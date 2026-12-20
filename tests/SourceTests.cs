using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using LogicMaple.Modules.Ingestion.Infrastructure;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Directory.Domain;
using LogicMaple.Modules.Directory.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LogicMaple.Tests;

public sealed class SourceRuleTests
{
    internal static readonly string Hash = new('a', 64);
    internal static SourceTerms Terms(string method = "permitted-page") => new("Synthetic open licence",
        "https://register.example.test/licence", "Synthetic register", ["https://register.example.test/open"],
        10, 1, method, ["en", "bn"], ["name", "tuition"], ["institutions", "fees"], [2026], 24,
        "https://register.example.test/licence", Hash);

    private static readonly DateOnly Today = new(2026, 6, 1);
    private static Source New() => Source.Register(Guid.NewGuid(), "synthetic-register", "Synthetic", "Publisher", "XA", null)!;

    [Fact]
    public void CollectionNeedsCurrentUnrevokedPermission()
    {
        var source = New();
        source.Revise();
        var now = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal("unknown-permission", source.Schedule(null, now));
        Assert.False(source.Approve(2, Today.AddDays(30), Today));
        Assert.False(source.Approve(1, Today, Today));
        Assert.False(source.Approve(1, Today.AddDays(400), Today));
        Assert.True(source.Approve(1, Today.AddDays(30), Today));
        Assert.Null(source.Schedule(Terms(), now));
        Assert.Equal("manual-only", source.Schedule(Terms("manual-import"), now));
        Assert.Equal("expired", source.Schedule(Terms(), now.AddDays(31)));
        Assert.True(source.Pause());
        Assert.Null(source.NextRun);
        Assert.Equal("paused", source.Schedule(Terms(), now));
        Assert.True(source.Resume());
        Assert.Null(source.NextRun);
        Assert.True(source.Revoke());
        Assert.Equal("revoked", source.Schedule(Terms(), now));
        Assert.False(source.Verified(Today));
        // Only a newer revision can restore rights.
        Assert.False(source.Approve(1, Today.AddDays(30), Today));
        source.Revise();
        Assert.Equal("pending", source.State(Today));
        Assert.Equal("revoked", source.Schedule(Terms(), now));
        Assert.True(source.Approve(2, Today.AddDays(30), Today));
    }

    [Theory]
    [InlineData("https://register.example.test/open", true)]
    [InlineData("https://register.example.test/open/list?page=2", true)]
    [InlineData("https://register.example.test/openness", false)]
    [InlineData("https://register.example.test/open/../private", false)]
    [InlineData("https://register.example.test/open/%2e%2e/private", false)]
    [InlineData("https://register.example.test/open%2f..%2fprivate", false)]
    [InlineData("https://register.example.test.evil.test/open", false)]
    [InlineData("https://user@register.example.test/open", false)]
    [InlineData("https://register.example.test:8443/open", false)]
    [InlineData("http://register.example.test/open", false)]
    public void AllowlistMatchesHostAndPathSegments(string url, bool allowed) => Assert.Equal(allowed, Terms().Allows(url));

    [Theory]
    [InlineData("https://127.0.0.1/open")]
    [InlineData("https://localhost/open")]
    [InlineData("https://[::1]/open")]
    [InlineData("https://service.internal/open")]
    [InlineData("file:///etc/passwd")]
    public void PrivateTargetsCannotBeAllowlisted(string url) =>
        Assert.False((Terms() with { AllowedUrls = [url] }).Valid());

    [Fact]
    public void IncompleteTermsAreRejected()
    {
        Assert.True(Terms().Valid());
        Assert.False((Terms() with { Licence = "" }).Valid());
        Assert.False((Terms() with { EvidenceHash = "abc" }).Valid());
        Assert.False((Terms() with { RequestsPerMinute = 0 }).Valid());
        Assert.False((Terms() with { Categories = ["applicants"] }).Valid());
        Assert.False((Terms() with { Fields = [] }).Valid());
    }
}

