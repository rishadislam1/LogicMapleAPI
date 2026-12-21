using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private static readonly GradeScale Inverted = new("Sample", "https://example.test/rule", new(2025, 1, 1),
        "2025/26", "Points", 5, 4, 1, 1, 4, [], null);
    private static readonly TranscriptLine Maths = new("M1", "Calculus", 1, 3, "Math");
    private static readonly TranscriptDraft Sheet = new(Guid.NewGuid(), 1, "semester", true,
        [Maths, new("M2", "Geometry", 3, 1, "Math")], "Math", 10);

    [Fact]
    public void GradeBoundariesAndWeightedCredits()
    {
        GradeTools.Validate(Inverted);
        var template = new GradeTemplate(Sheet.Template!.Value, 1, Inverted, false);
        var report = GradeTools.Calculate(Sheet, template);
        Assert.Equal(1.5m, report.Average);
        Assert.Equal(3.5m, report.Converted);
        Assert.Null(report.MappedEcts);
        Assert.Equal("unsupported", report.CreditStatus);
        Assert.True(report.Informal);
        var bands = Inverted with { Bands = [new(2, 4), new(4, 1)], SemesterToEcts = 2 };
        GradeTools.Validate(bands);
        Assert.Equal(4, bands.ConvertGrade(2));
        Assert.Equal(1, bands.ConvertGrade(4));
        Assert.Null(bands.ConvertGrade(4.001m));
        var converted = GradeTools.Calculate(Sheet, template with { Scale = bands });
        Assert.Equal(8, converted.MappedEcts);
        Assert.Equal(2, converted.Shortfall);
        Assert.Throws<InvalidProgramme>(() => GradeTools.Validate(bands with { Pass = 6 }));
        Assert.Throws<InvalidProgramme>(() => GradeTools.Validate(bands with { Bands = [new(2, 4)] }));
        Assert.Throws<InvalidProgramme>(() => GradeTools.Validate(bands with { Source = "http://example.test" }));
        var forward = Inverted with { Worst = 0, Pass = 50, Best = 100, TargetBest = 1, TargetPass = 4 };
        GradeTools.Validate(forward);
        Assert.Equal(2.5m, forward.ConvertGrade(75));
    }

    [Fact]
    public void GradeIncompleteAndDuplicateRowsNeverCount()
    {
        var template = new GradeTemplate(Sheet.Template!.Value, 1, Inverted, false);
        Assert.Equal("duplicate", GradeTools.Calculate(Sheet with { Modules = [Maths, Maths with { Code = " m1 " }] }, template).GradeStatus);
        Assert.Null(GradeTools.Calculate(Sheet with { Complete = false }, template).Average);
        Assert.Null(GradeTools.Calculate(Sheet with { Modules = [Maths with { Grade = null }] }, template).Converted);
        Assert.Equal("outside-scale", GradeTools.Calculate(Sheet with { Modules = [Maths with { Grade = 6 }] }, template).GradeStatus);
        Assert.Null(GradeTools.Calculate(Sheet with { Template = null, Revision = null }, null).Converted);
        Assert.Throws<InvalidProgramme>(() => GradeTools.Calculate(Sheet with { Modules = [Maths with { Credits = 0 }] }, template));
    }

    [Fact]
    public Task GradePrivateCorrectionDeletionAndLibrary() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdmissionsDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        const string path = "v1/admissions/grades/transcript";
        const string admin = "v1/admissions/admin/equivalences";
        await app.StartAsync();
        using var guest = app.GetTestClient();
        guest.BaseAddress = new("https://localhost");
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(path)).StatusCode);
        var first = new Visitor(app);
        var second = new Visitor(app);
        await Member(app, "grade1@example.test");
        await Member(app, "grade2@example.test");
        await first.SignIn("grade1@example.test");
        await second.SignIn("grade2@example.test");
        var write = new GradeWrite(null, 0, Inverted, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await first.Post(admin, write)).StatusCode);
        var staff = new Visitor(app);
        await staff.SignIn("grade-review@example.test", await Member(app, "grade-review@example.test", "reviewer"));
        var item = (await (await staff.Post(admin, write)).Content.ReadFromJsonAsync<GradeTemplate>())!;
        var draft = Sheet with { Template = item.Id };
        var report = await (await first.Post("v1/admissions/grades/calculate", draft)).Content.ReadFromJsonAsync<GradeReport>();
        Assert.Equal(3.5m, report!.Converted);
        var saved = (await (await first.Put(path, new TranscriptWrite(draft, null))).Content.ReadFromJsonAsync<TranscriptRecord>())!;
        Assert.NotNull(saved.Version);
        Assert.DoesNotContain("Calculus", (await db.Set<PrivateTranscript>().AsNoTracking().SingleAsync()).Ciphertext);
        Assert.Null((await (await second.Get(path)).Content.ReadFromJsonAsync<TranscriptRecord>())!.Draft);
        Assert.Equal(HttpStatusCode.Conflict, (await second.Delete(path + "?version=" + saved.Version)).StatusCode);
        var edit = new TranscriptWrite(draft with { Modules = [Maths with { Grade = 2 }] }, saved.Version);
        var updated = (await (await first.Put(path, edit)).Content.ReadFromJsonAsync<TranscriptRecord>())!;
        Assert.Equal(2, (await (await first.Get(path)).Content.ReadFromJsonAsync<TranscriptRecord>())!.Draft!.Modules[0].Grade);
        Assert.Equal(HttpStatusCode.Conflict, (await first.Put(path, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await first.Delete(path + "?version=" + updated.Version)).StatusCode);
        Assert.Empty(await db.Set<PrivateTranscript>().ToArrayAsync());
        var archive = write with { Id = item.Id, Revision = 1, Archived = true };
        (await staff.Post(admin, archive)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await staff.Post(admin, archive)).StatusCode);
        Assert.Empty((await guest.GetFromJsonAsync<GradeTemplate[]>("v1/admissions/grades/templates"))!);
        Assert.Equal(HttpStatusCode.Conflict, (await first.Post("v1/admissions/grades/calculate", draft)).StatusCode);
        await db.GetService<IMigrator>().MigrateAsync("20261221070100_EligibilityProfiles");
    });
}
