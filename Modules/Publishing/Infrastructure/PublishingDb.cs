using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Publishing.Infrastructure;

internal sealed record ArticleRow(Guid Id, int Revision, Guid Family, string Language, string Slug, string Title,
    string Summary, string Author, string Topic, string Tags, string Series, int Minutes, string Search,
    string Payload, Guid Actor, string Action, DateTimeOffset Written, DateTimeOffset? Release);
internal sealed record ArticlePath(string Language, string Slug, Guid Id);
public sealed class PublishingDb(DbContextOptions<PublishingDb> options) : DbContext(options)
{
    public static void Configure(DbContextOptionsBuilder builder, string connection) =>
        builder.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "publishing"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("publishing");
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
