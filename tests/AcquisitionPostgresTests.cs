using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class AcquisitionClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FeedTransport : IAcquisitionTransport
    {
        public bool FailSecond;
        public Task<Downloaded> GetAsync(AcquisitionPlan plan, Uri url, AcquisitionRights rights, Validator? validator, CancellationToken ct)
        {
            if (url.Query.Length != 0 && FailSecond) throw new AcquisitionFailure("timeout", true);
            return Task.FromResult(new Downloaded(url, Encoding.UTF8.GetBytes(url.Query.Length != 0
                ? """{"items":[2]}""" : """{"items":[1],"next":"?page=2"}"""), new("\"fixture\"", null), false));
        }
    }

    [PostgreSqlFact]
    public Task AcquisitionCheckpointSurvivesProcessScope() => WithDatabaseAsync(async (_, connection) =>
    {
        var builder = new DbContextOptionsBuilder<IngestionDb>();
        IngestionDb.Configure(builder, connection);
        var clock = new AcquisitionClock();
        var transport = new FeedTransport { FailSecond = true };
        var id = Guid.NewGuid();
        Guid run;
        await using (var db = new IngestionDb(builder.Options))
        {
            Assert.False(db.Database.HasPendingModelChanges());
            await db.Database.MigrateAsync();
            var source = Source.Register(id, "fixture-feed", "Fixture", "Publisher", "AL", null)!;
            source.Revise();
            Assert.True(source.Approve(1, new DateOnly(2027, 1, 10), DateOnly.FromDateTime(clock.Now.UtcDateTime)));
            db.Sources.Add(source);
            db.Revisions.Add(new(id, 1, SourceRuleTests.Terms("api"), Guid.NewGuid(), clock.Now));
            await db.SaveChangesAsync();
            await db.Database.OpenConnectionAsync();
            var store = new AcquisitionStore(db, clock);
            Assert.Equal(clock.Now, await store.ReserveHost("register.example.test", 10, default));
            Assert.Equal(clock.Now.AddSeconds(6), await store.ReserveHost("register.example.test", 20, default));
            await store.DeferHost("register.example.test", clock.Now.AddMinutes(2), default);
            Assert.Equal(clock.Now.AddMinutes(2), await store.ReserveHost("register.example.test", 20, default));
            var runner = new AcquisitionRunner(new AcquisitionGate(db, clock), transport, store, new OfflineChromium(false), clock);
            var partial = await runner.StartAsync(new(id, new("https://register.example.test/open/data"), FeedFormat.Api), default);
            Assert.Equal(("timeout", 1), (partial.Status, partial.Pages));
            run = partial.Run;
        }
        clock.Now = clock.Now.AddSeconds(30);
        transport.FailSecond = false;
        await using (var db = new IngestionDb(builder.Options))
        {
            var store = new AcquisitionStore(db, clock);
            Assert.Equal("https://register.example.test/open/data?page=2", (await store.ReadAsync(run, default))!.Next);
            var runner = new AcquisitionRunner(new AcquisitionGate(db, clock), transport, store, new OfflineChromium(false), clock);
            var result = await runner.ResumeAsync(run, default);
            Assert.Equal(("complete", 2), (result.Status, result.Pages));
            var next = new AcquisitionPlan(id, new("https://register.example.test/open/data"), FeedFormat.Api);
            var prior = (await store.PreviousAsync(new(Guid.NewGuid(), next, 1, null, 0, null, "pending"), next.Entry.AbsoluteUri, default))!;
            Assert.Equal(64, prior.Digest.Length);
            Assert.Null(prior.Body);
            await db.Database.GetService<IMigrator>().MigrateAsync("20261220021944_ProgrammeEvidenceLinks");
            Assert.DoesNotContain(await db.Database.GetAppliedMigrationsAsync(), m => m.EndsWith("AcquisitionCheckpoints"));
            Assert.True(await db.Sources.AnyAsync(s => s.Id == id));
        }
    });
}
