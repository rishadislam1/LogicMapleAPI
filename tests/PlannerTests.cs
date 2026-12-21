using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Media.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    static readonly PlanDetails Autumn = new(null, null, "Science", "Autumn", new("https://example.test/apply"),
        "planning", new(2028, 9, 1), "owner only", "", null, "", [new("task", "Prepare", new(2028, 8, 1), new(2028, 7, 1), false, null)]);

    [Fact]
    public void PlannerInvariants()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Throws<ArgumentException>(() => PersonalPlan.Revise(null, Autumn with { Status = "submit" }, now));
        Assert.Throws<ArgumentException>(() => PersonalPlan.Revise(null, Autumn with { Apply = new("http://example.test/") }, now));
        Assert.Throws<ArgumentException>(() => PersonalPlan.Revise(null, Autumn with
        {
            Steps = [Autumn.Steps[0] with { Remind = new(2029, 1, 1) }]
        }, now));
    }

    [PostgreSqlFact]
    public Task PlannerIsolationAndVaultLoss() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdmissionsDb>();
        var media = scope.ServiceProvider.GetRequiredService<MediaDb>();
        await db.Database.MigrateAsync();
        await media.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await app.StartAsync();
        var student = new Visitor(app);
        await Member(app, "plan@example.test");
        await student.SignIn("plan@example.test");
        var other = new Visitor(app);
        await other.SignIn("other25@example.test", await Member(app, "other25@example.test", "reviewer"));
        const string path = "v1/admissions/applications";
        var file = new Asset
        {
            Owner = student.Id,
            Id = Guid.NewGuid(),
            Name = "record.pdf",
            Kind = "document",
            Type = "application/pdf",
            State = "ready",
            Created = DateTimeOffset.UtcNow,
            Metadata = new("", "", "", "", null)
        };
        media.Assets.Add(file);
        await media.SaveChangesAsync();
        async Task<PlanView[]> List(Visitor actor) => (await (await actor.Get(path)).Content.ReadFromJsonAsync<PlanView[]>())!;
        async Task<Guid> Save(PlanWrite write) =>
            await (await student.Post(path, write)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<Guid>();
        var original = new PlanWrite(null, 0, Autumn with
        {
            Steps = [Autumn.Steps[0], new("document", "Record", null, null, true, file.Id)]
        });
        var id = await Save(original);
        await Save(original with { Details = Autumn with { Intake = "Spring" } });
        Assert.Empty(await List(other));
        Assert.Empty((await (await other.Get(path + "/vault")).Content.ReadFromJsonAsync<VaultFile[]>())!);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.Post(path, original)).StatusCode);
        var update = new PlanWrite(id, 1, original.Details with
        {
            Deadline = new(2028, 9, 10),
            Status = "preparing",
            Steps = [Autumn.Steps[0] with { Due = new(2028, 8, 5) }, original.Details.Steps[1]]
        });
        Assert.Equal(HttpStatusCode.NotFound, (await other.Post(path, update)).StatusCode);
        await Save(update);
        Assert.Equal(HttpStatusCode.Conflict, (await student.Post(path, update)).StatusCode);
        media.Assets.Remove(file);
        await media.SaveChangesAsync();
        var plans = await List(student);
        Assert.Equal(2, plans.Length);
        var first = plans.Single(x => x.Id == id);
        Assert.Equal("owner only", first.Plan.Details.Notes);
        Assert.Equal(2, first.Plan.History.Length);
        Assert.Equal(new DateOnly(2028, 8, 5), first.Plan.Details.Steps[0].Due);
        Assert.Equal(file.Id, Assert.Single(first.Unavailable));
        Assert.Equal(HttpStatusCode.BadRequest, (await student.Post(path, update with { Version = 2 })).StatusCode);
        var url = $"{path}/{id}?version=2";
        Assert.Equal(HttpStatusCode.NotFound, (await other.Delete(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await student.Delete(url)).StatusCode);
        Assert.Equal("Spring", Assert.Single(await List(student)).Plan.Details.Intake);
    });
}
