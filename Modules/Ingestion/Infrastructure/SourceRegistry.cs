using System.Security.Claims;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed class SourceRegistry(IngestionDb db, TimeProvider clock, ISourceCatalogue catalogue) : ISourceRegistry
{
    private const int PageSize = 25;
    private DateTimeOffset Now => clock.GetUtcNow();
    private DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);
    private static Guid Actor(ClaimsPrincipal user) => Guid.Parse(user.FindFirst(ClaimTypes.NameIdentifier)!.Value);

    private SourceRow Row(Source s) => new(s.Id, s.Code, s.Name, s.Publisher, s.Destination, s.InstitutionId,
        s.State(Today), s.LatestRevision, s.ApprovedRevision, s.ReviewBy, s.NextRun, s.Version);

    public async Task<SourcePage?> ListAsync(ClaimsPrincipal user, string? state, string? query, int page, CancellationToken ct)
    {
        if (!SourceAccess.CanRead(user) || page is < 0 or > 100000 || query?.Length > 100) return null;
        var today = Today;
        var sources = db.Sources.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim().ToLowerInvariant();
            sources = sources.Where(s => s.Code.Contains(term) || s.Name.ToLower().Contains(term) || s.Destination.ToLower() == term);
        }
        sources = state switch
        {
            null or "" => sources,
            "revoked" => sources.Where(s => s.Permission == Permission.Revoked && s.LatestRevision == s.RevokedThrough),
            "paused" => sources.Where(s => s.Paused && !(s.Permission == Permission.Revoked && s.LatestRevision == s.RevokedThrough)),
            "verified" => sources.Where(s => s.Permission == Permission.Granted && !s.Paused && s.ReviewBy >= today),
            "expired" => sources.Where(s => s.Permission == Permission.Granted && !s.Paused && s.ReviewBy < today),
            "pending" => sources.Where(s => !s.Paused && s.Permission != Permission.Granted &&
                (s.LatestRevision == 0 || s.RejectedRevision != s.LatestRevision && s.RevokedThrough != s.LatestRevision)),
            "rejected" => sources.Where(s => !s.Paused && s.Permission != Permission.Granted && s.LatestRevision > 0 &&
                s.RejectedRevision == s.LatestRevision && s.RevokedThrough != s.LatestRevision),
            _ => sources.Where(s => false)
        };
        var rows = await sources.OrderBy(s => s.Code).Skip(page * PageSize).Take(PageSize + 1).ToListAsync(ct);
        return new(rows.Take(PageSize).Select(Row).ToArray(), rows.Count > PageSize,
            SourceAccess.CanSubmit(user), SourceAccess.CanReview(user));
    }

    public async Task<SourceDetail?> DetailAsync(ClaimsPrincipal user, Guid id, CancellationToken ct)
    {
        if (!SourceAccess.CanRead(user)) return null;
        var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
        if (source == null) return null;
        var revisions = await db.Revisions.AsNoTracking().Where(r => r.SourceId == id)
            .OrderByDescending(r => r.Number).Take(50).ToArrayAsync(ct);
        var decisions = await db.Decisions.AsNoTracking().Where(d => d.SourceId == id)
            .OrderByDescending(d => d.At).Take(100).ToArrayAsync(ct);
        var fields = await db.Fields.AsNoTracking().Where(f => f.SourceId == id)
            .OrderByDescending(f => f.At).Take(100).ToArrayAsync(ct);
        var numbers = fields.Select(f => f.Revision).Distinct().ToArray();
        var attribution = (await db.Revisions.AsNoTracking().Where(r => r.SourceId == id && numbers.Contains(r.Number))
            .ToListAsync(ct)).ToDictionary(r => r.Number, r => r.Terms.Attribution);
        var programmes = await ProgrammeIndex(fields, ct);
        var today = Today;
        return new(Row(source),
            revisions.Select(r => new RevisionView(r.Number, r.Terms, r.SubmittedBy, r.At)).ToArray(),
            decisions.Select(d => new DecisionView(d.Action, d.Revision, d.Actor, d.Note, d.At)).ToArray(),
            fields.Select(f => new FieldView(f.Id, f.Revision, f.InstitutionId, f.Category, f.Cycle, f.Subject, f.Field,
                f.Value, f.EvidenceUrl, f.EvidenceHash, f.Pointer, f.CheckedOn, f.At, attribution[f.Revision],
                Live(source, f, programmes, today), f.ProgrammeId, f.ProgrammeRevision)).ToArray(),
            SourceAccess.CanSubmit(user), SourceAccess.CanReview(user), await LeadAsync(source, ct));
    }

    // The imported inventory note for this source, shown beside it. It grants nothing.
    private async Task<SourceLead?> LeadAsync(Source source, CancellationToken ct)
    {
        var content = await db.Documents.AsNoTracking()
            .Where(d => d.Country == source.Destination && d.Name == "inventory.v1.json")
            .Select(d => d.Content).SingleOrDefaultAsync(ct);
        if (content == null) return null;
        using var json = System.Text.Json.JsonDocument.Parse(content);
        foreach (var entry in json.RootElement.GetProperty("sources").EnumerateArray())
        {
            string Text(string key) => entry.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";
            if (Text("id") != source.Code) continue;
            var reviewed = json.RootElement.TryGetProperty("reviewed", out var date) ? date.GetString() ?? "" : "";
            return new(Text("category"), Text("language"), Text("url"), Text("rightsUrl"), Text("licence"), Text("blocker"), reviewed);
        }
        return null;
    }

    public async Task<DocumentRow[]?> DocumentsAsync(ClaimsPrincipal user, string? country, CancellationToken ct) =>
        !SourceAccess.CanRead(user) ? null : await db.Documents.AsNoTracking()
            .Where(d => country == null || d.Country == country).OrderBy(d => d.Country).ThenBy(d => d.Name).Take(500)
            .Select(d => new DocumentRow(d.Country, d.Name, d.Sha256, d.ImportedAt)).ToArrayAsync(ct);

    public async Task<string?> DocumentAsync(ClaimsPrincipal user, string country, string name, CancellationToken ct) =>
        !SourceAccess.CanRead(user) ? null : await db.Documents.AsNoTracking()
            .Where(d => d.Country == country && d.Name == name).Select(d => d.Content).SingleOrDefaultAsync(ct);

    public async Task<Outcome> SubmitAsync(ClaimsPrincipal user, NewSource input, CancellationToken ct)
    {
        if (!SourceAccess.CanSubmit(user)) return new(403);
        var source = Source.Register(Guid.NewGuid(), input.Code, input.Name, input.Publisher, input.Destination, input.InstitutionId);
        if (source == null || input.Terms?.Valid() != true) return new(400, "invalid");
        if (!await catalogue.DestinationExists(source.Destination, ct)) return new(400, "unknown-destination");
        if (!await InstitutionMatches(source.Destination, source.InstitutionId, ct)) return new(400, "institution-mismatch");
        if (await db.Sources.AnyAsync(s => s.Code == source.Code, ct)) return new(409, "duplicate-code");
        db.Sources.Add(source);
        AddRevision(source, input.Terms, Actor(user));
        return await SaveAsync(201, source.Id, ct);
    }

    public async Task<Outcome> ReviseAsync(ClaimsPrincipal user, Guid id, NewRevision input, CancellationToken ct)
    {
        if (!SourceAccess.CanSubmit(user)) return new(403);
        if (input.Terms?.Valid() != true) return new(400, "invalid");
        var source = await db.Sources.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (source == null) return new(404);
        if (source.Version != input.Version) return new(409, "stale");
        AddRevision(source, input.Terms, Actor(user));
        return await SaveAsync(201, id, ct);
    }

    private void AddRevision(Source source, SourceTerms terms, Guid actor)
    {
        var number = source.Revise();
        db.Revisions.Add(new(source.Id, number, terms, actor, Now));
        db.Decisions.Add(new(Guid.NewGuid(), source.Id, number, "submit", actor, "", Now));
    }

    public async Task<Outcome> DecideAsync(ClaimsPrincipal user, Guid id, Decision input, CancellationToken ct)
    {
        var allowed = input.Action switch
        {
            "approve" or "reject" or "revoke" or "resume" => SourceAccess.CanReview(user),
            "pause" => SourceAccess.CanRead(user),
            _ => false
        };
        if (!allowed) return new(403);
        var note = input.Note?.Trim() ?? "";
        if (note.Length is 0 or > 500) return new(400, "note-required");
        var source = await db.Sources.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (source == null) return new(404);
        if (source.Version != input.Version) return new(409, "stale");
        var actor = Actor(user);
        if (input.Action is "approve" or "reject")
        {
            var revision = await db.Revisions.AsNoTracking()
                .SingleOrDefaultAsync(r => r.SourceId == id && r.Number == input.Revision, ct);
            if (revision == null) return new(404);
            if (revision.SubmittedBy == actor) return new(403, "independent-reviewer-required");
        }
        var changed = input.Action switch
        {
            "approve" => input.ReviewBy is { } by && source.Approve(input.Revision, by, Today),
            "reject" => source.Reject(input.Revision),
            "revoke" => source.Revoke(),
            "pause" => source.Pause(),
            _ => source.Resume()
        };
        if (!changed) return new(409, "not-allowed-now");
        var number = input.Action is "approve" or "reject" ? input.Revision : source.LatestRevision;
        db.Decisions.Add(new(Guid.NewGuid(), id, number, input.Action, actor, note, Now));
        return await SaveAsync(204, id, ct);
    }

    public async Task<Outcome> ScheduleAsync(ClaimsPrincipal user, Guid id, ScheduleRequest input, CancellationToken ct)
    {
        if (!SourceAccess.CanSubmit(user)) return new(403);
        var source = await db.Sources.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (source == null) return new(404);
        if (source.Version != input.Version) return new(409, "stale");
        if (!input.Enabled) source.Unschedule();
        else if (source.Schedule(await ApprovedAsync(source, ct), Now) is { } refusal) return new(409, refusal);
        db.Decisions.Add(new(Guid.NewGuid(), id, source.LatestRevision,
            input.Enabled ? "schedule" : "unschedule", Actor(user), "", Now));
        return await SaveAsync(204, id, ct);
    }

    private async Task<SourceTerms?> ApprovedAsync(Source source, CancellationToken ct) =>
        source.ApprovedRevision is { } number
            ? (await db.Revisions.AsNoTracking().SingleAsync(r => r.SourceId == source.Id && r.Number == number, ct)).Terms
            : null;

    public async Task<Outcome> PublishAsync(ClaimsPrincipal user, Guid id, FieldInput input, CancellationToken ct)
    {
        if (!SourceAccess.CanReview(user)) return new(403);
        // Lock the source so a concurrent revocation or pause cannot slip between the check and the insert.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM ingestion.\"Sources\" WHERE \"Id\" = {id} FOR UPDATE", ct);
        var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
        if (source == null) return new(404);
        var terms = await ApprovedAsync(source, ct);
        if (!source.Verified(Today) || terms == null) return new(409, "source-not-verified");
        if (input.InstitutionId == Guid.Empty ||
            source.InstitutionId is { } own && input.InstitutionId is { } other && own != other)
            return new(400, "institution-mismatch");
        var institution = input.InstitutionId ?? source.InstitutionId;
        if (input.ProgrammeId.HasValue != input.ProgrammeRevision.HasValue) return new(400, "programme-mismatch");
        if (input.ProgrammeId is { } programmeId)
        {
            var programme = (await catalogue.Programmes([programmeId], ct)).SingleOrDefault();
            if (programme == null || programme.Revision != input.ProgrammeRevision || programme.Cycle != input.Cycle ||
                institution is { } selected && selected != programme.InstitutionId ||
                input.Category is not ("programmes" or "admissions" or "fees" or "deadlines" or "scholarships"))
                return new(409, "programme-mismatch");
            institution = programme.InstitutionId;
        }
        if (!await InstitutionMatches(source.Destination, institution, ct)) return new(400, "institution-mismatch");
        if (!terms.Categories.Contains(input.Category) || !terms.Cycles.Contains(input.Cycle) || !terms.Fields.Contains(input.Field))
            return new(409, "outside-field-scope");
        if (await DataQualityStore.IsHeldAsync(db, id, input.Category, input.Cycle, ct))
            return new(409, "quality-hold");
        if (!terms.Allows(input.EvidenceUrl)) return new(409, "evidence-url-not-allowed");
        if (!SourceTerms.Sha256(input.EvidenceHash) || !SourceTerms.Text(input.Pointer, 500) ||
            !SourceTerms.Text(input.Subject, 200) || !SourceTerms.Text(input.Value, 2000) ||
            input.CheckedOn > Today || input.CheckedOn < Today.AddYears(-10)) return new(400, "invalid");
        var field = new PublishedField(Guid.NewGuid(), id, source.ApprovedRevision!.Value,
            institution, input.Category, input.Cycle, input.Subject.Trim(), input.Field,
            input.Value.Trim(), input.EvidenceUrl, input.EvidenceHash, input.Pointer.Trim(), input.CheckedOn, Actor(user), Now,
            input.ProgrammeId, input.ProgrammeRevision);
        db.Fields.Add(field);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(201, "", field.Id);
    }

    public async Task<CoveragePage?> CoverageAsync(ClaimsPrincipal user, string? destination, string? category, int? cycle,
        int page, CancellationToken ct, Guid? institution = null)
    {
        if (!SourceAccess.CanRead(user) || page is < 0 or > 100000 || destination?.Length > 2) return null;
        var today = Today;
        var query = db.Sources.AsNoTracking();
        if (!string.IsNullOrEmpty(destination))
        {
            var code = destination.ToUpperInvariant();
            query = query.Where(s => s.Destination == code);
        }
        var sources = await query.ToDictionaryAsync(s => s.Id, ct);
        var ids = sources.Keys.ToArray();
        // Declared scope comes from the approved revision, or the latest submission while unapproved.
        var revisions = (await db.Revisions.AsNoTracking().Where(r => ids.Contains(r.SourceId)).ToListAsync(ct))
            .Where(r => r.Number == (sources[r.SourceId].ApprovedRevision ?? sources[r.SourceId].LatestRevision));
        var fieldQuery = db.Fields.AsNoTracking().Where(f => ids.Contains(f.SourceId));
        if (!string.IsNullOrEmpty(category)) fieldQuery = fieldQuery.Where(f => f.Category == category);
        if (cycle.HasValue) fieldQuery = fieldQuery.Where(f => f.Cycle == cycle);
        if (institution.HasValue) fieldQuery = fieldQuery.Where(f => f.InstitutionId == institution);
        var fields = Latest(await fieldQuery.ToArrayAsync(ct));
        var programmes = await ProgrammeIndex(fields, ct);

        var declared = from revision in revisions
                       let source = sources[revision.SourceId]
                       from c in revision.Terms.Categories
                       from y in revision.Terms.Cycles
                       select (Key: (source.Destination, Institution: source.InstitutionId, Category: c, Cycle: y),
                           Source: source, Field: false, Eligible: source.Verified(today));
        var published = from field in fields
                        let source = sources[field.SourceId]
                        select (Key: (source.Destination, Institution: field.InstitutionId, field.Category, field.Cycle),
                            Source: source, Field: true, Eligible: Live(source, field, programmes, today));
        var cells = declared.Concat(published)
            .Where(x => (string.IsNullOrEmpty(category) || x.Key.Category == category) &&
                (cycle == null || x.Key.Cycle == cycle) && (!institution.HasValue || x.Key.Institution == institution))
            .GroupBy(x => x.Key)
            .Select(group =>
            {
                var all = group.Select(x => x.Source).Distinct().ToArray();
                var verified = group.Where(x => x.Eligible).Select(x => x.Source.Id).Distinct().Count();
                var total = group.Count(x => x.Field);
                var live = group.Count(x => x.Field && x.Eligible);
                var status = live > 0 ? "live"
                    : verified > 0 ? "no-data"
                    : all.All(s => s.State(today) == "revoked") ? "revoked"
                    : all.Any(s => s.Paused) ? "paused" : "unverified";
                var (d, institutionId, c, y) = group.Key;
                return new CoverageCell(d, institutionId, c, y, all.Length, verified, total, live, status, null);
            })
            .OrderBy(c => c.Destination).ThenBy(c => c.InstitutionId).ThenBy(c => c.Category).ThenBy(c => c.Cycle)
            .ToArray();
        var slice = cells.Skip(page * 50).Take(50).ToArray();
        var names = (await catalogue.Institutions(slice.Where(c => c.InstitutionId.HasValue)
            .Select(c => c.InstitutionId!.Value).Distinct().ToArray(), ct)).ToDictionary(i => i.Id, i => i.Name);
        return new(slice.Select(cell => cell with { InstitutionName = cell.InstitutionId is { } id
            ? names.GetValueOrDefault(id) : null }).ToArray(), cells.Length, cells.Count(c => c.Status == "live"),
            cells.Length > (page + 1) * 50);
    }

    public async Task<ProgrammeEvidence[]> ProgrammeEvidenceAsync(Guid programmeId, int revision, CancellationToken ct)
    {
        var programme = (await catalogue.Programmes([programmeId], ct)).SingleOrDefault();
        if (programme == null || programme.Revision != revision) return [];
        var today = Today;
        // A rights change hides historical evidence instead of reclassifying it.
        var candidates = await (from f in db.Fields.AsNoTracking()
                                join s in db.Sources.AsNoTracking() on f.SourceId equals s.Id
                                where f.ProgrammeId == programmeId && f.ProgrammeRevision == programme.Revision &&
                                    f.InstitutionId == programme.InstitutionId && f.Cycle == programme.Cycle &&
                                    s.Permission == Permission.Granted && !s.Paused && s.ReviewBy >= today &&
                                    s.ApprovedRevision == f.Revision
                                orderby f.At descending, f.Id
                                select f).Take(500).ToArrayAsync(ct);
        var ids = candidates.Select(f => f.SourceId).Distinct().ToArray();
        var revisions = (await db.Revisions.AsNoTracking().Where(r => ids.Contains(r.SourceId)).ToArrayAsync(ct))
            .ToDictionary(r => (r.SourceId, r.Number), r => r.Terms);
        var holds = (await db.Set<RefreshCursor>().AsNoTracking()
            .Where(x => ids.Contains(x.SourceId) && x.Cycle == programme.Cycle && x.Held).ToArrayAsync(ct))
            .Select(x => (x.SourceId, x.Category)).ToHashSet();
        return Latest(candidates).OrderBy(f => f.Category).ThenBy(f => f.Field).ThenBy(f => f.Id).Take(100)
            .Select(f =>
            {
                var terms = revisions[(f.SourceId, f.Revision)];
                var maxAge = (Math.Max(RefreshCadence.Hours(f.Category), terms.RefreshHours) + 23) / 24;
                var freshness = holds.Contains((f.SourceId, f.Category)) ? "under-review" :
                    today.DayNumber - f.CheckedOn.DayNumber >= maxAge ? "stale" : "current";
                return new ProgrammeEvidence(f.Id, f.Category, f.Field, f.Value, f.EvidenceUrl, f.EvidenceHash,
                    f.Pointer, f.CheckedOn, terms.Attribution, f.Revision, freshness);
            }).ToArray();
    }

    private async Task<bool> InstitutionMatches(string destination, Guid? id, CancellationToken ct) =>
        id == null || (await catalogue.Institutions([id.Value], ct)).Any(i => i.Destination == destination);

    private async Task<Dictionary<Guid, ProgrammeScope>> ProgrammeIndex(PublishedField[] fields, CancellationToken ct) =>
        (await catalogue.Programmes(fields.Where(f => f.ProgrammeId.HasValue)
            .Select(f => f.ProgrammeId!.Value).Distinct().ToArray(), ct)).ToDictionary(p => p.Id);

    private static bool Live(Source source, PublishedField field, Dictionary<Guid, ProgrammeScope> programmes, DateOnly today) =>
        source.Verified(today) && source.ApprovedRevision == field.Revision &&
        (field.ProgrammeId is not { } id || programmes.TryGetValue(id, out var p) &&
            p.Revision == field.ProgrammeRevision && p.InstitutionId == field.InstitutionId && p.Cycle == field.Cycle);

    private static PublishedField[] Latest(PublishedField[] fields) => fields
        .GroupBy(f => (f.SourceId, f.InstitutionId, f.Category, f.Cycle, Subject: f.ProgrammeId.HasValue ? "" : f.Subject,
            f.Field, f.ProgrammeId))
        .Select(group => group.OrderByDescending(f => f.At).ThenByDescending(f => f.Id).First()).ToArray();

    public async Task<string?> RefusalAsync(Guid id, string url, CancellationToken ct)
    {
        var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
        if (source == null) return "unknown-permission";
        var terms = await ApprovedAsync(source, ct);
        return source.CollectionRefusal(terms, Today) ?? (terms!.Allows(url) ? null : "url-not-allowed");
    }

    public async Task<Guid[]> DueAsync(int limit, CancellationToken ct)
    {
        var now = Now;
        var today = Today;
        return await db.Sources.AsNoTracking()
            .Where(s => s.NextRun <= now && s.Permission == Permission.Granted && !s.Paused && s.ReviewBy >= today)
            .OrderBy(s => s.NextRun).Select(s => s.Id).Take(Math.Clamp(limit, 1, 100)).ToArrayAsync(ct);
    }

    private async Task<Outcome> SaveAsync(int status, Guid id, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return new(status, "", id);
        }
        catch (DbUpdateConcurrencyException) { return new(409, "stale"); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return new(409, "duplicate-code"); }
    }
}
