using LogicMaple.Modules.Notifications.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Notifications.Infrastructure;

public sealed class Notice
{
    public Guid Id { get; init; }
    public long Seq { get; init; }
    public Guid MemberId { get; init; }
    public required string Kind { get; init; }
    public required string Detail { get; init; }
    // Idempotency key from the producing module's durable event.
    public Guid Source { get; init; }
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset? ReadAt { get; set; }
}

public sealed class NotificationsDb(DbContextOptions<NotificationsDb> options) : DbContext(options)
{
    public DbSet<Notice> Notices => Set<Notice>();

    public static void Configure(DbContextOptionsBuilder options, string connection) =>
        options.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "notifications"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("notifications");
        var notice = model.Entity<Notice>();
        notice.Property(n => n.Seq).UseIdentityAlwaysColumn();
        notice.HasAlternateKey(n => n.Seq);
        notice.HasIndex(n => n.Source).IsUnique();
        notice.HasIndex(n => new { n.MemberId, n.Seq });
        notice.Property(n => n.Kind).HasMaxLength(48);
        notice.Property(n => n.Detail).HasMaxLength(48);
        notice.ToTable(t => t.HasCheckConstraint("ck_notice_kind", "\"Kind\" IN ('role-invited','role-changed','session-ended','order-receipt','study-reminder')"));
    }
}

public sealed class NotificationsFactory : IDesignTimeDbContextFactory<NotificationsDb>
{
    public NotificationsDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<NotificationsDb>();
        NotificationsDb.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=logicmaple_design;Username=design");
        return new NotificationsDb(options.Options);
    }
}

public sealed class NoticeStore(NotificationsDb db, TimeProvider clock) : INoticeStore
{
    private static NoticeView View(Notice n) => new(n.Id, n.Seq, n.Kind, n.Detail, n.Created, n.ReadAt != null);

    public async Task<NoticeView> RecordAsync(Guid member, string kind, string detail, Guid source, CancellationToken token)
    {
        if (!NoticeKinds.All.Contains(kind) || detail.Length > 48)
            throw new ArgumentOutOfRangeException(nameof(kind));
        // A redelivered source event resolves to the notice it already produced.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO notifications."Notices" ("Id", "MemberId", "Kind", "Detail", "Source", "Created")
            VALUES ({Guid.NewGuid()}, {member}, {kind}, {detail}, {source}, {clock.GetUtcNow()})
            ON CONFLICT ("Source") DO NOTHING
            """, token);
        return View(await db.Notices.AsNoTracking().SingleAsync(n => n.Source == source, token));
    }

    public async Task<NoticePage> PageAsync(Guid member, long after, int limit, CancellationToken token)
    {
        var mine = db.Notices.AsNoTracking().Where(n => n.MemberId == member);
        var rows = await mine.Where(n => n.Seq > after).OrderByDescending(n => n.Seq)
            .Take(Math.Clamp(limit, 1, 50)).ToListAsync(token);
        var latest = await mine.MaxAsync(n => (long?)n.Seq, token) ?? 0;
        return new(rows.Select(View).ToArray(), latest, await mine.CountAsync(n => n.ReadAt == null, token));
    }

    public async Task<bool> MarkReadAsync(Guid member, Guid id, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        return await db.Notices.Where(n => n.Id == id && n.MemberId == member)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, n => n.ReadAt ?? now), token) == 1;
    }

    public Task<int> MarkAllAsync(Guid member, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        return db.Notices.Where(n => n.MemberId == member && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), token);
    }
}
