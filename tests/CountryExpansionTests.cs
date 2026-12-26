using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed class CountryExpansionTests
{
    [Fact]
    public void SeedQueueContainsEveryCountryAndSupportsConfiguredGroups()
    {
        var catalog = new ExpansionCountries(new Dictionary<string, string[]> { ["Pilot group"] = ["AL", "XK"] });
        var queue = catalog.Apply(new Dictionary<string, ExpansionCountry>());
        Assert.Equal(51, queue.Countries.Length);
        Assert.Equal(51, queue.Countries.Select(country => country.Code).Distinct().Count());
        Assert.Contains(queue.Countries, country => country.Code == "AT");
        Assert.Contains(queue.Countries, country => country.Code == "XK" && country.Groups.Contains("Pilot group"));
        Assert.All(queue.Countries, c => Assert.Equal(("no-sources", 0, 0, 0), (c.State, c.Sources, c.Pending, c.Reconciled)));
        Assert.Throws<InvalidOperationException>(() => new ExpansionCountries(new Dictionary<string, string[]> { ["Invalid"] = ["ZZ"] }));
    }
}

public sealed partial class DirectoryPostgresTests
{
    private sealed class CountryPilotTransport : IAcquisitionTransport
    {
        public int Calls { get; private set; }
        public Task<Downloaded> GetAsync(AcquisitionPlan plan, Uri url, AcquisitionRights rights, Validator? validator, CancellationToken ct)
        {
            Calls++;
            var body = Encoding.UTF8.GetBytes("""
                {"items":[{"id":"fixture-course-1","name":"Synthetic Applied Sciences","fee":"1.250,00 EUR","campus":"Test Campus"}]}
                """);
            return Task.FromResult(new Downloaded(url, body, new("\"fixture\"", null), false));
        }
    }

    [PostgreSqlFact]
    public Task CountryExpansionPilotReachesIndependentReviewAndReplay() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using (var setup = app.Services.CreateAsyncScope())
        {
            await CatalogueStore.SeedAsync(setup.ServiceProvider.GetRequiredService<DirectoryDb>());
            var ingestion = setup.ServiceProvider.GetRequiredService<IngestionDb>();
            Assert.False(ingestion.Database.HasPendingModelChanges());
            await ingestion.Database.MigrateAsync();
        }
        await app.StartAsync();
        var operatorUser = new Visitor(app);
        await operatorUser.SignIn("country-operator@example.test", await Member(app, "country-operator@example.test", "owner"));
        var reviewer = new Visitor(app);
        await reviewer.SignIn("country-reviewer@example.test", await Member(app, "country-reviewer@example.test", "reviewer"));
        var student = new Visitor(app);
        await Member(app, "country-student@example.test");
        await student.SignIn("country-student@example.test");
        const string endpoint = "v1/country-connectors/";
        const string evidence = "https://register.example.test/open/data";
        const string reviews = "v1/extraction/reviews";
        Assert.Equal(HttpStatusCode.Unauthorized, (await new Visitor(app).Get(endpoint + "coverage")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.Get(endpoint + "coverage")).StatusCode);

        async Task<T> Read<T>(Visitor user, string path)
        {
            using var response = await user.Get(path);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
        async Task<ExpansionCountry> Country(string code) =>
            (await Read<ExpansionQueue>(reviewer, endpoint + "coverage")).Countries.Single(row => row.Code == code);

        var queue = await Read<ExpansionQueue>(reviewer, endpoint + "coverage");
        Assert.Equal(51, queue.Countries.Length);
        Assert.All(queue.Countries, row => Assert.Equal(("no-sources", 0), (row.State, row.Pending)));

        var terms = SourceRuleTests.Terms("api") with
        {
            RetainSnapshots = true, Languages = ["de"], Fields = ["name", "stable-id", "campus", "tuition"]
        };
        var created = await operatorUser.Post("v1/sources", new NewSource("country-pilot-fixture", "Synthetic register",
            "Fixture publisher", "AT", null, terms));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = (await created.Content.ReadFromJsonAsync<Outcome>())!.Id!.Value;
        var sourcePath = "v1/sources/" + source;
        var configuration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", "country-expansion", "connector.v1.json"));
        var connector = JsonSerializer.Deserialize<CountryConnector>(configuration, JsonSerializerOptions.Web)! with { Source = source };
        var transport = new CountryPilotTransport();

        Assert.Equal(HttpStatusCode.Forbidden, (await operatorUser.Post(endpoint + "verify", connector)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorUser.Post(endpoint + "verify", connector with { Source = Guid.NewGuid() })).StatusCode);
        Assert.Equal("rights-required", (await Country("AT")).State);
        var submitted = await Read<SourceDetail>(operatorUser, sourcePath);
        Assert.Equal(HttpStatusCode.Conflict,
            (await operatorUser.Post(sourcePath + "/schedule", new ScheduleRequest(submitted.Source.Version, true))).StatusCode);
        Guid run;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IngestionDb>();
            var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
            var runner = new AcquisitionRunner(new AcquisitionGate(db, clock), transport, new AcquisitionStore(db, clock),
                new OfflineChromium(false), clock);
            var plan = new AcquisitionPlan(source, new Uri(evidence), FeedFormat.Api);
            var refused = await Assert.ThrowsAsync<AcquisitionFailure>(() => runner.StartAsync(plan, default));
            Assert.Equal("unknown-permission", refused.Code);
            Assert.Equal(0, transport.Calls);

            var decision = new Decision(submitted.Source.Version, "approve", 1, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
                "Synthetic licence verified");
            Assert.Equal(HttpStatusCode.Forbidden, (await operatorUser.Post(sourcePath + "/decisions", decision)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(sourcePath + "/decisions", decision)).StatusCode);
            using var verified = await operatorUser.Post(endpoint + "verify", connector);
            verified.EnsureSuccessStatusCode();
            var access = (await verified.Content.ReadFromJsonAsync<ConnectorScope>())!;
            Assert.True(access.CanSchedule);
            Assert.Equal(HttpStatusCode.NoContent,
                (await operatorUser.Post(sourcePath + "/schedule", new ScheduleRequest(access.SourceVersion, true))).StatusCode);
            Assert.Equal(1, (await Country("AT")).Scheduled);
            var acquisition = await runner.StartAsync(plan, default);
            Assert.Equal("complete", acquisition.Status);
            run = acquisition.Run;
        }

