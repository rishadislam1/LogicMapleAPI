using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Directory.Domain;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class RefreshClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan time) => now += time;
    }

    private sealed class QualityTransport : IAcquisitionTransport
    {
        public int Count { get; set; } = 10;
        public bool Broken { get; set; }
        public bool Defer { get; set; }
        public int Requests { get; private set; }
        public string Fee { get; set; } = "900 EUR";

        public Task<Downloaded> GetAsync(AcquisitionPlan plan, Uri url, AcquisitionRights rights, Validator? validator, CancellationToken ct)
        {
            Requests++;
            Assert.True(plan.Scheduled);
            if (Defer) throw new AcquisitionFailure("source-deferred", true);
            var items = Enumerable.Range(1, Count).Select(i => Broken
                ? (object)new { id = "fixture-" + i, name = "Synthetic report " + i, unexpected = Fee }
                : new { id = "fixture-" + i, name = "Synthetic report " + i, fee = Fee }).ToArray();
            return Task.FromResult(new Downloaded(url, JsonSerializer.SerializeToUtf8Bytes(new { items }), new(null, null), false));
        }
    }

    [PostgreSqlFact]
    public Task ScheduledRefreshGuardsLastGoodPublicationAndAcceptsPublicCorrections() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        Guid programme;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            await services.GetRequiredService<IngestionDb>().Database.MigrateAsync();
            await services.GetRequiredService<AdmissionsDb>().Database.MigrateAsync();
            await CatalogueStore.SeedAsync(services.GetRequiredService<DirectoryDb>());
            var catalogue = services.GetRequiredService<CatalogueStore>();
            var evidence = new DirectoryEvidence("https://catalogue.example.test", new(2025, 1, 1), "Fixture");
            var destination = new DestinationFacts([new("en", "Test destination")], "Test", "Test", "Test", [], [], [], evidence);
            await catalogue.SaveDestination("AL", new("AL", "Synthetic destination", "AL", destination, 1, "verified"), true, null, default);
            var institution = (await catalogue.SaveInstitution(null, new("AL", new([new("en", "Quality fixture university")],
                "Public", [], [], [], [], evidence), 0, "verified"), true, null, default))!.Id;
            var admissions = services.GetRequiredService<ProgrammeCatalogue>();
            var department = (await admissions.AddDepartment(new(institution, "Engineering"), default)).Id;
            var draft = new ProgrammeDraft("Quality fixture programme", 2026, DegreeLevel.Integrated, Modality.Hybrid, 60, "en",
                new(300, "ECTS"), new("061", "Computing"), new(new Uri(evidence.Url), new(2025, 1, 1)),
                [], [new("non-eu", "Non-EU")], [], [], [], []);
            programme = (await admissions.Save(null, new(department, 0, "publish", draft), true, null, default))!.Programme.Id;
        }
        await app.StartAsync();
        var steward = new Visitor(app);
        await steward.SignIn("quality-steward@example.test", await Member(app, "quality-steward@example.test", "data-steward"));
        var reviewer = new Visitor(app);
        await reviewer.SignIn("quality-reviewer@example.test", await Member(app, "quality-reviewer@example.test", "reviewer"));
        var student = new Visitor(app);
        await Member(app, "quality-student@example.test");
        await student.SignIn("quality-student@example.test");

        const string url = "https://register.example.test/open/list";
        const string quality = "v1/data-quality";
        var clock = new RefreshClock();
        var transport = new QualityTransport();
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var terms = SourceRuleTests.Terms("api") with { RetainSnapshots = true, Fields = ["name", "stable-id", "tuition"] };
        var created = await steward.Post("v1/sources", new NewSource("quality-fixture", "Quality source", "Synthetic", "AL", null, terms));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = (await created.Content.ReadFromJsonAsync<Outcome>())!.Id!.Value;
        var sourcePath = "v1/sources/" + source;
        var connector = new CountryConnector(1, 1, "AL", source, 1, url, "api", "en-GB", "fees", 2026,
            "name", "id", null, null, [new("fee", "tuition", "fee", "EUR", null)], "programme");
        var profile = new RefreshProfile(connector, 1);

        async Task<T> Read<T>(Visitor visitor, string path)
        {
            using var response = await visitor.Get(path);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
        Task<SourceDetail> Source() => Read<SourceDetail>(reviewer, sourcePath);
        Task<QualityPage> Quality() => Read<QualityPage>(reviewer, quality);
        async Task<ProgrammeEvidence> PublicValue() => Assert.Single(await Read<ProgrammeEvidence[]>(new Visitor(app),
            $"v1/admissions/programmes/{programme}/evidence?revision=1"));
        async Task<bool> Run(RefreshProfile? selected = null)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var db = services.GetRequiredService<IngestionDb>();
            var runner = new AcquisitionRunner(new AcquisitionGate(db, clock), transport, new AcquisitionStore(db, clock),
                new OfflineChromium(false, null), clock);
            return await new ScheduledRefresh(db, services.GetRequiredService<CountryExpansion>(),
                services.GetRequiredService<ReconciliationStore>(), runner, clock).RunAsync(selected ?? profile, default);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await new Visitor(app).Get(quality)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.Get(quality)).StatusCode);
        Assert.False(await Run());
        Assert.Equal(0, transport.Requests);
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(sourcePath + "/decisions",
            new Decision((await Source()).Source.Version, "approve", 1, today.AddDays(30), "Reviewed synthetic terms"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await steward.Post(sourcePath + "/schedule",
            new ScheduleRequest((await Source()).Source.Version, true))).StatusCode);
        clock.Advance(TimeSpan.FromMinutes(1));
        var field = new FieldInput(null, "fees", 2026, "fixture", "tuition", "EUR 900", url, SourceRuleTests.Hash,
            "Row 1", today.AddDays(-14), programme, 1);
        Assert.Equal(HttpStatusCode.Created, (await reviewer.Post(sourcePath + "/fields", field)).StatusCode);
        Assert.Equal("stale", (await PublicValue()).Freshness);

        transport.Defer = true;
        Assert.True(await Run());
        var retry = Assert.Single((await Quality()).History);
        Assert.Equal("retry", retry.Status);
        Assert.False(await Run());
        transport.Defer = false;
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(await Run());
        var healthy = Assert.Single((await Quality()).Sources);
        Assert.Equal(("change-review", 10), (healthy.Status, healthy.LastGoodCount));
        Assert.True(healthy.NextCheck >= clock.GetUtcNow().AddHours(24));
        Assert.Contains((await Quality()).History, x => x.Status == "change-review" && x.Run == retry.Run);
        Assert.False(await Run());

        transport.Broken = true;
        clock.Advance(TimeSpan.FromDays(2));
        Assert.True(await Run());
        var held = Assert.Single((await Quality()).Sources);
        Assert.True(held.Held);
        Assert.Equal(10, held.LastGoodCount);
        Assert.Contains((await Quality()).History, x => x.Reason == "source-structure-changed");
        var release = $"{quality}/{source}/fees/2026/release";
        Assert.Equal(HttpStatusCode.Conflict, (await reviewer.Post(release, new QualityRelease(held.Version, "Wait for recovery"))).StatusCode);
        var blocked = await reviewer.Post(sourcePath + "/fields", field with { Value = "EUR 100" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("quality-hold", (await blocked.Content.ReadFromJsonAsync<Outcome>())!.Reason);
        var afterFailure = await PublicValue();
        Assert.Equal(("EUR 900", "under-review"), (afterFailure.Value, afterFailure.Freshness));

        transport.Broken = false;
        transport.Count = 2;
        clock.Advance(TimeSpan.FromDays(2));
        Assert.True(await Run());
        Assert.Contains((await Quality()).History, x => x.Reason == "record-drop" && x.Missing == 8 && x.Records == 2);
        Assert.Equal("EUR 900", (await PublicValue()).Value);
        Assert.Equal(10, (await Read<ReviewPage>(reviewer, "v1/extraction/reviews")).Items.Length);

        transport.Count = 10;
        clock.Advance(TimeSpan.FromDays(2));
        Assert.True(await Run());
        var recovered = Assert.Single((await Quality()).Sources);
        Assert.True(recovered.Recoverable && recovered.Held);
        Assert.Equal(HttpStatusCode.Forbidden, (await steward.Post(release, new QualityRelease(recovered.Version, "No approval role"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(release, new QualityRelease(recovered.Version, "Coverage restored"))).StatusCode);
        Assert.Equal("stale", (await PublicValue()).Freshness);
        clock.Advance(TimeSpan.FromDays(2));
        Assert.True(await Run());
        Assert.Equal("healthy", Assert.Single((await Quality()).Sources).Status);
        Assert.Equal(10, (await Read<ReviewPage>(reviewer, "v1/extraction/reviews")).Items.Length);

        var first = (await Read<ReviewPage>(reviewer, "v1/extraction/reviews")).Items[0];
        var batch = new BulkReviewInput([new(first.Id, first.Version, null)], "Inspected batch");
        Assert.Equal(HttpStatusCode.Forbidden, (await student.Post(quality + "/bulk-review", batch)).StatusCode);
        var batchResult = await reviewer.Post(quality + "/bulk-review", batch);
        Assert.Equal("individual-review-required", Assert.Single((await batchResult.Content.ReadFromJsonAsync<BulkReviewResult[]>())!).Reason);

        var institutions = new RefreshProfile(connector with { Category = "institutions", SubjectKind = "institution",
            Fields = [new("name", "name", "text", null, null)] });
        Assert.True(await Run(institutions));
        var candidate = (await Read<ReviewPage>(reviewer, "v1/extraction/reviews")).Items.First(x => x.Category == "institutions");
        var reviewPath = $"v1/extraction/reviews/{candidate.Id}";
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(reviewPath + "/decisions", new ReviewDecision(candidate.Version,
            "split", null, null, null, "Verified unique fixture institution"))).StatusCode);
        var ready = await Read<ReviewDetail>(reviewer, reviewPath);
        var approved = await reviewer.Post(quality + "/bulk-review", new BulkReviewInput(
            [new(candidate.Id, ready.Review.Version, ready.TargetVersion)], "Verified the proposed name"));
        Assert.Equal(204, Assert.Single((await approved.Content.ReadFromJsonAsync<BulkReviewResult[]>())!).Status);
        Assert.Equal("approved", (await Read<ReviewDetail>(reviewer, reviewPath)).Review.State);

        var report = new ErrorReportInput(programme, "fees", "The fee in the official notice differs from the value shown.");
        using var guest = app.GetTestClient();
        guest.BaseAddress = new Uri("https://localhost/");
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.PostAsJsonAsync("v1/data-reports", report)).StatusCode);
        using var csrf = await guest.GetAsync("v1/auth/csrf");
        guest.DefaultRequestHeaders.Add("Cookie", csrf.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        guest.DefaultRequestHeaders.Add("X-CSRF", (await csrf.Content.ReadFromJsonAsync<Csrf>())!.Token);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync("v1/data-reports", report with { ProgrammeId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await guest.PostAsJsonAsync("v1/data-reports", report)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await guest.PostAsJsonAsync("v1/data-reports", report)).StatusCode);
        var received = Assert.Single((await Quality()).Reports);
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post($"{quality}/reports/{received.Id}/resolve",
            new QualityResolution("Checked the source and filed the correction"))).StatusCode);
        Assert.NotNull(Assert.Single((await Quality()).Reports).ResolvedAt);

        var requests = transport.Requests;
        clock.Advance(TimeSpan.FromDays(31));
        Assert.True(await Run());
        Assert.Equal(requests, transport.Requests);
        Assert.Contains((await Quality()).History, item => item.Reason == "expired");

        await using var rollback = app.Services.CreateAsyncScope();
        var finalDb = rollback.ServiceProvider.GetRequiredService<IngestionDb>();
        await finalDb.GetService<IMigrator>().MigrateAsync("20261220163255_EuropeanBaseline");
        Assert.Single(await finalDb.Fields.AsNoTracking().ToArrayAsync());
    });
}
