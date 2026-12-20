using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal sealed class AcquisitionRun
{
    public Guid Id { get; init; }
    public Guid SourceId { get; init; }
    public int RightsRevision { get; init; }
    public FeedFormat Format { get; init; }
    public bool Render { get; init; }
    public int Position { get; set; }
    public string State { get; set; } = "";
    public string Payload { get; set; } = "";
    public uint Stamp { get; set; }
}

internal sealed record AcquisitionPage(Guid RunId, int Position, string Requested, string FinalUrl,
    string State, DateTimeOffset At, string Payload, byte[]? Body);
internal sealed record AcquisitionPace(string Host, DateTimeOffset LastAt, int Limit);

public sealed class AcquisitionStore(IngestionDb db, TimeProvider clock) : IAcquisitionState
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    internal static void Configure(ModelBuilder model)
    {
        var run = model.Entity<AcquisitionRun>();
        run.ToTable("AcquisitionRuns");
        run.HasKey(r => r.Id);
        run.HasIndex(r => new { r.SourceId, r.RightsRevision, r.Format, r.Render });
        run.HasOne<SourceRevision>().WithMany().HasForeignKey(r => new { r.SourceId, Number = r.RightsRevision })
            .OnDelete(DeleteBehavior.Restrict);
        run.Property(r => r.Stamp).IsRowVersion();
        run.Property(r => r.Payload).HasColumnType("jsonb");

        var page = model.Entity<AcquisitionPage>();
        page.ToTable("AcquisitionPages");
        page.HasKey(p => new { p.RunId, p.Position });
        page.HasOne<AcquisitionRun>().WithMany().HasForeignKey(p => p.RunId).OnDelete(DeleteBehavior.Restrict);
        page.Property(p => p.Payload).HasColumnType("jsonb");
        page.Property(p => p.Requested).HasMaxLength(2048);
        page.Property(p => p.FinalUrl).HasMaxLength(2048);
        var pace = model.Entity<AcquisitionPace>();
        pace.ToTable("AcquisitionPaces");
        pace.HasKey(p => p.Host);
        pace.Property(p => p.Host).HasMaxLength(253);
    }

    public async Task<DateTimeOffset> ReserveHost(string host, int limit, CancellationToken ct)
    {
        // The operator command owns the single acquisition lease and keeps this connection open.
        await using var dbCommand = db.Database.GetDbConnection().CreateCommand();
        dbCommand.CommandText = """
            INSERT INTO ingestion."AcquisitionPaces" ("Host", "LastAt", "Limit") VALUES (@host, @now, @limit)
            ON CONFLICT ("Host") DO UPDATE SET
              "Limit" = least("AcquisitionPaces"."Limit", @limit),
              "LastAt" = CASE WHEN "AcquisitionPaces"."LastAt" > @now THEN "AcquisitionPaces"."LastAt"
                ELSE greatest("AcquisitionPaces"."LastAt" + make_interval(secs => 60.0 / least("AcquisitionPaces"."Limit", @limit)), @now) END
            RETURNING "LastAt"
            """;
        foreach (var (name, value) in new[] { ("host", (object)host), ("now", clock.GetUtcNow()), ("limit", limit) })
        {
            var parameter = dbCommand.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            dbCommand.Parameters.Add(parameter);
        }
        var timestamp = (DateTime)(await dbCommand.ExecuteScalarAsync(ct))!;
        return new DateTimeOffset(DateTime.SpecifyKind(timestamp, DateTimeKind.Utc));
    }

    public Task DeferHost(string host, DateTimeOffset due, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            UPDATE ingestion."AcquisitionPaces" SET "LastAt" = greatest("LastAt", {due}) WHERE "Host" = {host}
            """, ct);

    public async Task<Checkpoint?> ReadAsync(Guid id, CancellationToken ct) =>
        await db.Set<AcquisitionRun>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) is { } row
            ? JsonSerializer.Deserialize<Checkpoint>(row.Payload, Json) : null;

    public async Task CreateAsync(Checkpoint value, CancellationToken ct)
    {
        db.Add(new AcquisitionRun {
            Id = value.Id, SourceId = value.Plan.SourceId, RightsRevision = value.RightsRevision,
            Format = value.Plan.Format, Render = value.Plan.Render, Position = value.Position,
            State = value.Status, Payload = JsonSerializer.Serialize(value, Json)
        });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    public async Task<Snapshot?> PreviousAsync(Checkpoint checkpoint, string requested, CancellationToken ct)
    {
        var plan = checkpoint.Plan;
        var payload = await (from row in db.Set<AcquisitionRun>().AsNoTracking()
                             join page in db.Set<AcquisitionPage>().AsNoTracking() on row.Id equals page.RunId
                             where row.Id != checkpoint.Id && row.SourceId == plan.SourceId && row.RightsRevision == checkpoint.RightsRevision &&
                                row.Format == plan.Format && row.Render == plan.Render && page.Requested == requested && page.State != "quarantined"
                             orderby page.At descending, row.Id descending
                             select page.Payload).FirstOrDefaultAsync(ct);
        return payload == null ? null : JsonSerializer.Deserialize<Snapshot>(payload, Json);
    }

    public Task<bool> SeenAsync(Guid run, string url, CancellationToken ct) =>
        db.Set<AcquisitionPage>().AnyAsync(p => p.RunId == run && (p.Requested == url || p.FinalUrl == url), ct);

    public async Task SaveAsync(Checkpoint before, Checkpoint after, Snapshot? snapshot, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var row = await db.Set<AcquisitionRun>().SingleAsync(r => r.Id == before.Id, ct);
            if (row.Payload != JsonSerializer.Serialize(before, Json) &&
                JsonSerializer.Deserialize<Checkpoint>(row.Payload, Json) != before)
                throw new DbUpdateConcurrencyException("Acquisition checkpoint changed.");
            if (snapshot != null)
            {
                if (snapshot.State != "quarantined")
                {
                    await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ingestion.\"Sources\" WHERE \"Id\" = {row.SourceId} FOR UPDATE", ct);
                    var source = await db.Sources.AsNoTracking().SingleAsync(s => s.Id == row.SourceId, ct);
                    if (source.ApprovedRevision != before.RightsRevision ||
                        !source.Verified(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)))
                        throw new AcquisitionFailure("rights-changed");
                }
                db.Add(new AcquisitionPage(row.Id, snapshot.Position, snapshot.Requested, snapshot.FinalUrl,
                    snapshot.State, snapshot.At, JsonSerializer.Serialize(snapshot with { Body = null }, Json), snapshot.Body));
            }
            row.Position = after.Position;
            row.State = after.Status;
            row.Payload = JsonSerializer.Serialize(after, Json);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        finally { db.ChangeTracker.Clear(); }
    }
}
