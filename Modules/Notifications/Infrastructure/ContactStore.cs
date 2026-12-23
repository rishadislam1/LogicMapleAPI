using System.Security.Cryptography;
using System.Text.Json;
using LogicMaple.Modules.Notifications.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Notifications.Infrastructure;

internal sealed class Contact
{
    public Guid Member { get; init; }
    public int Revision { get; set; }
    public string Payload { get; set; } = "{}";
    public bool EmailOn { get; set; }
    public bool News { get; set; }
    public DateTimeOffset? OptedOut { get; set; }
    // Random capability for unsubscribe links. It can only turn this member's email off.
    public required string Stop { get; init; }

    public ContactChoices Choices => JsonSerializer.Deserialize<ContactChoices>(Payload)!;

    public void Apply(ContactChoices choices, DateTimeOffset now)
    {
        var on = choices.Email.Length > 0;
        OptedOut = on ? null : EmailOn ? now : OptedOut;
        (Payload, EmailOn) = (JsonSerializer.Serialize(choices), on);
        News = choices.Email.Contains("news") || !choices.InboxOff.Contains("news");
        Revision++;
    }
}

internal sealed record Suppression(Guid Member, string Reason, DateTimeOffset Created);
internal sealed record FeedCursor(string Name, DateTimeOffset Position);

public sealed class ContactStore(NotificationsDb db, IMailTransport mail, TimeProvider clock)
{
    public async Task<ContactSettings> LoadAsync(Guid member, CancellationToken ct)
    {
        var row = await db.Contacts.AsNoTracking().SingleOrDefaultAsync(c => c.Member == member, ct);
        var suppressed = await db.Suppressions.Where(s => s.Member == member).Select(s => s.Reason).SingleOrDefaultAsync(ct);
        return new(row?.Revision ?? 0, row?.Choices ?? ContactChoices.Default, mail.Enabled, suppressed);
    }

    public async Task<ContactSettings> SaveAsync(Guid member, SaveContact input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input.Choices);
        input.Choices.Validate();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await db.Contacts.SingleOrDefaultAsync(c => c.Member == member, ct);
        if ((row?.Revision ?? 0) != input.Revision) throw new DbUpdateConcurrencyException();
        row ??= db.Contacts.Add(new() { Member = member, Stop = RandomNumberGenerator.GetHexString(48, true) }).Entity;
        row.Apply(input.Choices, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        if (!row.EmailOn) await CancelAsync(member, ct);
        await tx.CommitAsync(ct);
        return await LoadAsync(member, ct);
    }

    // Repeating a request succeeds. An unknown token changes nothing.
    public async Task<bool> UnsubscribeAsync(string token, CancellationToken ct)
    {
        if (token is not { Length: 48 }) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await db.Contacts.FromSqlInterpolated(
            $"""SELECT * FROM notifications.contact_preferences WHERE "Stop" = {token} FOR UPDATE""").SingleOrDefaultAsync(ct);
        if (row == null) return false;
        if (row.EmailOn)
        {
            row.Apply(row.Choices with { Email = [] }, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        await CancelAsync(row.Member, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public Task<int> ResumeAsync(Guid member, CancellationToken ct) =>
        db.Suppressions.Where(s => s.Member == member).ExecuteDeleteAsync(ct);

    public async Task<MailRecordPage> HistoryAsync(Guid member, int page, CancellationToken ct)
    {
        var rows = await MailQueue.Records(db, db.Deliveries.Where(d => d.Member == member), page, ct);
        return new(rows.Take(MailQueue.PageSize).Select(r => r.Mail).ToArray(), rows.Length > MailQueue.PageSize);
    }

    private Task<int> CancelAsync(Guid member, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.Deliveries.Where(d => d.Member == member && d.State == "pending").ExecuteUpdateAsync(s => s
            .SetProperty(d => d.State, "cancelled").SetProperty(d => d.Reason, "opted-out").SetProperty(d => d.Finished, now), ct);
    }
}

// Remembers how far each change log was read. The first run starts now, so older changes never flood members.
public sealed class FeedCursors(NotificationsDb db, TimeProvider clock)
{
    // Re-reads a short window so that a change committed late is not missed. Source keys remove the duplicates.
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    public async Task RunAsync(string name, Func<DateTimeOffset, CancellationToken, Task> read, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var row = await db.Cursors.AsNoTracking().SingleOrDefaultAsync(c => c.Name == name, ct);
        if (row == null)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO notifications.feed_cursors ("Name", "Position") VALUES ({name}, {now}) ON CONFLICT DO NOTHING
                """, ct);
        else
        {
            await read(row.Position - Overlap, ct);
            await db.Cursors.Where(c => c.Name == name && c.Position < now)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Position, now), ct);
        }
    }
}
