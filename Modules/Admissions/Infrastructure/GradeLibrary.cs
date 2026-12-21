using System.Text.Json;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

internal sealed record ScaleRow(Guid Id, int Revision, string Name, string Payload, bool Archived, Guid Author, DateTimeOffset Written);
public sealed class PrivateTranscript
{
    public Guid Owner { get; init; }
    public Guid Version { get; set; }
    public string Ciphertext { get; set; } = "";
}

public sealed class GradeLibrary(AdmissionsDb db)
{
    private static GradeTemplate Read(ScaleRow row) =>
        new(row.Id, row.Revision, JsonSerializer.Deserialize<GradeScale>(row.Payload)!, row.Archived);

    public async Task<GradeTemplate[]> List(bool admin, string? q, int? page, CancellationToken ct)
    {
        if (q?.Length > 120 || page is < 0 or > 10000) throw new InvalidProgramme("Invalid search.");
        var rows = db.Set<ScaleRow>();
        var query = rows.Where(s => !rows.Any(x => x.Id == s.Id && x.Revision > s.Revision) && (admin || !s.Archived));
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.Name.ToLower().Contains(q.Trim().ToLower()));
        return (await query.OrderBy(s => s.Name).ThenBy(s => s.Id).Skip((page ?? 0) * 20).Take(20)
            .ToArrayAsync(ct)).Select(Read).ToArray();
    }

    public async Task<GradeTemplate> Publish(GradeWrite input, Guid actor, CancellationToken ct)
    {
        GradeTools.Validate(input.Scale);
        var latest = await db.Set<ScaleRow>().Where(x => x.Id == input.Id).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        if (input.Id != null && latest == null || (latest?.Revision ?? 0) != input.Revision)
            throw new ProgrammeConflict("Reload the template.");
        if (input.Archived && latest == null) throw new InvalidProgramme("Publish a template before archiving.");
        var row = new ScaleRow(input.Id ?? Guid.NewGuid(), input.Revision + 1, input.Scale.Name.Trim(),
            JsonSerializer.Serialize(input.Scale), input.Archived, actor, DateTimeOffset.UtcNow);
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return Read(row);
    }

    public async Task<GradeReport> Calculate(TranscriptDraft draft, CancellationToken ct)
    {
        if (draft == null) throw new InvalidProgramme("Transcript required.");
        var scale = draft.Template == null ? null : await db.Set<ScaleRow>().Where(x => x.Id == draft.Template)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        if (draft.Template != null && (scale == null || scale.Archived || scale.Revision != draft.Revision))
            throw new ProgrammeConflict("Select a current template.");
        return GradeTools.Calculate(draft, scale == null ? null : Read(scale));
    }
}
