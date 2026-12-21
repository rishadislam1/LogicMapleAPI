using LogicMaple.Modules.Admissions.Domain;

namespace LogicMaple.Modules.Admissions.Application;

public sealed record GradeTemplate(Guid Id, int Revision, GradeScale Scale, bool Archived);
public sealed record GradeWrite(Guid? Id, int Revision, GradeScale Scale, bool Archived);
public sealed record TranscriptRecord(TranscriptDraft? Draft, Guid? Version);
public sealed record TranscriptWrite(TranscriptDraft Draft, Guid? Version);
public sealed record GradeReport(decimal? Average, decimal? Converted, decimal? MappedEcts, decimal? Shortfall,
    string GradeStatus, string CreditStatus, GradeTemplate? Evidence, bool Informal = true);

public static class GradeTools
{
    private static bool Missing(string? s) => string.IsNullOrWhiteSpace(s) || s.Length > 120;

    public static void Validate(GradeScale s)
    {
        if (s == null || Missing(s.Name) || Missing(s.Target) || Missing(s.Cycle) ||
            !Uri.TryCreate(s.Source, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            url.UserInfo.Length != 0 || s.Source.Length > 1024 || s.CheckedOn == default ||
            s.CheckedOn > DateOnly.FromDateTime(DateTime.UtcNow) || s.Bands == null || s.Bands.Length > 50 ||
            s.SemesterToEcts is <= 0 or > 100 || s.Best == s.Worst || s.Best == s.Pass ||
            !s.Meets(s.Pass, s.Worst) || !s.Meets(s.Best, s.Pass) || s.TargetPass == s.TargetBest ||
            new[] { s.Worst, s.Best, s.Pass, s.TargetBest, s.TargetPass }.Any(v => v is < -10000 or > 10000))
            throw new InvalidProgramme("Check the scale, official source, date and pass limits.");
        if (s.Bands.Length == 0) return;
        if (s.Bands.Any(b => b == null || !s.Meets(b.Threshold, s.Pass) || !s.Meets(s.Best, b.Threshold) ||
            b.Points < Math.Min(s.TargetBest, s.TargetPass) || b.Points > Math.Max(s.TargetBest, s.TargetPass)) ||
            s.Bands.Select(b => b.Threshold).Distinct().Count() != s.Bands.Length)
            throw new InvalidProgramme("Invalid grade boundaries.");
        var ordered = s.Bands.OrderBy(b => Math.Abs(s.Best - b.Threshold)).ToArray();
        if (ordered[^1].Threshold != s.Pass || ordered[^1].Points != s.TargetPass || ordered[0].Points != s.TargetBest ||
            !ordered.Select(b => b.Points).SequenceEqual(ordered.OrderBy(b => Math.Abs(s.TargetBest - b.Points)).Select(b => b.Points)))
            throw new InvalidProgramme("Include the pass boundary and order points consistently.");
    }

    public static GradeReport Calculate(TranscriptDraft d, GradeTemplate? template)
    {
        if (d == null || d.Modules == null || d.Modules.Length is < 1 or > 150 ||
            d.Unit is not ("semester" or "ects" or "other") || d.RequiredEcts is < 0 or > 1000 ||
            d.Requirement?.Length > 120 || d.Template != template?.Id || d.Revision != template?.Revision ||
            d.Modules.Any(m => m == null || m.Code?.Length > 120 || m.Subject?.Length > 120 ||
                m.Prerequisite?.Length > 120 || m.Grade is < -10000 or > 10000 || m.Credits is <= 0 or > 1000))
            throw new InvalidProgramme("Check the module count, grades, units and credits.");
        var lines = d.Modules;
        var scale = template is { Archived: false } ? template.Scale : null;
        GradeReport Unresolved(string reason) => new(null, null, null, null, reason, reason, template);
        if (lines.Where(m => !Missing(m.Code)).GroupBy(m => m.Code.Trim(), StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            return Unresolved("duplicate");
        if (!d.Complete || lines.Any(m => Missing(m.Code) || Missing(m.Subject) || m.Credits == null || m.Grade == null))
            return Unresolved("incomplete");
        if (scale != null && lines.Any(m => !scale.Meets(m.Grade!.Value, scale.Worst) || !scale.Meets(scale.Best, m.Grade.Value)))
            return Unresolved("outside-scale");
        var average = lines.Sum(m => m.Grade!.Value * m.Credits!.Value) / lines.Sum(m => m.Credits!.Value);
        var converted = scale?.ConvertGrade(average);
        decimal? factor = d.Unit switch { "ects" => 1m, "semester" => scale?.SemesterToEcts, _ => null };
        var mapped = lines.Where(m => !Missing(d.Requirement) && string.Equals(m.Prerequisite?.Trim(),
            d.Requirement!.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        var credit = factor == null ? "unsupported" : mapped.Length == 0 ? "unmapped" :
            scale == null ? "pass-unknown" : "mapped";
        decimal? total = credit == "mapped" ? mapped.Where(m => scale!.Meets(m.Grade!.Value, scale.Pass))
            .Sum(m => m.Credits!.Value) * factor : null;
        return new(average, converted, total, total.HasValue && d.RequiredEcts.HasValue ?
            Math.Max(0m, d.RequiredEcts.Value - total.Value) : null,
            scale == null ? "unsupported" : converted == null ? "below-pass" : "converted", credit, template);
    }
}
