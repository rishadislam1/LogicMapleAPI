using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class NorthMacedoniaEvidence
{
    // Names and aliases are deliberately absent: a renamed listing is the same decision.
    private static readonly string[] Accreditation = ["authority-id", "accreditation-authority", "accreditation-type", "programme-id",
        "decision-number"];
    private static readonly string[] Programme = ["authority-id", "programme-id", "application-round", "applicant-scope",
        "citizenship-scope", "residency-scope", "qualification-country", "prior-level", "degree-level", "programme-language"];

    private static readonly string[] Names = ["name-mk", "name-sq"];

    public static bool Applies(CountryConnector? connector) => connector is { Country: "MK" } &&
        (connector is { SubjectKind: "institution", Category: "institutions" } ||
         connector is { SubjectKind: "programme", Category: "programmes" or "admissions" or "fees" });

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = connector.Category == "institutions"
            ? Accreditation.Concat(["decision", "period-status", "period-from", "period-until", "name-mk", "name-sq", "aliases", "register-url"])
            : connector.Category == "programmes" ? Programme.Concat(Names)
            : Programme.Concat(Names).Concat(["application-url", "date-status", "opens", "cutoff", "tuition-status", "tuition", "fee-period"]);
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) ||
            connector.Category == "institutions" && (maps["period-from"].Kind != "date" || maps["period-until"].Kind != "date") ||
            connector.Category != "institutions" && maps["programme-language"].Kind != "language" ||
            connector.Category is "admissions" or "fees" &&
            (maps["opens"] is not { Kind: "date", Zone: "Europe/Skopje" } || maps["cutoff"] is not { Kind: "date", Zone: "Europe/Skopje" } ||
             maps["tuition"] is not { Kind: "fee", Currency: "MKD" or "EUR" }))
            throw new ReconciliationFailure("mk-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        var identity = profile.Category == "institutions" ? Accreditation : Programme;
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("mk-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            identity.Any(k => Required(k) == "unknown"))
            throw new ReconciliationFailure("mk-missing-identity", 409);

        Scripts(fields);
        if (profile.Category == "institutions") Period(fields, profile.Cycle);
        else if (profile.Category != "programmes") Intake(fields);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Category,
            profile.Cycle,
            Scope = identity.Select(Required).ToArray()
        });
        return subject with { ExternalId = "mk-v1-" + SnapshotExtractor.Hash(bytes), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }

    // Each published name stays in its own script; a name in the wrong column is refused rather than transliterated.
    private static void Scripts(Dictionary<string, FieldProposal> fields)
    {
        static bool Cyrillic(char c) => c is >= '\u0400' and <= '\u04FF';
        var albanian = fields["name-sq"].Value;
        var macedonian = fields["name-mk"].Value;
        if (albanian == null && macedonian == null) throw new ReconciliationFailure("mk-name-required", 409);
        if (albanian != null && albanian.Any(Cyrillic) || macedonian != null && !macedonian.Any(Cyrillic))
            throw new ReconciliationFailure("mk-name-script", 409);
    }

    private static void Period(Dictionary<string, FieldProposal> fields, int cycle)
    {
        var type = fields["accreditation-type"].Value!.Trim().ToLowerInvariant();
        var programme = fields["programme-id"].Value!.Trim();
        if (type is not ("institutional" or "programme") || (type == "institutional") != programme.Equals("none", StringComparison.OrdinalIgnoreCase))
            throw new ReconciliationFailure("mk-accreditation-type", 409);
        fields["accreditation-type"] = fields["accreditation-type"] with { Value = type };
        var decision = fields["decision"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (decision is not ("positive" or "conditional" or "negative" or "unknown"))
            throw new ReconciliationFailure("mk-decision", 409);
        fields["decision"] = fields["decision"] with { Value = decision };
        if (!SourceTerms.SafeUrl(fields["register-url"].Value)) throw new ReconciliationFailure("mk-register-url", 409);
        foreach (var key in new[] { "period-from", "period-until" })
            if (fields[key].Value == null && !string.IsNullOrWhiteSpace(fields[key].Original))
                throw new ReconciliationFailure("mk-period-date", 409);

        var status = fields["period-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("mk-period-status", 409);
        var from = fields["period-from"].Value;
        var until = fields["period-until"].Value;
        if (from != null && until != null && string.CompareOrdinal(from, until) > 0)
            throw new ReconciliationFailure("mk-reversed-period", 409);
        if (status is "confirmed" or "expired" && (from == null || until == null)) status = "unknown";
        if (status == "confirmed" && string.CompareOrdinal(until, $"{cycle:D4}-01-01") < 0) status = "expired";
        fields["period-status"] = fields["period-status"] with { Value = status };
        if (status is "unknown" or "expected" or "disputed")
            foreach (var key in new[] { "period-from", "period-until" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "mk-period-" + status };
    }

    private static void Intake(Dictionary<string, FieldProposal> fields)
    {
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("mk-application-url", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("mk-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };
        var status = fields["date-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("mk-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("mk-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "mk-date-" + status };
    }
}
