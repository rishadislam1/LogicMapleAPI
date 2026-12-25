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
    public string Title { get; init; } = "";
    public string Changes { get; init; } = "";
    // False when the member chose email only for this topic.
    public bool Visible { get; init; } = true;
    public Guid? Delivery { get; init; }
}

public sealed class NotificationsDb(DbContextOptions<NotificationsDb> options) : DbContext(options)
{
    public DbSet<Notice> Notices => Set<Notice>();
    internal DbSet<Contact> Contacts => Set<Contact>();
    internal DbSet<Suppression> Suppressions => Set<Suppression>();
    internal DbSet<Delivery> Deliveries => Set<Delivery>();
    internal DbSet<Broadcast> Broadcasts => Set<Broadcast>();
    internal DbSet<FeedCursor> Cursors => Set<FeedCursor>();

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
        notice.Property(n => n.Detail).HasMaxLength(200);
        notice.Property(n => n.Title).HasMaxLength(300).HasDefaultValue("");
        notice.Property(n => n.Changes).HasMaxLength(160).HasDefaultValue("");
        notice.Property(n => n.Visible).HasDefaultValue(true).HasSentinel(true);
        notice.HasOne<Delivery>().WithMany().HasForeignKey(n => n.Delivery).OnDelete(DeleteBehavior.Restrict);
        notice.ToTable(t => t.HasCheckConstraint("ck_notice_kind", "\"Kind\" IN ('role-invited','role-changed','session-ended','order-receipt','study-reminder','programme-changed','deadline-changed','deadline-alarm','chapter-added','video-added','processing-finished','news','tool-update','project-update')"));
        var contact = model.Entity<Contact>();
        contact.ToTable("contact_preferences", t => t.HasCheckConstraint("ck_contact_revision", "\"Revision\" > 0"));
        contact.HasKey(c => c.Member);
        contact.Property(c => c.Member).ValueGeneratedNever();
        contact.Property(c => c.Revision).IsConcurrencyToken();
        contact.Property(c => c.Payload).HasColumnType("jsonb");
        contact.Property(c => c.Stop).HasMaxLength(64);
        contact.HasIndex(c => c.Stop).IsUnique();
        contact.Ignore(c => c.Choices);
        var suppression = model.Entity<Suppression>();
        suppression.ToTable("mail_suppressions", t => t.HasCheckConstraint("ck_suppression_reason", "\"Reason\" IN ('bounce','complaint')"));
        suppression.HasKey(s => s.Member);
        suppression.Property(s => s.Member).ValueGeneratedNever();
        var delivery = model.Entity<Delivery>();
        delivery.ToTable("mail_deliveries", t => t.HasCheckConstraint("ck_delivery_state",
            "\"State\" IN ('pending','sending','sent','failed','bounced','complained','cancelled')"));
        delivery.Property(d => d.State).HasMaxLength(16);
        delivery.Property(d => d.Reason).HasMaxLength(48);
        delivery.HasIndex(d => new { d.Member, d.Due }).IsUnique().HasFilter("\"State\" = 'pending'");
        delivery.HasIndex(d => new { d.State, d.Due });
        delivery.HasIndex(d => new { d.Member, d.Created });
        var broadcast = model.Entity<Broadcast>();
        broadcast.ToTable("broadcasts", t => t.HasCheckConstraint("ck_broadcast_state", "\"State\" IN ('queued','sent')"));
        broadcast.Property(b => b.English).HasMaxLength(160);
        broadcast.Property(b => b.Bangla).HasMaxLength(160);
        broadcast.Property(b => b.Path).HasMaxLength(200);
        broadcast.HasIndex(b => new { b.State, b.Created });
        model.Entity<FeedCursor>().ToTable("feed_cursors").HasKey(c => c.Name);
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

public sealed class NoticeStore(NotificationsDb db, IMailTransport mail, TimeProvider clock) : INoticeStore
{
    internal static NoticeView View(Notice n) => new(n.Id, n.Seq, n.Kind, n.Detail, n.Created, n.ReadAt != null, n.Title, n.Changes);
    private static string Cut(string value) => value.Length <= 300 ? value : value[..299] + "…";

    public async Task<Announcement?> AnnounceAsync(NoticeDraft draft, CancellationToken token)
    {
        if (!NoticeKinds.All.Contains(draft.Kind) || draft.Detail.Length > 200 || draft.Changes.Length > 160)
            throw new ArgumentOutOfRangeException(nameof(draft));
        var topic = Topics.Of(draft.Kind);
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var contact = await db.Contacts.AsNoTracking().SingleOrDefaultAsync(c => c.Member == draft.Member, token);
        var choices = contact?.Choices ?? ContactChoices.Default;
        var visible = !choices.InboxOff.Contains(topic);
        var email = mail.Enabled && choices.Email.Contains(topic) &&
            !await db.Suppressions.AnyAsync(s => s.Member == draft.Member, token);
        if (!visible && !email) return null;
        var now = clock.GetUtcNow();
        // A redelivered source event resolves to the notice it already produced and never schedules a second email.
        var fresh = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO notifications."Notices" ("Id", "MemberId", "Kind", "Detail", "Source", "Created", "Title", "Changes", "Visible")
            VALUES ({Guid.NewGuid()}, {draft.Member}, {draft.Kind}, {draft.Detail}, {draft.Source}, {now}, {Cut(draft.Title)}, {draft.Changes}, {visible})
            ON CONFLICT ("Source") DO NOTHING
            """, token) == 1;
        if (fresh && email)
        {
            var delivery = await MailQueue.Slot(db, draft.Member, MailSchedule.Next(choices, draft.Kind, now), now, token);
            await db.Notices.Where(n => n.Source == draft.Source).ExecuteUpdateAsync(s => s.SetProperty(n => n.Delivery, delivery), token);
        }
        var notice = await db.Notices.AsNoTracking().SingleAsync(n => n.Source == draft.Source, token);
        if (notice.MemberId != draft.Member) throw new InvalidOperationException("The event key belongs to another member.");
        await tx.CommitAsync(token);
        return new(View(notice), fresh, notice.Visible);
    }

    public async Task<NoticePage> PageAsync(Guid member, NoticeFilter filter, CancellationToken token)
    {
        var mine = db.Notices.AsNoTracking().Where(n => n.MemberId == member && n.Visible);
        var query = mine.Where(n => n.Seq > filter.After);
        if (filter.Before is { } before) query = query.Where(n => n.Seq < before);
        if (filter.Unread) query = query.Where(n => n.ReadAt == null);
        if (filter.Topic is { } topic)
        {
            var kinds = Topics.Kinds(topic);
            query = query.Where(n => kinds.Contains(n.Kind));
        }
        var limit = Math.Clamp(filter.Limit, 1, 50);
        var rows = await query.OrderByDescending(n => n.Seq).Take(limit + 1).ToListAsync(token);
        var latest = await mine.MaxAsync(n => (long?)n.Seq, token) ?? 0;
        return new(rows.Take(limit).Select(View).ToArray(), latest, await mine.CountAsync(n => n.ReadAt == null, token), rows.Count > limit);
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
