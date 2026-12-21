using System.Globalization;
using LogicMaple.Modules.Admissions.Domain;

namespace LogicMaple.Modules.Admissions.Application;

public sealed record AssessmentDraft(ApplicantDetails Applicant, Guid? Programme = null, int Stage = 0);
public sealed record AssessmentDraftView(AssessmentDraft? Draft, bool Expired = false);
public sealed record EligibilityProfileWrite(AssessmentDraft Draft, Guid? ExpectedVersion = null);
public sealed record EligibilityProfileView(AssessmentDraft? Draft, Guid? Version);
public sealed record AssessmentRequest(ApplicantDetails Applicant, Guid? Programme = null, Guid? After = null, int? Age = null);
public sealed record RuleSimulation(ApplicantDetails Applicant, int? Revision = null, int? Age = null);
public sealed record EligibilityExplanation(string Metric, string Importance, string Status, string Reason,
    string Requirement, Evidence[] Sources);
public sealed record EligibilityMatch(Guid Programme, string Title, string? Institution, int AcademicYear, int Revision,
    int EngineVersion, bool AgeRelevant, string Status, int PreferredMatched, EligibilityExplanation[] Explanations);
public sealed record EligibilityPage(EligibilityMatch[] Items, Guid? Next);
public sealed record EligibilityPublication(int Revision, string Action, DateTimeOffset At, bool Current);

public static class EligibilityRules
{
    public const int EngineVersion = 1;
    private static readonly string[] Tests = ["ielts", "toefl", "pte", "duolingo", "gre"];
    private static readonly string[] Numeric = ["grade", "work-months", "budget", "sponsor-funds", "age"];

    public static AssessmentDraft Validate(AssessmentDraft? draft)
    {
        if (draft == null || draft.Stage is < 0 or > 2 || draft.Programme == Guid.Empty)
            throw new InvalidProgramme("Supply a valid assessment draft.");
        Validate(draft.Applicant);
        return draft;
    }

    public static void Validate(ApplicantDetails? applicant, int? age = null)
    {
        if (applicant == null || !Country(applicant.Citizenship) || !Country(applicant.Residence) ||
            !Country(applicant.QualificationCountry) || !OptionalText(applicant.Subject, 80) ||
            !OptionalText(applicant.GradeScale, 32) || !OptionalText(applicant.Category, 80) ||
            applicant.Specialization == Guid.Empty || applicant.WorkMonths is < 0 or > 960 || age is < 13 or > 120 ||
            applicant.Grade != null && !GradeWithinScale(applicant.Grade.Value, applicant.GradeScale) ||
            applicant.TargetLevel is { } target && !Enum.IsDefined(target) ||
            applicant.PreviousLevel is { } prior && !Enum.IsDefined(prior) ||
            !Money(applicant.Budget) || !Money(applicant.SponsorFunds))
            throw new InvalidProgramme("Check applicant fields and scoring units.");
        var tests = applicant.Tests ?? [];
        if (tests.Length > Tests.Length || tests.Any(x => x == null || !Tests.Contains(x.Test) ||
            !OptionalText(x.Scale, 32) || x.Scale == null || !Score(x.Test, x.Overall) || !Bands(x.Test, x.Bands)) ||
            tests.Select(x => x.Test).Distinct().Count() != tests.Length)
            throw new InvalidProgramme("Check test scores, scales and IELTS bands.");
    }

    internal static void ValidateGates(ProgrammeDraft draft, DateOnly today)
    {
        var gates = draft.Eligibility ?? [];
        if (gates.Length > 32) throw new InvalidProgramme("Use at most 32 eligibility rules.");
        foreach (var gate in gates)
        {
            if (gate == null || gate.Importance is not ("hard" or "preferred") || !OptionalText(gate.Wording, 500) ||
                gate.Wording == null || !SafeEvidence(gate.Source, today) || !ValidScope(gate.Scope, draft) ||
                !Definition(gate)) throw new InvalidProgramme("Check eligibility rule values, units, applicant scope and official evidence.");
        }
    }

