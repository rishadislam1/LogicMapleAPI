using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Learning.Infrastructure;

internal sealed record EditionRow(Guid Id, int Revision, Guid Instructor, string Title, string State,
    string Content, Guid Actor, DateTimeOffset Written, DateTimeOffset? Release, string Feedback);
internal sealed record TeacherRow(Guid Id, string Name, string Bio, bool Active, int Revision, Guid Actor);
internal sealed record Wish(Guid Member, Guid Product);

internal sealed record Enrollment(Guid Member, Guid Product, int Edition, int Revision, string Work,
    int Completed, int Total, DateTimeOffset Updated, DateTimeOffset? Due, string Zone, Guid Reminder);

internal sealed record ExamRow(Guid Lesson, Guid Product, int Edition, string Bank, Guid Author);
internal sealed record Sitting(Guid Member, Guid Lesson, Guid Product, int Edition, int Number, int Revision,
    DateTimeOffset Until, string Pool, string Responses, string Assignment, int? Score, bool Passed, string Feedback, Guid? Reviewer);
internal sealed record Award(Guid Member, Guid Product, int Edition, Guid Token, DateTimeOffset Issued, Guid Issuer,
    bool Shared, Guid? RevokedBy, int Revision);

public sealed class LearningDb(DbContextOptions<LearningDb> options) : DbContext(options)
{
    public static void Configure(DbContextOptionsBuilder options, string connection) =>
        options.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "learning"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("learning");
        var banks = model.Entity<ExamRow>();
        banks.ToTable("assessments").HasKey(x => new { x.Product, x.Edition, x.Lesson });
        banks.Property(x => x.Bank).HasColumnType("jsonb");
        var attempts = model.Entity<Sitting>();
        attempts.ToTable("attempts", t => t.HasCheckConstraint("valid_score", "\"Score\" BETWEEN 0 AND 100 AND \"Number\" > 0"));
        attempts.HasKey(x => new { x.Product, x.Edition, x.Lesson, x.Member, x.Number });
        attempts.HasOne<ExamRow>().WithMany().HasForeignKey(x => new { x.Product, x.Edition, x.Lesson });
        attempts.Property(x => x.Revision).IsConcurrencyToken();
        attempts.HasIndex(x => new { x.Member, x.Product, x.Edition });
        var awards = model.Entity<Award>();
        awards.ToTable("certificates").HasKey(x => new { x.Member, x.Product, x.Edition });
        awards.HasIndex(x => x.Token).IsUnique();
        awards.Property(x => x.Revision).IsConcurrencyToken();
        awards.HasOne<EditionRow>().WithMany().HasForeignKey(x => new { x.Product, x.Edition }).OnDelete(DeleteBehavior.Restrict);
        var studies = model.Entity<Enrollment>();
        studies.ToTable("enrolments", t => t.HasCheckConstraint("progress_bounds",
            "\"Revision\" > 0 AND \"Total\" > 0 AND \"Completed\" BETWEEN 0 AND \"Total\""));
        studies.HasKey(x => new { x.Member, x.Product });
        studies.HasOne<EditionRow>().WithMany().HasForeignKey(x => new { x.Product, x.Edition }).OnDelete(DeleteBehavior.Restrict);
        studies.Property(x => x.Revision).IsConcurrencyToken();
        studies.Property(x => x.Work).HasColumnType("jsonb");
        studies.HasIndex(x => x.Due);
        var editions = model.Entity<EditionRow>();
        editions.ToTable("editions", t =>
        {
            t.HasCheckConstraint("edition_revision", "\"Revision\" > 0");
            t.HasCheckConstraint("edition_state", "\"State\" IN ('draft','review','returned','approved','archived')");
        });
        editions.HasKey(e => new { e.Id, e.Revision });
        editions.HasIndex(e => new { e.Instructor, e.Id });
        editions.HasIndex(e => new { e.State, e.Release });
        editions.Property(e => e.Content).HasColumnType("jsonb");
        var teachers = model.Entity<TeacherRow>();
        teachers.ToTable("instructors");
        teachers.HasKey(t => t.Id);
        teachers.Property(t => t.Revision).IsConcurrencyToken();
        model.Entity<Wish>().ToTable("wishlist").HasKey(w => new { w.Member, w.Product });
    }
}

public sealed class LearningFactory : IDesignTimeDbContextFactory<LearningDb>
{
    public LearningDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<LearningDb>();
        LearningDb.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=logicmaple_design;Username=design");
        return new(options.Options);
    }
}
