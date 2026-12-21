using LogicMaple.Contracts;
using LogicMaple.Modules.Admissions.Domain;

namespace LogicMaple.Modules.Admissions.Application;

public sealed record InstitutionLabel(Guid Id, string Name, string Destination);
public interface IInstitutions
{
    Task<InstitutionLabel[]> Verified(Guid[] ids, CancellationToken ct);
}

public sealed record DepartmentInput(Guid InstitutionId, string Name);
public sealed record DepartmentView(Guid Id, Guid InstitutionId, string Name);
public sealed record ProgrammeDraft(string Title, int AcademicYearStart, DegreeLevel Level, Modality Modality,
    int DurationMonths, string Language, Credits RequiredCredits, Field Field, Evidence Source,
    Specialization[] Specializations, ApplicantCategory[] Categories, FeeInput[] Fees,
    RuleInput[] Rules, ExceptionInput[] Exceptions, IntakeInput[] Intakes, EligibilityGate[]? Eligibility = null);
public sealed record FeeInput(string Name, decimal? Amount, string Currency, string Basis, string Category, Evidence Source);
public sealed record RuleInput(RuleKind Kind, string Category, Guid? SpecializationId, decimal? Minimum,
    string? Scale, string Wording, Evidence Source, IeltsBands? Bands, bool? MoiAccepted = null);
public sealed record ExceptionInput(string Category, Guid? SpecializationId, string Wording, Evidence Source);
public sealed record IntakeInput(Guid Id, string Name, RoundInput[] Rounds, Guid? Successor);
public sealed record RoundInput(Guid Id, string Name, string Category, Uri Portal, DeadlineInput Deadline, bool Closed, Evidence Source);
public sealed record DeadlineInput(string Wording, bool Rolling, string? LocalCutoff, string? ZoneId,
    int? OffsetMinutes, CutoffPrecision? Precision);
public sealed record ProgrammeWrite(Guid DepartmentId, int ExpectedRevision, string Action, ProgrammeDraft Draft);
public sealed record ProgrammeRow(Guid Id, string Title, int Year, int Revision, int? PublishedRevision,
    DepartmentView Department, InstitutionLabel? Institution, bool Archived);
public sealed record ProgrammePage(ProgrammeRow[] Items, Guid? Next);
public sealed record ProgrammeView(ProgrammeRow Programme, ProgrammeDraft Draft, RoundDate[] Dates);
public sealed record RoundDate(Guid Id, DateTimeOffset? CutoffUtc);
public sealed record PublishedProgrammeScope(Guid Id, Guid InstitutionId, int Cycle, int Revision);
public sealed record AdmissionsPermissions(bool Edit, bool Publish);
public sealed class InvalidProgramme(string message) : Exception(message);
public sealed class ProgrammeConflict(string message) : Exception(message);

