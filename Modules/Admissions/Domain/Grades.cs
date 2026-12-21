namespace LogicMaple.Modules.Admissions.Domain;

public sealed record GradeBoundary(decimal Threshold, decimal Points);
public sealed record GradeScale(string Name, string Source, DateOnly CheckedOn, string Cycle, string Target,
    decimal Worst, decimal Pass, decimal Best, decimal TargetPass, decimal TargetBest,
    GradeBoundary[] Bands, decimal? SemesterToEcts)
{
    public bool Meets(decimal grade, decimal threshold) => Best > Worst ? grade >= threshold : grade <= threshold;

    public decimal? ConvertGrade(decimal grade)
    {
        if (!Meets(grade, Pass)) return null;
        if (Bands.Length == 0)
            return TargetPass + (grade - Pass) * (TargetBest - TargetPass) / (Best - Pass);
        return Bands.OrderBy(b => Math.Abs(Best - b.Threshold)).First(b => Meets(grade, b.Threshold)).Points;
    }
}

public sealed record TranscriptLine(string Code, string Subject, decimal? Grade, decimal? Credits, string? Prerequisite);
public sealed record TranscriptDraft(Guid? Template, int? Revision, string Unit, bool Complete,
    TranscriptLine[] Modules, string? Requirement, decimal? RequiredEcts);
