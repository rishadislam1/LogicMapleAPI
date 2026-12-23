using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Admissions.Infrastructure;

internal sealed record Department(Guid Id, Guid InstitutionId, string Name, string NormalizedName);
internal sealed class Programme
{
    public Guid Id { get; init; }
    public Guid DepartmentId { get; init; }
    public Department Department { get; init; } = null!;
    public int Head { get; set; }
    public int? Published { get; set; }
    public bool Archived { get; set; }
}
internal sealed record Revision(Guid ProgrammeId, int Number, string Title, int Year, string Payload, string Action, Guid? Actor, DateTimeOffset Written);
public sealed class SavedApplicantProfile
{
    public Guid Owner { get; init; }
    public Guid Version { get; set; }
    public string Payload { get; set; } = "";
}

internal sealed record ToolPolicy(int Version, Guid Actor, DateTimeOffset Created, bool Enabled, bool External, int Daily, int Budget, string Prompt, string[] Features);
internal sealed record ToolUsage(Guid Member, DateOnly Day, int Count, int Units);
internal sealed record ToolHistory(Guid Id, Guid Member, DateTimeOffset Created, string Feature, string Payload);
public sealed class AdmissionsDb(DbContextOptions<AdmissionsDb> options) : DbContext(options)
{
    public static void Configure(DbContextOptionsBuilder builder, string connection) =>
        builder.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "admissions"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("admissions");
        var policy = model.Entity<ToolPolicy>();
        policy.ToTable("tool_policies", t => t.HasCheckConstraint("tool_limits", "\"Daily\" >= 0 AND \"Budget\" >= 0"));
        policy.HasKey(x => x.Version);
        policy.Property(x => x.Version).ValueGeneratedNever();
        var usage = model.Entity<ToolUsage>();
        usage.ToTable("tool_usage", t => t.HasCheckConstraint("positive_usage", "\"Count\" >= 0 AND \"Units\" >= 0"));
        usage.HasKey(x => new { x.Day, x.Member });
        var history = model.Entity<ToolHistory>();
        history.ToTable("tool_history").HasKey(x => x.Id);
        history.HasIndex(x => new { x.Member, x.Created });
        model.Entity<PlanRow>().ToTable("personal_plans", t => t.HasCheckConstraint("ck_plan_version", "\"Version\" > 0"))
            .HasKey(x => new { x.Owner, x.Id });
        model.Entity<PlanRow>().Property(x => x.Version).IsConcurrencyToken();
        model.Entity<GuideRow>().ToTable("study_guides", t => t.HasCheckConstraint("ck_guide_revision", "\"Revision\" > 0"))
            .HasKey(x => new { x.Country, x.Language, x.Revision });
        model.Entity<RateRow>().ToTable("study_rates", t => t.HasCheckConstraint("ck_rate_pair", "length(\"Pair\") = 6"))
            .HasKey(x => new { x.Pair, x.Observed });
        model.Entity<CalendarRevision>().ToTable("calendar_revisions", t =>
            t.HasCheckConstraint("ck_calendar_sequence", "\"Sequence\" > 0")).HasKey(x => new { x.Id, x.Sequence });
        model.Entity<CalendarWatch>().ToTable("calendar_watches").HasKey(x => new { x.Owner, x.Id });
        model.Entity<CalendarWatch>().HasOne<CalendarRevision>().WithMany().HasForeignKey(x => new { x.Id, x.Seen });
        model.Entity<CalendarKey>().ToTable("calendar_keys").HasKey(x => x.Owner);
        model.Entity<CalendarKey>().HasIndex(x => x.Digest).IsUnique();
        model.Entity<CalendarKey>().Property(x => x.Digest).IsConcurrencyToken();
        var awards = model.Entity<AwardRow>();
        awards.ToTable("scholarships", t => t.HasCheckConstraint("ck_award_action",
            "\"Revision\" > 0 AND \"Action\" IN ('draft','publish','archive')"));
        awards.HasKey(x => new { x.Id, x.Revision });
        awards.HasIndex(x => new { x.Title, x.Id });
        awards.HasIndex(x => x.Provider);
        awards.Property(x => x.Payload).HasColumnType("jsonb");
        var saved = model.Entity<SavedList>();
        saved.ToTable("shortlists");
        saved.HasKey(x => x.Owner);
        saved.Property(x => x.Owner).ValueGeneratedNever();
        saved.Property(x => x.Version).IsConcurrencyToken();
        var share = model.Entity<SharedList>();
        share.ToTable("comparison_links", t => t.HasCheckConstraint("ck_comparison_count",
            "jsonb_array_length(\"Selection\") BETWEEN 2 AND 6"));
        share.HasKey(x => x.Token);
        share.HasIndex(x => new { x.Owner, x.Expires });
        share.Property(x => x.Selection).HasColumnType("jsonb");
        share.HasOne<SavedList>().WithMany().HasForeignKey(x => x.Owner).OnDelete(DeleteBehavior.Cascade);
        var department = model.Entity<Department>();
        department.ToTable("departments");
        department.HasKey(d => d.Id);
        department.HasIndex(d => new { d.InstitutionId, d.NormalizedName }).IsUnique();
        department.Property(d => d.Name).HasMaxLength(200);
        department.Property(d => d.NormalizedName).HasMaxLength(200);
        var programme = model.Entity<Programme>();
        programme.ToTable("programmes", t => t.HasCheckConstraint("ck_programme_revisions",
            """ "Head" > 0 AND ("Published" IS NULL OR "Published" BETWEEN 1 AND "Head") """));
        programme.HasKey(p => p.Id);
        programme.HasOne(p => p.Department).WithMany().HasForeignKey(p => p.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        programme.Property(p => p.Head).IsConcurrencyToken();
        var revision = model.Entity<Revision>();
        revision.ToTable("revisions");
        revision.HasKey(r => new { r.ProgrammeId, r.Number });
        revision.HasOne<Programme>().WithMany().HasForeignKey(r => r.ProgrammeId).OnDelete(DeleteBehavior.Restrict);
        revision.Property(r => r.Title).HasMaxLength(200);
        revision.Property(r => r.Payload).HasColumnType("jsonb");
        var scale = model.Entity<ScaleRow>();
        scale.ToTable("grade_templates", t => t.HasCheckConstraint("ck_grade_version", "\"Revision\" > 0"));
        scale.HasKey(x => new { x.Id, x.Revision });
        scale.HasIndex(x => x.Name);
        scale.Property(x => x.Name).HasMaxLength(120);
        scale.Property(x => x.Payload).HasColumnType("jsonb");
        var transcript = model.Entity<PrivateTranscript>();
        transcript.ToTable("private_transcripts");
        transcript.HasKey(x => x.Owner);
        transcript.Property(x => x.Owner).ValueGeneratedNever();
        transcript.Property(x => x.Version).IsConcurrencyToken();
        var profile = model.Entity<SavedApplicantProfile>();
        profile.ToTable("eligibility_profiles");
        profile.HasKey(p => p.Owner);
        profile.Property(p => p.Owner).ValueGeneratedNever();
        profile.Property(p => p.Version).IsConcurrencyToken();
        profile.Property(p => p.Payload).HasMaxLength(4096);
    }
}

public sealed class AdmissionsDesignFactory : IDesignTimeDbContextFactory<AdmissionsDb>
{
    public AdmissionsDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AdmissionsDb>();
        AdmissionsDb.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=logicmaple_design;Username=design");
        return new AdmissionsDb(options.Options);
    }
}
