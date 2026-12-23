using LogicMaple.Modules.Notifications.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Notifications.Infrastructure;

internal sealed class Delivery
{
    public Guid Id { get; init; }
    public Guid Member { get; init; }
    public string State { get; set; } = "pending";
    // The send time while pending and the lease end while sending.
    public DateTimeOffset Due { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset? Finished { get; set; }
    public string? Reason { get; set; }
}

internal sealed class Broadcast
{
    public Guid Id { get; init; }
    public Guid Actor { get; init; }
    public required string English { get; init; }
    public required string Bangla { get; init; }
    public required string Path { get; init; }
    public string State { get; set; } = "queued";
    public int Reached { get; set; }
    public DateTimeOffset Created { get; init; }
}

public sealed class MailQueue(NotificationsDb db, IMailTransport transport, IMailDirectory directory, IMailLinks links, TimeProvider clock)
{
    internal const int PageSize = 25;
    private const int MaxNotices = 50;
    private static readonly int[] RetryMinutes = [1, 5, 30, 120];

    // Updates that share a member and a send time travel in one message.
    internal static async Task<Guid> Slot(NotificationsDb db, Guid member, DateTimeOffset due, DateTimeOffset now, CancellationToken ct) =>
        (await db.Database.SqlQuery<Guid>($"""
            INSERT INTO notifications.mail_deliveries ("Id", "Member", "State", "Due", "Attempts", "Created")
            VALUES ({Guid.NewGuid()}, {member}, 'pending', {due}, 0, {now})
            ON CONFLICT ("Member", "Due") WHERE "State" = 'pending' DO UPDATE SET "Due" = EXCLUDED."Due"
            RETURNING "Id" AS "Value"
            """).ToListAsync(ct)).Single();

