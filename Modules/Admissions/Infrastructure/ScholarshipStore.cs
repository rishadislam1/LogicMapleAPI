using System.Text.Json;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

internal sealed record AwardRow(Guid Id, int Revision, string Title, string Provider, string Action, string Payload,
    Guid Actor, DateTimeOffset Written);

public sealed class ScholarshipStore(AdmissionsDb db, ProgrammeCatalogue programmes)
{
    private static AwardView Read(AwardRow row) => new(row.Id, row.Revision, row.Action,
        JsonSerializer.Deserialize<AwardDetails>(row.Payload)!);

    private IQueryable<AwardRow> Current(bool staff)
    {
        var rows = db.Set<AwardRow>().AsNoTracking().Where(r => staff || r.Action != "draft");
        return rows.Where(r => (staff || r.Action == "publish") && !rows.Any(x => x.Id == r.Id && x.Revision > r.Revision));
    }

    public async Task<AwardPage> Browse(string? q, string? provider, int page, bool staff, CancellationToken ct)
    {
        if (q?.Length > 200 || provider?.Length > 1024 || page is < 0 or > 10000)
            throw new InvalidProgramme("Invalid catalogue filters.");
        var rows = Current(staff);
        if (!string.IsNullOrWhiteSpace(q)) rows = rows.Where(r => r.Title.ToLower().Contains(q.Trim().ToLower()));
        if (!string.IsNullOrWhiteSpace(provider)) rows = rows.Where(r => r.Provider == provider);
        var count = await rows.CountAsync(ct);
        var items = await rows.OrderBy(x => x.Title).ThenBy(x => x.Id).Skip(page * 12).Take(12).ToArrayAsync(ct);
        return new(items.Select(Read).ToArray(), count, page);
    }

    public async Task<AwardView?> Find(Guid id, CancellationToken ct)
    {
        var row = await Current(false).SingleOrDefaultAsync(x => x.Id == id, ct);
        return row == null ? null : Read(row);
    }

    public async Task<FundingResults> Match(FundingRequest input, CancellationToken ct)
    {
        AwardValidation.Check(input.Answers);
        var page = await Browse(input.Query, input.Provider, input.Page, false, ct);
        var now = DateTimeOffset.UtcNow;
        return new(page.Items.Select(a => new FundingResult(a, FundingRules.Match(a.Details, input.Answers, now))).ToArray(), page.Total);
    }

    public async Task<AwardView> Write(AwardWrite input, Guid actor, CancellationToken ct)
    {
        if (input.Action is not ("draft" or "publish" or "archive"))
            throw new InvalidProgramme("Unknown award action.");
        var latest = await Current(true).SingleOrDefaultAsync(r => r.Id == input.Id, ct);
        if ((latest?.Revision ?? 0) != input.Revision || input.Id != null && latest == null)
            throw new ProgrammeConflict("Reload the award.");
        if (input.Action == "archive" && latest == null) throw new InvalidProgramme("Select an existing award.");
        var details = input.Action == "archive" ? Read(latest!).Details : input.Details;
        if (input.Action != "archive")
        {
            AwardValidation.Check(details);
            var scopes = await programmes.PublishedScopes(details.Programmes, ct);
            if (scopes.Length != details.Programmes.Length || scopes.Any(p => p.Cycle != details.Cycle))
                throw new InvalidProgramme("Choose published programmes for this cycle.");
        }
        var row = new AwardRow(input.Id ?? Guid.NewGuid(), input.Revision + 1, details.Title.Trim(),
            new Uri(details.Provider.Website).AbsoluteUri, input.Action, JsonSerializer.Serialize(details), actor, DateTimeOffset.UtcNow);
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return Read(row);
    }
}
