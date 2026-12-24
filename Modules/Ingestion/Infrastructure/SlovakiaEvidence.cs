using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class SlovakiaEvidence
{
    private static readonly HashSet<string> Languages = System.Globalization.CultureInfo
        .GetCultures(System.Globalization.CultureTypes.NeutralCultures)
        .Select(culture => culture.TwoLetterISOLanguageName).Where(code => code.Length == 2 && code != "iv").ToHashSet();
    private static readonly string[] Offering = ["provider-id", "awarding-body-id", "degree-level", "campus-id", "track-id", "catalogue-id"];
    private static readonly string[] Call = [.. Offering, "round-reference", "application-id", "intake-round", "applicant-scope",
        "citizenship-scope", "residency-scope", "qualification-country", "prior-level"];

    private static readonly string[] Funding = ["authority-id", "scheme-id", "intake-round", "applicant-scope",
        "citizenship-scope", "residency-scope", "qualification-country"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "SK", Category: "scholarships" or "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var listing = connector.Category == "programmes";
        var funding = connector.Category == "scholarships";
        var keys = funding ? Funding : listing ? Offering : Call;
        bool CrossesSourceBoundary(string name) => funding
            ? name.StartsWith("tuition", StringComparison.OrdinalIgnoreCase) ||
              name.StartsWith("catalogue-", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("fee-period", StringComparison.OrdinalIgnoreCase)
            : name.StartsWith("award-", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("scheme-id", StringComparison.OrdinalIgnoreCase);
        if (connector.SubjectKind != "programme" || !funding && connector.CampusColumn == null ||
            !keys.Append("source-role").All(k => maps.TryGetValue(k, out var map) && map.Kind == "text") ||
            connector.Fields.Any(map => CrossesSourceBoundary(map.Field) || CrossesSourceBoundary(map.Column)) ||
            !funding && (!maps.ContainsKey("teaching-languages") || !maps.ContainsKey("catalogue-url")) ||
            (listing ? !maps.ContainsKey("official-site") :
                !new[] { "application-url", "date-status", "opens", "cutoff" }.All(maps.ContainsKey) ||
                maps["opens"] is not { Kind: "date", Zone: "Europe/Bratislava" } ||
                maps["cutoff"] is not { Kind: "date", Zone: "Europe/Bratislava" } ||
                (funding ? !new[] { "award-period", "award-conditions", "award-coverage" }.All(maps.ContainsKey) ||
                    maps["award-amount"] is not { Kind: "fee", Currency: "EUR" }
                    : !new[] { "tuition-status", "fee-period", "round-reference", "round-url" }.All(maps.ContainsKey) ||
                    maps["tuition"] is not { Kind: "fee", Currency: "EUR" })))
            throw new ReconciliationFailure("sk-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value?.Trim().ToLowerInvariant() is { Length: > 0 and <= 100 } value
            && value is not ("unknown" or "n/a") ? value : throw new ReconciliationFailure("sk-scope-required", 409);
        var listing = profile.Category == "programmes";
        var funding = profile.Category == "scholarships";
        var keys = funding ? Funding : listing ? Offering : Call;
        var role = Required("source-role");
        if (role != (funding ? "scholarship" : "catalogue") || string.IsNullOrWhiteSpace(subject.ExternalId) ||
            !SourceTerms.SafeUrl(fields[listing ? "official-site" : "application-url"].Value))
            throw new ReconciliationFailure("sk-source-role", 409);

        string? language = null;
        if (funding)
        {
            var amountField = fields["award-amount"];
            if (amountField.Value != null && (fields["award-period"].Value == null || amountField.Value.EndsWith(" 0", StringComparison.Ordinal)) ||
                amountField.Value == null && !string.IsNullOrWhiteSpace(amountField.Original))
                throw new ReconciliationFailure("sk-award-evidence", 409);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(subject.Campus) || !SourceTerms.SafeUrl(fields["catalogue-url"].Value) ||
                !listing && (Required("round-reference") != Required("intake-round") ||
                    !SourceTerms.SafeUrl(fields["round-url"].Value)))
                throw new ReconciliationFailure("sk-catalogue-evidence", 409);
            var languages = fields["teaching-languages"].Value?.ToLowerInvariant()
                .Split('|', StringSplitOptions.TrimEntries).Distinct().Order(StringComparer.Ordinal).ToArray();
            if (languages != null && languages.Any(code => !Languages.Contains(code)))
                throw new ReconciliationFailure("sk-language-evidence", 409);
            language = languages == null ? null : string.Join("|", languages);
            fields["teaching-languages"] = fields["teaching-languages"] with { Value = language };
        }

        ExtractedSubject Result()
        {
            var identity = JsonSerializer.SerializeToUtf8Bytes(new
            {
                subject.ExternalId,
                Campus = NormalizeEvidence.Key(subject.Campus ?? ""),
                profile.Cycle,
                Scope = keys.Select(Required).ToArray(),
                language,
                role
            });
            return subject with { ExternalId = "sk-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
        }
        if (listing) return Result();
        if (!funding)
        {
            var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
            if (fee is not ("charged" or "waived" or "unknown") ||
                fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
                fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
                throw new ReconciliationFailure("sk-tuition-evidence", 409);
            fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        }
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("sk-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";

        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("sk-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "sk-date-" + status };

        return Result();
    }
}
