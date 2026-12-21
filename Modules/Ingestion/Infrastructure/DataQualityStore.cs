using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal sealed class RefreshCursor
{
    public Guid SourceId { get; init; }
    public string Category { get; init; } = "";
    public int Cycle { get; init; }
    public string Profile { get; set; } = "";
    public DateTimeOffset NextCheck { get; set; }
    public Guid? ActiveRun { get; set; }
    public int Attempts { get; set; }
    public string Status { get; set; } = "waiting";
    public bool Held { get; set; }
    public bool Recoverable { get; set; }
    public string[]? LastGoodIds { get; set; }
    public string? LastGoodDigest { get; set; }
    public DateTimeOffset? LastGoodAt { get; set; }
    public int? ObservedCount { get; set; }
    public uint Version { get; set; }
}

public sealed class DataQualityStore(IngestionDb db, TimeProvider clock, ISourceCatalogue catalogue)
{
    internal static void Configure(ModelBuilder model)
    {
        var cursor = model.Entity<RefreshCursor>();
        cursor.ToTable("RefreshCursors");
        cursor.HasKey(x => new { x.SourceId, x.Category, x.Cycle });
        cursor.HasOne<Source>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        cursor.Property(x => x.Category).HasMaxLength(32);
        cursor.Property(x => x.Profile).HasMaxLength(64);
        cursor.Property(x => x.LastGoodDigest).HasMaxLength(64);
        cursor.Property(x => x.Status).HasMaxLength(32);
        cursor.Property(x => x.Version).IsRowVersion();
        cursor.HasIndex(x => x.NextCheck);

        var check = model.Entity<QualityCheck>();
        check.ToTable("QualityChecks");
        check.HasOne<RefreshCursor>().WithMany().HasForeignKey(x => new { x.SourceId, x.Category, x.Cycle })
            .OnDelete(DeleteBehavior.Restrict);
        check.HasIndex(x => new { x.SourceId, x.Category, x.Cycle, x.At });
        check.HasIndex(x => x.At);
        check.Property(x => x.Status).HasMaxLength(32);
        check.Property(x => x.Reason).HasMaxLength(64);
        check.Property(x => x.Note).HasMaxLength(500);

        var report = model.Entity<ErrorReport>();
        report.ToTable("ErrorReports");
        report.HasIndex(x => new { x.ResolvedAt, x.At });
        report.HasIndex(x => new { x.ProgrammeId, x.At });
        report.Property(x => x.Area).HasMaxLength(24);
        report.Property(x => x.Description).HasMaxLength(1000);
        report.Property(x => x.Resolution).HasMaxLength(500);
    }

    public async Task<QualityPage> ReadAsync(int page, Guid? source, bool canReview, CancellationToken ct)
    {
        const int size = 25;
        var skip = Math.Clamp(page, 0, 10000) * size;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var sourceRows = await (from cursor in db.Set<RefreshCursor>().AsNoTracking()
                                join origin in db.Sources.AsNoTracking() on cursor.SourceId equals origin.Id
                                where source == null || cursor.SourceId == source
                                orderby cursor.Held descending, cursor.NextCheck, cursor.SourceId, cursor.Category, cursor.Cycle
                                select new SourceHealth(cursor.SourceId, origin.Name, origin.Destination, cursor.Category,
                                    cursor.Cycle, cursor.Status, cursor.Held, cursor.Recoverable,
                                    cursor.LastGoodIds == null ? null : cursor.LastGoodIds.Length, cursor.ObservedCount,
                                    cursor.LastGoodAt, cursor.NextCheck, cursor.Version, origin.NextRun != null && !origin.Paused &&
                                    origin.Permission == Permission.Granted && origin.ReviewBy >= today))
            .Skip(skip).Take(size + 1).ToArrayAsync(ct);
        var history = await db.Set<QualityCheck>().AsNoTracking().Where(x => source == null || x.SourceId == source)
            .OrderByDescending(x => x.At).ThenBy(x => x.Id).Skip(skip).Take(size + 1).ToArrayAsync(ct);
        var reports = source.HasValue ? [] : await db.Set<ErrorReport>().AsNoTracking()
            .OrderBy(x => x.ResolvedAt.HasValue).ThenByDescending(x => x.At).ThenBy(x => x.Id)
            .Skip(skip).Take(size + 1).ToArrayAsync(ct);
        return new(sourceRows.Take(size).ToArray(), history.Take(size).ToArray(), reports.Take(size).ToArray(), canReview,
            sourceRows.Length > size, history.Length > size, reports.Length > size);
    }

