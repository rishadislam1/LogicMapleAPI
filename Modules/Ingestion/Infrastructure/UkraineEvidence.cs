using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class UkraineEvidence
{
    // Where a campus operates now is dated evidence, not identity: a move updates the same record.
    private static readonly string[] Scope = ["authority-id", "programme-id", "admission-route", "application-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "UA", SubjectKind: "programme", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = Scope.Concat(["current-city", "campus-status", "delivery-mode", "location-url", "location-checked"]);
        if (connector.Category != "programmes")
            required = required.Concat(["application-url", "date-status", "opens", "cutoff", "tuition-status",
                "tuition", "fee-period"]);
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) || maps["programme-language"].Kind != "language" ||
            connector.Category != "programmes" &&
            (maps["opens"] is not { Kind: "date", Zone: "Europe/Kyiv" } || maps["cutoff"] is not { Kind: "date", Zone: "Europe/Kyiv" } ||
             maps["tuition"] is not { Kind: "fee", Currency: "UAH" or "USD" or "EUR" }))
            throw new ReconciliationFailure("ua-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("ua-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown"))
            throw new ReconciliationFailure("ua-missing-identity", 409);

        if (fields.ContainsKey("date-status")) Intake(fields);
        Location(fields, profile.Cycle);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "ua-v1-" + SnapshotExtractor.Hash(bytes), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }

    private static void Location(Dictionary<string, FieldProposal> fields, int cycle)
    {
        var state = fields["campus-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        var mode = fields["delivery-mode"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (state is not ("operating" or "relocated" or "suspended" or "unknown") ||
            mode is not ("on-site" or "remote" or "mixed" or "unknown"))
            throw new ReconciliationFailure("ua-location", 409);
        var city = fields["current-city"].Value?.Trim();
        if (string.IsNullOrEmpty(city)) city = null;
        if (state == "relocated" && city == null || state is "suspended" or "unknown" && city != null)
            throw new ReconciliationFailure("ua-current-city", 409);
        var url = fields["location-url"].Value;
        var checkedOn = fields["location-checked"].Value;
        if ((state != "unknown" || mode != "unknown") && (checkedOn == null || url == null) || url != null && !SourceTerms.SafeUrl(url) ||
            checkedOn == null && !string.IsNullOrWhiteSpace(fields["location-checked"].Original))
            throw new ReconciliationFailure("ua-location-evidence", 409);
        if (checkedOn != null && string.CompareOrdinal(checkedOn, $"{cycle - 1:D4}-01-01") < 0)
            (state, mode, city) = ("unknown", "unknown", null);
        fields["campus-status"] = fields["campus-status"] with { Value = state };
        fields["delivery-mode"] = fields["delivery-mode"] with { Value = mode };
        fields["current-city"] = fields["current-city"] with { Value = city };
        if (!fields.ContainsKey("date-status") || state is "operating" or "relocated" && mode != "unknown") return;
        if (fields["date-status"].Value == "confirmed") fields["date-status"] = fields["date-status"] with { Value = "unknown" };
        foreach (var key in new[] { "opens", "cutoff" })
            fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "ua-campus-" + state };
    }

    private static void Intake(Dictionary<string, FieldProposal> fields)
    {
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("ua-application-url", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("ua-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };
        var status = fields["date-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("ua-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("ua-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "ua-date-" + status };
    }
}
