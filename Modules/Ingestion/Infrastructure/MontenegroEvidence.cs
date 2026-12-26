using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class MontenegroEvidence
{
    // A programme is identified by its code, not by any of its names; accreditation is dated evidence about it.
    private static readonly string[] Scope = ["authority-id", "programme-id", "admission-route", "application-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "ME", SubjectKind: "programme", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = Scope.Concat(["name-local", "name-en", "accreditation-status", "accreditation-url", "accreditation-checked"]);
        if (connector.Category != "programmes")
            required = required.Concat(["application-url", "date-status", "opens", "cutoff", "tuition-status",
                "tuition", "fee-period"]);
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) || maps["programme-language"].Kind != "language" ||
            connector.Category != "programmes" &&
            (maps["opens"] is not { Kind: "date", Zone: "Europe/Podgorica" } || maps["cutoff"] is not { Kind: "date", Zone: "Europe/Podgorica" } ||
             maps["tuition"] is not { Kind: "fee", Currency: "EUR" }))
            throw new ReconciliationFailure("me-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("me-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown"))
            throw new ReconciliationFailure("me-missing-identity", 409);

        if (fields.ContainsKey("date-status")) Intake(fields);
        Accreditation(fields, profile.Cycle);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "me-v1-" + SnapshotExtractor.Hash(bytes), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }

    private static void Accreditation(Dictionary<string, FieldProposal> fields, int cycle)
    {
        if (string.IsNullOrWhiteSpace(fields["name-local"].Value)) throw new ReconciliationFailure("me-local-name", 409);
        var state = fields["accreditation-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (state is not ("accredited" or "not-accredited" or "unknown"))
            throw new ReconciliationFailure("me-accreditation", 409);
        var url = fields["accreditation-url"].Value;
        var checkedOn = fields["accreditation-checked"].Value;
        if (state != "unknown" && (checkedOn == null || !SourceTerms.SafeUrl(url)) || url != null && !SourceTerms.SafeUrl(url) ||
            checkedOn == null && !string.IsNullOrWhiteSpace(fields["accreditation-checked"].Original))
            throw new ReconciliationFailure("me-accreditation-evidence", 409);
        if (checkedOn != null && string.CompareOrdinal(checkedOn, $"{cycle - 1:D4}-01-01") < 0) state = "unknown";
        fields["accreditation-status"] = fields["accreditation-status"] with { Value = state };
        if (!fields.ContainsKey("date-status") || state == "accredited") return;
        if (fields["date-status"].Value == "confirmed") fields["date-status"] = fields["date-status"] with { Value = "unknown" };
        foreach (var key in new[] { "opens", "cutoff" })
            fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "me-accreditation-" + state };
    }

    private static void Intake(Dictionary<string, FieldProposal> fields)
    {
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("me-application-url", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("me-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };
        var status = fields["date-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("me-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("me-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "me-date-" + status };
    }
}
