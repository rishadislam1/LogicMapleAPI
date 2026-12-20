using LogicMaple.Modules.Directory.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Directory.Infrastructure;

public sealed class DirectoryDb(DbContextOptions<DirectoryDb> options) : DbContext(options)
{
    public DbSet<Country> Countries => Set<Country>();
    public DbSet<CountryChanged> Changes => Set<CountryChanged>();

    public static void Configure(DbContextOptionsBuilder builder, string connection) =>
        builder.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "directory"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("directory");
        CatalogueStore.Configure(model);
        var country = model.Entity<Country>();
        country.ToTable("countries", table =>
        {
            table.HasCheckConstraint("ck_code", "\"Code\" ~ '^[A-Z]{2}$'");
            table.HasCheckConstraint("ck_names", "btrim(\"English\") <> '' AND btrim(\"Bangla\") <> ''");
            table.HasCheckConstraint("ck_revision", "\"Revision\" > 0");
            table.HasCheckConstraint("ck_state", "\"State\" IN ('Draft','Published','Archived')");
        });
        country.HasKey(c => c.Id);
        country.Property(c => c.Id).HasConversion(id => id.Value, value => new CountryId(value)).ValueGeneratedNever();
        country.Property(c => c.Code).HasMaxLength(2).UseCollation("C");
        country.HasIndex(c => c.Code).IsUnique().HasDatabaseName("ux_country_code");
        country.HasIndex(c => new { c.State, c.Code });
        country.Property(c => c.English).HasMaxLength(150);
        country.Property(c => c.Bangla).HasMaxLength(150);
        country.Property(c => c.State).HasConversion<string>().HasMaxLength(16);
        country.Property(c => c.Revision).IsConcurrencyToken();
        country.Ignore(c => c.Changes);

        var change = model.Entity<CountryChanged>();
        change.ToTable("country_changes");
        change.HasKey(e => new { e.CountryId, e.Revision });
        change.Property(e => e.CountryId).HasConversion(id => id.Value, value => new CountryId(value));
        change.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
        change.HasOne<Country>().WithMany().HasForeignKey(e => e.CountryId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class DirectoryDesignFactory : IDesignTimeDbContextFactory<DirectoryDb>
{
    public DirectoryDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<DirectoryDb>();
        DirectoryDb.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=logicmaple_design;Username=design");
        return new DirectoryDb(options.Options);
    }
}
