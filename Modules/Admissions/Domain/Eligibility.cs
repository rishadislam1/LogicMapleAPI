namespace LogicMaple.Modules.Admissions.Domain;

public sealed record AssessmentMoney(decimal Amount, string Currency);
public sealed record AssessmentScore(string Test, string Scale, decimal? Overall, IeltsBands? Bands = null);

public sealed record ApplicantDetails(string? Citizenship = null, string? Residence = null, string? QualificationCountry = null,
    DegreeLevel? TargetLevel = null, DegreeLevel? PreviousLevel = null, string? Subject = null, string? GradeScale = null,
    decimal? Grade = null, AssessmentScore[]? Tests = null, int? WorkMonths = null, AssessmentMoney? Budget = null,
    AssessmentMoney? SponsorFunds = null, bool? MoiEvidence = null, string? Category = null, Guid? Specialization = null);

public sealed record EligibilityScope(string? Category = null, string? Citizenship = null, string? Residence = null,
    string? QualificationCountry = null, Guid? Specialization = null);

public sealed record EligibilityGate(string Metric, string Importance, string Operator, decimal? Amount, string? Value,
    string? Unit, EligibilityScope? Scope, bool Overrides, string Wording, Evidence Source, IeltsBands? Bands = null);
