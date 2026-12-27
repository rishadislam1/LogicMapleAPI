using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Publishing.Infrastructure;

/// <summary>Queue sizes only. Ticket text and post bodies are never read.</summary>
public sealed class PublishingReporting(PublishingDb db)
{
    public async Task<(string Area, string Metric, string Detail, decimal Value)[]> Report(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var rows = new List<(string, string, string, decimal)>();
        foreach (var g in await db.Set<TicketRow>().AsNoTracking().GroupBy(x => x.Status).Select(g => new { g.Key, Count = g.Count() }).ToArrayAsync(ct))
            rows.Add(("support", "tickets", g.Key, g.Count));
        foreach (var g in await db.Set<PostRow>().AsNoTracking().GroupBy(x => x.State).Select(g => new { g.Key, Count = g.Count() }).ToArrayAsync(ct))
            rows.Add(("moderation", "posts", g.Key, g.Count));
        rows.Add(("moderation", "post-reports", "filed in range",
            await db.Set<Interaction>().CountAsync(x => x.Kind == "report" && x.Created >= @from && x.Created < to, ct)));
        rows.Add(("engagement", "posts", "written in range",
            await db.Set<PostRow>().CountAsync(x => x.Created >= @from && x.Created < to, ct)));
        return [.. rows];
    }
}