    private static bool Definition(EligibilityGate gate)
    {
        if (!OptionalText(gate.Unit, 32) || !OptionalText(gate.Value, 80)) return false;
        return gate.Operator switch
        {
            "required-evidence" => gate.Metric == "moi" && gate.Amount == null && gate.Value == null && gate.Unit == null && gate.Bands == null,
            "moi-waiver" => Tests.Contains(gate.Metric) && gate.Overrides && gate.Amount == null && gate.Value == null && gate.Unit == null && gate.Bands == null,
            "equals" => gate.Amount == null && gate.Unit == null && gate.Bands == null && gate.Value != null &&
                (gate.Metric == "subject" || gate.Metric == "degree" && Enum.GetNames<DegreeLevel>().Contains(gate.Value)),
            "minimum" or "maximum" => gate.Value == null && ((Numeric.Contains(gate.Metric) && gate.Bands == null && gate.Amount != null && NumericBound(gate)) ||
                (Tests.Contains(gate.Metric) && gate.Operator == "minimum" && gate.Unit != null &&
                    (gate.Amount != null || BandValues(gate.Bands).Any(x => x != null)) && Score(gate.Metric, gate.Amount) && Bands(gate.Metric, gate.Bands))),
            _ => false
        };
    }

    private static bool NumericBound(EligibilityGate gate) => gate.Metric switch
    {
        "age" => gate.Unit == null && gate.Amount is >= 13 and <= 120 && Whole(gate.Amount!.Value),
        "work-months" => gate.Unit == null && gate.Amount is >= 0 and <= 960 && Whole(gate.Amount!.Value),
        "grade" => GradeWithinScale(gate.Amount!.Value, gate.Unit),
        _ => Currency(gate.Unit) && gate.Amount is >= 0 and <= 1_000_000_000
    };

    private static bool ValidScope(EligibilityScope? scope, ProgrammeDraft draft) => scope == null ||
        Country(scope.Citizenship) && Country(scope.Residence) && Country(scope.QualificationCountry) &&
        (scope.Category == null || draft.Categories.Any(x => x.Code == scope.Category)) &&
        (scope.Specialization == null || draft.Specializations.Any(x => x.Id == scope.Specialization));

    private static bool SafeEvidence(Evidence? evidence, DateOnly today) => evidence != null &&
        evidence.OfficialSource is { IsAbsoluteUri: true, Scheme: "https" } uri && uri.AbsoluteUri.Length <= 1024 &&
        uri.UserInfo.Length == 0 && uri.Host.Length > 0 && evidence.CheckedOn != default && evidence.CheckedOn <= today;

    private static bool Country(string? code) => code == null || code.Length == 2 && code.All(char.IsAsciiLetterUpper);
    private static bool Currency(string? code) => code is { Length: 3 } && code.All(char.IsAsciiLetterUpper);
    private static bool OptionalText(string? value, int limit) => value == null || value.Length <= limit &&
        value.Length > 0 && value == value.Trim() && !value.Any(char.IsControl);
    private static bool Whole(decimal value) => value == decimal.Truncate(value);
    private static bool GradeWithinScale(decimal value, string? scale)
    {
        if (scale == null || value is < 0 or > 1000) return false;
        // Only a declared numeric ceiling is used. Arbitrary board-specific scales are compared without conversion.
        var limit = scale.StartsWith("CGPA ", StringComparison.OrdinalIgnoreCase) ? scale[5..] :
            scale.Equals("percentage", StringComparison.OrdinalIgnoreCase) || scale == "%" ? "100" : null;
        return !decimal.TryParse(limit, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var ceiling) ||
            ceiling > 0 && value <= ceiling;
    }
    private static bool Money(AssessmentMoney? money) => money == null || Currency(money.Currency) && money.Amount is >= 0 and <= 1_000_000_000;
    private static bool Score(string test, decimal? value) => value == null || (test == "ielts"
        ? value is >= 0 and <= 9 && Whole(value.Value * 2) : value is >= 0 and <= 1000);
    private static bool Bands(string test, IeltsBands? bands) => bands == null ||
        test == "ielts" && BandValues(bands).All(x => Score("ielts", x));
    private static decimal?[] BandValues(IeltsBands? b) => [b?.Listening, b?.Reading, b?.Writing, b?.Speaking];

    private enum ScopeMatch { Excluded, Unknown, Applies }

