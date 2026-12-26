using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class AlbaniaEvidence
{
    // Identity parts that compare without regard to case. The programme identifier is kept exactly as published.
    private static readonly string[] Scope = ["admission-route", "programme-id-scheme", "authority-id", "application-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "AL", SubjectKind: "programme", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = Scope.Append("programme-id");
        if (connector.Category != "programmes")
            required = required.Concat(["tuition-status", "tuition", "fee-period", "fee-exception", "recognition-authority",
                "recognition-url", "application-url", "date-status", "opens", "cutoff"]);
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) || maps["programme-language"].Kind != "language" ||
            connector.Category != "programmes" &&
            (maps["opens"] is not { Kind: "date", Zone: "Europe/Tirane" } || maps["cutoff"] is not { Kind: "date", Zone: "Europe/Tirane" } ||
             maps["tuition"] is not { Kind: "fee", Currency: "ALL" or "EUR" }))
            throw new ReconciliationFailure("al-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("al-scope-required", 409);
        var programme = fields["programme-id"].Value?.Trim();
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            programme is not { Length: > 0 and <= 100 } || programme.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
            Scope.Any(k => Required(k) == "unknown")) throw new ReconciliationFailure("al-missing-identity", 409);

        // A central-portal programme code and a university's own code are different namespaces, never interchangeable.
        var route = Required("admission-route");
        var scheme = Required("programme-id-scheme");
        if ((route, scheme) is not (("central-portal", "u-albania") or ("institution-direct", "institution")) ||
            programme.Equals(fields["authority-id"].Value?.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new ReconciliationFailure("al-programme-identifier", 409);
        fields["admission-route"] = fields["admission-route"] with { Value = route };
        fields["programme-id-scheme"] = fields["programme-id-scheme"] with { Value = scheme };
        fields["programme-id"] = fields["programme-id"] with { Value = programme };

        if (fields.ContainsKey("date-status"))
        {
            if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("al-application-url", 409);
            var authority = fields["recognition-authority"].Value;
            var link = fields["recognition-url"].Value;
            if (authority != null && authority != "unknown" && !SourceTerms.SafeUrl(link) ||
                link != null && !SourceTerms.SafeUrl(link))
                throw new ReconciliationFailure("al-recognition-evidence", 409);
            var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
            if (fee is not ("charged" or "waived" or "unknown") ||
                fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
                fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
                throw new ReconciliationFailure("al-tuition-evidence", 409);
            fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

            var status = Required("date-status");
            if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
                throw new ReconciliationFailure("al-date-status", 409);
            if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
            if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
                string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
                throw new ReconciliationFailure("al-reversed-window", 409);
            fields["date-status"] = fields["date-status"] with { Value = status };
            if (status != "confirmed")
                foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "al-date-" + status };
        }

        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Programme = programme,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "al-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }
}
