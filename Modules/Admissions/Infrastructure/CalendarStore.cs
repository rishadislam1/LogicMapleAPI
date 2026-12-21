using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

internal sealed record CalendarRevision(Guid Id, int Sequence, string Payload, DateTimeOffset? Instant, Guid Actor, DateTimeOffset Written);
internal sealed record CalendarWatch(Guid Owner, Guid Id, int Seen);
internal sealed record CalendarKey(Guid Owner, string Digest);

public sealed class CalendarStore(AdmissionsDb db)
{
    IQueryable<CalendarRevision> Latest => db.Set<CalendarRevision>().AsNoTracking()
        .Where(r => !db.Set<CalendarRevision>().Any(n => n.Id == r.Id && n.Sequence > r.Sequence));

    static CalendarRound Read(CalendarRevision row) => JsonSerializer.Deserialize<CalendarRound>(row.Payload)!;

    public async Task<CalendarList> Browse(Guid? owner, CancellationToken ct, bool trackedOnly = false)
    {
        var watches = await db.Set<CalendarWatch>().Where(w => w.Owner == owner).ToDictionaryAsync(w => w.Id, ct);
        var query = Latest;
        if (trackedOnly)
        {
            var ids = watches.Keys.ToArray();
            query = query.Where(r => ids.Contains(r.Id));
        }
        var rows = await query.ToListAsync(ct);
        return new(rows.Select(r => new CalendarItem(r.Id, r.Sequence, Read(r), r.Instant, r.Written,
            watches.ContainsKey(r.Id), watches.TryGetValue(r.Id, out var w) && w.Seen < r.Sequence))
            .OrderBy(i => i.Details.Closes).ThenBy(i => i.Details.Title).ToArray(),
            owner.HasValue, await db.Set<CalendarKey>().AnyAsync(k => k.Owner == owner, ct));
    }

    public async Task<Guid> Publish(CalendarWrite input, Guid actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input.Details);
        var now = DateTimeOffset.UtcNow;
        var instant = input.Details.Validate(DateOnly.FromDateTime(now.UtcDateTime));
        var id = input.Id ?? Guid.NewGuid();
        var last = await Latest.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (input.Id.HasValue && last == null) throw new KeyNotFoundException();
        if ((last?.Sequence ?? 0) != input.Sequence) throw new DbUpdateConcurrencyException();
        var previous = last == null ? null : Read(last);
        if (previous != null && (previous.Country != input.Details.Country || previous.Cycle != input.Details.Cycle ||
            previous.Closes != null && input.Details.Closes == null) ||
            input.Details.Status == "cancelled" && (previous?.Closes == null || previous.Closes != input.Details.Closes ||
            last!.Instant != instant)) throw new ArgumentException("Keep country and cycle. Cancel using the original cutoff.");
        db.Add(new CalendarRevision(id, input.Sequence + 1, JsonSerializer.Serialize(input.Details), instant, actor, now));
        await db.SaveChangesAsync(ct);
        return id;
    }

    public async Task Watch(Guid owner, Guid id, int sequence, CancellationToken ct)
    {
        var row = await db.Set<CalendarWatch>().FindAsync([owner, id], ct);
        if (sequence == 0)
        {
            if (row != null) db.Remove(row);
        }
        else
        {
            if (!await Latest.AnyAsync(x => x.Id == id && x.Sequence == sequence, ct)) throw new DbUpdateConcurrencyException();
            if (row == null) db.Add(new CalendarWatch(owner, id, sequence));
            else db.Entry(row).CurrentValues.SetValues(row with { Seen = sequence });
        }
        await db.SaveChangesAsync(ct);
    }

    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

    public async Task<Subscription> Rotate(Guid owner, bool revoke, CancellationToken ct)
    {
        var key = await db.Set<CalendarKey>().FindAsync([owner], ct);
        string? token = null;
        if (revoke)
        {
            if (key != null) db.Remove(key);
        }
        else
        {
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var next = new CalendarKey(owner, Hash(token));
            if (key == null) db.Add(next);
            else db.Entry(key).CurrentValues.SetValues(next);
        }
        await db.SaveChangesAsync(ct);
        return new(token);
    }

    public async Task<string> Feed(string token, CancellationToken ct)
    {
        if (token.Length != 64) throw new KeyNotFoundException();
        var digest = Hash(token);
        var key = await db.Set<CalendarKey>().SingleOrDefaultAsync(k => k.Digest == digest, ct)
            ?? throw new KeyNotFoundException();
        return CalendarExport.Render((await Browse(key.Owner, ct, true)).Items);
    }
}
