using System.Globalization;
using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal static class BaselineCommand
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public static async Task<int> RunAsync(string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; timeout.Cancel(); };
        Console.CancelKeyPress += cancel;
        var ct = timeout.Token;
        try
        {
            if (args is ["dry-run", var feed, var destination, var cycle, var release, var input, var output, .. var prior]
                && prior.Length < 2)
            {
                var profile = new BaselineProfile(feed, destination, Number(cycle), release);
                await DryRun(profile, input, output, prior.FirstOrDefault(), ct);
                return 0;
            }
            if (args is ["discover", var index, var country, var html])
            {
                await using var file = File.OpenRead(html);
                if (file.Length > 2_000_000) throw new BaselineFailure("discovery-input-size");
                using var reader = new StreamReader(file);
                Print(BaselineLinkDiscovery.Discover(index, country, await reader.ReadToEndAsync(ct)));
                return 0;
            }
            if (args.FirstOrDefault() is not ("stage" or "stage-deqar" or "verify" or "diff"))
                throw new BaselineFailure("usage: see infra/european-baseline.md");

            await using var app = Program.CreateApp([]);
            var token = app.Configuration["Baseline:DeqarToken"];
            if (args[0] == "stage-deqar" && string.IsNullOrWhiteSpace(token))
                throw new BaselineFailure("deqar-credentials-pending");
            if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Postgres")))
                throw new BaselineFailure("postgres-required");
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IngestionDb>();
            var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
            var store = new BaselineStore(db, clock);

            if (args is ["verify", var verifySource, var verifyFeed, var verifyDestination, var verifyCycle])
            {
                var revision = await store.AuthorizeAsync(Source(verifySource),
                    new(verifyFeed, verifyDestination, Number(verifyCycle), "verify"), null, ct);
                Print(new { revision.SourceId, Revision = revision.Number, State = "scope-approved" });
            }
            else if (args is ["stage", var source, var stageFeed, var stageDestination, var stageCycle, var stageRelease, var stageFile])
            {
                var profile = new BaselineProfile(stageFeed, stageDestination, Number(stageCycle), stageRelease);
                var sourceId = Source(source);
                var rights = await store.AuthorizeAsync(sourceId, profile, null, ct);
                await using var stream = File.OpenRead(stageFile);
                var snapshot = await BaselineReader.ReadAsync(profile, stream, ct);
                Print(await store.StageAsync(sourceId, profile, snapshot, ct, rights.Number));
            }
            else if (args is ["stage-deqar", var deqarSource, var deqarCountry, var deqarCycle, var deqarRelease, var countryId, var offset])
            {
                var profile = new BaselineProfile("deqar", deqarCountry, Number(deqarCycle), deqarRelease);
                var sourceId = Source(deqarSource);
                var request = DeqarReader.Page(Number(countryId), Number(offset));
                var revision = await store.AuthorizeAsync(sourceId, profile, request, ct);
                var pace = new AcquisitionStore(db, clock);
                await db.Database.OpenConnectionAsync(ct);
                await using var lease = db.Database.GetDbConnection().CreateCommand();
                lease.CommandText = "SELECT pg_try_advisory_lock(130013)";
                if (await lease.ExecuteScalarAsync(ct) is not true) throw new BaselineFailure("acquisition-busy");
                var reserved = await pace.ReserveHost(request.IdnHost, revision.Terms.RequestsPerMinute, ct);
                var remaining = reserved - clock.GetUtcNow();
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, clock, ct);
                if ((await store.AuthorizeAsync(sourceId, profile, request, ct)).Number != revision.Number)
                    throw new BaselineFailure("feed-rights-changed");
                using var http = DeqarReader.CreateClient();
                await using var stream = await new DeqarReader(http).FetchAsync(Number(countryId), Number(offset), token, ct);
                var snapshot = await BaselineReader.ReadAsync(profile, stream, ct);
                Print(await store.StageAsync(sourceId, profile, snapshot, ct, revision.Number));
            }
            else if (args is ["diff", var diffSource, var diffFeed, var diffCycle, var hash] && SourceTerms.Sha256(hash))
            {
                var diff = await store.DiffAsync(Source(diffSource), diffFeed, Number(diffCycle), hash, ct);
                Console.WriteLine(diff ?? throw new BaselineFailure("manifest-not-found"));
            }
            else throw new BaselineFailure("usage: see infra/european-baseline.md");
            return 0;
        }
        catch (BaselineFailure error) { Console.Error.WriteLine(error.Code); return 2; }
        catch (OperationCanceledException) { Console.Error.WriteLine("baseline-cancelled"); return 3; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NpgsqlException or DbUpdateException)
        {
            Console.Error.WriteLine("baseline-input-or-store-unavailable");
            return 3;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static async Task DryRun(BaselineProfile profile, string input, string output, string? prior, CancellationToken ct)
    {
        await using var stream = File.OpenRead(input);
        var snapshot = await BaselineReader.ReadAsync(profile, stream, ct);
        var previous = new Dictionary<string, BaselineCandidate>(StringComparer.Ordinal);
        if (prior != null)
        {
            await using var file = File.OpenRead(prior);
            if (file.Length > BaselineReader.MaxBytes) throw new BaselineFailure("prior-report-size");
            var report = await JsonSerializer.DeserializeAsync<DryReport>(file, Json, ct);
            if (report?.Snapshot is not { } before || before.Feed != snapshot.Feed || before.Cycle != snapshot.Cycle ||
                before.Destination != snapshot.Destination || before.ManifestHash != BaselineReader.Hash(before))
                throw new BaselineFailure("prior-manifest-mismatch");
            previous = before.Candidates.ToDictionary(record => record.Key, StringComparer.Ordinal);
        }
        var diff = BaselineReconciliation.Compare(snapshot.Candidates, previous);
        var counts = BaselineReconciliation.Count(diff, snapshot.Rejections.Values.Sum());
        await using var result = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(result, new DryReport(snapshot, counts, diff.Where(c => c.Action != "unchanged").ToArray()), Json, ct);
        Print(new BaselineResult(snapshot.ManifestHash, counts, false));
    }

    private static int Number(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        ? number : throw new BaselineFailure("invalid-number");

    private static Guid Source(string value) => Guid.TryParse(value, out var id) && id != Guid.Empty
        ? id : throw new BaselineFailure("invalid-source-id");

    private static void Print<T>(T data) => Console.WriteLine(JsonSerializer.Serialize(data, Json));

    private sealed record DryReport(BaselineSnapshot Snapshot, BaselineCounts Counts, BaselineChange[] Changes);
}
