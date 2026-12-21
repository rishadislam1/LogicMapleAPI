using System.Text.Json;
using LogicMaple.Modules.Admissions.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

public sealed class ProgrammeCatalogue(AdmissionsDb db, IInstitutions institutions, TimeProvider clock)
{
    private sealed record Snapshot(ProgrammeDraft Draft, RoundDate[] Dates);
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<DepartmentView[]> Departments(Guid institution, CancellationToken ct) =>
        await db.Set<Department>().AsNoTracking().Where(d => d.InstitutionId == institution)
            .OrderBy(d => d.Name).ThenBy(d => d.Id).Take(201)
            .Select(d => new DepartmentView(d.Id, d.InstitutionId, d.Name)).ToArrayAsync(ct);

    public async Task<DepartmentView> AddDepartment(DepartmentInput input, CancellationToken ct)
    {
        if ((await institutions.Verified([input.InstitutionId], ct)).Length == 0)
            throw new InvalidProgramme("Select a verified institution.");
        var name = ProgrammeValidation.Text(input.Name);
        if (await db.Set<Department>().CountAsync(d => d.InstitutionId == input.InstitutionId, ct) >= 200)
            throw new ProgrammeConflict("This institution has reached the department limit.");
        var row = new Department(Guid.NewGuid(), input.InstitutionId, name, name.ToUpperInvariant());
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return View(row);
    }

    private static DepartmentView View(Department row) => new(row.Id, row.InstitutionId, row.Name);
    private static ProgrammeRow View(Programme row, Revision version, InstitutionLabel? institution) =>
        new(row.Id, version.Title, version.Year, version.Number, row.Published, View(row.Department), institution, row.Archived);

