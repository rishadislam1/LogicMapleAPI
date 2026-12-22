using System.Text.Json;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Publishing.Infrastructure;

public sealed class HubStore(PublishingDb db, TimeProvider clock)
{
    async Task<HubRow?> Row(Guid key, CancellationToken ct) =>
        await db.Set<HubRow>().AsNoTracking().SingleOrDefaultAsync(x => x.Key == key, ct);

    async Task Write(Guid key, Guid actor, int expected, object data, CancellationToken ct)
    {
        var row = new HubRow(key, checked(expected + 1), JsonSerializer.Serialize(data), actor, clock.GetUtcNow());
        if (expected == 0) db.Add(row);
        else
        {
            db.Update(row);
            db.Entry(row).Property(x => x.Revision).OriginalValue = expected;
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new RevisionConflict(); }
    }

    async Task<HubEdition> Edition(CancellationToken ct)
    {
        var row = await Row(Guid.Empty, ct);
        return row == null ? new(0, new([], [], [])) : new(row.Revision, JsonSerializer.Deserialize<HubCatalogue>(row.Content)!);
    }

    public async Task<HubCatalogue> Browse(CancellationToken ct) =>
        (await Edition(ct)).Catalogue.Public(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));

    public async Task<HubWorkspace> Workspace(CancellationToken ct) =>
        new(await Edition(ct), await db.Set<HubReportRow>().OrderByDescending(r => r.Created).Take(200)
            .Select(r => new HubReport(r.Video, r.Reason, r.Created)).ToArrayAsync(ct));

    public async Task<HubEdition> Publish(Guid actor, HubEdition edition, CancellationToken ct)
    {
        if (edition.Catalogue == null || edition.Revision is < 0 or int.MaxValue) throw new ArgumentException();
        edition.Catalogue.Validate();
        await Write(Guid.Empty, actor, edition.Revision, edition.Catalogue, ct);
        return edition with { Revision = edition.Revision + 1 };
    }

    public async Task<HubPersonal> Personal(Guid member, CancellationToken ct)
    {
        if (member == Guid.Empty) throw new UnauthorizedAccessException();
        var row = await Row(member, ct);
        return row == null ? new(0, new(false, [], [], [], [])) :
            new(row.Revision, JsonSerializer.Deserialize<HubPreferences>(row.Content)!);
    }

    public async Task<HubPersonal> Change(Guid member, HubAction command, CancellationToken ct)
    {
        var current = await Personal(member, ct);
        if (current.Revision != command.Expected) throw new RevisionConflict();
        var next = current.Preferences.Change(command.Action, command.Target, await Browse(ct));
        if (ReferenceEquals(next, current.Preferences)) return current;
        await Write(member, member, current.Revision, next, ct);
        return new(current.Revision + 1, next);
    }

    public async Task<HubReport> Report(Guid member, ReportVideo input, CancellationToken ct)
    {
        if (input.Reason is not ("broken" or "rights" or "inappropriate")) throw new ArgumentException();
        if (!(await Browse(ct)).Videos.Any(x => x.Id == input.Video)) throw new KeyNotFoundException();
        var report = new HubReportRow(input.Video, member, input.Reason, clock.GetUtcNow());
        db.Add(report);
        await db.SaveChangesAsync(ct);
        return new(report.Video, report.Reason, report.Created);
    }
}
