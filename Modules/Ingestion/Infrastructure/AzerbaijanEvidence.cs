using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class AzerbaijanEvidence
{
    // The teaching language is part of identity: each track keeps its own eligibility, fee and dates.
    private static readonly string[] Scope = ["authority-id", "programme-id", "admission-route", "application-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "AZ", SubjectKind: "programme", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = Scope.Concat(["international-eligibility", "eligibility-url"]);
        if (connector.Category != "programmes")
            required = required.Concat(["preparatory", "application-url", "date-status", "opens", "cutoff", "tuition-status",
                "tuition", "fee-period"]);
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) || maps["programme-language"].Kind != "language" ||
            connector.Category != "programmes" &&
            (maps["opens"] is not { Kind: "date", Zone: "Asia/Baku" } || maps["cutoff"] is not { Kind: "date", Zone: "Asia/Baku" } ||
             maps["tuition"] is not { Kind: "fee", Currency: "AZN" or "USD" or "EUR" }))
            throw new ReconciliationFailure("az-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("az-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown"))
            throw new ReconciliationFailure("az-missing-identity", 409);

        var eligibility = fields["international-eligibility"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (eligibility is not ("eligible" or "not-eligible" or "unknown"))
            throw new ReconciliationFailure("az-eligibility", 409);
        var evidence = fields["eligibility-url"].Value;
        if (eligibility != "unknown" && !SourceTerms.SafeUrl(evidence) || evidence != null && !SourceTerms.SafeUrl(evidence))
            throw new ReconciliationFailure("az-eligibility-evidence", 409);
        fields["international-eligibility"] = fields["international-eligibility"] with { Value = eligibility };

        if (fields.ContainsKey("date-status")) Intake(fields);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "az-v1-" + SnapshotExtractor.Hash(bytes), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }

    private static void Intake(Dictionary<string, FieldProposal> fields)
    {
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("az-application-url", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("az-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };
        var status = fields["date-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("az-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("az-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "az-date-" + status };
    }
}
