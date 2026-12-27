using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Publishing.Infrastructure;

internal sealed record ArticleRow(Guid Id, int Revision, Guid Family, string Language, string Slug, string Title,
    string Summary, string Author, string Topic, string Tags, string Series, int Minutes, string Search,
    string Payload, Guid Actor, string Action, DateTimeOffset Written, DateTimeOffset? Release);
internal sealed record ArticlePath(string Language, string Slug, Guid Id);
internal sealed record PostRow(Guid Id, string Kind, Guid Topic, Guid Author, Guid? Parent, string Body, int Rating,
    bool Instructor, string State, int Revision, DateTimeOffset Created);
internal sealed record Interaction(Guid Post, Guid Member, string Kind, string Reason, DateTimeOffset Created);
internal sealed record Decision(Guid Post, int Revision, Guid Actor, string Action, string Reason, DateTimeOffset Created);
internal sealed record CommunityBlock(Guid Member, Guid Actor, DateTimeOffset Created);

public sealed class PublishingDb(DbContextOptions<PublishingDb> options) : DbContext(options)
{
    public static void Configure(DbContextOptionsBuilder builder, string connection) =>
        builder.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "publishing"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("publishing");
        model.Entity<MenuRevision>().ToTable("site_menu").HasKey(x => x.Version);
        model.Entity<MenuRevision>().Property(x => x.Version).ValueGeneratedNever();
        model.Entity<TicketAudit>().ToTable("ticket_audit").HasKey(x => new { x.Ticket, x.Version });
        var tickets = model.Entity<TicketRow>();
        tickets.ToTable("support_ticket", t => t.HasCheckConstraint("ck_ticket_status", "\"Status\" IN ('open','answered','resolved')"));
        tickets.HasKey(x => x.Id);
        tickets.Property(x => x.Version).IsConcurrencyToken();
        tickets.HasIndex(x => new { x.Owner, x.Updated });
        tickets.HasIndex(x => new { x.Status, x.Updated });
        tickets.HasIndex(x => x.Licence);
        var events = model.Entity<ContentEvent>();
        events.ToTable("content_events", t => t.HasCheckConstraint("ck_content_kind", "\"Kind\" IN ('chapter','video')"));
        events.HasKey(x => new { x.Kind, x.Subject });
        events.Property(x => x.Kind).HasMaxLength(16);
        events.Property(x => x.Title).HasMaxLength(400);
        events.HasIndex(x => x.Created).HasFilter("\"Sent\" IS NULL");
        var posts = model.Entity<PostRow>();
        posts.ToTable("discussion", t => t.HasCheckConstraint("discussion_state", "\"State\" IN ('pending','approved','reported','rejected','appealed','withdrawn','resolved') AND \"Rating\" BETWEEN 0 AND 5"));
        posts.HasKey(x => x.Id);
        posts.Property(x => x.Revision).IsConcurrencyToken();
        posts.HasIndex(x => new { x.Kind, x.Topic, x.Created });
        posts.HasIndex(x => new { x.State, x.Created });
        posts.HasIndex(x => new { x.Author, x.Created });
        posts.HasIndex(x => new { x.Author, x.Topic, x.Kind }).IsUnique().HasFilter("\"Kind\" IN ('review','experience') AND \"Parent\" IS NULL AND \"State\" <> 'withdrawn'");
        posts.HasOne<PostRow>().WithMany().HasForeignKey(x => x.Parent).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Interaction>().ToTable("discussion_actions").HasKey(x => new { x.Post, x.Member, x.Kind });
        model.Entity<Interaction>().HasOne<PostRow>().WithMany().HasForeignKey(x => x.Post);
        model.Entity<Decision>().ToTable("discussion_history").HasKey(x => new { x.Post, x.Revision });
        model.Entity<Decision>().HasOne<PostRow>().WithMany().HasForeignKey(x => x.Post);
        model.Entity<CommunityBlock>().ToTable("discussion_blocks").HasKey(x => x.Member);
        var hub = model.Entity<HubRow>();
        hub.ToTable("video_hub", t => t.HasCheckConstraint("ck_hub_revision", "\"Revision\" > 0"));
        hub.HasKey(x => x.Key);
        hub.Property(x => x.Key).ValueGeneratedNever();
        hub.Property(x => x.Revision).IsConcurrencyToken();
        var reports = model.Entity<HubReportRow>();
        reports.ToTable("video_reports");
        reports.HasKey(x => new { x.Video, x.Reporter });
        reports.HasIndex(x => x.Created);
        var library = model.Entity<ReadingRow>();
        library.ToTable("reading_libraries", t => t.HasCheckConstraint("ck_reading_revision", "\"Revision\" > 0"));
        library.HasKey(x => x.Owner);
        library.Property(x => x.Revision).IsConcurrencyToken();
        var books = model.Entity<TutorialRow>();
        books.ToTable("tutorials", t => t.HasCheckConstraint("ck_tutorial_revision", "\"Revision\" > 0"));
        books.HasKey(x => x.Id);
        books.Property(x => x.Revision).IsConcurrencyToken();
        books.HasIndex(x => new { x.LiveTitle, x.Id });
        var rows = model.Entity<ArticleRow>();
        rows.ToTable("editions", t => t.HasCheckConstraint("ck_revision", "\"Revision\" > 0"));
        rows.HasKey(x => new { x.Id, x.Revision });
        rows.HasIndex(x => new { x.Family, x.Language }).IsUnique().HasFilter("\"Revision\" = 1");
        rows.HasIndex(x => new { x.Release, x.Id });
        model.Entity<ArticlePath>().ToTable("paths").HasKey(x => new { x.Language, x.Slug });
    }
}
public sealed class PublishingFactory : IDesignTimeDbContextFactory<PublishingDb>
{
    public PublishingDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PublishingDb>();
        PublishingDb.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=logicmaple_design;Username=design");
        return new(options.Options);
    }
}
internal sealed record TutorialRow(Guid Id, int Revision, string Title, string Draft, string? LiveTitle, string? Live, Guid Actor, DateTimeOffset Updated);
internal sealed record ReadingRow(Guid Owner, int Revision, string Payload);
internal sealed record HubRow(Guid Key, int Revision, string Content, Guid Actor, DateTimeOffset Updated);
internal sealed record HubReportRow(Guid Video, Guid Reporter, string Reason, DateTimeOffset Created);
