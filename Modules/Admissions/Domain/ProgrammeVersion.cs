using LogicMaple.Contracts;

namespace LogicMaple.Modules.Admissions.Domain;

public enum DegreeLevel { Bachelor, Master, Integrated, Doctorate, Other }
public enum Modality { OnCampus, Online, Hybrid }
public enum IntakeStatus { Current, Superseded }
public enum CutoffPrecision { Date, Minute, Second }
public enum RuleKind { Ielts, Toefl, Pte, Duolingo, MediumOfInstruction, Gre, PriorDegree, Grade }

public sealed record Evidence(Uri OfficialSource, DateOnly CheckedOn);
public sealed record Field(string Code, string Name);
public sealed record Specialization(Guid Id, string Name, Field Field);
public sealed record ApplicantCategory(string Code, string Label);
public sealed record Credits(decimal Amount, string System);
public sealed record Fee(string Name, decimal? Amount, string Currency, string Basis,
    ApplicantCategory Category, Evidence Source);

public sealed record ApplicantScope(Guid DepartmentId, string Category, Guid? SpecializationId = null);
public sealed record AdmissionRule(RuleKind Kind, ApplicantScope Scope, decimal? Minimum, string? Scale,
    string Wording, Evidence Source, IeltsBands? Bands = null);
public sealed record IeltsBands(decimal? Listening, decimal? Reading, decimal? Writing, decimal? Speaking);
public sealed record RuleException(ApplicantScope Scope, string Wording, Evidence Source);

public sealed class Deadline
{
    public DateTime? LocalCutoff { get; }
    public string? ZoneId { get; }
    public DateTimeOffset? CutoffUtc { get; }
    public string SourceWording { get; }
    public CutoffPrecision? Precision { get; }
    public bool Rolling => CutoffUtc is null;

    private Deadline(DateTime? local, string? zone, DateTimeOffset? utc, string wording, CutoffPrecision? precision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wording);
        (LocalCutoff, ZoneId, CutoffUtc, SourceWording) = (local, zone, utc, wording);
        Precision = precision;
    }

    public static Deadline RollingUntilClosed(string wording) => new(null, null, null, wording, null);

    public static Deadline Fixed(DateTime local, string ianaZone, TimeSpan? offset, string wording,
        CutoffPrecision precision = CutoffPrecision.Minute)
    {
        if (local.Kind != DateTimeKind.Unspecified || !TimeZoneInfo.TryConvertIanaIdToWindowsId(ianaZone, out _))
            throw new ArgumentException("Supply a local wall time and IANA time zone.");
        var zone = TimeZoneInfo.FindSystemTimeZoneById(ianaZone);
        if (zone.IsInvalidTime(local))
            throw new ArgumentException("The local time falls in a clock change gap.", nameof(local));
        var offsets = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local) : [zone.GetUtcOffset(local)];
        if (offsets.Length != 1 && offset is null || offset is { } explicitOffset && !offsets.Contains(explicitOffset))
            throw new ArgumentException("Supply the published offset when local time is ambiguous.", nameof(offset));
        return new(local, ianaZone, new DateTimeOffset(local, offset ?? offsets[0]).ToUniversalTime(), wording, precision);
    }
}

public sealed record ApplicationRound(Guid Id, string Name, ApplicantCategory Category, Uri Portal,
    Deadline Deadline, Evidence Source);

public sealed class Intake
{
    public Guid Id { get; }
    public string Name { get; }
    public IntakeStatus Status { get; }
    public Guid? Successor { get; }
    public IReadOnlyList<ApplicationRound> Rounds { get; }

    public Intake(Guid id, string name, IEnumerable<ApplicationRound> rounds, Guid? successor = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(rounds);
        var calls = rounds.ToArray();
        if (id == Guid.Empty || successor == id || successor == Guid.Empty ||
            calls.Length == 0 || calls.Select(r => r.Id).Distinct().Count() != calls.Length ||
            calls.Any(r => r.Id == Guid.Empty || !ProgrammeVersion.Https(r.Portal) || !ProgrammeVersion.Https(r.Source.OfficialSource)))
            throw new ArgumentException("Invalid intake or application round.", nameof(rounds));
        Id = id;
        Name = name;
        Successor = successor;
        Status = successor.HasValue ? IntakeStatus.Superseded : IntakeStatus.Current;
        Rounds = Array.AsReadOnly(calls);
    }

    public IEnumerable<ApplicationRound> OpenCalls(string category, DateTimeOffset now) =>
        Status == IntakeStatus.Current
            ? Rounds.Where(r => r.Category.Code == category && (r.Deadline.Rolling || r.Deadline.CutoffUtc >= now))
            : [];
}

