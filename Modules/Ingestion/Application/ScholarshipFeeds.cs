namespace LogicMaple.Modules.Ingestion.Application;

// Licensed partner exports. A profile describes the columns only. The registry and
// acquisition gate must still authorize the exact source, revision, URL and fields.
public sealed record ScholarshipFeed(string Scheme, string Country, Guid Source, int RightsRevision,
    string EvidenceUrl, int Cycle, string Format, string Locale)
{
    public RefreshProfile Profile()
    {
        var columns = Scheme switch
        {
            "erasmus-mundus" => ("joint_master", "project_id", "scholarship", "consortium"),
            "stipendium-hungaricum" when Country == "HU" => ("study_programme", "programme_id", "award", "host"),
            "romania-mfa" when Country == "RO" => ("programme", "programme_id", "scholarship", "university"),
            _ => throw new ArgumentException("Unsupported scholarship scheme or destination.")
        };
        if (Source == Guid.Empty || RightsRevision < 1 || Cycle is < 2000 or > 2100 ||
            Format is not ("csv" or "json" or "api") || !Uri.TryCreate(EvidenceUrl, UriKind.Absolute, out var url) ||
            url.Scheme != "https" || url.UserInfo.Length != 0)
            throw new ArgumentException("Invalid scholarship feed.");
        var fields = new FieldMapping[]
        {
            new(columns.Item3, "title", "text", null, null),
            new(columns.Item4, "provider", "text", null, null),
            new("coverage", "coverage", "text", null, null),
            new("eligibility", "eligibility", "condition", null, null),
            new("deadline_wording", "deadline-wording", "text", null, null),
            new("application_url", "application-url", "text", null, null)
        };
        return new(new CountryConnector(1, 1, Country, Source, RightsRevision, EvidenceUrl, Format, Locale,
            "scholarships", Cycle, columns.Item1, columns.Item2, null, null, fields, "programme"),
            24, ["title", "provider", "application-url"]);
    }
}
