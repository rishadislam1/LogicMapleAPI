using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class SanMarinoEvidence
{
    // Teaching site is part of identity; who awards the qualification is dated evidence about the record.
    private static readonly string[] Scope = ["authority-id", "programme-id", "campus-country", "admission-route", "application-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "SM", SubjectKind: "programme", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = Scope.Concat(["award-type", "award-partners", "italy-recognition", "award-url", "award-checked"]);
        if (connector.Category != "programmes")
            required = required.Concat(["application-url", "date-status", "opens", "cutoff", "tuition-status",
                "tuition", "fee-period"]);
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) || maps["programme-language"].Kind != "language" ||
            connector.Category != "programmes" &&
            (maps["opens"] is not { Kind: "date", Zone: "Europe/San_Marino" } || maps["cutoff"] is not { Kind: "date", Zone: "Europe/San_Marino" } ||
             maps["tuition"] is not { Kind: "fee", Currency: "EUR" }))
            throw new ReconciliationFailure("sm-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("sm-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown"))
            throw new ReconciliationFailure("sm-missing-identity", 409);

        if (fields.ContainsKey("date-status")) Intake(fields);
        Award(fields, profile.Cycle);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "sm-v1-" + SnapshotExtractor.Hash(bytes), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }

    private static void Award(Dictionary<string, FieldProposal> fields, int cycle)
    {
        var site = fields["campus-country"].Value?.Trim().ToUpperInvariant();
        if (site is not ("SM" or "IT")) throw new ReconciliationFailure("sm-campus-country", 409);
        fields["campus-country"] = fields["campus-country"] with { Value = site };
        var type = fields["award-type"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        // A partnership says nothing about recognition in Italy, so that answer is stated on its own.
        var italy = fields["italy-recognition"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (type is not ("joint" or "single" or "cooperation" or "unknown") || italy is not ("recognised" or "not-recognised" or "unknown"))
            throw new ReconciliationFailure("sm-award", 409);
        var partners = (fields["award-partners"].Value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (type is "joint" or "cooperation" && partners.Length == 0 || type == "single" && partners.Length > 0)
            throw new ReconciliationFailure("sm-award-partners", 409);
        var url = fields["award-url"].Value;
        var checkedOn = fields["award-checked"].Value;
        if ((type != "unknown" || italy != "unknown") && (checkedOn == null || url == null) || url != null && !SourceTerms.SafeUrl(url) ||
            checkedOn == null && !string.IsNullOrWhiteSpace(fields["award-checked"].Original))
            throw new ReconciliationFailure("sm-award-evidence", 409);
        if (checkedOn != null && string.CompareOrdinal(checkedOn, $"{cycle - 1:D4}-01-01") < 0)
        {
            (type, italy) = ("unknown", "unknown");
            partners = [];
        }
        fields["award-type"] = fields["award-type"] with { Value = type };
        fields["italy-recognition"] = fields["italy-recognition"] with { Value = italy };
        fields["award-partners"] = fields["award-partners"] with { Value = partners.Length == 0 ? null : string.Join(';', partners) };
    }

    private static void Intake(Dictionary<string, FieldProposal> fields)
    {
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("sm-application-url", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("sm-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };
        var status = fields["date-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("sm-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("sm-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "sm-date-" + status };
    }
}
