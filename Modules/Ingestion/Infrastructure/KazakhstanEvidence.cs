using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class KazakhstanEvidence
{
    // The official register code identifies a programme; its standing is dated evidence, not identity.
    private static readonly string[] Scope = ["authority-id", "register-authority", "register-code", "admission-route", "application-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "KZ", SubjectKind: "programme", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = Scope.Concat(["register-status", "register-url", "register-checked", "campus-region"]);
        if (connector.Category != "programmes")
            required = required.Concat(["application-url", "date-status", "opens", "cutoff", "tuition-status",
                "tuition", "fee-period"]);
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) || maps["programme-language"].Kind != "language" ||
            connector.Category != "programmes" &&
            (maps["opens"] is not { Kind: "date", Zone: "Asia/Almaty" } || maps["cutoff"] is not { Kind: "date", Zone: "Asia/Almaty" } ||
             maps["tuition"] is not { Kind: "fee", Currency: "KZT" or "USD" or "EUR" }))
            throw new ReconciliationFailure("kz-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("kz-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown"))
            throw new ReconciliationFailure("kz-missing-identity", 409);

        if (fields.ContainsKey("date-status")) Intake(fields);
        Register(fields, profile.Cycle);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "kz-v1-" + SnapshotExtractor.Hash(bytes), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }

    private static void Register(Dictionary<string, FieldProposal> fields, int cycle)
    {
        var state = fields["register-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        // Kazakhstan spans two continents, so the region is stated for the campus and never assumed.
        var region = fields["campus-region"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (state is not ("listed" or "suspended" or "removed" or "unknown") || region is not ("europe" or "asia" or "unknown"))
            throw new ReconciliationFailure("kz-register", 409);
        var url = fields["register-url"].Value;
        var checkedOn = fields["register-checked"].Value;
        if (state != "unknown" && (checkedOn == null || !SourceTerms.SafeUrl(url)) || url != null && !SourceTerms.SafeUrl(url) ||
            checkedOn == null && !string.IsNullOrWhiteSpace(fields["register-checked"].Original))
            throw new ReconciliationFailure("kz-register-evidence", 409);
        if (checkedOn != null && string.CompareOrdinal(checkedOn, $"{cycle - 1:D4}-01-01") < 0) state = "unknown";
        fields["register-status"] = fields["register-status"] with { Value = state };
        fields["campus-region"] = fields["campus-region"] with { Value = region };
        if (!fields.ContainsKey("date-status") || state == "listed") return;
        if (fields["date-status"].Value == "confirmed") fields["date-status"] = fields["date-status"] with { Value = "unknown" };
        foreach (var key in new[] { "opens", "cutoff" })
            fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "kz-register-" + state };
    }

    private static void Intake(Dictionary<string, FieldProposal> fields)
    {
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("kz-application-url", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("kz-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };
        var status = fields["date-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("kz-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("kz-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        // Kazakhstan has used UTC+5 everywhere since 1 March 2024; some hosts still carry +06:00 for Almaty.
        foreach (var key in new[] { "opens", "cutoff" })
            if (fields[key].Value is { } moment && string.CompareOrdinal(moment, "2024-03-01") >= 0)
                fields[key] = fields[key] with { Value = moment.Replace("+06:00 [Asia/Almaty]", "+05:00 [Asia/Almaty]", StringComparison.Ordinal) };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "kz-date-" + status };
    }
}
