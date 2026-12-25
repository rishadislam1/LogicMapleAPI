using System.Text.Json;
using LogicMaple.Modules.Ingestion.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed record SourceRevision(Guid SourceId, int Number, SourceTerms Terms, Guid SubmittedBy, DateTimeOffset At);
public sealed record SourceDecision(Guid Id, Guid SourceId, int Revision, string Action, Guid Actor, string Note, DateTimeOffset At);
public sealed record PublishedField(Guid Id, Guid SourceId, int Revision, Guid? InstitutionId, string Category, int Cycle,
    string Subject, string Field, string Value, string EvidenceUrl, string EvidenceHash, string Pointer,
    DateOnly CheckedOn, Guid PublishedBy, DateTimeOffset At, Guid? ProgrammeId, int? ProgrammeRevision);

public sealed class IngestionDb(DbContextOptions<IngestionDb> options) : DbContext(options)
{
    public DbSet<Source> Sources => Set<Source>();
    public DbSet<SourceRevision> Revisions => Set<SourceRevision>();
    public DbSet<SourceDecision> Decisions => Set<SourceDecision>();
    public DbSet<PublishedField> Fields => Set<PublishedField>();
    public DbSet<SourceDocument> Documents => Set<SourceDocument>();

    public static void Configure(DbContextOptionsBuilder options, string connection) =>
        options.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "ingestion"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("ingestion");
        AcquisitionStore.Configure(model);
        ReconciliationStore.Configure(model);
        BaselineStore.Configure(model);
        DataQualityStore.Configure(model);
        var document = model.Entity<SourceDocument>();
        document.ToTable("source_documents").HasKey(d => new { d.Country, d.Name });
        document.Property(d => d.Country).HasMaxLength(2);
        document.Property(d => d.Name).HasMaxLength(100);
        document.Property(d => d.Sha256).HasMaxLength(64);
        document.Property(d => d.Content).HasColumnType("jsonb");
        var source = model.Entity<Source>();
        source.HasKey(s => s.Id);
        source.Property(s => s.Code).HasMaxLength(64);
        source.Property(s => s.Name).HasMaxLength(200);
        source.Property(s => s.Publisher).HasMaxLength(200);
        source.Property(s => s.Destination).HasMaxLength(2);
        source.Property(s => s.Permission).HasConversion<string>().HasMaxLength(8);
        source.Property(s => s.Version).IsRowVersion();
        source.HasIndex(s => s.Code).IsUnique();
        source.HasIndex(s => new { s.Destination, s.InstitutionId });
        source.HasIndex(s => s.NextRun).HasFilter("\"NextRun\" IS NOT NULL");

        var revision = model.Entity<SourceRevision>();
        revision.HasKey(r => new { r.SourceId, r.Number });
        revision.Property(r => r.Terms).HasColumnType("jsonb").HasConversion(
            terms => JsonSerializer.Serialize(terms, JsonSerializerOptions.Web),
            json => JsonSerializer.Deserialize<SourceTerms>(json, JsonSerializerOptions.Web)!,
            new ValueComparer<SourceTerms>(
                (a, b) => JsonSerializer.Serialize(a, JsonSerializerOptions.Web) == JsonSerializer.Serialize(b, JsonSerializerOptions.Web),
                t => JsonSerializer.Serialize(t, JsonSerializerOptions.Web).GetHashCode(StringComparison.Ordinal),
                t => t));
        revision.HasOne<Source>().WithMany().HasForeignKey(r => r.SourceId).OnDelete(DeleteBehavior.Restrict);

        var decision = model.Entity<SourceDecision>();
        decision.Property(d => d.Action).HasMaxLength(16);
        decision.Property(d => d.Note).HasMaxLength(500);
        decision.HasIndex(d => new { d.SourceId, d.At });
        decision.HasOne<Source>().WithMany().HasForeignKey(d => d.SourceId).OnDelete(DeleteBehavior.Restrict);

        var field = model.Entity<PublishedField>();
        field.ToTable("Fields", table => table.HasCheckConstraint("ck_programme_evidence_scope",
            """ ("ProgrammeId" IS NULL AND "ProgrammeRevision" IS NULL) OR ("ProgrammeId" IS NOT NULL AND "ProgrammeRevision" IS NOT NULL AND "ProgrammeRevision" > 0 AND "InstitutionId" IS NOT NULL) """));
        field.HasIndex(f => new { f.ProgrammeId, f.ProgrammeRevision });
        field.Property(f => f.Category).HasMaxLength(32);
        field.Property(f => f.Subject).HasMaxLength(200);
        field.Property(f => f.Field).HasMaxLength(64);
        field.Property(f => f.Value).HasMaxLength(2000);
        field.Property(f => f.EvidenceUrl).HasMaxLength(2048);
        field.Property(f => f.EvidenceHash).HasMaxLength(64).IsFixedLength();
        field.Property(f => f.Pointer).HasMaxLength(500);
        field.HasIndex(f => new { f.SourceId, f.Subject, f.Field, f.Cycle, f.At });
        // A published value cannot exist without the exact revision that permitted it.
        field.HasOne<SourceRevision>().WithMany().HasForeignKey(f => new { f.SourceId, f.Revision }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class IngestionFactory : IDesignTimeDbContextFactory<IngestionDb>
{
    public IngestionDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<IngestionDb>();
        IngestionDb.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=logicmaple_design;Username=design");
        return new IngestionDb(options.Options);
    }
}
