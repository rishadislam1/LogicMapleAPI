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
