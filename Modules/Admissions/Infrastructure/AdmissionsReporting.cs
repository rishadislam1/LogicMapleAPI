using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

/// <summary>How long ago each published record was last written.</summary>
public sealed class AdmissionsReporting(AdmissionsDb db, TimeProvider clock)
{
    public async Task<(string Area, string Metric, string Detail, decimal Value)[]> Report(CancellationToken ct)
    {
        var rows = new List<(string, string, string, decimal)>();
        var programmes = await (from p in db.Set<Programme>().AsNoTracking()
                                join r in db.Set<Revision>().AsNoTracking() on new { Id = p.Id, Number = p.Published!.Value } equals new { Id = r.ProgrammeId, r.Number }
                                where p.Published != null && !p.Archived
                                select r.Written).ToArrayAsync(ct);
        var awards = db.Set<AwardRow>().AsNoTracking();
        var scholarships = await awards.Where(x => x.Action == "publish" && x.Revision == awards.Where(y => y.Id == x.Id).Max(y => y.Revision))
            .Select(x => x.Written).ToArrayAsync(ct);
        var guides = db.Set<GuideRow>().AsNoTracking();
        var published = await guides.Where(x => !x.Archived && x.Revision ==
            guides.Where(y => y.Country == x.Country && y.Language == x.Language).Max(y => y.Revision)).Select(x => x.Written).ToArrayAsync(ct);
        var now = clock.GetUtcNow();
        foreach (var (kind, written) in new[] { ("programmes", programmes), ("scholarships", scholarships), ("guides", published) })
        {
            rows.Add(("content", kind, "under 90 days", written.Count(x => now - x < TimeSpan.FromDays(90))));
            rows.Add(("content", kind, "90 to 365 days", written.Count(x => now - x >= TimeSpan.FromDays(90) && now - x < TimeSpan.FromDays(365))));
            rows.Add(("content", kind, "over a year", written.Count(x => now - x >= TimeSpan.FromDays(365))));
        }
        return [.. rows];
    }
}
