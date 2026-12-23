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
    private static string NorwegianFixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "no", name);
    private static async Task<CountryConnector> NorwayProfile(string category, Guid source, string evidence)
    {
        var json = await File.ReadAllTextAsync(NorwegianFixture($"manual-{category}.v1.json"));
        return JsonSerializer.Deserialize<CountryConnector>(json, JsonSerializerOptions.Web)! with
        {
            Source = source,
            EvidenceUrl = evidence
        };
    }

    [PostgreSqlFact]
    public Task NorwayCohortAndApplicantStatusFeesStageReviewAndReplayOnce() => WithDatabaseAsync(async (_, connection) =>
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
        await steward.SignIn("no-steward@example.test", await Member(app, "no-steward@example.test", "data-steward"));
        var reviewer = new Visitor(app);
        await reviewer.SignIn("no-reviewer@example.test", await Member(app, "no-reviewer@example.test", "reviewer"));
        var student = new Visitor(app);
        await Member(app, "no-student@example.test");
        await student.SignIn("no-student@example.test");
        const string endpoint = "v1/country-connectors/";
        const string reviewPath = "v1/extraction/reviews";
        const string evidence = "https://register.example.test/open/no";
        var admissions = await NorwayProfile("admissions", Guid.Empty, evidence);
        var fields = admissions.Fields.Select(field => field.Field)
            .Concat(["name", "stable-id", "campus", "status"]).Distinct().ToArray();
        var terms = SourceRuleTests.Terms("manual-import") with
        {
            RetainSnapshots = true,
            Languages = ["nb", "en"],
            Fields = fields,
            Categories = ["admissions", "fees"],
            Cycles = [2027]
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
            return Assert.Single(queue.Countries, row => row.Code == "NO");
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await student.Get(endpoint + "coverage")).StatusCode);
        Assert.Equal("no-sources", (await Coverage()).State);
        using var created = await steward.Post("v1/sources",
            new NewSource("no-fixture-manual", "Synthetic NO export", "Synthetic publisher", "NO", null, terms));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = (await created.Content.ReadFromJsonAsync<Outcome>())!.Id!.Value;
        var registryPath = $"v1/sources/{source}";
        admissions = admissions with { Source = source };

        Assert.Equal(HttpStatusCode.Forbidden, (await steward.Post(endpoint + "verify", admissions)).StatusCode);
        var sourceState = (await Read<SourceDetail>(registryPath)).Source;
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(registryPath + "/schedule", new ScheduleRequest(sourceState.Version, true))).StatusCode);
        var decision = new Decision(sourceState.Version, "approve", 1, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), "Fixture licence verified");
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(registryPath + "/decisions", decision)).StatusCode);
        foreach (var required in new[] { "fee-cohort", "applicant-status", "tuition-status", "semester-fee" })
            Assert.Equal(HttpStatusCode.BadRequest, (await steward.Post(endpoint + "verify",
                admissions with { Fields = admissions.Fields.Where(field => field.Field != required).ToArray() })).StatusCode);
        using var verified = await steward.Post(endpoint + "verify", admissions);
        Assert.False((await verified.Content.ReadFromJsonAsync<ConnectorScope>())!.CanSchedule);
        var feesProfile = await NorwayProfile("fees", source, evidence);
        using var verifiedFees = await steward.Post(endpoint + "verify", feesProfile);
        Assert.Equal(HttpStatusCode.OK, verifiedFees.StatusCode);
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
            var value = await File.ReadAllTextAsync(NorwegianFixture(file));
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

        var calls = await Upload("calls.csv");
        Assert.Equal("complete", calls.Status);
        var preview = await Run<ConnectorPreview>("dry-run", admissions, calls.Run);
        string? Value(ExtractedSubject row, string key) => row.Fields.Single(f => f.Field == key).Value;
        Assert.Equal(5, preview.Total);
        Assert.Equal(5, preview.Sample.Select(s => s.ExternalId).Distinct().Count());
        Assert.Equal(new[] { "2023-onwards", "pre-2023-continuing", "2023-onwards", "2023-onwards", "2023-onwards" },
            preview.Sample.Select(row => Value(row, "fee-cohort")));
        Assert.Equal(new[] { "charged", "exempt", "exempt", "exempt", "unknown" },
            preview.Sample.Select(row => Value(row, "tuition-status")));
        Assert.Equal("NOK 180000", Value(preview.Sample[0], "tuition"));
        Assert.Equal("NOK 1000", Value(preview.Sample[0], "semester-fee"));
        Assert.Equal("2026-11-15T23:59+01:00 [Europe/Oslo]", Value(preview.Sample[0], "cutoff"));
        Assert.Equal("2027-05-01T12:00+02:00 [Europe/Oslo]", Value(preview.Sample[0], "fee-deadline"));
        Assert.Null(Value(preview.Sample[1], "tuition"));
        Assert.Equal("NOK 1000", Value(preview.Sample[1], "semester-fee"));
        Assert.NotEqual(preview.Sample[0].ExternalId, preview.Sample[1].ExternalId);
        Assert.NotEqual(preview.Sample[0].ExternalId, preview.Sample[3].ExternalId);
        Assert.Equal("scheme-exempt", Value(preview.Sample[3], "applicant-status"));
        Assert.Null(Value(preview.Sample[3], "tuition"));
        Assert.Equal("unknown", Value(preview.Sample[4], "tuition-status"));
        Assert.Null(Value(preview.Sample[4], "tuition"));
        Assert.Equal("unknown", Value(preview.Sample[4], "date-status"));
        Assert.Null(Value(preview.Sample[4], "cutoff"));
        Assert.Equal(0, (await Coverage()).Pending);

        var staged = await Run<Staged>("stage", admissions, calls.Run);
        var replay = await Run<Staged>("stage", admissions, calls.Run);
        Assert.True(replay.Replay);
        Assert.Equal(staged.Reviews, replay.Reviews);
        var first = staged.Reviews[0];
        Assert.Equal(HttpStatusCode.NoContent, await Decide(first, "split"));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(first, "approve"));
        Assert.Empty((await Detail(staged.Reviews[1])).Matches);
        Assert.Empty((await Detail(staged.Reviews[2])).Matches);

        var changed = await Upload("change.csv");
        var updated = Assert.Single((await Run<Staged>("stage", admissions, changed.Run)).Reviews);
        var target = Assert.Single((await Detail(updated)).Matches);
        Assert.Equal("stable-id", target.Reason);
        Assert.Equal(HttpStatusCode.NoContent, await Decide(updated, "merge", target.Id));
        var diff = await Detail(updated);
        Assert.Equal("NOK 180000", diff.Current.Single(f => f.Field == "tuition").Value);
        Assert.Equal("NOK 192000", diff.Fields.Single(f => f.Field == "tuition").Value);
        Assert.Equal(HttpStatusCode.Conflict, await Decide(updated, "approve"));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(updated, "approve", conflicts: true));
        var repeated = await Run<Staged>("stage", admissions, changed.Run);
        Assert.True(repeated.Replay);
        Assert.Equal(updated, Assert.Single(repeated.Reviews));

        var malformed = await Upload("broken.csv");
        Assert.Equal("malformed-file", malformed.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(admissions, malformed.Run, 0))).StatusCode);
        foreach (var (from, to) in new[]
        {
            (",charged,192 000 NOK,", ",exempt,192 000 NOK,"),
            (",2023-onwards,", ",pre-2023-continuing,"),
            (",degree-seeking,", ",doctoral,"),
            (",2023-onwards,", ",legacy-2020,"),
            (",degree-seeking,", ",guest-unknown,"),
            ("call-noneu-2023", ""),
            ("2026-10-01", "2027-02-01")
        })
        {
            var invalid = await Upload("change.csv", text => text.Replace(from, to));
            Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(admissions, invalid.Run, 0))).StatusCode);
        }

        Assert.Equal("NOK 192000", (await Detail(updated)).Current.Single(f => f.Field == "tuition").Value);
        Assert.Equal("2026-12-01T23:59+01:00 [Europe/Oslo]",
            (await Detail(updated)).Current.Single(f => f.Field == "cutoff").Value);
        var status = await Coverage();
        Assert.Equal((4, 2, 1, 0), (status.Pending, status.Reconciled, status.FailedRuns, status.Scheduled));
        await using var final = app.Services.CreateAsyncScope();
        Assert.Empty(await final.ServiceProvider.GetRequiredService<IngestionDb>().Fields.AsNoTracking().ToArrayAsync());
    });
}