    public async Task<Outcome> ReportAsync(ErrorReportInput input, CancellationToken ct)
    {
        var detail = input.Description?.Trim();
        if (input.ProgrammeId == Guid.Empty || input.Area is not ("programme" or "deadline" or "fees" or "requirements" or "other") ||
            detail is not { Length: >= 10 and <= 1000 } || !NormalizeEvidence.Printable(detail)) return new(400, "invalid-report");
        if ((await catalogue.Programmes([input.ProgrammeId], ct)).Length == 0) return new(404, "programme-not-found");
        var cutoff = clock.GetUtcNow().AddDays(-1);
        var prior = await db.Set<ErrorReport>().Where(x => x.ProgrammeId == input.ProgrammeId && x.Area == input.Area &&
            x.Description == detail && x.At >= cutoff).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        if (prior != null) return new(202, Id: prior);
        var id = Guid.NewGuid();
        db.Add(new ErrorReport(id, input.ProgrammeId, input.Area, detail, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        return new(202, Id: id);
    }

    public async Task<Outcome> ResolveAsync(Guid id, string? note, Guid actor, CancellationToken ct)
    {
        if (!ValidNote(note)) return new(400, "decision-note-required");
        var count = await db.Set<ErrorReport>().Where(x => x.Id == id && x.ResolvedAt == null)
            .ExecuteUpdateAsync(x => x.SetProperty(r => r.ResolvedAt, clock.GetUtcNow())
                .SetProperty(r => r.ResolvedBy, actor).SetProperty(r => r.Resolution, note!.Trim()), ct);
        return count == 1 ? new(204) : new(409, "report-unavailable");
    }

    public async Task<Outcome> ReleaseAsync(Guid source, string category, int cycle, QualityRelease input, Guid actor, CancellationToken ct)
    {
        if (!ValidNote(input.Note)) return new(400, "decision-note-required");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockSourceAsync(db, source, ct);
        var cursor = await db.Set<RefreshCursor>().FindAsync([source, category, cycle], ct);
        if (cursor == null) return new(404);
        if (cursor.Version != input.Version || !cursor.Held || !cursor.Recoverable)
            return new(409, "recovery-required");
        var origin = await db.Sources.AsNoTracking().SingleAsync(x => x.Id == source, ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var repaired = await (from check in db.Set<QualityCheck>().AsNoTracking()
                              join run in db.Set<AcquisitionRun>().AsNoTracking() on check.Run equals (Guid?)run.Id
                              where check.SourceId == source && check.Category == category && check.Cycle == cycle &&
                                  check.Status == "recoverable"
                              orderby check.At descending
                              select (int?)run.RightsRevision).FirstOrDefaultAsync(ct);
        if (!origin.Verified(today) || origin.NextRun == null || repaired != origin.ApprovedRevision)
            return new(409, "recovery-required");
        cursor.Held = false;
        cursor.Recoverable = false;
        cursor.Status = "released";
        db.Add(Check(cursor, clock.GetUtcNow(), "released", actor: actor, note: input.Note.Trim()));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(204);
    }

    internal static bool ValidNote(string? note) => note?.Trim() is { Length: > 0 and <= 500 } words && NormalizeEvidence.Printable(words);

    internal static Task LockSourceAsync(IngestionDb db, Guid source, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM ingestion.\"Sources\" WHERE \"Id\" = {source} FOR UPDATE", ct);

    internal static Task<bool> IsHeldAsync(IngestionDb db, Guid source, string category, int cycle, CancellationToken ct) =>
        db.Set<RefreshCursor>().AnyAsync(x => x.SourceId == source && x.Category == category && x.Cycle == cycle && x.Held, ct);

    internal static QualityCheck Check(RefreshCursor cursor, DateTimeOffset at, string status, string? reason = null,
        int? records = null, int? missing = null, Guid? actor = null, string? note = null) =>
        new(Guid.NewGuid(), cursor.SourceId, cursor.Category, cursor.Cycle, status, reason, records,
            cursor.LastGoodIds?.Length, missing, at, cursor.ActiveRun, actor, note);
}
