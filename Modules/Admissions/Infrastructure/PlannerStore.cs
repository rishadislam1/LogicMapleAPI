using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

internal sealed record PlanRow(Guid Owner, Guid Id, int Version, string Payload);

public sealed class PlannerStore(AdmissionsDb db, ProgrammeCatalogue programmes, IPlanPrivacy privacy)
{
    public async Task<PlanView[]> List(Guid owner, CancellationToken ct)
    {
        var rows = await db.Set<PlanRow>().AsNoTracking().Where(x => x.Owner == owner).ToListAsync(ct);
        var files = (await privacy.Available(owner, ct)).Select(x => x.Id).ToHashSet();
        return rows.Select(row =>
        {
            var plan = privacy.Read(owner, row.Payload);
            var missing = plan.Details.Steps.Where(s => s.Document.HasValue && !files.Contains(s.Document.Value))
                .Select(s => s.Document!.Value).Distinct().ToArray();
            return new PlanView(row.Id, row.Version, plan, missing);
        }).OrderBy(p => p.Plan.Details.Deadline ?? DateOnly.MaxValue).ThenBy(p => p.Id).ToArray();
    }

    public async Task<Guid> Save(Guid owner, PlanWrite input, CancellationToken ct)
    {
        var row = input.Id is Guid id ? await db.Set<PlanRow>().FindAsync([owner, id], ct)
            ?? throw new KeyNotFoundException() : null;
        if ((row?.Version ?? 0) != input.Version) throw new DbUpdateConcurrencyException();
        var previous = row == null ? null : privacy.Read(owner, row.Payload);
        var details = input.Details;
        ArgumentNullException.ThrowIfNull(details);
        if (details.Programme is Guid programme)
        {
            if (previous == null)
            {
                var result = await programmes.Detail(programme, false, null, ct) ?? throw new KeyNotFoundException();
                var intake = result.Draft.Intakes.FirstOrDefault(i => i.Successor == null && i.Rounds.Any(r => r.Id == details.Round && !r.Closed))
                    ?? throw new ArgumentException("Select a current intake and round.");
                var round = intake.Rounds.Single(r => r.Id == details.Round);
                details = details with { Target = result.Draft.Title, Intake = intake.Name + " · " + round.Name, Apply = round.Portal };
            }
            else
                details = details with { Target = previous.Details.Target, Intake = previous.Details.Intake, Apply = previous.Details.Apply };
        }
        var plan = PersonalPlan.Revise(previous, details, DateTimeOffset.UtcNow);
        if (details.Steps.Any(s => s.Document.HasValue))
        {
            var available = (await privacy.Available(owner, ct)).Select(f => f.Id).ToHashSet();
            if (details.Steps.Any(s => s.Document.HasValue && !available.Contains(s.Document.Value)))
                throw new ArgumentException("Unlink unavailable files before saving.");
        }
        var next = new PlanRow(owner, row?.Id ?? Guid.NewGuid(), input.Version + 1, privacy.Protect(owner, plan));
        if (row == null) db.Add(next);
        else db.Entry(row).CurrentValues.SetValues(next);
        await db.SaveChangesAsync(ct);
        return next.Id;
    }

    public async Task Delete(Guid owner, Guid id, int version, CancellationToken ct)
    {
        var row = await db.Set<PlanRow>().FindAsync([owner, id], ct) ?? throw new KeyNotFoundException();
        if (row.Version != version) throw new DbUpdateConcurrencyException();
        db.Remove(row);
        await db.SaveChangesAsync(ct);
    }
}
