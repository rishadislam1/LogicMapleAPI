using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Directory.Application;
using LogicMaple.Modules.Directory.Domain;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private static Task<int> Scalar(DirectoryDb db, string sql) =>
        db.Database.SqlQueryRaw<int>(sql).SingleAsync();

    [PostgreSqlFact]
    public Task KilledWorkerReclaimsWithoutSecondEffect() => WithDatabaseAsync(async (db, connection) =>
    {
        await db.Database.MigrateAsync();
        await new CountryStore(db).SaveAsync(Country.Create("XA", "Test", "নাম", DateTimeOffset.UtcNow), default);
        // Hold only acknowledgement open in this disposable database. Even a late COMMIT cannot escape the fault.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION directory.hold_ack() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_sleep(2);
                RAISE EXCEPTION 'test acknowledgement barrier';
            END $$;
            CREATE TRIGGER hold_ack BEFORE UPDATE ON directory.outbox
                FOR EACH ROW WHEN (NEW.completed_at IS NOT NULL) EXECUTE FUNCTION directory.hold_ack();
            """);
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Worker.dll"));
        start.Environment["ConnectionStrings__Postgres"] = connection;
        start.Environment["Jobs__Parallelism"] = "1";
        using var worker = Process.Start(start)!;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            while (await Scalar(db, "SELECT count(*)::int AS \"Value\" FROM directory.inbox") == 0)
            {
                Assert.False(worker.HasExited);
                await Task.Delay(40, deadline.Token);
            }
            Assert.Equal(1, await Scalar(db, "SELECT applied_count AS \"Value\" FROM directory.country_projection"));
        }
        finally
        {
            if (!worker.HasExited)
                worker.Kill();
            await worker.WaitForExitAsync();
        }
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER hold_ack ON directory.outbox");
        Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
            "UPDATE directory.outbox SET lease_until=now()-interval '1 second' WHERE lease_id IS NOT NULL AND completed_at IS NULL"));
        var jobs = new CountryJobs(db);
        var recovered = await jobs.ClaimAsync(TimeSpan.FromSeconds(10), default);
        Assert.Equal(2, recovered!.Attempt);
        await new JobProcessor(jobs).ProcessAsync(recovered, default);
        Assert.Equal(1, await Scalar(db, "SELECT applied_count AS \"Value\" FROM directory.country_projection"));
        Assert.Equal(1, await Scalar(db, "SELECT count(*)::int AS \"Value\" FROM directory.inbox"));
        Assert.Equal(1, await Scalar(db, "SELECT count(*)::int AS \"Value\" FROM directory.outbox WHERE completed_at IS NOT NULL"));
        Assert.Null(await jobs.ClaimAsync(TimeSpan.FromSeconds(10), default));
    });

    [PostgreSqlFact]
    public Task ScheduleFenceRetryPoisonAndReplay() => WithDatabaseAsync(async (db, _) =>
    {
        await db.Database.MigrateAsync();
        var jobs = new CountryJobs(db);
        var lease = TimeSpan.FromSeconds(30);
        Assert.True(await jobs.ScheduleInvalidationAsync("test", DateTimeOffset.UtcNow.AddHours(1), default));
        Assert.False(await jobs.ScheduleInvalidationAsync("test", DateTimeOffset.UnixEpoch, default));
        Assert.Null(await jobs.ClaimAsync(lease, default));
        await db.Database.ExecuteSqlRawAsync("UPDATE directory.outbox SET due_at=now()");
        var expired = (await jobs.ClaimAsync(lease, default))!;
        Assert.Null(await jobs.ClaimAsync(lease, default));
        await db.Database.ExecuteSqlRawAsync("UPDATE directory.outbox SET lease_until=now()");
        for (var attempt = 2; attempt <= 5; attempt++)
        {
            var current = (await jobs.ClaimAsync(lease, default))!;
            Assert.Equal(attempt, current.Attempt);
            await jobs.ApplyAsync(expired, default);
            Assert.False(await jobs.AcknowledgeAsync(expired, default));
            Assert.Equal(0, await Scalar(db, "SELECT count(*)::int AS \"Value\" FROM directory.inbox"));
            await jobs.FailAsync(current, "TestFailure", default);
            Assert.Null(await jobs.ClaimAsync(lease, default));
            await db.Database.ExecuteSqlRawAsync("UPDATE directory.outbox SET due_at=now()");
        }
        Assert.Equal(1, await Scalar(db, "SELECT count(*)::int AS \"Value\" FROM directory.poison_queue"));
        Assert.True(await jobs.ReplayAsync(expired.Key, default));
        Assert.False(await jobs.ReplayAsync(expired.Key, default));
        var replay = (await jobs.ClaimAsync(lease, default))!;
        Assert.Equal(1, replay.Attempt);
        await new JobProcessor(jobs).ProcessAsync(replay, default);
        Assert.False(await jobs.ReplayAsync(expired.Key, default));
    });

    private sealed class Probe
    {
        public ConcurrentBag<Guid> Contexts { get; } = [];
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Full { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class PausedProcessor(DirectoryDb context, Probe probe, CountryJobs jobs) : IJobProcessor
    {
        public async Task ProcessAsync(JobLease lease, CancellationToken token)
        {
            probe.Contexts.Add(context.ContextId.InstanceId);
            if (probe.Contexts.Count >= 2)
                probe.Full.TrySetResult();
            await probe.Release.Task.WaitAsync(token);
            await new JobProcessor(jobs).ProcessAsync(lease, token);
        }
    }

    [PostgreSqlFact]
    public Task BackfillAndOutOfOrderDelivery() => WithDatabaseAsync(async (db, _) =>
    {
        var migrator = db.Database.GetService<IMigrator>();
        const string previous = "20261219145232_InitialCountries";
        await migrator.MigrateAsync(previous);
        var store = new CountryStore(db);
        var country = Country.Create("XA", "Example", "নাম", DateTimeOffset.UtcNow);
        country.Revise("Example", "নাম", CountryState.Published, DateTimeOffset.UtcNow);
        await store.SaveAsync(country, default);
        await db.Database.MigrateAsync();
        var jobs = new CountryJobs(db);
        var lease = TimeSpan.FromSeconds(30);
        var first = (await jobs.ClaimAsync(lease, default))!;
        var second = (await jobs.ClaimAsync(lease, default))!;
        Assert.EndsWith(":1", first.Key);
        Assert.EndsWith(":2", second.Key);
        var processor = new JobProcessor(jobs);
        await processor.ProcessAsync(second, default);
        await processor.ProcessAsync(first, default);
        Assert.Equal(2, await Scalar(db, "SELECT revision AS \"Value\" FROM directory.country_projection"));
        Assert.Equal(1, await Scalar(db, "SELECT applied_count AS \"Value\" FROM directory.country_projection"));
        Assert.Equal(2, await Scalar(db, "SELECT count(*)::int AS \"Value\" FROM directory.inbox"));
        await migrator.MigrateAsync(previous);
        Assert.Equal(2, await db.Changes.CountAsync());
        Assert.Single(await db.Countries.ToListAsync());
    });

    [PostgreSqlFact]
    public Task TwoScopesAndGracefulDrain() => DispatchAsync(false);

    [PostgreSqlFact]
    public Task DrainDeadlineCancelsWorkWithoutAcknowledging() => DispatchAsync(true);

    private static Task DispatchAsync(bool cancel) => WithDatabaseAsync(async (db, connection) =>
    {
        await db.Database.MigrateAsync();
        var jobs = new CountryJobs(db);
        for (var i = 0; i < 6; i++)
            await jobs.ScheduleInvalidationAsync($"page-{i}", DateTimeOffset.UnixEpoch, default);

        var probe = new Probe();
        await using var provider = new ServiceCollection()
            .AddDbContext<DirectoryDb>(options => DirectoryDb.Configure(options, connection))
            .AddScoped<CountryJobs>().AddSingleton(probe).AddScoped<IJobProcessor, PausedProcessor>()
            .BuildServiceProvider(validateScopes: true);
        using var pump = new JobPump(provider.GetRequiredService<IServiceScopeFactory>(),
            new DispatchSettings(2, TimeSpan.FromSeconds(20), cancel ? TimeSpan.FromMilliseconds(150) : TimeSpan.FromSeconds(5)),
            NullLogger<JobPump>.Instance);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await pump.StartAsync(deadline.Token);
        await probe.Full.Task.WaitAsync(deadline.Token);
        Assert.Equal(2, await Scalar(db, "SELECT count(*)::int AS \"Value\" FROM directory.outbox WHERE lease_id IS NOT NULL"));
        var stopping = pump.StopAsync(deadline.Token);
        Assert.False(stopping.IsCompleted);
        if (!cancel)
            probe.Release.SetResult();
        await stopping;
        Assert.False(deadline.IsCancellationRequested);
        Assert.Equal(2, probe.Contexts.Count);
        Assert.Equal(2, probe.Contexts.Distinct().Count());
        Assert.Equal(cancel ? 0 : 2, await Scalar(db, "SELECT count(*)::int AS \"Value\" FROM directory.outbox WHERE completed_at IS NOT NULL"));
        Assert.Equal(4, await Scalar(db, "SELECT count(*)::int AS \"Value\" FROM directory.outbox WHERE attempts=0"));
    });
}
