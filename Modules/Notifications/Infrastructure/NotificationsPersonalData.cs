using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Notifications.Infrastructure;

/// <summary>What this module holds about one member, and how it is removed. Both act on that member only.</summary>
public sealed class NotificationsPersonalData(NotificationsDb db)
{
    public async Task<string> Export(Guid member, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""
            SELECT json_build_object(
                'preferences', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Payload", "EmailOn", "News" FROM notifications.contact_preferences WHERE "Member" = {member}) t),
                'notices', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Kind", "Title", "Created" FROM notifications."Notices" WHERE "MemberId" = {member}) t))::text AS "Value"
            """).SingleAsync(ct);

    public async Task Erase(Guid member, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""DELETE FROM notifications.contact_preferences WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM notifications.mail_deliveries WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM notifications."Notices" WHERE "MemberId" = {member}""", ct);
    }
}
