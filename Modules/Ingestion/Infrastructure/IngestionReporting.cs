using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed class IngestionReporting(IngestionDb db)
{
    public async Task<(string Area, string Metric, string Detail, decimal Value)[]> Report(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var rows = new List<(string, string, string, decimal)>();
        foreach (var g in await db.Sources.AsNoTracking().GroupBy(x => x.Permission).Select(g => new { g.Key, Count = g.Count() }).ToArrayAsync(ct))
            rows.Add(("coverage", "sources-by-permission", g.Key.ToString(), g.Count));
        rows.Add(("coverage", "sources-paused", "now", await db.Sources.CountAsync(x => x.Paused, ct)));
        rows.Add(("coverage", "published-fields", "with source evidence", await db.Fields.CountAsync(ct)));
        foreach (var g in await db.Set<AcquisitionRun>().AsNoTracking().GroupBy(x => x.State).Select(g => new { g.Key, Count = g.Count() }).ToArrayAsync(ct))
            rows.Add(("imports", "acquisition-runs", g.Key, g.Count));
        foreach (var g in await db.Set<ExtractionReview>().AsNoTracking().GroupBy(x => x.State).Select(g => new { g.Key, Count = g.Count() }).ToArrayAsync(ct))
            rows.Add(("imports", "extraction-reviews", g.Key, g.Count));
        foreach (var g in await db.Set<QualityCheck>().AsNoTracking().Where(x => x.At >= @from && x.At < to)
            .GroupBy(x => x.Status).Select(g => new { g.Key, Count = g.Count() }).ToArrayAsync(ct))
            rows.Add(("imports", "quality-checks", g.Key, g.Count));
        var reports = db.Set<ErrorReport>().AsNoTracking();
        rows.Add(("errors", "data-reports-filed", "in range", await reports.CountAsync(x => x.At >= @from && x.At < to, ct)));
        rows.Add(("errors", "data-reports-open", "now", await reports.CountAsync(x => x.ResolvedAt == null, ct)));
        return [.. rows];
    }
}
