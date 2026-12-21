using System.Text;
using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed class ScheduledRefresh(IngestionDb db, CountryExpansion expansion, ReconciliationStore reviews,
    AcquisitionRunner runner, TimeProvider clock)
{
    public static readonly Guid Actor = new("06af2566-2769-4734-a544-a407a03cb1d7");

    public static bool Valid(RefreshProfile profile) => profile.Connector is { } mapping &&
        mapping.Source != Guid.Empty && Vocabulary.Categories.Contains(mapping.Category) &&
        profile.IntervalHours is null or (>= 1 and <= 8760) &&
        (profile.RequiredFields == null || (profile.RequiredFields is { Length: > 0 and <= 32 } &&
            mapping.Fields != null && profile.RequiredFields.All(name => mapping.Fields.Any(field => field.Field == name))));

    public async Task<bool> RunAsync(RefreshProfile profile, CancellationToken ct)
    {
        if (!Valid(profile)) throw new ArgumentException("Invalid scheduled refresh profile.", nameof(profile));
        var mapping = profile.Connector;
        var now = clock.GetUtcNow();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var lease = db.Database.GetDbConnection().CreateCommand();
            lease.CommandText = "SELECT pg_try_advisory_lock(130013)";
            if (await lease.ExecuteScalarAsync(ct) is not true) return false;

            var origin = await db.Sources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == mapping.Source, ct);
            if (origin == null || origin.NextRun == null || origin.NextRun > now) return false;
            var terms = await db.Revisions.AsNoTracking().Where(x => x.SourceId == origin.Id && x.Number == mapping.RightsRevision)
                .Select(x => x.Terms).SingleOrDefaultAsync(ct);
            var hours = Math.Max(profile.IntervalHours ?? RefreshCadence.Hours(mapping.Category), terms?.RefreshHours ?? 1);
            var next = now.AddHours(hours).AddSeconds(Random.Shared.Next(5, Math.Min(300, hours * 60)));
            var fingerprint = SnapshotExtractor.Hash(JsonSerializer.SerializeToUtf8Bytes(profile, JsonSerializerOptions.Web));
            var cursor = await db.Set<RefreshCursor>().FindAsync([mapping.Source, mapping.Category, mapping.Cycle], ct);
            if (cursor != null && cursor.NextCheck > now) return false;
            if (cursor == null)
            {
                cursor = new RefreshCursor { SourceId = origin.Id, Category = mapping.Category, Cycle = mapping.Cycle };
                db.Add(cursor);
            }
            if (cursor.Profile != fingerprint)
            {
                cursor.Profile = fingerprint;
                cursor.ActiveRun = null;
                cursor.Attempts = 0;
                cursor.Recoverable = false;
            }
            cursor.ActiveRun ??= Guid.NewGuid();
            cursor.NextCheck = now;
            var run = cursor.ActiveRun.Value;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            var today = DateOnly.FromDateTime(now.UtcDateTime);
            try
            {
                if (origin.CollectionRefusal(terms, today) is { } refusal)
                    return await Finish(mapping, next, "held", refusal, ct);
                if (origin.ApprovedRevision != mapping.RightsRevision || !terms!.RetainSnapshots)
                    return await Finish(mapping, next, "held", "retained-current-rights-required", ct);
                var verified = await expansion.VerifyAsync(mapping, ct);
                var url = new Uri(mapping.EvidenceUrl);
                var plan = new AcquisitionPlan(mapping.Source, url, Enum.Parse<FeedFormat>(mapping.Format, true), Scheduled: true);
                var checkpoint = await new AcquisitionStore(db, clock).ReadAsync(run, ct);
                var result = checkpoint == null
                    ? await runner.StartAsync(plan, run, verified.RightsRevision, ct)
                    : await runner.ResumeAsync(run, ct);
                if (result.RetryAt is { } retry && cursor.Attempts < 2)
                    return await Finish(mapping, retry > now.AddMinutes(1) ? retry : now.AddMinutes(1), "retry", result.Status, ct);
                if (result.Status != "complete") return await Finish(mapping, next, "held", result.Status, ct);

                var pages = await db.Set<AcquisitionPage>().AsNoTracking().Where(x => x.RunId == run)
                    .OrderBy(x => x.Position).Select(x => new { x.Position, x.FinalUrl }).ToArrayAsync(ct);
                if (pages.Length is 0 or > 3) return await Finish(mapping, next, "held", "snapshot-retention-limit", ct);
                var inputs = pages.Select(page => new CountryImport(mapping with { EvidenceUrl = page.FinalUrl }, run, page.Position)).ToArray();
                var previews = new List<PreparedExtraction>();
                foreach (var input in inputs)
                    previews.Add(await reviews.PrepareAsync(input.Connector.Extraction(run, input.Page), input.Connector, ct));
                var records = previews.SelectMany(x => x.Records).ToArray();
                var ids = records.Where(x => !x.Withdrawn).Select(x => x.ExternalId!).Order(StringComparer.Ordinal).ToArray();
                var required = profile.RequiredFields ?? mapping.Fields.Select(x => x.Field).ToArray();
                if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length ||
                    required.Any(field => records.All(record => record.Fields.All(x => x.Field != field || x.Evidence.Locator == "absent"))))
                    return await Finish(mapping, next, "held", "source-structure-changed", ct, ids.Length);
                var digest = SnapshotExtractor.Hash(Encoding.UTF8.GetBytes(string.Join('|', previews.Select(x => x.Snapshot.Digest))));
                var missing = cursor.LastGoodIds?.Except(ids, StringComparer.Ordinal).Count() ?? 0;
                if (ids.Length == 0 || RefreshCadence.MajorDrop(cursor.LastGoodIds?.Length ?? 0, missing))
                    return await Finish(mapping, next, "held", "record-drop", ct, ids.Length, missing);
                if (cursor.Held)
                    return await Finish(mapping, next, "recoverable", null, ct, ids.Length, missing);

                var changed = digest != cursor.LastGoodDigest;
                if (changed)
                    foreach (var input in inputs) await expansion.StageAsync(input, Actor, ct);
                return await Finish(mapping, next, changed ? "change-review" : "healthy", null, ct, ids.Length, missing, ids, digest);
            }
            catch (ReconciliationFailure error)
            {
                return await Finish(mapping, next, "held", error.Code, ct);
            }
            catch (AcquisitionFailure error)
            {
                return await Finish(mapping, next, "held", error.Code, ct);
            }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private async Task<bool> Finish(CountryConnector mapping, DateTimeOffset next, string status, string? reason,
        CancellationToken ct, int? count = null, int? missing = null, string[]? ids = null, string? digest = null)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await DataQualityStore.LockSourceAsync(db, mapping.Source, ct);
        var cursor = (await db.Set<RefreshCursor>().FindAsync([mapping.Source, mapping.Category, mapping.Cycle], ct))!;
        var at = clock.GetUtcNow();
        db.Add(DataQualityStore.Check(cursor, at, status, reason, count, missing));
        cursor.Status = status;
        cursor.NextCheck = next;
        cursor.Held |= status == "held";
        cursor.Recoverable = status == "recoverable";
        cursor.ObservedCount = count;
        if (ids != null)
        {
            cursor.LastGoodAt = at;
            cursor.LastGoodIds = ids;
            cursor.LastGoodDigest = digest;
        }
        if (status == "retry") cursor.Attempts++;
        else (cursor.ActiveRun, cursor.Attempts) = (null, 0);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
