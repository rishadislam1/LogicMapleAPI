using System.Text.Json;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Publishing.Infrastructure;

// One durable row per chapter or video. The unique subject means republishing never announces it again.
internal sealed class ContentEvent
{
    public required string Kind { get; init; }
    public Guid Subject { get; init; }
    public Guid Topic { get; init; }
    public required string Title { get; init; }
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset? Sent { get; set; }
}

public sealed class ContentAlerts(PublishingDb db, HubStore hub, TimeProvider clock)
{
    // Older releases are treated as an imported back catalogue.
    private const int ReleaseWindowDays = 7;

    // A video becomes public on its release date without an edit, so releases are discovered here.
    public async Task DiscoverVideos(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var oldest = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-ReleaseWindowDays);
        foreach (var video in (await hub.Browse(ct)).Videos.Where(v => v.Released >= oldest))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO publishing.content_events ("Kind", "Subject", "Topic", "Title", "Created")
                VALUES ('video', {video.Id}, {video.Channel}, {video.Title}, {now}) ON CONFLICT DO NOTHING
                """, ct);
    }

    // Returns false when no event is waiting.
    public async Task<bool> SendNext(Func<ContentAlert, CancellationToken, Task> publish, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = (await db.Set<ContentEvent>().FromSqlInterpolated($"""
            SELECT * FROM publishing.content_events WHERE "Sent" IS NULL ORDER BY "Created" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct)).SingleOrDefault();
        if (row == null) return false;
        var members = row.Kind == "video" ? await Followers(row, ct) : await Readers(row, ct);
        var detail = row.Kind == "video" ? row.Subject : row.Topic;
        foreach (var member in members)
            await publish(new(member, row.Kind, detail, $"{row.Kind}:{row.Subject:N}", row.Title), ct);
        row.Sent = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task<Guid[]> Followers(ContentEvent row, CancellationToken ct)
    {
        if (!(await hub.Browse(ct)).Videos.Any(v => v.Id == row.Subject)) return [];
        var channel = row.Topic.ToString("D");
        var rows = await db.Set<HubRow>().AsNoTracking().Where(h => h.Key != Guid.Empty && h.Content.Contains(channel)).ToListAsync(ct);
        return rows.Where(h => JsonSerializer.Deserialize<HubPreferences>(h.Content)!.Following.Contains(row.Topic)).Select(h => h.Key).ToArray();
    }

    // Members who opened the tutorial while signed in follow its new chapters.
    private async Task<Guid[]> Readers(ContentEvent row, CancellationToken ct)
    {
        var live = await db.Set<TutorialRow>().AsNoTracking().Where(t => t.Id == row.Topic).Select(t => t.Live).SingleOrDefaultAsync(ct);
        if (live == null || !Chapters(live).Any(c => c.Id == row.Subject)) return [];
        var path = $"/tutorials/{row.Topic:D}/";
        var rows = await db.Set<ReadingRow>().AsNoTracking().Where(r => r.Payload.Contains(path)).ToListAsync(ct);
        return rows.Where(r => JsonSerializer.Deserialize<ReadingLibrary>(r.Payload)!.History
            .Any(v => v.Item.Path.StartsWith(path, StringComparison.Ordinal))).Select(r => r.Owner).ToArray();
    }

    internal static IEnumerable<Chapter> Chapters(string live) =>
        JsonSerializer.Deserialize<Tutorial>(live)!.Parts.SelectMany(p => p.Chapters);
}