    // Returns false when nothing is due.
    public async Task<bool> SendNextAsync(CancellationToken ct)
    {
        if (!transport.Enabled) return false;
        db.ChangeTracker.Clear();
        var now = clock.GetUtcNow();
        // An interrupted send may have reached the member. Record it instead of risking a second copy.
        await db.Deliveries.Where(d => d.State == "sending" && d.Due < now).ExecuteUpdateAsync(s => s
            .SetProperty(d => d.State, "failed").SetProperty(d => d.Reason, "interrupted").SetProperty(d => d.Finished, now), ct);

        Delivery? row;
        OutgoingMail? message = null;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            row = (await db.Deliveries.FromSqlInterpolated($"""
                SELECT * FROM notifications.mail_deliveries WHERE "State" = 'pending' AND "Due" <= {now}
                ORDER BY "Due" LIMIT 1 FOR UPDATE SKIP LOCKED
                """).ToListAsync(ct)).SingleOrDefault();
            if (row == null) return false;
            // Consent, suppression and quiet hours are read again because they may have changed since scheduling.
            var contact = await db.Contacts.AsNoTracking().SingleOrDefaultAsync(c => c.Member == row.Member, ct);
            var kinds = contact?.Choices.Email.SelectMany(Topics.Kinds).ToArray() ?? [];
            var mine = db.Notices.AsNoTracking().Where(n => n.Delivery == row.Id && kinds.Contains(n.Kind));
            var total = await mine.CountAsync(ct);
            var suppressed = await db.Suppressions.AnyAsync(s => s.Member == row.Member, ct);
            if (contact == null || total == 0 || suppressed)
                Finish(row, "cancelled", suppressed ? "suppressed" : "opted-out");
            else if (MailSchedule.QuietEnd(contact.Choices, now) is { } later)
            {
                var other = await db.Deliveries.AsNoTracking().Where(d => d.Member == row.Member && d.State == "pending" &&
                    d.Due == later && d.Id != row.Id).Select(d => (Guid?)d.Id).SingleOrDefaultAsync(ct);
                if (other is { } target)
                {
                    await db.Notices.Where(n => n.Delivery == row.Id).ExecuteUpdateAsync(s => s.SetProperty(n => n.Delivery, target), ct);
                    db.Remove(row);
                }
                else row.Due = later;
            }
            else
            {
                var notices = await mine.OrderBy(n => n.Seq).Take(MaxNotices).ToListAsync(ct);
                var address = await directory.AddressAsync(row.Member, ct);
                if (address == null) Finish(row, "cancelled", "no-address");
                else
                {
                    message = new(row.Id, address, MailTemplates.Render(notices.Select(NoticeStore.View).ToArray(), contact.Choices.Language,
                        links.Page, links.Unsubscribe(contact.Stop), total - notices.Count), links.OneClick(contact.Stop));
                    (row.State, row.Due) = ("sending", now.AddMinutes(10));
                    row.Attempts++;
                }
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        if (message == null) return true;

        var result = await transport.SendAsync(message, ct);
        var done = clock.GetUtcNow();
        var retry = result.Outcome == MailOutcome.Retry && row.Attempts <= RetryMinutes.Length;
        var state = retry ? "pending" : result.Outcome switch { MailOutcome.Sent => "sent", MailOutcome.HardBounce => "bounced", _ => "failed" };
        var due = retry ? done.AddMinutes(RetryMinutes[row.Attempts - 1]) : row.Due;
        await using var finish = await db.Database.BeginTransactionAsync(ct);
        // Provider feedback can arrive first. Its outcome wins.
        await db.Deliveries.Where(d => d.Id == row.Id && d.State == "sending").ExecuteUpdateAsync(s => s
            .SetProperty(d => d.State, state).SetProperty(d => d.Reason, result.Reason).SetProperty(d => d.Due, due)
            .SetProperty(d => d.Finished, retry ? null : done), ct);
        if (result.Outcome == MailOutcome.HardBounce) await SuppressAsync(row.Member, "bounce", done, ct);
        await finish.CommitAsync(ct);
        return true;
    }

    // Applies signed provider feedback. Replaying an event leaves the same state.
    public async Task<bool> FeedbackAsync(MailFeedback input, CancellationToken ct)
    {
        if (input.Type is not ("bounce" or "complaint" or "soft-bounce")) throw new ArgumentException("Unknown mail event.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await db.Deliveries.SingleOrDefaultAsync(d => d.Id == input.Delivery &&
            (d.State == "sending" || d.State == "sent" || d.State == "bounced" || d.State == "complained"), ct);
        if (row == null) return false;
        if (input.Type == "soft-bounce") row.Reason ??= "soft-bounce";
        else
        {
            Finish(row, input.Type == "bounce" ? "bounced" : "complained", input.Type);
            await SuppressAsync(row.Member, input.Type, clock.GetUtcNow(), ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<MailLog> LogAsync(string? state, int page, CancellationToken ct)
    {
        if (state != null && state is not ("pending" or "sending" or "sent" or "failed" or "bounced" or "complained" or "cancelled"))
            throw new ArgumentException("Unknown delivery state.");
        var rows = await Records(db, db.Deliveries.Where(d => state == null || d.State == state), page, ct);
        var since = clock.GetUtcNow().AddDays(-30);
        var totals = await db.Deliveries.Where(d => d.Created >= since).GroupBy(d => d.State)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return new(rows.Take(PageSize).ToArray(), rows.Length > PageSize, totals, await db.Contacts.CountAsync(c => c.EmailOn, ct),
            await db.Suppressions.CountAsync(ct), await db.Contacts.CountAsync(c => c.OptedOut != null, ct));
    }

    internal static Task<MailLogEntry[]> Records(NotificationsDb db, IQueryable<Delivery> source, int page, CancellationToken ct)
    {
        if (page is < 0 or > 10000) throw new ArgumentException("Unknown page.");
        return source.AsNoTracking().OrderByDescending(d => d.Created).ThenBy(d => d.Id).Skip(page * PageSize).Take(PageSize + 1)
            .Select(d => new MailLogEntry(new(d.Id, d.State, db.Notices.Count(n => n.Delivery == d.Id), d.Attempts, d.Created, d.Finished, d.Reason), d.Member))
            .ToArrayAsync(ct);
    }

    private void Finish(Delivery row, string state, string reason) =>
        (row.State, row.Reason, row.Finished) = (state, reason, clock.GetUtcNow());

    private Task<int> SuppressAsync(Guid member, string reason, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO notifications.mail_suppressions ("Member", "Reason", "Created") VALUES ({member}, {reason}, {now})
            ON CONFLICT ("Member") DO UPDATE SET "Reason" = EXCLUDED."Reason"
            """, ct);
}

// News reaches only members who turned the topic on for the inbox or for email.
public sealed class Newsroom(NotificationsDb db, IMailLinks links, TimeProvider clock)
{
    public async Task<NewsPreview> PreviewAsync(NewsDraft draft, CancellationToken ct)
    {
        draft.Validate();
        MailPreview Render(string language, string title) => MailTemplates.Render(
            [new(Guid.Empty, 1, "news", draft.Path, clock.GetUtcNow(), false, title)], language, links.Page, links.Page("/unsubscribe"));
        var payloads = await db.Contacts.AsNoTracking().Where(c => c.News).ToListAsync(ct);
        return new(payloads.Count, payloads.Count(c => c.Choices.Email.Contains("news")), Render("en", draft.English), Render("bn", draft.Bangla));
    }

    // The client-supplied ID makes a repeated request resolve to the same broadcast.
    public async Task<bool> QueueAsync(NewsDraft draft, Guid actor, CancellationToken ct)
    {
        draft.Validate();
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO notifications.broadcasts ("Id", "Actor", "English", "Bangla", "Path", "State", "Reached", "Created")
            VALUES ({draft.Id}, {actor}, {draft.English}, {draft.Bangla}, {draft.Path}, 'queued', 0, {clock.GetUtcNow()})
            ON CONFLICT ("Id") DO NOTHING
            """, ct) == 1;
    }

    public Task<NewsEntry[]> RecentAsync(CancellationToken ct) => db.Broadcasts.AsNoTracking().OrderByDescending(b => b.Created).Take(20)
        .Select(b => new NewsEntry(b.Id, b.English, b.Path, b.State, b.Reached, b.Created)).ToArrayAsync(ct);

    // A repeated run reuses the same source keys, so nobody receives a broadcast twice.
    public async Task<bool> RunAsync(Func<NoticeDraft, CancellationToken, Task<bool>> publish, CancellationToken ct)
    {
        var news = await db.Broadcasts.AsNoTracking().Where(b => b.State == "queued").OrderBy(b => b.Created).FirstOrDefaultAsync(ct);
        if (news == null) return false;
        var members = await db.Contacts.AsNoTracking().Where(c => c.News).Select(c => new { c.Member, c.Payload }).ToListAsync(ct);
        var reached = 0;
        foreach (var item in members)
        {
            var language = System.Text.Json.JsonSerializer.Deserialize<ContactChoices>(item.Payload)!.Language;
            if (await publish(new(item.Member, "news", news.Path, ChangeKey.For(news.Id, item.Member),
                language == "bn" ? news.Bangla : news.English), ct)) reached++;
        }
        await db.Broadcasts.Where(b => b.Id == news.Id && b.State == "queued")
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.State, "sent").SetProperty(b => b.Reached, reached), ct);
        return true;
    }
}
