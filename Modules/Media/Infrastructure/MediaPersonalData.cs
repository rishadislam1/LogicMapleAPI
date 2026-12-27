using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Media.Infrastructure;

/// <summary>What this module holds about one member, and how it is removed. Both act on that member only.</summary>
public sealed class MediaPersonalData(MediaDb db)
{
    public async Task<string> Export(Guid member, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""
            SELECT json_build_object(
                'watchHistory', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Video", "Payload" FROM media."WatchRow" WHERE "Member" = {member}) t))::text AS "Value"
            """).SingleAsync(ct);

    public async Task Erase(Guid member, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""DELETE FROM media."WatchRow" WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM media."Entitlements" WHERE "Member" = {member}""", ct);
    }
}
