using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class TurkiyeEvidence
{
    // The calendar type is part of identity: a scholarship window and a university call are different records.
    private static readonly string[] Scope = ["authority-id", "programme-id", "calendar-type", "admission-route", "application-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "TR", SubjectKind: "programme", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = Scope.Concat(["calendar-url", "calendar-checked"]);
        if (connector.Category != "programmes")
            required = required.Concat(["application-url", "date-status", "opens", "cutoff", "tuition-status",
                "tuition", "fee-period"]);
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) || maps["programme-language"].Kind != "language" ||
            connector.Category != "programmes" &&
            (maps["opens"] is not { Kind: "date", Zone: "Europe/Istanbul" } || maps["cutoff"] is not { Kind: "date", Zone: "Europe/Istanbul" } ||
             maps["tuition"] is not { Kind: "fee", Currency: "TRY" or "USD" or "EUR" }))
            throw new ReconciliationFailure("tr-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("tr-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown"))
            throw new ReconciliationFailure("tr-missing-identity", 409);

        if (fields.ContainsKey("date-status")) Intake(fields);
        Calendar(fields, profile.Cycle);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "tr-v1-" + SnapshotExtractor.Hash(bytes), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }

    private static void Calendar(Dictionary<string, FieldProposal> fields, int cycle)
    {
        var type = fields["calendar-type"].Value?.Trim().ToLowerInvariant();
        if (type is not ("university-admission" or "government-scholarship")) throw new ReconciliationFailure("tr-calendar-type", 409);
        fields["calendar-type"] = fields["calendar-type"] with { Value = type };
        var url = fields["calendar-url"].Value;
        var checkedOn = fields["calendar-checked"].Value;
        if (url != null && !SourceTerms.SafeUrl(url) || checkedOn == null && !string.IsNullOrWhiteSpace(fields["calendar-checked"].Original))
            throw new ReconciliationFailure("tr-calendar-evidence", 409);
        if (!fields.ContainsKey("date-status")) return;
        if (type == "government-scholarship" && (fields["tuition-status"].Value == "charged" || fields["tuition"].Value != null))
            throw new ReconciliationFailure("tr-scholarship-tuition", 409);
        if (fields["date-status"].Value != "confirmed") return;
        if (url == null || checkedOn == null) throw new ReconciliationFailure("tr-calendar-evidence", 409);
        if (string.CompareOrdinal(checkedOn, $"{cycle - 1:D4}-01-01") >= 0) return;
        fields["date-status"] = fields["date-status"] with { Value = "unknown" };
        foreach (var key in new[] { "opens", "cutoff" })
            fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "tr-calendar-stale" };
    }

    private static void Intake(Dictionary<string, FieldProposal> fields)
    {
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("tr-application-url", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("tr-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };
        var status = fields["date-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("tr-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("tr-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "tr-date-" + status };
    }
}
