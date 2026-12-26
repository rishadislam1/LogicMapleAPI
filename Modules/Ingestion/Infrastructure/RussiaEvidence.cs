using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class RussiaEvidence
{
    // Availability is evidence with a date, not identity: a suspension updates the same record.
    private static readonly string[] Scope = ["authority-id", "programme-id", "admission-route", "application-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    private static readonly string[] Zones = ["Europe/Kaliningrad", "Europe/Moscow", "Europe/Samara", "Asia/Yekaterinburg",
        "Asia/Omsk", "Asia/Novosibirsk", "Asia/Krasnoyarsk", "Asia/Irkutsk", "Asia/Yakutsk", "Asia/Vladivostok", "Asia/Kamchatka"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "RU", SubjectKind: "programme", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = Scope.Concat(["international-availability", "availability-url", "availability-checked", "access-status", "publication-status"]);
        if (connector.Category != "programmes")
            required = required.Concat(["application-url", "date-status", "opens", "cutoff", "tuition-status",
                "tuition", "fee-period"]);
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) || maps["programme-language"].Kind != "language" ||
            connector.Category != "programmes" &&
            (maps["opens"].Kind != "date" || !Zones.Contains(maps["opens"].Zone) ||
             maps["cutoff"].Kind != "date" || maps["cutoff"].Zone != maps["opens"].Zone ||
             maps["tuition"] is not { Kind: "fee", Currency: "RUB" or "USD" or "EUR" }))
            throw new ReconciliationFailure("ru-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("ru-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown"))
            throw new ReconciliationFailure("ru-missing-identity", 409);

        if (fields.ContainsKey("date-status")) Intake(fields);
        Availability(fields, profile.Cycle);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "ru-v1-" + SnapshotExtractor.Hash(bytes), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }

    private static void Availability(Dictionary<string, FieldProposal> fields, int cycle)
    {
        var state = fields["international-availability"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        var access = fields["access-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        var publication = fields["publication-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (state is not ("open" or "closed" or "suspended" or "unknown") || access is not ("open" or "restricted" or "unknown") ||
            publication is not ("published" or "restricted" or "unknown"))
            throw new ReconciliationFailure("ru-availability", 409);
        var url = fields["availability-url"].Value;
        var checkedOn = fields["availability-checked"].Value;
        if (state != "unknown" && (checkedOn == null || !SourceTerms.SafeUrl(url)) || url != null && !SourceTerms.SafeUrl(url) ||
            checkedOn == null && !string.IsNullOrWhiteSpace(fields["availability-checked"].Original))
            throw new ReconciliationFailure("ru-availability-evidence", 409);
        // A check older than the year before the intake says nothing about that intake.
        if (checkedOn != null && string.CompareOrdinal(checkedOn, $"{cycle - 1:D4}-01-01") < 0) state = "unknown";
        fields["international-availability"] = fields["international-availability"] with { Value = state };
        fields["access-status"] = fields["access-status"] with { Value = access };
        fields["publication-status"] = fields["publication-status"] with { Value = publication };
        if (!fields.ContainsKey("date-status")) return;
        // What an institution may not publish is withheld, not filled in from elsewhere.
        if (publication == "restricted")
        {
            fields["tuition-status"] = fields["tuition-status"] with { Value = "unknown" };
            fields["tuition"] = fields["tuition"] with { Value = null, Confidence = 0, Issue = "ru-publication-restricted" };
        }
        if (state == "open" && access == "open" && publication == "published") return;
        if (fields["date-status"].Value == "confirmed") fields["date-status"] = fields["date-status"] with { Value = "unknown" };
        foreach (var key in new[] { "opens", "cutoff" })
            fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "ru-intake-withheld" };
    }

    private static void Intake(Dictionary<string, FieldProposal> fields)
    {
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("ru-application-url", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("ru-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };
        var status = fields["date-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("ru-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("ru-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "ru-date-" + status };
    }
}
