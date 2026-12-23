using System.Text.Json;
using LogicMaple.Modules.Media.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Media.Infrastructure;

public sealed record ProcessingAlert(Guid Owner, Guid Video, string Change, string Title, string State);

// Tells the uploader when a background job ends. A retry that ends again is a new result.
public sealed class ProcessingAlerts(MediaDb db)
{
    public async Task Read(DateTimeOffset since, Func<ProcessingAlert, CancellationToken, Task> publish, CancellationToken ct)
    {
        var rows = await db.Set<VideoRow>().AsNoTracking().Where(v => v.Changed >= since &&
            (v.State == "ready" || v.State == "failed" || v.State == "rejected")).OrderBy(v => v.Changed)
            .Select(v => new { v.Id, v.Owner, v.State, v.Changed, v.Metadata }).ToListAsync(ct);
        foreach (var row in rows)
            await publish(new(row.Owner, row.Id, $"video-job:{row.Id:N}:{row.State}:{row.Changed.UtcTicks}",
                JsonSerializer.Deserialize<OwnedVideo>(row.Metadata)!.Title, row.State), ct);
    }
}
