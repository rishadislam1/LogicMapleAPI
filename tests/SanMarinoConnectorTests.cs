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
    private static string SanMarinoFixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "sm", name);
    private static async Task<CountryConnector> SanMarinoProfile(string category, Guid source, string evidence)
    {
        var json = await File.ReadAllTextAsync(SanMarinoFixture($"manual-{category}.v1.json"));
        return JsonSerializer.Deserialize<CountryConnector>(json, JsonSerializerOptions.Web)! with
        {
            Source = source,
            EvidenceUrl = evidence
        };
    }

    [PostgreSqlFact]
    public Task SanMarinoJointAwardsAndCampusStageReviewAndReplayOnce() => WithDatabaseAsync(async (_, connection) =>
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
        await steward.SignIn("sm-steward@example.test", await Member(app, "sm-steward@example.test", "data-steward"));
        var reviewer = new Visitor(app);
        await reviewer.SignIn("sm-reviewer@example.test", await Member(app, "sm-reviewer@example.test", "reviewer"));
        const string endpoint = "v1/country-connectors/";
        const string reviewPath = "v1/extraction/reviews";
        const string evidence = "https://register.example.test/open/sm";
        var admissions = await SanMarinoProfile("admissions", Guid.Empty, evidence);
        var fields = admissions.Fields.Select(field => field.Field)
            .Concat(["name", "stable-id", "campus", "status"]).Distinct().ToArray();
        var terms = SourceRuleTests.Terms("manual-import") with
        {
            RetainSnapshots = true,
            Languages = ["it", "en"],
            Fields = fields,
            Categories = ["admissions"],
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
            return Assert.Single(queue.Countries, row => row.Code == "SM");
        }

        Assert.Equal("no-sources", (await Coverage()).State);
        using var created = await steward.Post("v1/sources",
            new NewSource("sm-fixture-manual", "Synthetic SM export", "Synthetic publisher", "SM", null, terms));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = (await created.Content.ReadFromJsonAsync<Outcome>())!.Id!.Value;
        var registryPath = $"v1/sources/{source}";
        admissions = admissions with { Source = source };

        Assert.Equal(HttpStatusCode.Forbidden, (await steward.Post(endpoint + "verify", admissions)).StatusCode);
        var sourceState = (await Read<SourceDetail>(registryPath)).Source;
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(registryPath + "/schedule", new ScheduleRequest(sourceState.Version, true))).StatusCode);
        var decision = new Decision(sourceState.Version, "approve", 1, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), "Fixture licence verified");
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(registryPath + "/decisions", decision)).StatusCode);
        foreach (var required in new[] { "campus-country", "award-type", "award-partners", "italy-recognition", "award-url" })
            Assert.Equal(HttpStatusCode.BadRequest, (await steward.Post(endpoint + "verify",
                admissions with { Fields = admissions.Fields.Where(field => field.Field != required).ToArray() })).StatusCode);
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
            var value = await File.ReadAllTextAsync(SanMarinoFixture(file));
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
        // Joint and cooperating partners differ, and the same programme at an Italian site is its own record.
        Assert.Equal(new[] { "joint", "cooperation", "joint", "unknown", "unknown" }, preview.Sample.Select(row => Value(row, "award-type")));
        Assert.Equal(new[] { "recognised", "unknown", "recognised", "unknown", "unknown" }, preview.Sample.Select(row => Value(row, "italy-recognition")));
        Assert.Equal("it-uni-a;it-uni-b", Value(preview.Sample[0], "award-partners"));
        Assert.Null(Value(preview.Sample[3], "award-partners"));
        Assert.Equal(("SM", "IT"), (Value(preview.Sample[0], "campus-country"), Value(preview.Sample[2], "campus-country")));
        Assert.Equal("2027-07-15T18:00+02:00 [Europe/San_Marino]", Value(preview.Sample[0], "cutoff"));
        Assert.Equal("EUR 3200", Value(preview.Sample[0], "tuition"));
        Assert.Null(Value(preview.Sample[4], "tuition"));
        // A date that is only expected is not shown as a date.
        var unconfirmed = await Upload("change.csv", text => text.Replace(",confirmed,", ",expected,"));
        var withheld = Assert.Single((await Run<ConnectorPreview>("dry-run", admissions, unconfirmed.Run)).Sample);
        Assert.Equal((null, null), (Value(withheld, "opens"), Value(withheld, "cutoff")));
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
        Assert.Equal("EUR 3200", diff.Current.Single(f => f.Field == "tuition").Value);
        Assert.Equal("EUR 3500", diff.Fields.Single(f => f.Field == "tuition").Value);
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
            (",charged,", ",waived,"),
            ("programme-01", ""),
            (",FX-PRG-001,SM,", ",FX-PRG-001,,"),
            (",joint,", ",shared,"),
            (",it-uni-a; it-uni-c,", ",,"),
            ("https://provider.example.test/award", ""),
            ("2026-12-20", ""),
            ("2027-07-31", "2027-05-10"),
            ("3500 EUR", "3500 USD")
                })
        {
            var wrong = await Upload("change.csv", text => text.Replace(from, to));
            Assert.Equal("complete", wrong.Status);
            Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(admissions, wrong.Run, 0))).StatusCode);
        }
        Assert.Equal("EUR 3500", (await Detail(updated)).Current.Single(f => f.Field == "tuition").Value);
        Assert.Equal("2027-07-31T18:00+02:00 [Europe/San_Marino]",
            (await Detail(updated)).Current.Single(f => f.Field == "cutoff").Value);
        var status = await Coverage();
        Assert.Equal((4, 2, 1, 0), (status.Pending, status.Reconciled, status.FailedRuns, status.Scheduled));
        await using var final = app.Services.CreateAsyncScope();
        Assert.Empty(await final.ServiceProvider.GetRequiredService<IngestionDb>().Fields.AsNoTracking().ToArrayAsync());
    });
}