    private static ScopeMatch Scope(EligibilityScope? scope, ApplicantDetails applicant)
    {
        if (scope == null) return ScopeMatch.Applies;
        (string? Required, string? Actual)[] dimensions = [
            (scope.Category, applicant.Category), (scope.Citizenship, applicant.Citizenship), (scope.Residence, applicant.Residence),
            (scope.QualificationCountry, applicant.QualificationCountry), (scope.Specialization?.ToString(), applicant.Specialization?.ToString())];
        if (dimensions.Any(x => x.Required != null && x.Actual != null && x.Required != x.Actual)) return ScopeMatch.Excluded;
        return dimensions.Any(x => x.Required != null && x.Actual == null) ? ScopeMatch.Unknown : ScopeMatch.Applies;
    }

    private static bool Refines(EligibilityScope? specific, EligibilityScope? broad)
    {
        if (broad == null) return true;
        specific ??= new();
        return (broad.Category == null || specific.Category == broad.Category) &&
            (broad.Citizenship == null || specific.Citizenship == broad.Citizenship) &&
            (broad.Residence == null || specific.Residence == broad.Residence) &&
            (broad.QualificationCountry == null || specific.QualificationCountry == broad.QualificationCountry) &&
            (broad.Specialization == null || specific.Specialization == broad.Specialization);
    }

    private static EligibilityGate Legacy(RuleInput rule)
    {
        var metric = rule.Kind switch
        {
            RuleKind.Grade => "grade", RuleKind.PriorDegree => "degree", RuleKind.MediumOfInstruction => "moi",
            _ => rule.Kind.ToString().ToLowerInvariant()
        };
        var op = metric == "moi" && rule.MoiAccepted == true ? "required-evidence" :
            metric != "degree" && (rule.Minimum.HasValue || BandValues(rule.Bands).Any(x => x != null)) ? "minimum" : "manual";
        return new(metric, "hard", op, rule.Minimum, null, rule.Scale, new(rule.Category, Specialization: rule.SpecializationId),
            false, rule.Wording, rule.Source, rule.Bands);
    }

    public static EligibilityMatch Evaluate(ProgrammeView programme, ApplicantDetails applicant, int? age)
    {
        var draft = programme.Draft;
        var row = programme.Programme;
        var explanations = new List<EligibilityExplanation>();
        void Review(string metric, string reason, string wording, Evidence evidence) =>
            explanations.Add(new(metric, "hard", "needs-review", reason, wording, [evidence]));

        var invalidScope = applicant.Category != null && !draft.Categories.Any(x => x.Code == applicant.Category) ||
            applicant.Specialization.HasValue && !draft.Specializations.Any(x => x.Id == applicant.Specialization);
        if (invalidScope) Review("applicant-scope", "unlisted-scope", "Confirm the programme’s applicant category or specialization.", draft.Source);
        if (applicant.TargetLevel is { } desired && desired != draft.Level)
            explanations.Add(new("target-level", "hard", "failed", "different-level", draft.Level.ToString(), [draft.Source]));

        var gates = draft.Rules.Select(Legacy).Concat(draft.Eligibility ?? [])
            .Where(x => Scope(x.Scope, applicant) != ScopeMatch.Excluded).ToArray();
        foreach (var group in gates.GroupBy(x => (x.Metric, x.Importance)))
        {
            var overrides = group.Where(x => x.Overrides && Scope(x.Scope, applicant) == ScopeMatch.Applies).ToArray();
            var remaining = group.Where(x => !overrides.Any(other => !ReferenceEquals(other, x) && Refines(other.Scope, x.Scope) &&
                (!x.Overrides || !Refines(x.Scope, other.Scope)))).ToArray();
            var evidence = remaining.Select(x => x.Source).Distinct().ToArray();
            var wording = string.Join("\n", remaining.Select(x => x.Wording).Distinct());
            var conflict = remaining.GroupBy(x => x.Operator).Any(op => op.Select(x => (x.Amount, x.Value, x.Unit, x.Bands)).Distinct().Count() > 1) ||
                remaining.Select(x => x.Unit).Distinct().Count() > 1 || remaining.Any(x => x.Operator == "moi-waiver") && remaining.Any(x => x.Operator != "moi-waiver") ||
                remaining.Any(min => min.Operator == "minimum" && remaining.Any(max => max.Operator == "maximum" && min.Amount > max.Amount));
            if (invalidScope || remaining.Any(x => Scope(x.Scope, applicant) == ScopeMatch.Unknown))
                explanations.Add(new(group.Key.Metric, group.Key.Importance, "needs-review", "scope-unconfirmed", wording, evidence));
            else if (conflict)
                explanations.Add(new(group.Key.Metric, group.Key.Importance, "needs-review", "conflicting-requirements", wording, evidence));
            else foreach (var equivalent in remaining.GroupBy(x => (x.Operator, x.Amount, x.Value, x.Unit, x.Bands)))
            {
                var gate = equivalent.First();
                var (status, reason) = Comparison(gate, applicant, age);
                explanations.Add(new(gate.Metric, gate.Importance, status, reason,
                    string.Join("\n", equivalent.Select(x => x.Wording).Distinct()), equivalent.Select(x => x.Source).Distinct().ToArray()));
            }
        }
        foreach (var exception in draft.Exceptions.Where(x => Scope(new(x.Category, Specialization: x.SpecializationId), applicant) != ScopeMatch.Excluded))
            Review("published-exception", "manual-exception", exception.Wording, exception.Source);
        if (!gates.Any(x => x.Importance == "hard"))
            Review("entry-requirements", "missing-published-gates", "Published evidence is insufficient for an automatic match.", draft.Source);

        var required = explanations.Where(x => x.Importance == "hard");
        var outcome = required.Any(x => x.Status == "failed") ? "failed" :
            required.Any(x => x.Status == "needs-review") ? "needs-review" : "matched";
        return new(row.Id, row.Title, row.Institution?.Name, row.Year, row.Revision, EngineVersion,
            gates.Any(x => x.Metric == "age" && Scope(x.Scope, applicant) == ScopeMatch.Applies),
            outcome, explanations.Count(x => x.Importance == "preferred" && x.Status == "matched"), explanations.ToArray());
    }

