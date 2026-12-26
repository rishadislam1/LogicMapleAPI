using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

/// <summary>What this module holds about one member, and how it is removed. Both act on that member only.</summary>
public sealed class AdmissionsPersonalData(AdmissionsDb db)
{
    public async Task<string> Export(Guid member, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""
            SELECT json_build_object(
                'eligibilityProfiles', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Payload" FROM admissions.eligibility_profiles WHERE "Owner" = {member}) t),
                'plans', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Payload" FROM admissions.personal_plans WHERE "Owner" = {member}) t),
                'toolHistory', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Created", "Feature", "Payload" FROM admissions.tool_history WHERE "Member" = {member}) t),
                'sharedComparisons', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Selection", "Expires" FROM admissions.comparison_links WHERE "Owner" = {member}) t))::text AS "Value"
            """).SingleAsync(ct);

    public async Task Erase(Guid member, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""DELETE FROM admissions.calendar_keys WHERE "Owner" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM admissions.calendar_watches WHERE "Owner" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM admissions.comparison_links WHERE "Owner" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM admissions.eligibility_profiles WHERE "Owner" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM admissions.personal_plans WHERE "Owner" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM admissions.private_transcripts WHERE "Owner" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM admissions.shortlists WHERE "Owner" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM admissions.tool_history WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM admissions.tool_usage WHERE "Member" = {member}""", ct);
    }
}
