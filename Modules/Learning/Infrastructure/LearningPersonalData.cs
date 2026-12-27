using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Learning.Infrastructure;

/// <summary>What this module holds about one member, and how it is removed. Both act on that member only.</summary>
public sealed class LearningPersonalData(LearningDb db)
{
    public async Task<string> Export(Guid member, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""
            SELECT json_build_object(
                'enrolments', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Product", "Completed", "Total", "Updated", "Work" FROM learning.enrolments WHERE "Member" = {member}) t),
                'attempts', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Lesson", "Number", "Score", "Passed", "Responses", "Assignment", "Feedback" FROM learning.attempts WHERE "Member" = {member}) t),
                'certificates', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Product", "Issued", "Shared" FROM learning.certificates WHERE "Member" = {member}) t),
                'wishlist', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Product" FROM learning.wishlist WHERE "Member" = {member}) t))::text AS "Value"
            """).SingleAsync(ct);

    public async Task Erase(Guid member, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""DELETE FROM learning.wishlist WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE learning.attempts SET "Responses" = {"{}"}, "Assignment" = '', "Feedback" = '' WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE learning.enrolments SET "Work" = {"{}"}::jsonb, "Due" = NULL WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE learning.certificates SET "Shared" = false WHERE "Member" = {member}""", ct);
    }
}
