using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.StudioProjects.Infrastructure;

/// <summary>What this module holds about one member, and how it is removed. Both act on that member only.</summary>
public sealed class StudioProjectsPersonalData(StudioDb db)
{
    public async Task<string> Export(Guid member, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""
            SELECT json_build_object(
                'briefs', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "State", "ProjectType", "Goal", "Features", "Currency", "BudgetFrom", "BudgetTo", "TargetDate", "ContactMethod", "Contact", "Submitted" FROM studio.briefs WHERE "Owner" = {member}) t),
                'projects', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Id", "Created", "Closed" FROM studio.projects WHERE "Client" = {member}) t),
                'messages', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Project", "Text", "At" FROM studio.messages WHERE "Author" = {member} AND NOT "Internal") t))::text AS "Value"
            """).SingleAsync(ct);

    public async Task Erase(Guid member, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""DELETE FROM studio.brief_files WHERE "Brief" IN (SELECT "Id" FROM studio.briefs WHERE "Owner" = {member})""", ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE studio.briefs SET "Goal" = 'removed', "Features" = 'removed', "Contact" = 'removed', "Message" = NULL, "State" = CASE WHEN "State" = 'accepted' THEN "State" ELSE 'withdrawn' END WHERE "Owner" = {member}""", ct);
    }
}
