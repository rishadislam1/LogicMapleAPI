using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.StudioProjects.Infrastructure;

public sealed class StudioDb(DbContextOptions<StudioDb> options) : DbContext(options)
{
    internal DbSet<ServiceRow> Services => Set<ServiceRow>();
    internal DbSet<SampleRow> Samples => Set<SampleRow>();
    internal DbSet<BriefRow> Briefs => Set<BriefRow>();
    internal DbSet<FileRow> Files => Set<FileRow>();
    internal DbSet<BriefEvent> Events => Set<BriefEvent>();
    internal DbSet<QuoteRow> Quotes => Set<QuoteRow>();
    internal DbSet<ProjectRow> Projects => Set<ProjectRow>();

    public static void Configure(DbContextOptionsBuilder builder, string connection) =>
        builder.UseNpgsql(connection, o => o.MigrationsHistoryTable("__EFMigrationsHistory", "studio"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("studio");
        model.Entity<ServiceRow>(x => { x.ToTable("services"); x.HasKey(y => y.Kind); x.Property(y => y.Revision).IsConcurrencyToken(); });
        model.Entity<SampleRow>(x =>
        {
            // A sample cannot be public without the client's recorded approval.
            x.ToTable("work_samples", t => t.HasCheckConstraint("ck_work_samples_approval",
                "NOT \"Published\" OR (\"ApprovedBy\" IS NOT NULL AND \"ApprovedOn\" IS NOT NULL AND \"ApprovalReference\" IS NOT NULL)"));
            x.HasKey(y => y.Id);
            x.Property(y => y.Revision).IsConcurrencyToken();
        });
        model.Entity<BriefRow>(x =>
        {
            x.ToTable("briefs", t => t.HasCheckConstraint("ck_briefs_state",
                "\"State\" IN ('draft','submitted','in-review','needs-info','declined','withdrawn','accepted')"));
            x.HasKey(y => y.Id);
            x.Property(y => y.Revision).IsConcurrencyToken();
            x.Property(y => y.BudgetFrom).HasPrecision(14, 2);
            x.Property(y => y.BudgetTo).HasPrecision(14, 2);
            x.HasIndex(y => new { y.Owner, y.Updated });
            x.HasIndex(y => new { y.State, y.Assignee, y.Submitted });
        });
        model.Entity<FileRow>(x => { x.ToTable("brief_files"); x.HasKey(y => y.Id); x.HasIndex(y => y.Brief); });
        model.Entity<QuoteRow>(x =>
        {
            x.ToTable("quotes", t => t.HasCheckConstraint("ck_quotes_state",
                "\"State\" IN ('draft','sent','superseded','expired','accepted','declined')"));
            x.HasKey(y => y.Id);
            x.Property(y => y.Revision).IsConcurrencyToken();
            x.HasIndex(y => new { y.Brief, y.Number }).IsUnique();
        });
        model.Entity<ProjectRow>(x =>
        {
            x.ToTable("projects");
            x.HasKey(y => y.Id);
            // One accepted quote, one project; and an enquiry never becomes two.
            x.HasIndex(y => y.Quote).IsUnique();
            x.HasIndex(y => y.Brief).IsUnique();
        });
        model.Entity<BriefEvent>(x => { x.ToTable("brief_events"); x.HasKey(y => y.Id); x.HasIndex(y => y.Brief); });
    }
}
public sealed class StudioFactory : IDesignTimeDbContextFactory<StudioDb>
{
    public StudioDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<StudioDb>();
        StudioDb.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=logicmaple_design;Username=design");
        return new(options.Options);
    }
}
internal sealed class ServiceRow
{
    public required string Kind { get; set; }
    public int Revision { get; set; }
    public required string Content { get; set; }
    public bool Published { get; set; }
    public Guid Actor { get; set; }
}
internal sealed class SampleRow
{
    public Guid Id { get; set; }
    public int Revision { get; set; }
    public required string Service { get; set; }
    public required string Title { get; set; }
    public required string Summary { get; set; }
    public string? Link { get; set; }
    public string? ApprovedBy { get; set; }
    public DateOnly? ApprovedOn { get; set; }
    public string? ApprovalReference { get; set; }
    public bool Published { get; set; }
    public Guid Actor { get; set; }
}
internal sealed class BriefRow
{
    public Guid Id { get; set; }
    public Guid Owner { get; set; }
    public int Revision { get; set; }
    public required string State { get; set; }
    public required string ProjectType { get; set; }
    public required string Goal { get; set; }
    public required string Features { get; set; }
    public required string Currency { get; set; }
    public decimal? BudgetFrom { get; set; }
    public decimal? BudgetTo { get; set; }
    public DateOnly? TargetDate { get; set; }
    public required string ContactMethod { get; set; }
    public required string Contact { get; set; }
    public DateTimeOffset? Consented { get; set; }
    public DateTimeOffset? Submitted { get; set; }
    public DateTimeOffset Updated { get; set; }
    public Guid? Assignee { get; set; }
    public string? Message { get; set; }
}
internal sealed class FileRow
{
    public Guid Id { get; set; }
    public Guid Brief { get; set; }
    public required string Name { get; set; }
    public required string Type { get; set; }
    public long Size { get; set; }
    public required string State { get; set; }
    public required byte[] Content { get; set; }
}
internal sealed class QuoteRow
{
    public Guid Id { get; set; }
    public Guid Brief { get; set; }
    public int Number { get; set; }
    public int Revision { get; set; }
    public required string State { get; set; }
    public required string Content { get; set; }
    public required string Hash { get; set; }
    public Guid Author { get; set; }
    public Guid? Approver { get; set; }
    public DateTimeOffset? Sent { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? Decided { get; set; }
    public string? ClientNote { get; set; }
}
internal sealed class ProjectRow
{
    public Guid Id { get; set; }
    public Guid Brief { get; set; }
    public Guid Quote { get; set; }
    public Guid Client { get; set; }
    public Guid? Manager { get; set; }
    public DateTimeOffset Created { get; set; }
}
internal sealed class BriefEvent
{
    public Guid Id { get; set; }
    public Guid Brief { get; set; }
    public Guid Actor { get; set; }
    public required string Action { get; set; }
    public DateTimeOffset At { get; set; }
}
