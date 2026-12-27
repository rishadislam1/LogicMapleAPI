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
    internal DbSet<MemberRow> Members => Set<MemberRow>();
    internal DbSet<MilestoneRow> Milestones => Set<MilestoneRow>();
    internal DbSet<DeliverableRow> Deliverables => Set<DeliverableRow>();
    internal DbSet<MessageRow> Messages => Set<MessageRow>();
    internal DbSet<ChangeRow> Changes => Set<ChangeRow>();
    internal DbSet<EventRow> ProjectEvents => Set<EventRow>();
    internal DbSet<InvoiceRow> Invoices => Set<InvoiceRow>();
    internal DbSet<ChargeRow> Charges => Set<ChargeRow>();
    internal DbSet<RefundRecord> Refunds => Set<RefundRecord>();
    internal DbSet<MoneyRow> MoneyHistory => Set<MoneyRow>();
    internal DbSet<HandoverRow> Handover => Set<HandoverRow>();
    internal DbSet<IssueRow> Issues => Set<IssueRow>();
    internal DbSet<AcceptanceRow> Acceptances => Set<AcceptanceRow>();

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
        model.Entity<MemberRow>(x =>
        {
            x.ToTable("project_members", t => t.HasCheckConstraint("ck_project_members_role", "\"Role\" IN ('developer','collaborator')"));
            x.HasKey(y => new { y.Project, y.Member });
            x.HasIndex(y => y.Member);
        });
        model.Entity<MilestoneRow>(x =>
        {
            x.ToTable("milestones", t => t.HasCheckConstraint("ck_milestones_state",
                "\"State\" IN ('planned','active','in-review','changes-requested','done')"));
            x.HasKey(y => y.Id);
            x.Property(y => y.Revision).IsConcurrencyToken();
            x.Property(y => y.Amount).HasPrecision(14, 2);
            x.HasIndex(y => new { y.Project, y.Position }).IsUnique();
        });
        model.Entity<DeliverableRow>(x =>
        {
            x.ToTable("deliverables");
            x.HasKey(y => y.Id);
            x.HasIndex(y => new { y.Milestone, y.Name, y.Version }).IsUnique();
            x.HasIndex(y => y.Project);
        });
        model.Entity<MessageRow>(x => { x.ToTable("messages"); x.HasKey(y => y.Id); x.HasIndex(y => new { y.Project, y.At }); });
        model.Entity<ChangeRow>(x =>
        {
            x.ToTable("change_requests", t => t.HasCheckConstraint("ck_change_requests_state", "\"State\" IN ('proposed','accepted','declined')"));
            x.HasKey(y => y.Id);
            x.Property(y => y.Amount).HasPrecision(14, 2);
            x.Property(y => y.Tax).HasPrecision(14, 2);
            x.HasIndex(y => y.Project);
        });
        model.Entity<EventRow>(x =>
        {
            x.ToTable("project_events");
            x.HasKey(y => y.Id);
            x.Property(y => y.Seq).UseIdentityAlwaysColumn();
            x.HasIndex(y => new { y.Project, y.Seq });
        });
        model.Entity<InvoiceRow>(x =>
        {
            x.ToTable("invoices", t => t.HasCheckConstraint("ck_invoices_total", "\"Total\" = \"Amount\" + \"Tax\" AND \"Amount\" > 0"));
            x.HasKey(y => y.Id);
            x.Property(y => y.Number).UseIdentityAlwaysColumn();
            x.Property(y => y.Amount).HasPrecision(14, 2);
            x.Property(y => y.Tax).HasPrecision(14, 2);
            x.Property(y => y.Total).HasPrecision(14, 2);
            x.HasIndex(y => y.Milestone).IsUnique();
            x.HasIndex(y => y.Number).IsUnique();
            x.HasIndex(y => y.Project);
        });
        model.Entity<ChargeRow>(x =>
        {
            x.ToTable("charges", t => t.HasCheckConstraint("ck_charges_state",
                "\"State\" IN ('pending','paid','failed','cancelled','disputed','chargeback') AND \"Amount\" > 0"));
            x.HasKey(y => y.Id);
            x.Property(y => y.Amount).HasPrecision(14, 2);
            x.HasIndex(y => y.Transaction).IsUnique();
            x.HasIndex(y => y.Bank).IsUnique();
            x.HasIndex(y => y.Project);
        });
        model.Entity<RefundRecord>(x =>
        {
            x.ToTable("studio_refunds", t => t.HasCheckConstraint("ck_studio_refunds_state",
                "\"State\" IN ('requested','processing','refunded','cancelled') AND \"Amount\" > 0"));
            x.HasKey(y => y.Id);
            x.Property(y => y.Amount).HasPrecision(14, 2);
            x.HasIndex(y => y.Project);
            x.HasIndex(y => y.Charge);
        });
        model.Entity<MoneyRow>(x =>
        {
            x.ToTable("money_history");
            x.HasKey(y => y.Id);
            x.Property(y => y.Amount).HasPrecision(14, 2);
            x.HasIndex(y => new { y.Project, y.At });
        });
        model.Entity<HandoverRow>(x =>
        {
            x.ToTable("handover_items", t => t.HasCheckConstraint("ck_handover_state",
                "\"State\" IN ('pending','delivered','not-applicable','confirmed')"));
            x.HasKey(y => new { y.Project, y.Key });
        });
        model.Entity<IssueRow>(x => { x.ToTable("issues"); x.HasKey(y => y.Id); x.HasIndex(y => y.Project); });
        model.Entity<AcceptanceRow>(x => { x.ToTable("acceptances"); x.HasKey(y => y.Id); x.HasIndex(y => y.Project); });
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
    public int RevisionsUsed { get; set; }
    public int HandoverVersion { get; set; }
    public DateOnly? SupportStarts { get; set; }
    public DateOnly? SupportEnds { get; set; }
    public DateTimeOffset? Closed { get; set; }
    public string? CloseNote { get; set; }
    public DateTimeOffset? Purged { get; set; }
}
internal sealed class MemberRow
{
    public Guid Project { get; set; }
    public Guid Member { get; set; }
    public required string Role { get; set; }
    public string? Label { get; set; }
}
internal sealed class MilestoneRow
{
    public Guid Id { get; set; }
    public Guid Project { get; set; }
    public int Position { get; set; }
    public required string Title { get; set; }
    public decimal Amount { get; set; }
    public DateOnly PaymentDue { get; set; }
    public DateOnly Target { get; set; }
    public required string State { get; set; }
    public int Revision { get; set; }
    public required int[] DependsOn { get; set; }
    public string? ReviewNote { get; set; }
    public required Guid[] ReviewFiles { get; set; }
}
internal sealed class DeliverableRow
{
    public Guid Id { get; set; }
    public Guid Project { get; set; }
    public Guid Milestone { get; set; }
    public required string Name { get; set; }
    public required string Type { get; set; }
    public int Version { get; set; }
    public long Size { get; set; }
    public required string Sha256 { get; set; }
    public required string State { get; set; }
    public string? Note { get; set; }
    public required byte[] Content { get; set; }
    public Guid Uploader { get; set; }
    public DateTimeOffset Uploaded { get; set; }
}
internal sealed class MessageRow
{
    public Guid Id { get; set; }
    public Guid Project { get; set; }
    public Guid? Milestone { get; set; }
    public Guid Author { get; set; }
    public required string AuthorRole { get; set; }
    public bool Internal { get; set; }
    public required string Text { get; set; }
    public DateTimeOffset At { get; set; }
}
internal sealed class ChangeRow
{
    public Guid Id { get; set; }
    public Guid Project { get; set; }
    public required string Title { get; set; }
    public required string Description { get; set; }
    public decimal Amount { get; set; }
    public decimal Tax { get; set; }
    public int ExtraRevisions { get; set; }
    public DateOnly Due { get; set; }
    public required string State { get; set; }
    public required string Hash { get; set; }
    public DateTimeOffset Proposed { get; set; }
    public DateTimeOffset? Decided { get; set; }
}
internal sealed class EventRow
{
    public Guid Id { get; set; }
    public long Seq { get; set; }
    public Guid Project { get; set; }
    public Guid Actor { get; set; }
    public required string Kind { get; set; }
    public required string Text { get; set; }
    public bool Internal { get; set; }
    public DateTimeOffset At { get; set; }
}
internal sealed class BriefEvent
{
    public Guid Id { get; set; }
    public Guid Brief { get; set; }
    public Guid Actor { get; set; }
    public required string Action { get; set; }
    public DateTimeOffset At { get; set; }
}
internal sealed class InvoiceRow
{
    public Guid Id { get; set; }
    public long Number { get; set; }
    public Guid Project { get; set; }
    public Guid Milestone { get; set; }
    public decimal Amount { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }
    public DateOnly Due { get; set; }
    public Guid IssuedBy { get; set; }
    public DateTimeOffset Issued { get; set; }
}
internal sealed class ChargeRow
{
    public Guid Id { get; set; }
    public Guid Project { get; set; }
    public Guid Invoice { get; set; }
    public decimal Amount { get; set; }
    public required string Currency { get; set; }
    public required string Gateway { get; set; }
    public required string Transaction { get; set; }
    public string? Session { get; set; }
    public string? Redirect { get; set; }
    public string? Bank { get; set; }
    public string? Simulated { get; set; }
    public required string State { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset? Paid { get; set; }
}
internal sealed class RefundRecord
{
    public Guid Id { get; set; }
    public Guid Project { get; set; }
    public Guid Charge { get; set; }
    public decimal Amount { get; set; }
    public required string Reason { get; set; }
    public required string State { get; set; }
    public string? Reference { get; set; }
    public Guid Actor { get; set; }
    public DateTimeOffset Created { get; set; }
}
internal sealed class MoneyRow
{
    public Guid Id { get; set; }
    public Guid Project { get; set; }
    public Guid Invoice { get; set; }
    public Guid? Charge { get; set; }
    public required string Kind { get; set; }
    public decimal Amount { get; set; }
    public Guid? Actor { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset At { get; set; }
}
internal sealed class HandoverRow
{
    public Guid Project { get; set; }
    public required string Key { get; set; }
    public required string State { get; set; }
    public string? Note { get; set; }
}
internal sealed class IssueRow
{
    public Guid Id { get; set; }
    public Guid Project { get; set; }
    public required string Title { get; set; }
    public required string State { get; set; }
    public string? Resolution { get; set; }
    public Guid Author { get; set; }
    public DateTimeOffset Opened { get; set; }
    public DateTimeOffset? Resolved { get; set; }
}
internal sealed class AcceptanceRow
{
    public Guid Id { get; set; }
    public Guid Project { get; set; }
    public Guid? Milestone { get; set; }
    public int Version { get; set; }
    public required string Content { get; set; }
    public string? Note { get; set; }
    public Guid Actor { get; set; }
    public DateTimeOffset At { get; set; }
}
