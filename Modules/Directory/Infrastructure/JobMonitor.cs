using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Directory.Infrastructure;

public sealed record JobRow(string Key, string Kind, string State, int Attempts, int Replays,
    DateTimeOffset Due, DateTimeOffset? Finished, string? Error);
public sealed record JobSnapshot(string Version, int Pending, int Running, int Completed, int Failed, JobRow[] Recent);

// Read-only operator projection over the module's own outbox. No payloads or country data leave the module.
public sealed class JobMonitor(DirectoryDb db)
{
    private sealed record Counts(int Pending, int Running, int Completed, int Failed);

    public async Task<JobSnapshot> SnapshotAsync(CancellationToken token)
    {
        var counts = await db.Database.SqlQuery<Counts>($"""
            SELECT count(*) FILTER (WHERE completed_at IS NULL AND poisoned_at IS NULL
                       AND (lease_until IS NULL OR lease_until <= now()))::int AS "Pending",
                   count(*) FILTER (WHERE lease_until > now())::int AS "Running",
                   count(*) FILTER (WHERE completed_at IS NOT NULL)::int AS "Completed",
                   count(*) FILTER (WHERE poisoned_at IS NOT NULL)::int AS "Failed"
            FROM directory.outbox
            """).SingleAsync(token);
        var recent = await db.Database.SqlQuery<JobRow>($"""
            SELECT job_key AS "Key", kind AS "Kind",
                   CASE WHEN poisoned_at IS NOT NULL THEN 'failed'
                        WHEN completed_at IS NOT NULL THEN 'completed'
                        WHEN lease_until > now() THEN 'running'
                        WHEN attempts > 0 THEN 'retrying'
                        ELSE 'pending' END AS "State",
                   attempts AS "Attempts", replays AS "Replays", due_at AS "Due",
                   coalesce(completed_at, poisoned_at) AS "Finished", last_error AS "Error"
            FROM directory.outbox
            ORDER BY (poisoned_at IS NULL), coalesce(completed_at, poisoned_at, due_at) DESC, job_key
            LIMIT 25
            """).ToArrayAsync(token);
        var text = new StringBuilder($"{counts.Pending}|{counts.Running}|{counts.Completed}|{counts.Failed}");
        foreach (var row in recent)
            text.Append($"|{row.Key}:{row.State}:{row.Attempts}:{row.Replays}");
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16].ToLowerInvariant();
        return new(version, counts.Pending, counts.Running, counts.Completed, counts.Failed, recent);
    }
}