        var input = new CountryImport(connector, run, 0, 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await operatorUser.Post(endpoint + "verify", connector with { SchemaVersion = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorUser.Post(endpoint + "verify", connector with { Cycle = 2027 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await operatorUser.Post(endpoint + "dry-run",
            input with { Connector = connector with { EvidenceUrl = evidence + "/other" } })).StatusCode);
        using var preview = await operatorUser.Post(endpoint + "dry-run", input);
        preview.EnsureSuccessStatusCode();
        var dry = (await preview.Content.ReadFromJsonAsync<ConnectorPreview>())!;
        Assert.Equal(1, dry.Total);
        Assert.Equal("EUR 1250", Assert.Single(Assert.Single(dry.Sample).Fields).Value);
        Assert.Equal(0, (await Country("AT")).Pending);
        Assert.Equal(HttpStatusCode.Forbidden, (await reviewer.Post(endpoint + "stage", input)).StatusCode);
        using var staged = await operatorUser.Post(endpoint + "stage", input);
        staged.EnsureSuccessStatusCode();
        var reviewId = Assert.Single((await staged.Content.ReadFromJsonAsync<Staged>())!.Reviews);
        using var second = await operatorUser.Post(endpoint + "stage", input);
        second.EnsureSuccessStatusCode();
        var replay = (await second.Content.ReadFromJsonAsync<Staged>())!;
        Assert.True(replay.Replay);
        Assert.Equal(reviewId, Assert.Single(replay.Reviews));
        var waiting = await Country("AT");
        Assert.Equal(("awaiting-review", 1, 0), (waiting.State, waiting.Pending, waiting.Reconciled));
        Assert.NotNull(waiting.LastCapture);
        Assert.Empty((await Read<ReviewPage>(reviewer, reviews + "?country=GB")).Items);
        Assert.Equal(reviewId, Assert.Single((await Read<ReviewPage>(reviewer, reviews + "?country=AT")).Items).Id);
        var reviewPath = $"{reviews}/{reviewId}";
        var draft = await Read<ReviewDetail>(reviewer, reviewPath);
        Assert.Equal(7, draft.MappingVersion);
        Assert.Equal(terms.Attribution, draft.Attribution);
        Assert.Equal(dry.EvidenceHash, draft.Digest);
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(reviewPath + "/decisions",
            new ReviewDecision(draft.Review.Version, "split", null, null, null, "Confirmed fixture identity"))).StatusCode);
        var ready = await Read<ReviewDetail>(reviewer, reviewPath);
        var approval = new ReviewDecision(ready.Review.Version, "approve", null, null, null, "Confirmed fixture evidence");
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorUser.Post(reviewPath + "/decisions", approval)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(reviewPath + "/decisions", approval)).StatusCode);
        Assert.Equal("reviewed-evidence", (await Country("AT")).State);

        var current = (await Read<SourceDetail>(reviewer, sourcePath)).Source;
        Assert.Equal(HttpStatusCode.NoContent, (await operatorUser.Post(sourcePath + "/decisions",
            new Decision(current.Version, "pause", current.LatestRevision, null, "Pause after fixture"))).StatusCode);
        Assert.Equal(0, (await Country("AT")).Scheduled);
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorUser.Post(endpoint + "stage", input)).StatusCode);
        Assert.Equal(1, transport.Calls);
        await using var read = app.Services.CreateAsyncScope();
        var store = read.ServiceProvider.GetRequiredService<IngestionDb>();
        Assert.Empty(await store.Fields.AsNoTracking().ToArrayAsync());
    });
}
