using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private static string GermanFixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "germany", name);
    private static async Task<CountryConnector> GermanyProfile(string category, Guid source, string evidence)
    {
        var json = await File.ReadAllTextAsync(GermanFixture($"manual-{category}.v1.json"));
        return JsonSerializer.Deserialize<CountryConnector>(json, JsonSerializerOptions.Web)! with
        {
            Source = source, EvidenceUrl = evidence
        };
    }

    [PostgreSqlFact]
    public Task GermanyConnectorStagesScopedRoutesAndFeeChangesThroughReview() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await CatalogueStore.SeedAsync(scope.ServiceProvider.GetRequiredService<DirectoryDb>());
            var ingestion = scope.ServiceProvider.GetRequiredService<IngestionDb>();
            Assert.False(ingestion.Database.HasPendingModelChanges());
            await ingestion.Database.MigrateAsync();
        }
        await app.StartAsync();
        var steward = new Visitor(app);
        await steward.SignIn("de-steward@example.test", await Member(app, "de-steward@example.test", "data-steward"));
        var reviewer = new Visitor(app);
        await reviewer.SignIn("de-reviewer@example.test", await Member(app, "de-reviewer@example.test", "reviewer"));
        const string endpoint = "v1/country-connectors/";
        const string reviewPath = "v1/extraction/reviews";
        const string evidence = "https://register.example.test/open/germany";
        var admissions = await GermanyProfile("admissions", Guid.Empty, evidence);
        var fees = await GermanyProfile("fees", Guid.Empty, evidence);
        var fields = admissions.Fields.Concat(fees.Fields).Select(field => field.Field)
            .Concat(["name", "stable-id", "campus", "status"]).Distinct().ToArray();
        var terms = SourceRuleTests.Terms("manual-import") with
        {
            RetainSnapshots = true, Languages = ["de"], Fields = fields, Categories = ["admissions", "fees"], Cycles = [2027]
        };

        async Task<T> Read<T>(string path)
        {
            using var response = await reviewer.Get(path);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
        async Task<ExpansionCountry> Coverage()
        {
            var queue = await Read<ExpansionQueue>(endpoint + "coverage");
            return Assert.Single(queue.Countries, row => row.Code == "DE");
        }

        Assert.Equal("no-sources", (await Coverage()).State);
        using var created = await steward.Post("v1/sources",
            new NewSource("de-fixture-manual", "Synthetic Germany export", "Synthetic publisher", "DE", null, terms));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = (await created.Content.ReadFromJsonAsync<Outcome>())!.Id!.Value;
        var registryPath = $"v1/sources/{source}";
        admissions = admissions with { Source = source };
        fees = fees with { Source = source };

        Assert.Equal(HttpStatusCode.Forbidden, (await steward.Post(endpoint + "verify", admissions)).StatusCode);
        var sourceState = (await Read<SourceDetail>(registryPath)).Source;
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(registryPath + "/schedule", new ScheduleRequest(sourceState.Version, true))).StatusCode);
        var decision = new Decision(sourceState.Version, "approve", 1, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), "Fixture licence verified");
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(registryPath + "/decisions", decision)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await steward.Post(endpoint + "verify",
            admissions with { Fields = admissions.Fields.Where(field => field.Field != "applicant-scope").ToArray() })).StatusCode);
        using var verified = await steward.Post(endpoint + "verify", admissions);
        Assert.False((await verified.Content.ReadFromJsonAsync<ConnectorScope>())!.CanSchedule);
        sourceState = (await Read<SourceDetail>(registryPath)).Source;
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(registryPath + "/schedule", new ScheduleRequest(sourceState.Version, true))).StatusCode);
        Assert.Equal(0, (await Coverage()).Scheduled);

        async Task<AcquisitionResult> Upload(string file, Func<string, string>? transform = null)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IngestionDb>();
            var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
            var runner = new AcquisitionRunner(new AcquisitionGate(db, clock), new CountryPilotTransport(),
                new AcquisitionStore(db, clock), new OfflineChromium(false), clock);
            var value = await File.ReadAllTextAsync(GermanFixture(file));
            await using var input = new MemoryStream(Encoding.UTF8.GetBytes(transform == null ? value : transform(value)));
            return await runner.UploadAsync(new(source, new Uri(evidence), FeedFormat.Csv), input,
                (_, _) => Task.FromResult(true), default);
        }

        async Task<T> Run<T>(string action, CountryConnector connector, Guid run)
        {
            using var response = await steward.Post(endpoint + action, new CountryImport(connector, run, 0));
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }

        async Task<ReviewDetail> Detail(Guid id) => await Read<ReviewDetail>($"{reviewPath}/{id}");
        async Task<HttpStatusCode> Decide(Guid id, string action, Guid? target = null, bool conflicts = false)
        {
            var current = await Detail(id);
            using var response = await reviewer.Post($"{reviewPath}/{id}/decisions",
                new ReviewDecision(current.Review.Version, action, target, null, null, "Checked scoped fixture",
                    TargetVersion: current.TargetVersion, AcceptConflicts: conflicts));
            return response.StatusCode;
        }

        var original = await Upload("release-1.csv");
        Assert.Equal("complete", original.Status);
        var preview = await Run<ConnectorPreview>("dry-run", admissions, original.Run);
        Assert.Equal(3, preview.Total);
        Assert.Equal(1, preview.Flagged);
        string? Proposal(ExtractedSubject row, string name) => row.Fields.Single(field => field.Field == name).Value;
        Assert.Equal(new[] { "direct", "uni-assist", "direct-with-vpd" }, preview.Sample.Select(row => Proposal(row, "application-route")));
        Assert.Equal(3, preview.Sample.Select(row => row.ExternalId).Distinct().Count());
        Assert.Equal("https://example-bavaria.test/apply", Proposal(preview.Sample[2], "application-url"));
        Assert.Equal("https://my.uni-assist.de/", Proposal(preview.Sample[2], "vpd-url"));
        Assert.Equal("2027-06-18T17:00+02:00 [Europe/Berlin]", Proposal(preview.Sample[2], "cutoff"));
        Assert.Null(Proposal(preview.Sample[1], "cutoff"));
        Assert.Equal("non-eu-eea", Proposal(preview.Sample[1], "citizenship-scope"));
        Assert.Equal("DE", Proposal(preview.Sample[1], "qualification-country"));
        Assert.Equal(0, (await Coverage()).Pending);

        var applicationCases = await Run<Staged>("stage", admissions, original.Run);
        var applicationReplay = await Run<Staged>("stage", admissions, original.Run);
        Assert.True(applicationReplay.Replay);
        Assert.Equal(applicationCases.Reviews, applicationReplay.Reviews);
        var feePreview = await Run<ConnectorPreview>("dry-run", fees, original.Run);
        Assert.Equal(new[] { "state-law", null, "institution-statute" },
            feePreview.Sample.Select(row => Proposal(row, "fee-basis")));
        var incompleteBasis = feePreview.Sample[1].Fields.Single(field => field.Field == "fee-basis");
        Assert.Equal("Landesgesetz", incompleteBasis.Original);
        Assert.Equal("de-fee-scope-incomplete", incompleteBasis.Issue);
        Assert.Equal(new[] { "DE-BW", "DE-BW", "DE-BY" }, feePreview.Sample.Select(row => Proposal(row, "state")));
        Assert.Null(Proposal(feePreview.Sample[1], "tuition"));
        Assert.Equal("EUR 110", Proposal(feePreview.Sample[1], "semester-contribution"));
        Assert.Equal("Synthetic exemption for the defined qualification cohort", Proposal(feePreview.Sample[0], "fee-exception"));
        var feeCases = await Run<Staged>("stage", fees, original.Run);
        var before = feeCases.Reviews[0];
        Assert.Equal(HttpStatusCode.NoContent, await Decide(before, "split"));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(before, "approve"));
        var beforeDetail = await Detail(before);
        Assert.Equal("EUR 900", beforeDetail.Current.Single(field => field.Field == "tuition").Value);
        Assert.Empty((await Detail(feeCases.Reviews[1])).Matches);

        var changed = await Upload("release-2.csv");
        Assert.Equal("complete", changed.Status);
        var updated = Assert.Single((await Run<Staged>("stage", fees, changed.Run)).Reviews);
        var candidate = await Detail(updated);
        var match = Assert.Single(candidate.Matches);
        Assert.Equal("stable-id", match.Reason);
        Assert.Equal(HttpStatusCode.NoContent, await Decide(updated, "merge", match.Id));
        candidate = await Detail(updated);
        Assert.Equal("EUR 900", candidate.Current.Single(field => field.Field == "tuition").Value);
        Assert.Equal("EUR 950", candidate.Fields.Single(field => field.Field == "tuition").Value);
        Assert.Equal("950,00 EUR", candidate.Fields.Single(field => field.Field == "tuition").Original);
        Assert.Equal(HttpStatusCode.Conflict, await Decide(updated, "approve"));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(updated, "approve", conflicts: true));
        var replay = await Run<Staged>("stage", fees, changed.Run);
        Assert.Equal(new[] { updated }, replay.Reviews);
        Assert.True(replay.Replay);
        Assert.Equal("EUR 950", (await Detail(updated)).Current.Single(field => field.Field == "tuition").Value);

        var malformed = await Upload("broken.csv");
        Assert.Equal("malformed-file", malformed.Status);
        using var blocked = await steward.Post(endpoint + "stage", new CountryImport(fees, malformed.Run, 0));
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("EUR 950", (await Detail(updated)).Current.Single(field => field.Field == "tuition").Value);
        var badRoute = await Upload("release-2.csv", data => data.Replace("https://example-university.test/apply", "https://my.uni-assist.de/"));
        var unsafePreview = await Run<ConnectorPreview>("dry-run", admissions, badRoute.Run);
        var unresolved = Assert.Single(Assert.Single(unsafePreview.Sample).Fields, field => field.Field == "application-route");
        Assert.Null(unresolved.Value);
        Assert.Equal("de-application-route-unresolved", unresolved.Issue);
        var coverage = await Coverage();
        Assert.Equal(("awaiting-review", 1, 0, 5, 2, 1),
            (coverage.State, coverage.Approved, coverage.Scheduled, coverage.Pending, coverage.Reconciled, coverage.FailedRuns));
        Assert.Equal(7, (await Read<ReviewPage>($"{reviewPath}?country=DE")).Items.Length);

        var vpdCase = applicationCases.Reviews[2];
        Assert.Equal(HttpStatusCode.NoContent, await Decide(vpdCase, "split"));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(vpdCase, "approve"));
        Assert.Contains((await Detail(vpdCase)).Current, field => field.Field == "vpd-url" && field.Value != null);
        var explicitDirect = await Upload("release-1.csv", data =>
        {
            var lines = data.Trim().Split('\n');
            return lines[0] + "\n" + lines[^1].Replace("Direkt mit VPD", "Direkt")
                .Replace("https://my.uni-assist.de/", "");
        });
        var directCase = Assert.Single((await Run<Staged>("stage", admissions, explicitDirect.Run)).Reviews);
        var vpdTarget = Assert.Single((await Detail(directCase)).Matches).Id;
        Assert.Equal(HttpStatusCode.NoContent, await Decide(directCase, "merge", vpdTarget));
        Assert.Equal(HttpStatusCode.Conflict, await Decide(directCase, "approve"));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(directCase, "approve", conflicts: true));
        Assert.DoesNotContain((await Detail(directCase)).Current, field => field.Field == "vpd-url");
        var finalCoverage = await Coverage();
        Assert.Equal((4, 4, 1), (finalCoverage.Pending, finalCoverage.Reconciled, finalCoverage.FailedRuns));

        await using var final = app.Services.CreateAsyncScope();
        var ingestionDb = final.ServiceProvider.GetRequiredService<IngestionDb>();
        Assert.Empty(await ingestionDb.Fields.AsNoTracking().ToArrayAsync());
    });
}
