using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Learning.Infrastructure;

internal sealed record EditionRow(Guid Id, int Revision, Guid Instructor, string Title, string State,
    string Content, Guid Actor, DateTimeOffset Written, DateTimeOffset? Release, string Feedback);
internal sealed record TeacherRow(Guid Id, string Name, string Bio, bool Active, int Revision, Guid Actor);
internal sealed record Wish(Guid Member, Guid Product);

internal sealed record Enrollment(Guid Member, Guid Product, int Edition, int Revision, string Work,
    int Completed, int Total, DateTimeOffset Updated, DateTimeOffset? Due, string Zone, Guid Reminder);

public sealed class LearningDb(DbContextOptions<LearningDb> options) : DbContext(options)
{
    public static void Configure(DbContextOptionsBuilder options, string connection) =>
        options.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "learning"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("learning");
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