public static class ProgrammeValidation
{
    public static ProgrammeVersion Build(Guid id, DepartmentView department, int revision, ProgrammeDraft draft, DateOnly today)
    {
        if (draft == null) throw new InvalidProgramme("Supply programme details.");
        Text(draft.Title);
        Text(draft.Language);
        if (draft.RequiredCredits is null) throw new InvalidProgramme("Supply required credits.");
        Text(draft.RequiredCredits.System);
        Validate(draft.Field);
        Source(draft.Source, today);
        var categories = Limited(draft.Categories).ToDictionary(c => Text(c.Code), c => new ApplicantCategory(c.Code, Text(c.Label)));
        if (categories.Count == 0) throw new InvalidProgramme("Add applicant categories before entering scoped records.");
        var specifications = Limited(draft.Specializations);
        foreach (var s in specifications) { Text(s.Name); Validate(s.Field); }
        ApplicantCategory Category(string code) => categories.TryGetValue(Text(code), out var value)
            ? value : throw new InvalidProgramme("Each scoped record must use a listed applicant category.");
        ApplicantScope Scope(string code, Guid? specialization) => new(department.Id, Category(code).Code, specialization);

        var fees = Limited(draft.Fees).Select(f => new Fee(Text(f.Name), f.Amount, Text(f.Currency), Text(f.Basis),
            Category(f.Category), Source(f.Source, today)));
        var rules = Limited(draft.Rules).Select(r =>
        {
            if (r.MoiAccepted != null && r.Kind != RuleKind.MediumOfInstruction)
                throw new InvalidProgramme("MOI acceptance applies only to medium-of-instruction rules.");
            if (r.Minimum < 0 || r.Minimum != null && string.IsNullOrWhiteSpace(r.Scale))
                throw new InvalidProgramme("Numeric rules require a scale and a non-negative minimum.");
            return new AdmissionRule(r.Kind, Scope(r.Category, r.SpecializationId), r.Minimum,
                r.Scale is null ? null : Text(r.Scale), Text(r.Wording, 1500), Source(r.Source, today), r.Bands);
        });
        var exceptions = Limited(draft.Exceptions).Select(e => new RuleException(Scope(e.Category, e.SpecializationId),
            Text(e.Wording, 1500), Source(e.Source, today)));
        EligibilityRules.ValidateGates(draft, today);
        var intakes = Limited(draft.Intakes).Select(i => new Intake(i.Id, Text(i.Name),
            Limited(i.Rounds).Select(r =>
            {
                if (r.Portal == null) throw new InvalidProgramme("Supply an official application portal.");
                return new ApplicationRound(r.Id, Text(r.Name), Category(r.Category), r.Portal,
                    Deadline(r.Deadline), Source(r.Source, today));
            }), i.Successor)).ToArray();
        if (intakes.SelectMany(i => i.Rounds).GroupBy(r => r.Id).Any(group => group.Count() > 1))
            throw new InvalidProgramme("Each round needs a distinct identity.");
        return new(new UniversityProgrammeId(id), department.InstitutionId, department.Id, revision,
            draft.Title, draft.AcademicYearStart, draft.Level, draft.Modality, draft.DurationMonths, draft.Language,
            draft.RequiredCredits, draft.Field, draft.Source, specifications, fees, rules, exceptions, intakes);
    }

    private static Deadline Deadline(DeadlineInput data)
    {
        if (data == null) throw new InvalidProgramme("Supply a deadline.");
        var wording = Text(data.Wording, 1500);
        if (data.Rolling)
        {
            if (data.LocalCutoff != null || data.ZoneId != null || data.OffsetMinutes != null || data.Precision != null)
                throw new InvalidProgramme("Rolling rounds cannot include a fixed cutoff.");
            return Domain.Deadline.RollingUntilClosed(wording);
        }
        string[] formats = ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"];
        if (data.Precision is not { } precision || !Enum.IsDefined(precision) ||
            !DateTime.TryParseExact(data.LocalCutoff, formats, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var local) || data.OffsetMinutes is < -840 or > 840)
            throw new InvalidProgramme("Supply a valid local cutoff, precision and published offset when needed.");
        return Domain.Deadline.Fixed(local, Text(data.ZoneId), data.OffsetMinutes is { } offset
            ? TimeSpan.FromMinutes(offset) : null, wording, precision);
    }

    private static T[] Limited<T>(T[]? items) => items is { Length: <= 60 } && items.All(item => item is not null)
        ? items : throw new InvalidProgramme("Each group accepts up to 60 complete records.");

    public static string Text(string? value, int limit = 200) =>
        value is { Length: > 0 } && value.Length <= limit && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl)
            ? value.Trim() : throw new InvalidProgramme("Supply a printable value within the field limit.");

    private static void Validate(Field? field)
    {
        if (field == null) throw new InvalidProgramme("Supply a field taxonomy code and name.");
        Text(field.Code);
        Text(field.Name);
    }

    private static Evidence Source(Evidence? evidence, DateOnly today)
    {
        if (evidence?.OfficialSource is not { IsAbsoluteUri: true, Scheme: "https" } uri ||
            uri.AbsoluteUri.Length > 1024 || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) ||
            evidence.CheckedOn == default || evidence.CheckedOn > today)
            throw new InvalidProgramme("Supply a dated HTTPS source reviewed on or before today.");
        return evidence;
    }
}