public sealed class ProgrammeVersion
{
    public UniversityProgrammeId ProgrammeId { get; }
    public Guid InstitutionId { get; }
    public Guid DepartmentId { get; }
    public int Revision { get; }
    public string Title { get; }
    public int AcademicYearStart { get; }
    public DegreeLevel Level { get; }
    public Modality Modality { get; }
    public int DurationMonths { get; }
    public string Language { get; }
    public Credits RequiredCredits { get; }
    public Field Field { get; }
    public Evidence Source { get; }
    public IReadOnlyList<Specialization> Specializations { get; }
    public IReadOnlyList<Fee> Fees { get; }
    public IReadOnlyList<AdmissionRule> Rules { get; }
    public IReadOnlyList<RuleException> Exceptions { get; }
    public IReadOnlyList<Intake> Intakes { get; }

    public ProgrammeVersion(UniversityProgrammeId programmeId, Guid institutionId, Guid departmentId,
        int revision, string title, int academicYearStart, DegreeLevel level, Modality modality,
        int durationMonths, string language, Credits requiredCredits, Field field, Evidence source,
        IEnumerable<Specialization> specializations, IEnumerable<Fee> fees, IEnumerable<AdmissionRule> rules,
        IEnumerable<RuleException> exceptions, IEnumerable<Intake> intakes)
    {
        if (programmeId.Value == Guid.Empty || institutionId == Guid.Empty || departmentId == Guid.Empty ||
            revision <= 0 || academicYearStart is < 1900 or > 9998 || durationMonths <= 0 ||
            requiredCredits.Amount <= 0 || string.IsNullOrWhiteSpace(requiredCredits.System) ||
            string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(language) ||
            !Enum.IsDefined(level) || !Enum.IsDefined(modality) || !Https(source.OfficialSource))
            throw new ArgumentException("Invalid programme version.");
        (ProgrammeId, InstitutionId, DepartmentId, Revision, Title, AcademicYearStart, Level,
            Modality, DurationMonths, Language, RequiredCredits, Field, Source) =
            (programmeId, institutionId, departmentId, revision, title, academicYearStart, level,
                modality, durationMonths, language, requiredCredits, field, source);
        Specializations = Array.AsReadOnly(specializations.ToArray());
        Fees = Array.AsReadOnly(fees.ToArray());
        Rules = Array.AsReadOnly(rules.ToArray());
        Exceptions = Array.AsReadOnly(exceptions.ToArray());
        Intakes = Array.AsReadOnly(intakes.ToArray());

        bool ValidScope(ApplicantScope scope) => scope.DepartmentId == DepartmentId &&
            !string.IsNullOrWhiteSpace(scope.Category) &&
            (scope.SpecializationId is null || Specializations.Any(s => s.Id == scope.SpecializationId));

        if (Specializations.Any(s => s.Id == Guid.Empty) ||
            Specializations.Select(s => s.Id).Distinct().Count() != Specializations.Count ||
            Fees.Any(f => f.Amount < 0 || f.Currency is not { Length: 3 } ||
                !f.Currency.All(c => c is >= 'A' and <= 'Z') || !Https(f.Source.OfficialSource)) ||
            Rules.Any(r => !ValidScope(r.Scope) || !Enum.IsDefined(r.Kind) || !Https(r.Source.OfficialSource) ||
                r.Bands != null && r.Kind != RuleKind.Ielts ||
                r.Kind == RuleKind.Ielts && new[] { r.Minimum, r.Bands?.Listening, r.Bands?.Reading,
                    r.Bands?.Writing, r.Bands?.Speaking }.Any(b => b is { } score && (score < 0 || score > 9 || score * 2 % 1 != 0))) ||
            Exceptions.Any(e => !ValidScope(e.Scope) || !Https(e.Source.OfficialSource)) ||
            Intakes.Select(i => i.Id).Distinct().Count() != Intakes.Count ||
            Intakes.Any(i => i.Successor is { } next && !Intakes.Any(target => target.Id == next && target.Status == IntakeStatus.Current)))
            throw new ArgumentException("Invalid scoped or nested programme records.");
    }

    public IEnumerable<Fee> FeesFor(string category) => Fees.Where(f => f.Category.Code == category);

    public IEnumerable<AdmissionRule> RulesFor(ApplicantScope scope)
    {
        if (scope.DepartmentId != DepartmentId) return [];
        return Rules.Where(r => Applies(r.Scope, scope));
    }

    public IEnumerable<RuleException> ExceptionsFor(ApplicantScope scope) =>
        Exceptions.Where(exception => Applies(exception.Scope, scope));

    private static bool Applies(ApplicantScope rule, ApplicantScope applicant) =>
        rule.DepartmentId == applicant.DepartmentId && rule.Category == applicant.Category &&
        (rule.SpecializationId is null || rule.SpecializationId == applicant.SpecializationId);

    internal static bool Https(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
        !string.IsNullOrWhiteSpace(uri.Host) && string.IsNullOrEmpty(uri.UserInfo);
}
