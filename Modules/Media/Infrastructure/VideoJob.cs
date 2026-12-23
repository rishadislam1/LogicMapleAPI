using System.Text.Json;
using LogicMaple.Modules.Media.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LogicMaple.Modules.Media.Infrastructure;

public sealed class VideoJob(MediaDb db, IMalwareScanner scanner, IVideoEncoder encoder, TimeProvider clock, ILogger<VideoJob> log)
{
    public async Task<bool> Run(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var stale = now.AddMinutes(-20);
        await db.Set<VideoRow>().Where(x => x.State == "encoding" && x.Changed < stale && x.Attempts >= 3)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "failed").SetProperty(x => x.Changed, now), ct);
        var row = await db.Set<VideoRow>().Where(x => x.Attempts < 3 &&
            (x.State == "queued" || x.State == "encoding" && x.Changed < stale))
            .OrderBy(x => x.Changed).FirstOrDefaultAsync(ct);
        if (row == null) return false;
        row.State = "encoding";
        row.Changed = now;
        row.Attempts++;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return false; }

        try
        {
            var source = new byte[row.Size];
            var offset = 0;
            var input = db.Set<VideoPart>().AsNoTracking().Where(x => x.Video == row.Id && x.Name.StartsWith("raw-"));
            await foreach (var part in input.OrderBy(x => x.Name).AsAsyncEnumerable().WithCancellation(ct))
            {
                part.Bytes.CopyTo(source, offset);
                offset += part.Bytes.Length;
            }
            if (offset != row.Size) throw new InvalidDataException();
            if (!await scanner.CleanAsync(source, ct))
            {
                row.State = "rejected";
                row.Changed = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                return true;
            }
            var info = JsonSerializer.Deserialize<OwnedVideo>(row.Metadata)!;
            var files = await encoder.Encode(source, info.PosterSecond, ct);
            files["captions.vtt"] = info.Vtt();
            foreach (var (name, bytes) in files)
                db.Add(new VideoPart(row.Id, name, bytes));
            row.State = "ready";
            row.Changed = clock.GetUtcNow();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.SaveChangesAsync(ct);
            await input.ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Video {Id} attempt {Attempt} failed ({Failure})", row.Id, row.Attempts, ex.GetType().Name);
            await db.Set<VideoRow>().Where(x => x.Id == row.Id && x.State == "encoding" && x.Attempts == row.Attempts)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "failed").SetProperty(x => x.Changed, clock.GetUtcNow()), ct);
        }
        return true;
    }
}
