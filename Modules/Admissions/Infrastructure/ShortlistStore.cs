using System.Text.Json;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

internal sealed class SavedList
{
    public Guid Owner { get; init; }
    public Guid Version { get; set; }
    public string ProtectedData { get; set; } = "";
}

internal sealed record SharedList(Guid Token, Guid Owner, DateTimeOffset Expires, string Selection);

public interface IShortlistPrivacy
{
    string Protect(Guid owner, Shortlist value);
    Shortlist Read(Guid owner, string payload);
}

public sealed class ShortlistStore(AdmissionsDb db, IShortlistPrivacy privacy)
{
    public async Task<ShortlistState> Load(Guid owner, CancellationToken ct)
    {
        var row = await db.Set<SavedList>().FindAsync([owner], ct);
        return row == null ? new(Shortlist.Empty, null) : new(privacy.Read(owner, row.ProtectedData), row.Version);
    }

    public async Task<ShortlistState> Save(Guid owner, ShortlistState state, CancellationToken ct)
    {
        ShortlistRules.Validate(state.List);
        var row = await db.Set<SavedList>().FindAsync([owner], ct);
        if (row?.Version != state.Version) throw new ProgrammeConflict("Reload before editing.");
        row ??= db.Add(new SavedList { Owner = owner }).Entity;
        row.ProtectedData = privacy.Protect(owner, state.List);
        row.Version = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        return new(state.List, row.Version);
    }

    public async Task<ShortlistState> Merge(Guid owner, MergeChoices input, CancellationToken ct)
    {
        ShortlistRules.Validate(input.Targets, 1, 60);
        var current = await Load(owner, ct);
        return await Save(owner, current with { List = current.List.Merge(input.Targets) }, ct);
    }

    private static SavedTarget[] Targets(SharedList row) => JsonSerializer.Deserialize<SavedTarget[]>(row.Selection)!;

    public async Task<ComparisonLink[]> Links(Guid owner, CancellationToken ct) =>
        (await db.Set<SharedList>().Where(l => l.Owner == owner).OrderByDescending(l => l.Expires).ToArrayAsync(ct))
            .Select(l => new ComparisonLink(l.Token, l.Expires, Targets(l))).ToArray();

    public async Task<ComparisonLink> Share(Guid owner, ShareSelection input, CancellationToken ct)
    {
        ShortlistRules.Validate(input.Targets, 2, 6);
        var saved = await Load(owner, ct);
        if (input.Days is < 1 or > 30 || input.Targets.Except(saved.List.Choices.Select(c => c.Target)).Any())
            throw new InvalidProgramme("Choose saved items and a lifetime of 1 to 30 days.");
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var links = db.Set<SharedList>().Where(l => l.Owner == owner);
        var now = DateTimeOffset.UtcNow;
        await links.Where(l => l.Expires <= now).ExecuteDeleteAsync(ct);
        if (await links.CountAsync(ct) >= 20) throw new InvalidProgramme("Revoke an existing link first.");
        var row = new SharedList(Guid.NewGuid(), owner, now.AddDays(input.Days), JsonSerializer.Serialize(input.Targets));
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(row.Token, row.Expires, input.Targets);
    }

    public async Task<PublicComparison?> Resolve(Guid token, CancellationToken ct)
    {
        var row = await db.Set<SharedList>().SingleOrDefaultAsync(l => l.Token == token && l.Expires > DateTimeOffset.UtcNow, ct);
        return row == null ? null : new(Targets(row), row.Expires);
    }

    public Task<int> Revoke(Guid owner, Guid token, CancellationToken ct) =>
        db.Set<SharedList>().Where(l => l.Owner == owner && l.Token == token).ExecuteDeleteAsync(ct);
}
