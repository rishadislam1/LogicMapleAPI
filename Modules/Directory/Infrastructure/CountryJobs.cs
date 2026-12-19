using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Directory.Infrastructure;

public sealed record JobLease(string Key, Guid Token, int Attempt);

public static class DirectoryMetrics
{
    public static readonly Meter Meter = new("LogicMaple.Directory");
    public static readonly Counter<long> Jobs = Meter.CreateCounter<long>("directory.jobs");
    public static readonly Counter<long> Cache = Meter.CreateCounter<long>("directory.cache");
    public static readonly UpDownCounter<long> Active = Meter.CreateUpDownCounter<long>("directory.jobs.active");

    public static void Count(Counter<long> counter, string outcome) =>
        counter.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}

public sealed class CountryJobs(DirectoryDb db)
{
    private const int MaxAttempts = 5;

    public async Task<bool> ScheduleInvalidationAsync(string key, DateTimeOffset due, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Length > 120)
            throw new ArgumentOutOfRangeException(nameof(key));
        var id = "invalidate:" + key;
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO directory.outbox (job_key, kind, due_at)
            VALUES ({id}, 'InvalidatePages', {due.ToUniversalTime()})
            ON CONFLICT (job_key) DO NOTHING
            """, token) == 1;
    }

    public async Task<JobLease?> ClaimAsync(TimeSpan duration, CancellationToken token)
    {
        if (duration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration));

        // A crash on the final attempt cannot leave an unclaimable row.
        var rows = await db.Database.SqlQuery<JobLease>($"""
            WITH candidate AS (
                SELECT job_key FROM directory.outbox
                WHERE completed_at IS NULL AND poisoned_at IS NULL AND due_at <= now()
                  AND (lease_until IS NULL OR lease_until <= now())
                ORDER BY due_at, job_key LIMIT 1 FOR UPDATE SKIP LOCKED
            )
            UPDATE directory.outbox j
            SET attempts = attempts + 1,
                lease_id = {Guid.NewGuid()}, lease_until = now() + {duration}
            FROM candidate c WHERE c.job_key = j.job_key
            RETURNING j.job_key AS "Key", lease_id AS "Token", attempts AS "Attempt"
            """).ToListAsync(token);
        var lease = rows.SingleOrDefault();
        if (lease is { Attempt: > MaxAttempts })
        {
            await FailAsync(lease, "LeaseExpired", token);
            return null;
        }
        if (lease is not null)
            DirectoryMetrics.Count(DirectoryMetrics.Jobs, lease.Attempt == 1 ? "claimed" : "retried");
        return lease;
    }

    // The receipt and the effect commit together. Acknowledgement is intentionally separate.
    public async Task ApplyAsync(JobLease lease, CancellationToken token)
    {
        var applied = await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH owned AS (
                SELECT * FROM directory.outbox
                WHERE job_key = {lease.Key} AND lease_id = {lease.Token} AND lease_until > now()
                FOR UPDATE
            ), receipt AS (
                INSERT INTO directory.inbox (job_key) SELECT job_key FROM owned
                ON CONFLICT DO NOTHING RETURNING job_key
            ), invalidate AS (
                UPDATE directory.page_epoch SET generation = gen_random_uuid()
                WHERE EXISTS (SELECT FROM receipt JOIN owned USING(job_key) WHERE kind = 'InvalidatePages')
            )
            INSERT INTO directory.country_projection AS p (country_id, revision, state)
            SELECT o.country_id, o.revision, c."State" FROM owned o
            JOIN receipt r USING(job_key)
            JOIN directory.country_changes c ON c."CountryId" = o.country_id AND c."Revision" = o.revision
            ON CONFLICT (country_id) DO UPDATE
                SET revision = excluded.revision, state = excluded.state, applied_count = p.applied_count + 1
                WHERE p.revision < excluded.revision
            """, token);
        if (applied > 0)
            DirectoryMetrics.Count(DirectoryMetrics.Jobs, "projected");
    }

    public async Task<bool> AcknowledgeAsync(JobLease lease, CancellationToken token)
    {
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE directory.outbox SET completed_at = now(), lease_id = NULL, lease_until = NULL, last_error = NULL
            WHERE job_key = {lease.Key} AND lease_id = {lease.Token} AND lease_until > now()
              AND EXISTS (SELECT FROM directory.inbox WHERE job_key = {lease.Key})
            """, token);
        DirectoryMetrics.Count(DirectoryMetrics.Jobs, changed == 1 ? "completed" : "lost_lease");
        return changed == 1;
    }

    public async Task FailAsync(JobLease lease, string errorType, CancellationToken token)
    {
        var delay = TimeSpan.FromSeconds((1 << Math.Min(lease.Attempt, MaxAttempts)) + Random.Shared.NextDouble());
        var poison = lease.Attempt >= MaxAttempts;
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE directory.outbox SET lease_id = NULL, lease_until = NULL,
                last_error = left({errorType}, 100), due_at = now() + {delay},
                poisoned_at = CASE WHEN {poison} THEN now() ELSE NULL END
            WHERE job_key = {lease.Key} AND lease_id = {lease.Token} AND lease_until > now()
            """, token);
        if (changed == 1)
            DirectoryMetrics.Count(DirectoryMetrics.Jobs, poison ? "poisoned" : "deferred");
    }

    public async Task<bool> ReplayAsync(string key, CancellationToken token)
    {
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE directory.outbox SET attempts = 0, due_at = now(), poisoned_at = NULL,
                last_error = NULL, replays = replays + 1
            WHERE job_key = {key} AND poisoned_at IS NOT NULL
            """, token);
        if (changed == 1)
            DirectoryMetrics.Count(DirectoryMetrics.Jobs, "replayed");
        return changed == 1;
    }
}
