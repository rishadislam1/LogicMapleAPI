namespace LogicMaple.Modules.Admissions.Domain;

public sealed record AwardProvider(string Name, string Website, string Profile);
public sealed record AwardBenefit(string Kind, string Coverage, decimal? Amount, string? Currency, string Basis);
public sealed record AwardConditions(string[] Citizenships, int? MinAge, int? MaxAge, decimal? MinimumGrade,
    string? GradeScale, int? WorkMonths, string Wording, bool Complete);
public sealed record AwardCall(DateOnly? Opens, DateOnly? Deadline, string Certainty, string? Zone, string Wording);
public sealed record AwardDetails(string Title, int Cycle, AwardProvider Provider, string Funding, AwardBenefit[] Benefits,
    int? Quota, AwardConditions Conditions, AwardCall Call, Guid[] Programmes, string ApplicationUrl, Evidence Source);
public sealed record FundingAnswers(string? Citizenship, int? Age, decimal? Grade, string? GradeScale, int? WorkMonths);
public sealed record FundingDecision(string Status, string[] Failed, string[] Review);

public static class FundingRules
{
    public static FundingDecision Match(AwardDetails award, FundingAnswers input, DateTimeOffset now)
    {
        var rules = award.Conditions;
        var failed = new List<string>();
        var review = new List<string>();
        void Check(string field, bool? passes)
        {
            if (passes == null) review.Add(field);
            else if (!passes.Value) failed.Add(field);
        }
        if (!rules.Complete) review.Add("conditions");
        if (rules.Citizenships.Length > 0)
            Check("citizenship", input.Citizenship == null ? null : rules.Citizenships.Contains(input.Citizenship));
        if (rules.MinAge != null || rules.MaxAge != null)
            Check("age", input.Age == null ? null : input.Age >= (rules.MinAge ?? 0) && input.Age <= (rules.MaxAge ?? 120));
        if (rules.MinimumGrade != null)
            Check("grade", input.Grade == null || !string.Equals(input.GradeScale, rules.GradeScale, StringComparison.OrdinalIgnoreCase)
                ? null : input.Grade >= rules.MinimumGrade);
        if (rules.WorkMonths != null)
            Check("work", input.WorkMonths == null ? null : input.WorkMonths >= rules.WorkMonths);
        var call = award.Call;
        if (call.Certainty != "confirmed") review.Add("deadline");
        else
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(now, call.Zone!).DateTime);
            if (today < call.Opens) failed.Add("not-open");
            if (today > call.Deadline) failed.Add("closed");
        }
        return new(failed.Count > 0 ? "ineligible" : review.Count > 0 ? "review" : "eligible", [.. failed], [.. review]);
    }
}
