using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Directory.Application;
using LogicMaple.Modules.Directory.Domain;
using LogicMaple.Modules.Directory.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    [PostgreSqlFact]
    public Task ProgrammeVersionsAndPublication() => WithDatabaseAsync(async (directory, connection) =>
    {
        await directory.Database.MigrateAsync();
        var directoryStore = new CatalogueStore(directory, TimeProvider.System);
        var evidence = new DirectoryEvidence("https://official.example.test", new(2025, 1, 1), "Synthetic evidence");
        var facts = new DestinationFacts([new("en","Test destination")], "Test", "Test", "Test", [], [], [], evidence);
        await directoryStore.SaveDestination("ZX", new("ZX","Test destination","ZX",facts,0,"verified"), true, null, default);
        var institution = (await directoryStore.SaveInstitution(null, new("ZX", new([new("en","Synthetic university")],
            "Public", [], [], [], [], evidence), 0, "verified"), true, null, default))!;
        var config = new DbContextOptionsBuilder<AdmissionsDb>();
        AdmissionsDb.Configure(config, connection);
        await using var db = new AdmissionsDb(config.Options);
        Assert.False(db.Database.HasPendingModelChanges());
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();

        await using var app = Api.Program.CreateApp(["--ConnectionStrings:Postgres", connection], host => host.UseTestServer());
        app.Use(next => context =>
        {
            if (context.Request.Headers.TryGetValue("X-Test-Role", out var role))
                context.User = new ClaimsPrincipal(new ClaimsIdentity([
                    new Claim(ClaimTypes.Role, role.ToString()), new Claim("amr", "mfa"),
                    new Claim(ClaimTypes.NameIdentifier, "43cb8df3-3a1d-4f06-9687-3c541863a198")
                ], "Test"));
            return next(context);
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        const string basePath = "/v1/admissions";
        const string admin = basePath + "/admin/programmes";
        const string list = basePath + "/programmes";
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(admin)).StatusCode);
        var csrf = await client.GetAsync("/v1/auth/csrf");
        client.DefaultRequestHeaders.Add("Cookie", csrf.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        client.DefaultRequestHeaders.Add("X-CSRF", (await csrf.Content.ReadFromJsonAsync<Csrf>())!.Token);

        void Role(string value)
        {
            client.DefaultRequestHeaders.Remove("X-Test-Role");
            client.DefaultRequestHeaders.Add("X-Test-Role", value);
        }
        Role("data-steward");
        async Task<DepartmentView> Department(string name)
        {
            var response = await client.PostAsJsonAsync(basePath + "/admin/departments", new DepartmentInput(institution.Id, name));
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<DepartmentView>())!;
        }
        var engineering = await Department("Engineering");
        var science = await Department("Science");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(basePath + "/admin/departments",
            new DepartmentInput(Guid.NewGuid(), "Unknown institution"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(basePath + "/admin/departments",
            new DepartmentInput(institution.Id, "engineering"))).StatusCode);

        var official = new Evidence(new Uri("https://admissions.example.test"), new(2025, 1, 1));
        var fixedAt = new DeadlineInput("June 1 at 17:00", false, "2026-06-01T17:00", "Europe/Paris", null, CutoffPrecision.Minute);
        var rolling = new DeadlineInput("Until places fill", true, null, null, null, null);
        RoundInput Call(string name, DeadlineInput deadline) =>
            new(Guid.NewGuid(), name, "non-eu", official.OfficialSource, deadline, false, official);
        var current = new IntakeInput(Guid.NewGuid(),"Main intake",[Call("First call",fixedAt),Call("Rolling call",rolling)],null);
        var old = new IntakeInput(Guid.NewGuid(),"Old intake",[Call("Former round",rolling)],current.Id);
        ProgrammeDraft Draft(string title, RuleKind kind, decimal minimum, decimal amount) =>
            new(title, 2026, DegreeLevel.Integrated, Modality.Hybrid, 60, "en", new(300,"ECTS"), new("061","Computing"), official,
                [], [new("non-eu","Non-EU")], [new("Tuition",amount,"EUR","per academic year","non-eu",official)],
                [new(kind,"non-eu",null,minimum,kind.ToString(),"Department rule",official,kind==RuleKind.Ielts ? new(null,null,6m,null) : null)],
                [], [current,old]);

        var eng = new ProgrammeWrite(engineering.Id, 0, "draft", Draft("Integrated engineering",RuleKind.Ielts,7m,14000m));
        var wrongScope = eng with { Draft = eng.Draft with { Fees = [eng.Draft.Fees[0] with { Category = "unknown" }] } };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(admin, wrongScope)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(admin, eng with { Action = "publish" })).StatusCode);
        var saved = await client.PostAsJsonAsync(admin, eng);
        saved.EnsureSuccessStatusCode();
        var draft = (await saved.Content.ReadFromJsonAsync<ProgrammeView>())!;
        var id = draft.Programme.Id;
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(list + "/" + id)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<ProgrammePage>(list))!.Items);

        Role("reviewer");
        var published = eng with { ExpectedRevision=1,Action="publish" };
        (await client.PutAsJsonAsync(admin+"/"+id,published)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(admin+"/"+id,published)).StatusCode);
        var sci = new ProgrammeWrite(science.Id,0,"publish",Draft("Integrated science",RuleKind.Toefl,92m,9200m));
        var savedScience = await client.PostAsJsonAsync(admin,sci);
        savedScience.EnsureSuccessStatusCode();
        var second = (await savedScience.Content.ReadFromJsonAsync<ProgrammeView>())!;
        Role("data-steward");
        var change = eng with { ExpectedRevision=2,Draft=eng.Draft with { Title="Engineering revision draft" } };
        (await client.PutAsJsonAsync(admin+"/"+id,change)).EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        var visible = (await client.GetFromJsonAsync<ProgrammeView>(list+"/"+id))!;
        var scienceVisible = (await client.GetFromJsonAsync<ProgrammeView>(list+"/"+second.Programme.Id))!;
        Assert.Equal(2,visible.Programme.Revision);
        Assert.Equal("Integrated engineering",visible.Draft.Title);
        Assert.Equal(14000m,Assert.Single(visible.Draft.Fees).Amount);
        Assert.Equal(9200m,Assert.Single(scienceVisible.Draft.Fees).Amount);
        Assert.Equal(6m,Assert.Single(visible.Draft.Rules).Bands!.Writing);
        Assert.Equal(RuleKind.Toefl,Assert.Single(scienceVisible.Draft.Rules).Kind);
        Assert.Equal(engineering.Id,visible.Programme.Department.Id);
        Assert.Equal(science.Id,scienceVisible.Programme.Department.Id);
        Assert.Equal(2,visible.Draft.Intakes[0].Rounds.Length);
        Assert.Equal(current.Id,visible.Draft.Intakes[1].Successor);
        Assert.Equal(new DateTimeOffset(2026,6,1,15,0,0,TimeSpan.Zero),visible.Dates.Single(d=>d.Id==current.Rounds[0].Id).CutoffUtc);
        Assert.Null(visible.Dates.Single(d=>d.Id==current.Rounds[1].Id).CutoffUtc);
        Assert.Equal(2,(await client.GetFromJsonAsync<ProgrammePage>(list+"?institution="+institution.Id))!.Items.Length);
        Assert.Single((await client.GetFromJsonAsync<ProgrammePage>(list+"?q=science"))!.Items);
        Role("reviewer");
        Assert.Equal(new[] {3,2,1},await client.GetFromJsonAsync<int[]>(admin+"/"+id+"/history"));
        (await client.PutAsJsonAsync(admin+"/"+id,eng with { ExpectedRevision=3,Action="archive" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync(list+"/"+id)).StatusCode);
        (await client.PutAsJsonAsync(admin+"/"+id,eng with { ExpectedRevision=4,Action="publish" })).EnsureSuccessStatusCode();
        (await client.GetAsync(list+"/"+id)).EnsureSuccessStatusCode();

        await db.Database.GetService<IMigrator>().MigrateAsync("0");
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync());
    });
}
