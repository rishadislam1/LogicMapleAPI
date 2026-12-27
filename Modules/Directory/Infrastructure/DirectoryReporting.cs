using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Directory.Infrastructure;

public sealed class DirectoryReporting(DirectoryDb db)
{
    public async Task<(string Area, string Metric, string Detail, decimal Value)[]> Report(CancellationToken ct) =>
        (await db.Set<DestinationRecord>().AsNoTracking().GroupBy(x => x.State).Select(g => new { g.Key, Count = g.Count() }).ToArrayAsync(ct))
            .Select(g => ("coverage", "destinations", g.Key, (decimal)g.Count)).ToArray();
}
