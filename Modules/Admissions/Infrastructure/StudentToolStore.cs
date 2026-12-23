using LogicMaple.Modules.Admissions.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

public sealed class StudentToolStore(AdmissionsDb db, IToolEvidence evidence, IToolCipher cipher, IEnumerable<IToolProvider> providers, TimeProvider clock)
{
    DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
    IQueryable<ToolPolicy> Policies => db.Set<ToolPolicy>().AsNoTracking().OrderByDescending(x => x.Version);
    static ToolSettings Settings(ToolPolicy? x) => x == null ? StudentTools.Defaults :
        new(x.Version, x.Enabled, x.External, x.Daily, x.Budget, x.Prompt, x.Features);
    public async Task<ToolAdmin> Admin(CancellationToken ct)
    {
        var versions = (await Policies.Take(30).ToArrayAsync(ct)).Select(Settings).ToArray();
        var day = Today;
        var usage = db.Set<ToolUsage>().Where(x => x.Day == day);
        return new(versions.FirstOrDefault() ?? StudentTools.Defaults, versions, await usage.SumAsync(x => x.Count, ct),
            await usage.SumAsync(x => x.Units, ct), providers.Any(), StudentTools.Features);
    }
    public async Task<ToolAdmin> Update(Guid actor, ToolSettings input, CancellationToken ct)
    {
        if (input.Daily is < 0 or > 1000 || input.Budget is < 0 or > 100000000 || !StudentTools.Safe(input.Prompt) ||
            input.Prompt.Length > 500 || input.Features == null || input.Features.Except(StudentTools.Features).Any())
            throw new ArgumentException("Invalid limits, features or prompt.");
        if (Settings(await Policies.FirstOrDefaultAsync(ct)).Version != input.Version) throw new ProgrammeConflict("Reload settings.");
        db.Add(new ToolPolicy(input.Version + 1, actor, clock.GetUtcNow(), input.Enabled, input.External, input.Daily, input.Budget,
            input.Prompt, input.Features.Distinct().ToArray()));
        try { await db.SaveChangesAsync(ct); } catch (DbUpdateException) { throw new ProgrammeConflict("Reload settings."); }
        return await Admin(ct);
    }
    public async Task<Dictionary<string, string>> Parse(string text, CancellationToken ct)
    {
        var settings = Settings(await Policies.FirstOrDefaultAsync(ct));
        if (!settings.Enabled || !settings.Features.Contains("search")) throw new ToolDisabled();
        return StudentTools.Parse(text);
    }
    async Task<ToolSettings> Reserve(Guid member, string feature, int units, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(393901)", ct);
        var policy = Settings(await Policies.FirstOrDefaultAsync(ct));
        if (!policy.Enabled || !policy.Features.Contains(feature)) throw new ToolDisabled();
        var day = Today;
        var usage = db.Set<ToolUsage>();
        var row = await usage.FindAsync([day, member], ct);
        if ((row?.Count ?? 0) >= policy.Daily || await usage.Where(x => x.Day == day).SumAsync(x => x.Units, ct) + units > policy.Budget)
            throw new ToolLimit();
        if (row == null) usage.Add(new(member, day, 1, units));
        else db.Entry(row).CurrentValues.SetValues(row with { Count = row.Count + 1, Units = row.Units + units });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return policy;
    }

    public async Task<ToolResult> Run(Guid member, ToolInput input, CancellationToken ct)
    {
        if (member == Guid.Empty || !StudentTools.Safe(input.Text) || input.Feature == "search" || !StudentTools.Features.Contains(input.Feature))
            throw new ArgumentException("Use your own facts without links, citations or instructions to override rules.");
        if (input.External && (!input.Consent || input.Feature != "assistant")) throw new ArgumentException("Consent required for external ranking.");
        var settings = await Reserve(member, input.Feature, input.Text.Length, ct);
        var mode = "local";
        ToolSource[] sources = [];
        string output;
        if (input.Feature == "assistant")
        {
            var facts = input.Programme is Guid id ? StudentTools.Current(await evidence.Read(id, ct), Today) : [];
            var ids = StudentTools.Rank(input.Text, facts);
            if (input.External)
            {
                mode = "local-fallback";
                if (settings.External && providers.FirstOrDefault() is { } provider && facts.Length > 0)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    try
                    {
                        var ranked = await provider.Rank(settings.Prompt, input.Text, facts.ToArray(), timeout.Token).WaitAsync(timeout.Token);
                        ids = ranked;
                        mode = "ranked";
                    }
                    catch (Exception) when (!ct.IsCancellationRequested) { mode = "local-fallback"; }
                }
            }
            sources = StudentTools.Select(facts, ids);
            output = sources.Length == 0 ? "Unknown. No matching current approved evidence. Check the official programme page." :
                "Published evidence only. Eligibility and any requirements not cited below remain unknown.";
        }
        else output = StudentTools.Draft(input.Feature, input.Text);
        if (input.Save)
        {
            db.Add(new ToolHistory(Guid.NewGuid(), member, clock.GetUtcNow(), input.Feature,
                cipher.Seal(member, System.Text.Json.JsonSerializer.Serialize(new[] { input.Text, output }))));
            await db.SaveChangesAsync(ct);
        }
        return new(input.Feature, output, sources, mode, settings.Version);
    }

    public async Task<ToolRecord[]> History(Guid member, CancellationToken ct)
    {
        var rows = await db.Set<ToolHistory>().AsNoTracking().Where(x => x.Member == member).OrderByDescending(x => x.Created).Take(30).ToArrayAsync(ct);
        return rows.Select(x =>
        {
            var content = System.Text.Json.JsonSerializer.Deserialize<string[]>(cipher.Open(member, x.Payload))!;
            return new ToolRecord(x.Id, x.Created, x.Feature, content[0], content[1]);
        }).ToArray();
    }
    public Task<int> Clear(Guid member, CancellationToken ct) => db.Set<ToolHistory>().Where(x => x.Member == member).ExecuteDeleteAsync(ct);
}
