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
    private static string RomaniaFixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "ro", name);
    private static async Task<CountryConnector> RomaniaProfile(string category, Guid source, string evidence)
    {
        var json = await File.ReadAllTextAsync(RomaniaFixture($"manual-{category}.v1.json"));
        return JsonSerializer.Deserialize<CountryConnector>(json, JsonSerializerOptions.Web)! with
        {
            Source = source,
            EvidenceUrl = evidence
        };
    }

    [PostgreSqlFact]
    public Task RomaniaPreparationAndScholarshipRestrictionsStageReviewAndReplayOnce() => WithDatabaseAsync(async (_, connection) =>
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
        await steward.SignIn("ro-steward@example.test", await Member(app, "ro-steward@example.test", "data-steward"));
        var reviewer = new Visitor(app);
        await reviewer.SignIn("ro-reviewer@example.test", await Member(app, "ro-reviewer@example.test", "reviewer"));
        const string endpoint = "v1/country-connectors/";
        const string reviewPath = "v1/extraction/reviews";
        const string evidence = "https://register.example.test/open/ro";
        var admissions = await RomaniaProfile("admissions", Guid.Empty, evidence);
        var fields = admissions.Fields.Select(field => field.Field)
            .Concat(["name", "stable-id", "campus", "status"]).Distinct().ToArray();
        var terms = SourceRuleTests.Terms("manual-import") with
        {
            RetainSnapshots = true,
            Languages = ["ro", "en"],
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
            return Assert.Single(queue.Countries, row => row.Code == "RO");
        }

        Assert.Equal("no-sources", (await Coverage()).State);
        using var created = await steward.Post("v1/sources",
            new NewSource("ro-fixture-manual", "Synthetic RO export", "Synthetic publisher", "RO", null, terms));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = (await created.Content.ReadFromJsonAsync<Outcome>())!.Id!.Value;
        var registryPath = $"v1/sources/{source}";
        admissions = admissions with { Source = source };

        Assert.Equal(HttpStatusCode.Forbidden, (await steward.Post(endpoint + "verify", admissions)).StatusCode);
        var sourceState = (await Read<SourceDetail>(registryPath)).Source;
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(registryPath + "/schedule", new ScheduleRequest(sourceState.Version, true))).StatusCode);
        var decision = new Decision(sourceState.Version, "approve", 1, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), "Fixture licence verified");
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(registryPath + "/decisions", decision)).StatusCode);
        async Task RejectMapping(CountryConnector invalid)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var expansion = scope.ServiceProvider.GetRequiredService<CountryExpansion>();
            var error = await Assert.ThrowsAsync<ReconciliationFailure>(() => expansion.VerifyAsync(invalid, default));
            Assert.Equal("ro-scope-mapping-required", error.Message);
        }
        foreach (var required in new[] { "teaching-languages", "campus-id", "prep-proof", "application-id", "round-url", "source-role", "prep-year", "prep-url" })
            await RejectMapping(admissions with { Fields = admissions.Fields.Where(field => field.Field != required).ToArray() });
        using var verified = await steward.Post(endpoint + "verify", admissions);
        Assert.False((await verified.Content.ReadFromJsonAsync<ConnectorScope>())!.CanSchedule);
        sourceState = (await Read<SourceDetail>(registryPath)).Source;
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(registryPath + "/schedule", new ScheduleRequest(sourceState.Version, true))).StatusCode);
        Assert.Equal(0, (await Coverage()).Scheduled);

        async Task<AcquisitionResult> Upload(string file, Func<string, string>? transform = null, Guid? owner = null)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IngestionDb>();
            var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
            var runner = new AcquisitionRunner(new AcquisitionGate(db, clock), new CountryPilotTransport(),
                new AcquisitionStore(db, clock), new OfflineChromium(false), clock);
            var value = await File.ReadAllTextAsync(RomaniaFixture(file));
            await using var input = new MemoryStream(Encoding.UTF8.GetBytes(transform == null ? value : transform(value)));
            return await runner.UploadAsync(new(owner ?? source, new Uri(evidence), FeedFormat.Csv), input,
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
        Assert.Equal("required", Value(preview.Sample[0], "prep-year"));
        Assert.Equal("not-applicable", Value(preview.Sample[2], "prep-year"));
        Assert.Equal("unknown", Value(preview.Sample[3], "prep-year"));
        Assert.Equal("first", Value(preview.Sample[0], "intake-round"));
        Assert.Equal("catalogue", Value(preview.Sample[0], "source-role"));
        Assert.Equal("exempt", Value(preview.Sample[1], "prep-year"));
        Assert.Equal("expected", Value(preview.Sample[2], "date-status"));
        Assert.Null(Value(preview.Sample[2], "cutoff"));
        Assert.Equal("catalogue", Value(preview.Sample[3], "source-role"));
        Assert.Equal("unknown", Value(preview.Sample[3], "date-status"));
        Assert.Equal("second", Value(preview.Sample[4], "intake-round"));
        Assert.Equal("EUR 1200", Value(preview.Sample[4], "tuition"));
        Assert.Null(Value(preview.Sample[3], "tuition"));
        Assert.Null(Value(preview.Sample[3], "cutoff"));
        Assert.Equal("2027-04-15T17:00+03:00 [Europe/Bucharest]", Value(preview.Sample[4], "cutoff"));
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
        Assert.Empty((await Detail(staged.Reviews[4])).Matches);
        var changed = await Upload("change.csv");
        var updated = Assert.Single((await Run<Staged>("stage", admissions, changed.Run)).Reviews);
        var target = Assert.Single((await Detail(updated)).Matches);
        Assert.Equal("stable-id", target.Reason);
        Assert.Equal(HttpStatusCode.NoContent, await Decide(updated, "merge", target.Id));
        var diff = await Detail(updated);
        Assert.Equal("EUR 900", diff.Current.Single(f => f.Field == "tuition").Value);
        Assert.Equal("EUR 950", diff.Fields.Single(f => f.Field == "tuition").Value);
        Assert.Equal(HttpStatusCode.Conflict, await Decide(updated, "approve"));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(updated, "approve", conflicts: true));
        var repeated = await Run<Staged>("stage", admissions, changed.Run);
        Assert.True(repeated.Replay);
        Assert.Equal(updated, Assert.Single(repeated.Reviews));
        var malformed = await Upload("broken.csv");
        Assert.Equal("malformed-file", malformed.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(admissions, malformed.Run, 0))).StatusCode);
        var conflict = await Upload("change.csv", text => text.Replace("charged", "waived"));
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(admissions, conflict.Run, 0))).StatusCode);
        var wrongId = await Upload("change.csv", text => text.Replace("call-a", ""));
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(admissions, wrongId.Run, 0))).StatusCode);
        var reversed = await Upload("calls.csv", text => text.Replace("2027-01-04", "2027-02-10"));
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(admissions, reversed.Run, 0))).StatusCode);
        foreach (var (from, to) in new[]
        {
            (",catalogue,", ",scholarship,"),
            ("required,", "exempt,"),
            ("no-proficiency", "certificate"),
            (",first,charged", ",,charged"),
            ("https://institution.example.test/prep", ""),
            ("https://institution.example.test/first", ""),
            (",ro,", ",en,")
        })
        {
            var wrong = await Upload("change.csv", text => text.Replace(from, to));
            Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(admissions, wrong.Run, 0))).StatusCode);
        }
        Assert.Equal("EUR 950", (await Detail(updated)).Current.Single(f => f.Field == "tuition").Value);
        Assert.Equal("2027-01-22T15:00+02:00 [Europe/Bucharest]",
            (await Detail(updated)).Current.Single(f => f.Field == "cutoff").Value);
        var funding = await RomaniaProfile("scholarships", Guid.Empty, evidence);
        var fundingTerms = terms with
        {
            Categories = ["scholarships"],
            Fields = funding.Fields.Select(f => f.Field).Concat(["name", "stable-id", "campus", "status"]).Distinct().ToArray()
        };
        using var added = await steward.Post("v1/sources",
            new NewSource("ro-funding-manual", "Synthetic funding", "Synthetic fund", "RO", null, fundingTerms));
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var fund = (await added.Content.ReadFromJsonAsync<Outcome>())!.Id!.Value;
        var fundPath = $"v1/sources/{fund}";
        var version = (await Read<SourceDetail>(fundPath)).Source.Version;
        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.Post(fundPath + "/decisions", decision with { Version = version })).StatusCode);
        funding = funding with { Source = fund };
        foreach (var (profile, field, column) in new[]
        {
            (funding, "award-amount", "Tuition"),
            (funding, "award-period", "fee-period"),
            (admissions, "tuition", "award-amount"),
            (admissions, "fee-period", "Award-Period")
        })
        {
            var invalid = profile with
            {
                Fields = profile.Fields.Select(map => map.Field == field ? map with { Column = column } : map).ToArray()
            };
            Assert.Equal(HttpStatusCode.BadRequest, (await steward.Post(endpoint + "verify", invalid)).StatusCode);
        }
        var award = await Upload("funding.csv", owner: fund);
        var sample = Assert.Single((await Run<ConnectorPreview>("dry-run", funding, award.Run)).Sample);
        Assert.NotEqual(preview.Sample[0].ExternalId, sample.ExternalId);
        Assert.Equal("EUR 600", Value(sample, "award-amount"));
        Assert.Equal("2027-04-30T16:00+03:00 [Europe/Bucharest]", Value(sample, "cutoff"));
        Assert.DoesNotContain(sample.Fields, f => f.Field == "tuition");
        foreach (var subject in new[] { "medicine", "dental-medicine", "pharmacy" })
        {
            var invalid = await Upload("funding.csv", text => text.Replace("engineering", subject), fund);
            Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(funding, invalid.Run, 0))).StatusCode);
        }
        var excluded = await Upload("funding.csv", text => text.Replace("engineering", "medicine").Replace(",review,", ",excluded,"), fund);
        Assert.Equal("excluded", Value(Assert.Single((await Run<ConnectorPreview>("dry-run", funding, excluded.Run)).Sample), "restriction-status"));
        string English(string text) => text.Replace(",ro,ro,", ",en,ro,").Replace("required,no-proficiency", "not-applicable,other-language");
        var wrongLanguage = await Upload("funding.csv", English, fund);
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(funding, wrongLanguage.Run, 0))).StatusCode);
        var doctorate = await Upload("funding.csv", text => English(text).Replace(",master,", ",doctorate,").Replace(",en,ro,", ",en,ro|en,"), fund);
        Assert.Equal("review", Value(Assert.Single((await Run<ConnectorPreview>("dry-run", funding, doctorate.Run)).Sample), "restriction-status"));
        var grant = Assert.Single((await Run<Staged>("stage", funding, award.Run)).Reviews);
        Assert.Empty((await Detail(grant)).Matches);
        Assert.Equal(HttpStatusCode.NoContent, await Decide(grant, "split"));
        Assert.Equal(HttpStatusCode.NoContent, await Decide(grant, "approve"));
        Assert.True((await Run<Staged>("stage", funding, award.Run)).Replay);
        var missing = await Upload("funding.csv", text => text.Replace("600 EUR", "").Replace("2027-04-30T16:00", ""), fund);
        var incomplete = Assert.Single((await Run<ConnectorPreview>("dry-run", funding, missing.Run)).Sample);
        Assert.Null(Value(incomplete, "award-amount"));
        Assert.Null(Value(incomplete, "cutoff"));
        Assert.Equal("unknown", Value(incomplete, "date-status"));
        Assert.Equal("EUR 600", (await Detail(grant)).Current.Single(f => f.Field == "award-amount").Value);
        Assert.Equal("2027-01-22T15:00+02:00 [Europe/Bucharest]",
            (await Detail(updated)).Current.Single(f => f.Field == "cutoff").Value);
        Assert.Equal("EUR 950", (await Detail(updated)).Current.Single(f => f.Field == "tuition").Value);
        var mixed = await Upload("funding.csv", text => text.Replace(",scholarship,", ",catalogue,"), fund);
        Assert.Equal(HttpStatusCode.Conflict, (await steward.Post(endpoint + "stage", new CountryImport(funding, mixed.Run, 0))).StatusCode);
        var status = await Coverage();
        Assert.Equal((4, 3, 1, 0), (status.Pending, status.Reconciled, status.FailedRuns, status.Scheduled));
        await using var final = app.Services.CreateAsyncScope();
        Assert.Empty(await final.ServiceProvider.GetRequiredService<IngestionDb>().Fields.AsNoTracking().ToArrayAsync());
    });
}
