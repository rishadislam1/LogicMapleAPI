using System.Text.Json;
using System.Text.RegularExpressions;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static partial class SpainEvidence
{
    private static readonly string[] Authority = ["authority-level", "authority-id", "region", "applicant-scope",
        "citizenship-scope", "residency-scope", "qualification-country", "intake-round"];
    private static readonly string[] Programme = ["application-id", "prior-level", "degree-level", "programme-language"];

    [GeneratedRegex("^es-(an|ar|as|cn|cb|cl|cm|ct|ce|ex|ga|ib|ri|md|ml|mc|nc|pv|vc)$")]
    private static partial Regex RegionCode();

    [GeneratedRegex("^ruct-[0-9]{3}$")]
    private static partial Regex RegisterCode();

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "ES", SubjectKind: "programme", Category: "admissions" or "fees" or "scholarships" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = Authority.Concat(["application-url", "date-status", "opens", "cutoff"]).Concat(
            connector.Category == "scholarships"
                ? ["award-conditions"]
                : Programme.Concat(["tuition-status", "tuition", "fee-period", "fee-exception", "recognition-authority",
                    "recognition-url"]));
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) ||
            maps["opens"] is not { Kind: "date", Zone: "Europe/Madrid" or "Atlantic/Canary" } ||
            maps["cutoff"].Kind != "date" || maps["cutoff"].Zone != maps["opens"].Zone ||
            connector.Category != "scholarships" &&
            (maps["tuition"] is not { Kind: "fee", Currency: "EUR" } || maps["programme-language"].Kind != "language"))
            throw new ReconciliationFailure("es-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        var scope = profile.Category == "scholarships" ? Authority : Authority.Concat(Programme).ToArray();
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("es-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            scope.Any(k => Required(k) == "unknown")) throw new ReconciliationFailure("es-missing-identity", 409);

        // National register or call, regional portal and institution award are separate authorities.
        var level = Required("authority-level");
        var region = Required("region");
        var valid = level switch
        {
            "national" => region == "es",
            "regional" => RegionCode().IsMatch(region),
            "institution" => RegionCode().IsMatch(region) && RegisterCode().IsMatch(Required("authority-id")),
            _ => false
        };
        if (!valid) throw new ReconciliationFailure("es-authority-level", 409);
        fields["authority-level"] = fields["authority-level"] with { Value = level };
        fields["region"] = fields["region"] with { Value = region };

        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("es-application-url", 409);
        if (profile.Category != "scholarships")
        {
            var authority = fields["recognition-authority"].Value;
            var link = fields["recognition-url"].Value;
            if (authority != null && authority != "unknown" && !SourceTerms.SafeUrl(link) ||
                link != null && !SourceTerms.SafeUrl(link))
                throw new ReconciliationFailure("es-recognition-evidence", 409);
            var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
            if (fee is not ("charged" or "waived" or "unknown") ||
                fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
                fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
                throw new ReconciliationFailure("es-tuition-evidence", 409);
            fields["tuition-status"] = fields["tuition-status"] with { Value = fee };
        }

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("es-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        var zone = region == "es-cn" ? "[Atlantic/Canary]" : "[Europe/Madrid]";
        if (status == "confirmed" && new[] { fields["opens"].Value, fields["cutoff"].Value }
                .Any(value => value != null && value.Contains('[') && !value.EndsWith(zone, StringComparison.Ordinal)))
            throw new ReconciliationFailure("es-time-zone", 409);
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("es-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "es-date-" + status };

        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            profile.Category,
            Scope = scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "es-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }
}
