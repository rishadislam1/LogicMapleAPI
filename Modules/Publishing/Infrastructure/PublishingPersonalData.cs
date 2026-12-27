using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Publishing.Infrastructure;

/// <summary>What this module holds about one member, and how it is removed. Both act on that member only.</summary>
public sealed class PublishingPersonalData(PublishingDb db)
{
    public async Task<string> Export(Guid member, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""
            SELECT json_build_object(
                'posts', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Kind", "Body", "State", "Created" FROM publishing.discussion WHERE "Author" = {member}) t),
                'readingLibrary', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Payload" FROM publishing.reading_libraries WHERE "Owner" = {member}) t))::text AS "Value"
            """).SingleAsync(ct);

    public async Task Erase(Guid member, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""DELETE FROM publishing.reading_libraries WHERE "Owner" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE publishing.discussion_actions SET "Reason" = '' WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE publishing.discussion SET "Body" = '', "State" = 'withdrawn' WHERE "Author" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM publishing.ticket_audit WHERE "Ticket" IN (SELECT "Id" FROM publishing.support_ticket WHERE "Owner" = {member})""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM publishing.support_ticket WHERE "Owner" = {member}""", ct);
    }
}
