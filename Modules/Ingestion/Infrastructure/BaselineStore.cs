using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal sealed class BaselineEntry
{
    public Guid SourceId { get; init; }
    public string Feed { get; init; } = "";
    public int Cycle { get; init; }
    public string Key { get; init; } = "";
    public Guid Batch { get; set; }
    public string Fields { get; set; } = "";
}

internal sealed record BaselineBatch(Guid Id, Guid SourceId, int Revision, string Feed, int Cycle,
    string ManifestHash, DateTimeOffset StagedAt, string Report);

public sealed class BaselineStore(IngestionDb db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    internal static void Configure(ModelBuilder model)
    {
        var batch = model.Entity<BaselineBatch>();
        batch.ToTable("BaselineBatches");
        batch.HasKey(b => b.Id);
        batch.HasIndex(b => new { b.SourceId, b.Revision, b.ManifestHash }).IsUnique();
        batch.HasIndex(b => new { b.SourceId, b.Feed, b.Cycle, b.StagedAt });
        batch.Property(b => b.ManifestHash).HasMaxLength(64);
        batch.Property(b => b.Report).HasColumnType("jsonb");
        batch.HasOne<SourceRevision>().WithMany().HasForeignKey(b => new { b.SourceId, Number = b.Revision })
            .OnDelete(DeleteBehavior.Restrict);
        var entry = model.Entity<BaselineEntry>();
        entry.ToTable("BaselineEntries");
        entry.HasKey(e => new { e.SourceId, e.Feed, e.Cycle, e.Key });
        entry.Property(e => e.Key).HasMaxLength(120);
        entry.Property(e => e.Fields).HasColumnType("jsonb");
        entry.HasIndex(e => e.Batch);
        entry.HasOne<BaselineBatch>().WithMany().HasForeignKey(e => e.Batch).OnDelete(DeleteBehavior.Restrict);
    }

    public async Task<SourceRevision> AuthorizeAsync(Guid sourceId, BaselineProfile profile, Uri? request, CancellationToken ct)
    {
        profile.Validate();
        var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sourceId, ct);
        if (source == null || source.Destination != profile.Destination || source.InstitutionId != null ||
            !source.Verified(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)))
            throw new BaselineFailure("source-not-approved");
        var revision = await db.Revisions.AsNoTracking().SingleAsync(r => r.SourceId == sourceId && r.Number == source.ApprovedRevision, ct);
        var terms = revision.Terms;
        var provider = profile.Source;
        if (terms.Method != provider.Method || terms.Licence != provider.Licence || !terms.Allows(provider.Landing) ||
            request != null && !terms.Allows(request.AbsoluteUri) || !terms.Categories.Contains(provider.Category) ||
            !terms.Cycles.Contains(profile.Cycle) || !terms.Languages.Contains(provider.Language) ||
            !provider.Fields.All(terms.Fields.Contains))
            throw new BaselineFailure("outside-approved-feed-scope");
        return revision;
    }

    public async Task<BaselineResult> StageAsync(Guid sourceId, BaselineProfile profile, BaselineSnapshot snapshot, CancellationToken ct,
        int? expectedRevision = null)
    {
        if (snapshot.Feed != profile.Feed || snapshot.Destination != profile.Destination ||
            snapshot.Cycle != profile.Cycle || snapshot.Release != profile.Release ||
            snapshot.DatasetUrl != profile.Source.Landing || snapshot.Licence != profile.Source.Licence ||
            snapshot.ManifestHash != BaselineReader.Hash(snapshot))
            throw new BaselineFailure("manifest-mismatch");
        if (snapshot.Candidates.Length == 0) throw new BaselineFailure("no-eligible-candidates");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The same source row guards rights changes and concurrent staging.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ingestion.\"Sources\" WHERE \"Id\" = {sourceId} FOR UPDATE", ct);
        var revision = await AuthorizeAsync(sourceId, profile, null, ct);
        if (expectedRevision != null && revision.Number != expectedRevision) throw new BaselineFailure("feed-rights-changed");
        if (await db.Set<BaselineBatch>().AnyAsync(b => b.SourceId == sourceId && b.Revision == revision.Number &&
            b.ManifestHash == snapshot.ManifestHash, ct))
            return new(snapshot.ManifestHash, new(0, 0, snapshot.Candidates.Length, snapshot.Rejections.Values.Sum()), true);

        var keys = snapshot.Candidates.Select(c => c.Key).ToArray();
        var entries = await db.Set<BaselineEntry>().Where(e => e.SourceId == sourceId && e.Feed == snapshot.Feed &&
            e.Cycle == snapshot.Cycle && keys.Contains(e.Key)).ToDictionaryAsync(e => e.Key, StringComparer.Ordinal, ct);
        var previous = entries.ToDictionary(p => p.Key, p => JsonSerializer.Deserialize<BaselineCandidate>(p.Value.Fields, Json)!,
            StringComparer.Ordinal);
        var diff = BaselineReconciliation.Compare(snapshot.Candidates, previous);
        var changes = diff.Where(c => c.Action != "unchanged").ToArray();
        var result = new BaselineResult(snapshot.ManifestHash, BaselineReconciliation.Count(diff, snapshot.Rejections.Values.Sum()), false);
        var batchId = Guid.NewGuid();
        db.Add(new BaselineBatch(batchId, sourceId, revision.Number, profile.Feed, profile.Cycle, snapshot.ManifestHash,
            clock.GetUtcNow(), JsonSerializer.Serialize(new
            {
                snapshot.Feed, snapshot.Destination, snapshot.Cycle, snapshot.Release, snapshot.ParserVersion,
                snapshot.DatasetUrl, snapshot.Licence, snapshot.Attribution, snapshot.InputHash, snapshot.ManifestHash,
                snapshot.Rejections, result.Counts, Changes = changes
            }, Json)));
        foreach (var change in changes)
        {
            if (!entries.TryGetValue(change.After.Key, out var row))
            {
                row = new BaselineEntry { SourceId = sourceId, Feed = profile.Feed, Cycle = profile.Cycle, Key = change.After.Key };
                db.Add(row);
            }
            row.Fields = JsonSerializer.Serialize(change.After, Json);
            row.Batch = batchId;
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<string?> DiffAsync(Guid sourceId, string feed, int cycle, string manifest, CancellationToken ct)
    {
        var profile = new BaselineProfile(feed,
            (await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sourceId, ct))?.Destination
                ?? throw new BaselineFailure("source-not-approved"), cycle, "diff");
        var rights = await AuthorizeAsync(sourceId, profile, null, ct);
        return await db.Set<BaselineBatch>().AsNoTracking().Where(b => b.SourceId == sourceId && b.Feed == feed && b.Cycle == cycle &&
            b.Revision == rights.Number && b.ManifestHash == manifest).Select(b => b.Report).SingleOrDefaultAsync(ct);
    }
}