    private static (string Status, string Reason) Comparison(EligibilityGate gate, ApplicantDetails applicant, int? age)
    {
        if (gate.Operator == "manual") return ("needs-review", "manual-rule");
        if (gate.Operator is "required-evidence" or "moi-waiver")
            return applicant.MoiEvidence switch { true => ("matched", "requirement-met"), false => ("failed", "requirement-not-met"), _ => ("needs-review", "missing-evidence") };
        if (gate.Operator == "equals")
        {
            var text = gate.Metric == "degree" ? applicant.PreviousLevel?.ToString() : applicant.Subject;
            return text == null ? ("needs-review", "missing-evidence") :
                (string.Equals(text, gate.Value, StringComparison.OrdinalIgnoreCase) ? ("matched", "requirement-met") : ("failed", "requirement-not-met"));
        }

        var score = applicant.Tests?.SingleOrDefault(x => x.Test == gate.Metric);
        (decimal? Amount, string? Unit) = gate.Metric switch
        {
            "grade" => (applicant.Grade, applicant.GradeScale), "age" => (age, null), "work-months" => (applicant.WorkMonths, null),
            "budget" => (applicant.Budget?.Amount, applicant.Budget?.Currency),
            "sponsor-funds" => (applicant.SponsorFunds?.Amount, applicant.SponsorFunds?.Currency),
            _ => (score?.Overall, score?.Scale)
        };
        var bands = BandValues(gate.Bands).Zip(BandValues(score?.Bands)).Where(x => x.First != null).ToArray();
        if (gate.Amount != null && Amount == null || bands.Any(x => x.Second == null) || gate.Amount == null && bands.Length == 0)
            return ("needs-review", "missing-evidence");
        if (!string.Equals(gate.Unit, Unit, StringComparison.OrdinalIgnoreCase)) return ("needs-review", "different-scale-or-currency");
        var passes = (gate.Amount == null || (gate.Operator == "maximum" ? Amount <= gate.Amount : Amount >= gate.Amount)) &&
            bands.All(x => x.Second >= x.First);
        return passes ? ("matched", "requirement-met") : ("failed", "requirement-not-met");
    }
}