public sealed partial class DirectoryPostgresTests
{
    [PostgreSqlFact]
    public Task SourceGovernanceAndCoverage() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        Guid institutionId;
        Guid programmeId;
        ProgrammeDraft programmeDraft;
        Guid departmentId;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IngestionDb>();
            Assert.False(db.Database.HasPendingModelChanges());
            await db.Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<AdmissionsDb>().Database.MigrateAsync();
            await CatalogueStore.SeedAsync(scope.ServiceProvider.GetRequiredService<DirectoryDb>());
            var catalogue = scope.ServiceProvider.GetRequiredService<CatalogueStore>();
            var citation = new DirectoryEvidence("https://catalogue.example.test", new(2025,1,1), "Synthetic");
            var destination = new DestinationFacts([new("en","Test destination")], "Test", "Test", "Test", [], [], [], citation);
            await catalogue.SaveDestination("AL", new("AL","Synthetic destination","AL",destination,1,"verified"), true, null, default);
            institutionId = (await catalogue.SaveInstitution(null, new("AL",new([new("en","Example University")],"Public",
                [],[],[],[],citation),0,"verified"),true,null,default))!.Id;
            var programmes = scope.ServiceProvider.GetRequiredService<ProgrammeCatalogue>();
            departmentId = (await programmes.AddDepartment(new(institutionId,"Engineering"),default)).Id;
            programmeDraft = new("Test programme",2026,DegreeLevel.Integrated,Modality.Hybrid,60,"en",
                new(300,"ECTS"), new("061","Computing"), new(new Uri("https://catalogue.example.test"),new(2025,1,1)),
                [],[new("non-eu","Non-EU")],[],[],[],[]);
            programmeId = (await programmes.Save(null,new(departmentId,0,"publish",programmeDraft),true,null,default))!.Programme.Id;
        }
        await app.StartAsync();
        var ownerKey = await Member(app, "owner@example.test", "owner");
        var stewardKey = await Member(app, "steward@example.test", "data-steward");
        var reviewerKey = await Member(app, "reviewer@example.test", "reviewer");
        await Member(app, "student@example.test");
        var owner = new Visitor(app);
        await owner.SignIn("owner@example.test", ownerKey);
        var steward = new Visitor(app);
        await steward.SignIn("steward@example.test", stewardKey);
        var reviewer = new Visitor(app);
        await reviewer.SignIn("reviewer@example.test", reviewerKey);
        var student = new Visitor(app);
        await student.SignIn("student@example.test");

        var terms = SourceRuleTests.Terms();
        var submission = new NewSource("synthetic-register", "Synthetic register", "Publisher", "AL", null, terms);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new Visitor(app).Get("v1/sources")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.Get("v1/sources")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.Get("v1/sources/coverage")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.Post("v1/sources", submission)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reviewer.Post("v1/sources", submission)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await steward.Post("v1/sources", submission with { Destination = "al" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await steward.Post("v1/sources", submission with { Destination = "ZZ" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await steward.Post("v1/sources", submission with { InstitutionId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await steward.Post("v1/sources", submission with { Destination = "AT", InstitutionId = institutionId })).StatusCode);
        var created = await steward.Post("v1/sources", submission);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<Outcome>())!.Id!.Value;
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post("v1/sources", submission)).StatusCode);
        var path = "v1/sources/" + id;

        async Task<SourceDetail> Detail() => (await (await reviewer.Get(path)).Content.ReadFromJsonAsync<SourceDetail>())!;
        async Task<CoveragePage> Coverage() =>
            (await (await reviewer.Get("v1/sources/coverage?destination=al")).Content.ReadFromJsonAsync<CoveragePage>())!;
        async Task<HttpStatusCode> Decide(Visitor who, string action, int revision, DateOnly? by = null) =>
            (await who.Post(path + "/decisions", new Decision((await Detail()).Source.Version, action, revision, by, "Synthetic review"))).StatusCode;
        async Task<HttpStatusCode> Schedule() =>
            (await steward.Post(path + "/schedule", new ScheduleRequest((await Detail()).Source.Version, true))).StatusCode;
        async Task<string?> Refusal(string url)
        {
            await using var scope = app.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ISourceRegistry>().RefusalAsync(id, url, CancellationToken.None);
        }
        async Task<Guid[]> Due()
        {
            await using var scope = app.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ISourceRegistry>().DueAsync(10, CancellationToken.None);
        }

        var url = "https://register.example.test/open/list";
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var field = new FieldInput(null, "fees", 2026, "synthetic-university", "tuition", "EUR 900",
            url, SourceRuleTests.Hash, "Row 2", today);

        // Unknown permission: no schedule, no publication, no live coverage.
        Assert.Equal(HttpStatusCode.Conflict, await Schedule());
        Assert.Equal("unknown-permission", await Refusal(url));
        Assert.Equal(HttpStatusCode.Conflict, (await reviewer.Post(path + "/fields", field)).StatusCode);
        var coverage = await Coverage();
        Assert.Equal(2, coverage.Total);
        Assert.All(coverage.Items, cell => Assert.Equal("unverified", cell.Status));

        // The submitter cannot approve their own revision.
        Assert.Equal(HttpStatusCode.Forbidden, await Decide(steward, "approve", 1, today.AddDays(30)));
        var own = await owner.Post("v1/sources", submission with { Code = "owner-register" });
        var ownId = (await own.Content.ReadFromJsonAsync<Outcome>())!.Id;
        var ownVersion = (await owner.Get("v1/sources/" + ownId)).Content.ReadFromJsonAsync<SourceDetail>();
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.Post($"v1/sources/{ownId}/decisions",
            new Decision((await ownVersion)!.Source.Version, "approve", 1, today.AddDays(30), "Self"))).StatusCode);

        var stale = (await Detail()).Source.Version;
        Assert.Equal(HttpStatusCode.NoContent, await Decide(reviewer, "approve", 1, today.AddDays(30)));
        Assert.Equal(HttpStatusCode.Conflict, (await reviewer.Post(path + "/decisions",
            new Decision(stale, "revoke", 1, null, "Stale"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, await Schedule());
        Assert.Equal(id, Assert.Single(await Due()));
        Assert.Null(await Refusal(url));
        Assert.Equal("url-not-allowed", await Refusal("https://other.example.test/open"));
        Assert.All((await Coverage()).Items, cell => Assert.Equal(1, cell.VerifiedSources));
        Assert.Equal(0, (await Coverage()).Live);

        // A published value stays linked to the revision and evidence that permitted it.
        Assert.Equal(HttpStatusCode.Conflict, (await reviewer.Post(path + "/fields", field with { Field = "visa" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await reviewer.Post(path + "/fields", field with { Cycle = 2027 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await reviewer.Post(path + "/fields", field with { EvidenceUrl = "https://other.example.test/a" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await reviewer.Post(path + "/fields", field with { EvidenceHash = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await steward.Post(path + "/fields", field)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await reviewer.Post(path + "/fields", field)).StatusCode);
        var published = Assert.Single((await Detail()).Fields);
        Assert.Equal((1, url, SourceRuleTests.Hash, "Row 2", "Synthetic register", true),
            (published.Revision, published.EvidenceUrl, published.EvidenceHash, published.Pointer, published.Attribution, published.Live));
        coverage = await Coverage();
        Assert.Equal(1, coverage.Live);
        Assert.Equal("live", coverage.Items.Single(c => c.Category == "fees").Status);
        Assert.Equal("no-data", coverage.Items.Single(c => c.Category == "institutions").Status);

        // Pausing and revoking both stop collection and remove live coverage.
        Assert.Equal(HttpStatusCode.NoContent, await Decide(steward, "pause", 1));
        Assert.Empty(await Due());
        Assert.Equal("paused", await Refusal(url));
        Assert.Equal(0, (await Coverage()).Live);
        Assert.Equal(HttpStatusCode.Forbidden, await Decide(steward, "resume", 1));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(reviewer, "resume", 1));
        Assert.Empty(await Due());
        Assert.Equal(HttpStatusCode.NoContent, await Schedule());
        Assert.Equal(HttpStatusCode.NoContent, await Decide(reviewer, "revoke", 1));
        Assert.Empty(await Due());
        Assert.Equal("revoked", await Refusal(url));
        Assert.Equal(HttpStatusCode.Conflict, await Schedule());
        Assert.Equal(HttpStatusCode.Conflict, (await reviewer.Post(path + "/fields", field)).StatusCode);
        Assert.Equal(0, (await Coverage()).Live);
        Assert.False(Assert.Single((await Detail()).Fields).Live);

        // A new revision adds history without rewriting it.
        Assert.Equal(HttpStatusCode.Created, (await steward.Post(path + "/revisions",
            new NewRevision((await Detail()).Source.Version, terms with { Licence = "Renewed licence" }))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, await Decide(reviewer, "approve", 2, today.AddDays(30)));
        var detail = await Detail();
        Assert.Equal(["Synthetic open licence", "Renewed licence"], detail.Revisions.OrderBy(r => r.Number).Select(r => r.Terms.Licence));
        Assert.Equal(1, Assert.Single(detail.Fields).Revision);
        Assert.False(Assert.Single(detail.Fields).Live);
        Assert.Equal(0, (await Coverage()).Live);
        var linked = field with { ProgrammeId=programmeId, ProgrammeRevision=1 };
        Assert.Equal(HttpStatusCode.Conflict,(await reviewer.Post(path + "/fields", linked with { ProgrammeRevision=2 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await reviewer.Post(path + "/fields", field with { InstitutionId=Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Created,(await reviewer.Post(path + "/fields", linked)).StatusCode);
        var scopedCoverage = (await (await reviewer.Get($"v1/sources/coverage?destination=AL&institution={institutionId}"))
            .Content.ReadFromJsonAsync<CoveragePage>())!;
        var cell = Assert.Single(scopedCoverage.Items);
        Assert.Equal(("Example University", "live", 1),(cell.InstitutionName,cell.Status,cell.LiveFields));
        async Task<ProgrammeEvidence[]> PublicEvidence(int revision = 1) => (await (await new Visitor(app).Get(
            $"v1/admissions/programmes/{programmeId}/evidence?revision={revision}")).Content.ReadFromJsonAsync<ProgrammeEvidence[]>())!;
        var publicField = Assert.Single(await PublicEvidence());
        Assert.Equal((url, SourceRuleTests.Hash, 2),(publicField.Url,publicField.Hash,publicField.SourceRevision));
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var programmes = scope.ServiceProvider.GetRequiredService<ProgrammeCatalogue>();
            await programmes.Save(programmeId,new(departmentId,1,"publish",programmeDraft with { Title="New revision" }),true,null,default);
        }
        Assert.Empty(await PublicEvidence());
        Assert.Equal(0,(await Coverage()).Live);
        Assert.Equal(HttpStatusCode.Created,(await reviewer.Post(path + "/fields", linked with { ProgrammeRevision=2 })).StatusCode);
        Assert.Empty(await PublicEvidence());
        Assert.Single(await PublicEvidence(2));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(reviewer,"revoke",2));
        Assert.Empty(await PublicEvidence(2));
        await using var raw = new NpgsqlConnection(connection);
        await raw.OpenAsync();
        foreach (var statement in new[] { "UPDATE ingestion.\"Revisions\" SET \"At\"=now()",
            "DELETE FROM ingestion.\"Decisions\"", "UPDATE ingestion.\"Fields\" SET \"Value\"='changed'" })
        {
            await using var command = new NpgsqlCommand(statement, raw);
            await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        }
    });
}
