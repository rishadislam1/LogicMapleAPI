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
    private static string GeorgiaFixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "ge", name);
    private static async Task<CountryConnector> GeorgiaProfile(string category, Guid source, string evidence)
    {
        var json = await File.ReadAllTextAsync(GeorgiaFixture($"manual-{category}.v1.json"));
        return JsonSerializer.Deserialize<CountryConnector>(json, JsonSerializerOptions.Web)! with
        {
            Source = source,
            EvidenceUrl = evidence
        };
    }

    [PostgreSqlFact]
    public Task GeorgiaAuthorizationAndAccreditationStageReviewAndReplayOnce() => WithDatabaseAsync(async (_, connection) =>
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
        await steward.SignIn("ge-steward@example.test", await Member(app, "ge-steward@example.test", "data-steward"));
        var reviewer = new Visitor(app);
        await reviewer.SignIn("ge-reviewer@example.test", await Member(app, "ge-reviewer@example.test", "reviewer"));
        const string endpoint = "v1/country-connectors/";
        const string reviewPath = "v1/extraction/reviews";
        const string evidence = "https://register.example.test/open/ge";
        var accreditations = await GeorgiaProfile("institutions", Guid.Empty, evidence);
        var fields = accreditations.Fields.Concat((await GeorgiaProfile("admissions", Guid.Empty, evidence)).Fields).Select(field => field.Field)
            .Concat(["name", "stable-id", "campus", "status"]).Distinct().ToArray();
        var terms = SourceRuleTests.Terms("manual-import") with
        {
            RetainSnapshots = true,
            Languages = ["ka", "en"],
            Fields = fields,
            Categories = ["institutions", "admissions"],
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
            return Assert.Single(queue.Countries, row => row.Code == "GE");
        }

        Assert.Equal("no-sources", (await Coverage()).State);
        using var created = await steward.Post("v1/sources",
            new NewSource("ge-fixture-manual", "Synthetic GE export", "Synthetic publisher", "GE", null, terms));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = (await created.Content.ReadFromJsonAsync<Outcome>())!.Id!.Value;
        var registryPath = $"v1/sources/{source}";
        accreditations = accreditations with { Source = source };

        Assert.Equal(HttpStatusCode.Forbidden, (await steward.Post(endpoint + "verify", accreditations)).StatusCode);
        var sourceState = (await Read<SourceDetail>(registryPath)).Source;
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(registryPath + "/schedule", new ScheduleRequest(sourceState.Version, true))).StatusCode);
        var decision = new Decision(sourceState.Version, "approve", 1, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), "Fixture licence verified");
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(registryPath + "/decisions", decision)).StatusCode);
        foreach (var required in new[] { "decision-type", "period-until", "decision-number", "authority-id" })
            Assert.Equal(HttpStatusCode.BadRequest, (await steward.Post(endpoint + "verify",
                accreditations with { Fields = accreditations.Fields.Where(field => field.Field != required).ToArray() })).StatusCode);
        using var verified = await steward.Post(endpoint + "verify", accreditations);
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
            var value = await File.ReadAllTextAsync(GeorgiaFixture(file));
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
        var preview = await Run<ConnectorPreview>("dry-run", accreditations, calls.Run);
        string? Value(ExtractedSubject row, string key) => row.Fields.Single(f => f.Field == key).Value;
        Assert.Equal(5, preview.Total);
        // An old period, a new period and a programme decision for one institution stay separate.
        Assert.Equal(5, preview.Sample.Select(s => s.ExternalId).Distinct().Count());
        Assert.Equal(new[] { "confirmed", "expired", "confirmed", "expired", "unknown" }, preview.Sample.Select(row => Value(row, "period-status")));
        Assert.Equal(("2025-12-30", "2030-12-30"), (Value(preview.Sample[1], "period-until"), Value(preview.Sample[0], "period-until")));
        Assert.Equal("Fictional University; Test State Institute", Value(preview.Sample[0], "aliases"));
        Assert.Equal("accreditation", Value(preview.Sample[2], "decision-type"));
        Assert.Null(Value(preview.Sample[4], "period-from"));
        Assert.Null(Value(preview.Sample[4], "period-until"));
        Assert.Equal(0, (await Coverage()).Pending);
        // Intake records keep their own scope rules: unconfirmed dates and unpriced fees stay empty.
        var intake = await GeorgiaProfile("admissions", source, evidence);
        var intakeFile = await Upload("intake.csv");
        var intakes = await Run<ConnectorPreview>("dry-run", intake, intakeFile.Run);
        Assert.Equal(("authorized", "unknown"), (Value(intakes.Sample[0], "authorization-status"), Value(intakes.Sample[0], "accreditation-status")));
        Assert.Equal(("authorized", "not-accredited"), (Value(intakes.Sample[1], "authorization-status"), Value(intakes.Sample[1], "accreditation-status")));
        Assert.Equal(new[] { "GEL 9000", null }, intakes.Sample.Select(row => Value(row, "tuition")));
        Assert.Equal("2027-07-31T18:00+04:00 [Asia/Tbilisi]", Value(intakes.Sample[0], "cutoff"));
        Assert.Null(Value(intakes.Sample[1], "cutoff"));
        var staged = await Run<Staged>("stage", accreditations, calls.Run);
        var replay = await Run<Staged>("stage", accreditations, calls.Run);
        Assert.True(replay.Replay);
        Assert.Equal(staged.Reviews, replay.Reviews);
        var first = staged.Reviews[0];
        Assert.Equal(HttpStatusCode.NoContent, await Decide(first, "split"));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(first, "approve"));
        Assert.Empty((await Detail(staged.Reviews[1])).Matches);
        Assert.Empty((await Detail(staged.Reviews[2])).Matches);
        var changed = await Upload("change.csv");
        var updated = Assert.Single((await Run<Staged>("stage", accreditations, changed.Run)).Reviews);
        var target = Assert.Single((await Detail(updated)).Matches);
        Assert.Equal("stable-id", target.Reason);
        Assert.Equal(HttpStatusCode.NoContent, await Decide(updated, "merge", target.Id));
        var diff = await Detail(updated);
        Assert.Equal("2030-12-30", diff.Current.Single(f => f.Field == "period-until").Value);
        Assert.Equal("2031-12-30", diff.Fields.Single(f => f.Field == "period-until").Value);
        Assert.Equal(HttpStatusCode.Conflict, await Decide(updated, "approve"));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(updated, "approve", conflicts: true));
        var repeated = await Run<Staged>("stage", accreditations, changed.Run);
        Assert.True(repeated.Replay);
        Assert.Equal(updated, Assert.Single(repeated.Reviews));
        var malformed = await Upload("broken.csv");
        Assert.Equal("malformed-file", malformed.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(accreditations, malformed.Run, 0))).StatusCode);
        foreach (var (from, to) in new[]
        {
            (",authorization,", ",accreditation,"),
            (",authorization,", ",licence,"),
            (",none,", ",FX-PRG-9,"),
            ("GE-X,", ","),
            (",positive,", ",approved,"),
            (",confirmed,", ",current,"),
            ("2031-12-30", "2020-12-30"),
            ("2031-12-30", "soon"),
            ("https://provider.example.test/register", "register page")
                })
        {
            var wrong = await Upload("change.csv", text => text.Replace(from, to));
            Assert.Equal("complete", wrong.Status);
            Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(accreditations, wrong.Run, 0))).StatusCode);
        }
        Assert.Equal("2031-12-30", (await Detail(updated)).Current.Single(f => f.Field == "period-until").Value);
        var status = await Coverage();
        Assert.Equal((4, 2, 1, 0), (status.Pending, status.Reconciled, status.FailedRuns, status.Scheduled));
        await using var final = app.Services.CreateAsyncScope();
        Assert.Empty(await final.ServiceProvider.GetRequiredService<IngestionDb>().Fields.AsNoTracking().ToArrayAsync());
    });
}