    public async Task<ProgrammePage> List(bool admin, Guid? institution, string? q, Guid? after, CancellationToken ct)
    {
        if (q?.Length > 120) throw new InvalidProgramme("Use a search term of at most 120 characters.");
        var programmes = db.Set<Programme>().AsNoTracking();
        if (!admin) programmes = programmes.Where(p => !p.Archived && p.Published != null);
        if (institution is { } id) programmes = programmes.Where(p => p.Department.InstitutionId == id);
        if (after is { } cursor) programmes = programmes.Where(p => p.Id.CompareTo(cursor) > 0);

        var rows = from p in programmes.Include(p => p.Department)
                   join r in db.Set<Revision>().AsNoTracking() on new { p.Id, Revision = admin ? p.Head : p.Published }
                       equals new { Id = r.ProgrammeId, Revision = (int?)r.Number }
                   select new { P = p, R = r };
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            rows = rows.Where(x => x.R.Title.ToLower().Contains(term) || x.P.Department.NormalizedName.ToLower().Contains(term));
        }
        var batch = await rows.OrderBy(x => x.P.Id).Take(26).ToArrayAsync(ct);
        var page = batch.Take(25).ToArray();
        var labels = (await institutions.Verified(page.Select(x => x.P.Department.InstitutionId).Distinct().ToArray(), ct))
            .ToDictionary(i => i.Id);
        return new(page.Where(x => admin || labels.ContainsKey(x.P.Department.InstitutionId)).Select(x =>
            View(x.P, x.R, labels.GetValueOrDefault(x.P.Department.InstitutionId))).ToArray(),
            batch.Length > 25 ? page[^1].P.Id : null);
    }

    public async Task<ProgrammeView?> Detail(Guid id, bool admin, int? revision, CancellationToken ct)
    {
        var row = await db.Set<Programme>().AsNoTracking().Include(p => p.Department).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (row == null || !admin && row.Archived) return null;
        var number = admin ? revision ?? row.Head : row.Published;
        if (number == null) return null;
        var label = (await institutions.Verified([row.Department.InstitutionId], ct)).SingleOrDefault();
        if (!admin && label == null) return null;
        var version = await db.Set<Revision>().AsNoTracking().SingleOrDefaultAsync(r => r.ProgrammeId == id && r.Number == number, ct);
        if (version == null) return null;
        var snapshot = Decode(version);
        return new(View(row, version, label), snapshot.Draft, snapshot.Dates);
    }

    public async Task<int[]> History(Guid id, int? before, CancellationToken ct) =>
        await db.Set<Revision>().AsNoTracking().Where(r => r.ProgrammeId == id && (before == null || r.Number < before))
            .OrderByDescending(r => r.Number).Select(r => r.Number).Take(25).ToArrayAsync(ct);

    public async Task<EligibilityPublication[]> EligibilityHistory(Guid id, int? before, CancellationToken ct) =>
        await (from row in db.Set<Programme>().AsNoTracking()
               join revision in db.Set<Revision>().AsNoTracking() on row.Id equals revision.ProgrammeId
               where row.Id == id && (before == null || revision.Number < before)
               orderby revision.Number descending
               select new EligibilityPublication(revision.Number, revision.Action, revision.Written,
                   !row.Archived && row.Published == revision.Number)).Take(25).ToArrayAsync(ct);

    public async Task<EligibilityPage> Assess(AssessmentRequest input, CancellationToken ct)
    {
        EligibilityRules.Validate(input.Applicant, input.Age);
        if (input.Programme == Guid.Empty || input.After == Guid.Empty || input.Programme != null && input.After != null ||
            input.Programme == null && input.Age != null)
            throw new InvalidProgramme("Select a programme before supplying an age or use the catalogue cursor.");
        if (input.Programme is { } id)
        {
            var single = await Detail(id, false, null, ct);
            return new(single == null ? [] : [EligibilityRules.Evaluate(single, input.Applicant, input.Age)], null);
        }

        const int size = 20;
        var rows = from p in db.Set<Programme>().AsNoTracking().Include(p => p.Department)
                   join r in db.Set<Revision>().AsNoTracking() on new { p.Id, Number = p.Published }
                       equals new { Id = r.ProgrammeId, Number = (int?)r.Number }
                   where !p.Archived && (input.After == null || p.Id.CompareTo(input.After.Value) > 0)
                   select new { Programme = p, Revision = r };
        if (input.Applicant.TargetLevel is { } level)
        {
            var filter = JsonSerializer.Serialize(new { draft = new { level } }, Json);
            rows = rows.Where(x => EF.Functions.JsonContains(x.Revision.Payload, filter));
        }
        var batch = await rows.OrderBy(x => x.Programme.Id).Take(size + 1).ToArrayAsync(ct);
        var candidates = batch.Take(size).ToArray();
        var labels = (await institutions.Verified(candidates.Select(x => x.Programme.Department.InstitutionId).Distinct().ToArray(), ct))
            .ToDictionary(x => x.Id);
        var matches = candidates.Where(x => labels.ContainsKey(x.Programme.Department.InstitutionId)).Select(x =>
        {
            var snapshot = Decode(x.Revision);
            return EligibilityRules.Evaluate(new(View(x.Programme, x.Revision, labels[x.Programme.Department.InstitutionId]),
                snapshot.Draft, snapshot.Dates), input.Applicant, null);
        }).OrderBy(x => x.Status switch { "matched" => 0, "needs-review" => 1, _ => 2 })
            .ThenByDescending(x => x.PreferredMatched).ThenBy(x => x.Programme).ToArray();
        return new(matches, batch.Length > size ? candidates[^1].Programme.Id : null);
    }

    public async Task<PublishedProgrammeScope[]> PublishedScopes(Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var scopes = await (from programme in db.Set<Programme>().AsNoTracking()
                            where ids.Contains(programme.Id) && !programme.Archived && programme.Published != null
                            join revision in db.Set<Revision>().AsNoTracking()
                                on new { programme.Id, Number = programme.Published }
                                equals new { Id = revision.ProgrammeId, Number = (int?)revision.Number }
                            select new PublishedProgrammeScope(programme.Id, programme.Department.InstitutionId,
                                revision.Year, revision.Number)).ToArrayAsync(ct);
        var verified = (await institutions.Verified(scopes.Select(p => p.InstitutionId).Distinct().ToArray(), ct))
            .Select(i => i.Id).ToHashSet();
        return scopes.Where(p => verified.Contains(p.InstitutionId)).ToArray();
    }

    public async Task<ProgrammeView?> Save(Guid? id, ProgrammeWrite input, bool publisher, Guid? actor, CancellationToken ct)
    {
        if (input.Action is not ("draft" or "publish" or "archive")) throw new InvalidProgramme("Unknown programme action.");
        if (input.Action != "draft" && !publisher) return null;
        if (id == null && input.Action == "archive") throw new InvalidProgramme("Save a programme before archiving it.");
        var row = id is { } current
            ? await db.Set<Programme>().Include(p => p.Department).SingleOrDefaultAsync(p => p.Id == current, ct)
                ?? throw new KeyNotFoundException()
            : null;
        if ((row?.Head ?? 0) != input.ExpectedRevision) throw new ProgrammeConflict("Reload the latest revision before saving.");
        if (row != null && row.DepartmentId != input.DepartmentId) throw new InvalidProgramme("The department is fixed for this programme.");
        var department = row?.Department ?? await db.Set<Department>().SingleOrDefaultAsync(d => d.Id == input.DepartmentId, ct)
            ?? throw new InvalidProgramme("Select a registered department.");
        var label = (await institutions.Verified([department.InstitutionId], ct)).SingleOrDefault();
        if (input.Action != "archive" && label == null) throw new InvalidProgramme("The institution must be verified.");
        var revision = input.ExpectedRevision + 1;
        var newId = row?.Id ?? Guid.NewGuid();
        Snapshot snapshot;
        if (input.Action == "archive")
        {
            var latest = await db.Set<Revision>().SingleAsync(r => r.ProgrammeId == newId && r.Number == row!.Head, ct);
            snapshot = Decode(latest);
        }
        else snapshot = new(input.Draft, Dates(newId, department, revision, input.Draft));
        if (row == null)
        {
            row = new() { Id = newId, DepartmentId = department.Id, Department = department };
            db.Add(row);
        }
        row.Head = revision;
        if (input.Action == "publish") { row.Published = revision; row.Archived = false; }
        if (input.Action == "archive") row.Archived = true;
        var record = new Revision(row.Id, revision, snapshot.Draft.Title.Trim(), snapshot.Draft.AcademicYearStart,
            JsonSerializer.Serialize(snapshot, Json), input.Action, actor, clock.GetUtcNow());
        db.Add(record);
        await db.SaveChangesAsync(ct);
        return new(View(row, record, label), snapshot.Draft, snapshot.Dates);
    }

    private static Snapshot Decode(Revision version) =>
        JsonSerializer.Deserialize<Snapshot>(version.Payload, Json) ?? throw new InvalidOperationException("Missing programme revision.");

    private RoundDate[] Dates(Guid id, Department department, int revision, ProgrammeDraft draft) =>
        ProgrammeValidation.Build(id, View(department), revision, draft, Today).Intakes.SelectMany(i => i.Rounds)
            .Select(r => new RoundDate(r.Id, r.Deadline.CutoffUtc)).ToArray();
}
