using LogicMaple.Modules.Admissions.Domain;

namespace LogicMaple.Modules.Admissions.Application;

public sealed record AwardWrite(Guid? Id, int Revision, string Action, AwardDetails Details);
public sealed record AwardView(Guid Id, int Revision, string Action, AwardDetails Details);
public sealed record AwardPage(AwardView[] Items, int Total, int Page);
public sealed record FundingResult(AwardView Award, FundingDecision Decision);
public sealed record FundingRequest(FundingAnswers Answers, string? Query, string? Provider, int Page);
public sealed record FundingResults(FundingResult[] Items, int Total);

public static class AwardValidation
{
    private static bool Text(string? value, int limit = 200) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= limit && !value.Any(char.IsControl);
    private static bool Code(string s) => s is { Length: 2 } && s.All(char.IsAsciiLetterUpper);
    private static bool Website(string? value) => Text(value, 1024) && Uri.TryCreate(value, UriKind.Absolute, out var u)
        && u.Scheme == "https" && u.UserInfo.Length == 0 && !u.IsLoopback && u.HostNameType == UriHostNameType.Dns;

    public static void Check(FundingAnswers a)
    {
        if (a == null || a.Citizenship != null && !Code(a.Citizenship) || a.Age is < 0 or > 120 ||
            a.Grade is < 0 or > 10000 || a.GradeScale?.Length > 80 || a.WorkMonths is < 0 or > 1200)
            throw new InvalidProgramme("Check citizenship, age, grade and months worked.");
    }

    public static void Check(AwardDetails a)
    {
        if (a == null || !Text(a.Title) || a.Cycle is < 2000 or > 2200 || a.Provider == null ||
            !Text(a.Provider.Name) || !Text(a.Provider.Profile, 1000) || !Website(a.Provider.Website) || !Website(a.ApplicationUrl) ||
            a.Source == null || !Website(a.Source.OfficialSource?.OriginalString) || a.Source.CheckedOn == default ||
            a.Source.CheckedOn > DateOnly.FromDateTime(DateTime.UtcNow) || a.Quota is <= 0 or > 10000000 ||
            a.Programmes == null || a.Programmes.Length > 50 || a.Programmes.Contains(Guid.Empty) ||
            a.Programmes.Distinct().Count() != a.Programmes.Length)
            throw new InvalidProgramme("Check award, cycle, programme links, quota and official sources.");
        if (a.Funding is not ("full" or "partial" or "unknown") || a.Benefits == null || a.Benefits.Length > 30 ||
            a.Funding != "unknown" && a.Benefits.Length == 0 ||
            a.Benefits.Any(b => b == null || b.Kind is not ("tuition" or "stipend" or "travel" or "accommodation" or "other") ||
                !Text(b.Coverage, 500) || !Text(b.Basis) || b.Amount is <= 0 or > 1000000000000m ||
                (b.Amount == null ? b.Currency != null : b.Currency is not { Length: 3 } || !b.Currency.All(char.IsAsciiLetterUpper))))
            throw new InvalidProgramme("Specify actual benefits, basis and currency for every amount.");
        var r = a.Conditions;
        if (r == null || !Text(r.Wording, 1000) || r.Citizenships == null || r.Citizenships.Length > 250 ||
            !r.Citizenships.All(Code) || r.Citizenships.Distinct().Count() != r.Citizenships.Length ||
            r.MinAge is < 0 or > 120 || r.MaxAge is < 0 or > 120 || r.MinAge > r.MaxAge ||
            r.MinimumGrade is < 0 or > 10000 || r.MinimumGrade != null && !Text(r.GradeScale, 80) ||
            r.GradeScale?.Length > 80 || r.WorkMonths is < 0 or > 1200)
            throw new InvalidProgramme("Check eligibility conditions and grade scale.");
        var c = a.Call;
        if (c == null || !Text(c.Wording, 500) || c.Certainty is not ("confirmed" or "estimated" or "unknown") ||
            (c.Certainty == "unknown") != (c.Deadline == null) || c.Opens > c.Deadline ||
            (c.Deadline != null || c.Opens != null) && !Text(c.Zone, 100))
            throw new InvalidProgramme("Check deadline precision, dates and source zone.");
        if (c.Zone != null && !TimeZoneInfo.FindSystemTimeZoneById(c.Zone).HasIanaId)
            throw new InvalidProgramme("Use an IANA time zone.");
    }
}
