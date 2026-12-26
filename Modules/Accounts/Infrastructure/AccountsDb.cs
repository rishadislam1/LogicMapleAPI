using LogicMaple.Modules.Accounts.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Accounts.Infrastructure;

public sealed class Member : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = "";
    public bool Analytics { get; set; }
    public bool Ai { get; set; }
    public DateTimeOffset? LastOtp { get; set; }
}

public sealed record Session(Guid Id, Guid MemberId, DateTimeOffset Started, DateTimeOffset Expires, bool Mfa);
public sealed record Grant(Guid MemberId, ScopeKind Kind, Guid ResourceId, string Role);
public sealed record Invitation(Guid Id, Guid MemberId, Guid Issuer, string Role, DateTimeOffset Expires);
public sealed record Change(Guid Id, Guid Actor, Guid Target, string Action, string Before, string After, DateTimeOffset At);
public sealed class Option
{
    public required string Key { get; init; }
    public required string Value { get; set; }
}
public sealed record Audit(Guid Id, Guid MemberId, string Action, DateTimeOffset At);
/// <summary>A search that found nothing, counted per day. No member is stored.</summary>
public sealed class SearchGap
{
    public DateOnly Day { get; init; }
    public string Query { get; init; } = "";
    public int Count { get; set; }
}
public sealed class DataRequest
{
    public Guid Id { get; init; }
    public Guid Member { get; init; }
    public string Kind { get; init; } = "";
    public string State { get; set; } = "open";
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset? Resolved { get; set; }
    public Guid? Actor { get; set; }
    public string? Note { get; set; }
}
// Transactional outbox for other modules. Published is set by the relay after delivery.
public sealed class AccountEvent
{
    public Guid Id { get; init; }
    public Guid MemberId { get; init; }
    public required string Kind { get; init; }
    public required string Detail { get; init; }
    public Guid? SessionId { get; init; }
    public DateTimeOffset At { get; init; }
    public DateTimeOffset? Published { get; set; }
}

public sealed class AccountsDb(DbContextOptions<AccountsDb> options)
    : IdentityDbContext<Member, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<Change> Changes => Set<Change>();
    public DbSet<Option> Options => Set<Option>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<Grant> Grants => Set<Grant>();
    public DbSet<Audit> AuditTrail => Set<Audit>();
    public DbSet<SearchGap> SearchGaps => Set<SearchGap>();
    public DbSet<DataRequest> DataRequests => Set<DataRequest>();
    public DbSet<AccountEvent> Events => Set<AccountEvent>();

    public static void Configure(DbContextOptionsBuilder options, string connection) =>
        options.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "accounts"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.HasDefaultSchema("accounts");
        model.Entity<Option>().HasKey(o => o.Key);
        model.Entity<Change>().HasIndex(c => c.At);
        model.Entity<Invitation>().HasIndex(i => new { i.MemberId, i.Role }).IsUnique();
        model.Entity<Member>().HasIndex(m => m.NormalizedEmail).IsUnique();
        model.Entity<Member>().Property(m => m.DisplayName).HasMaxLength(80);
        model.Entity<Session>().HasIndex(s => new { s.MemberId, s.Expires });
        model.Entity<Session>().HasOne<Member>().WithMany().HasForeignKey(s => s.MemberId);
        model.Entity<Grant>().HasKey(g => new { g.MemberId, g.Kind, g.ResourceId, g.Role });
        model.Entity<Grant>().HasOne<Member>().WithMany().HasForeignKey(g => g.MemberId);
        model.Entity<Grant>().Property(g => g.Role).HasMaxLength(48);
        var gaps = model.Entity<SearchGap>();
        gaps.ToTable("search_gaps").HasKey(x => new { x.Day, x.Query });
        gaps.Property(x => x.Query).HasMaxLength(60);
        var requests = model.Entity<DataRequest>();
        requests.ToTable("data_requests", t =>
        {
            t.HasCheckConstraint("ck_data_request_kind", "\"Kind\" IN ('export','deletion')");
            t.HasCheckConstraint("ck_data_request_state", "\"State\" IN ('open','completed','declined')");
        });
        requests.Property(x => x.Kind).HasMaxLength(16);
        requests.Property(x => x.State).HasMaxLength(16).IsConcurrencyToken();
        requests.Property(x => x.Note).HasMaxLength(500);
        requests.HasIndex(x => new { x.State, x.Created });
        requests.HasIndex(x => new { x.Member, x.Kind }).IsUnique().HasFilter("\"State\" = 'open'");
        model.Entity<Audit>().HasIndex(a => new { a.MemberId, a.At });
        model.Entity<Audit>().Property(a => a.Action).HasMaxLength(128);
        model.Entity<AccountEvent>().HasIndex(e => e.At).HasFilter("\"Published\" IS NULL");
        model.Entity<AccountEvent>().Property(e => e.Kind).HasMaxLength(32);
        model.Entity<AccountEvent>().Property(e => e.Detail).HasMaxLength(48);
        model.Entity<AccountEvent>().HasOne<Member>().WithMany().HasForeignKey(e => e.MemberId);
        model.Entity<Audit>().HasIndex(a => a.Action).IsUnique().HasFilter("\"Action\" = 'bootstrap-owner'");
    }
}

public sealed class AccountsFactory : IDesignTimeDbContextFactory<AccountsDb>
{
    public AccountsDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AccountsDb>();
        AccountsDb.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=logicmaple_design;Username=design");
        return new AccountsDb(options.Options);
    }
}
