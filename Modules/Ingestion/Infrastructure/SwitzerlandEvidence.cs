using System.Text.Json;
using System.Text.RegularExpressions;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static partial class SwitzerlandEvidence
{
    private static readonly string[] Scope = ["institution-level", "canton", "authority-id", "application-id", "intake-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    [GeneratedRegex("^ch-(ag|ai|ar|be|bl|bs|fr|ge|gl|gr|ju|lu|ne|nw|ow|sg|sh|so|sz|tg|ti|ur|vd|vs|zg|zh)$")]
    private static partial Regex CantonCode();

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "CH", SubjectKind: "programme", Category: "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["tuition-status", "tuition", "fee-period", "fee-exception", "recognition-authority",
                "recognition-url", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            maps["opens"] is not { Kind: "date", Zone: "Europe/Zurich" } ||
            maps["cutoff"].Kind != "date" || maps["cutoff"].Zone != maps["opens"].Zone ||
            maps["tuition"] is not { Kind: "fee", Currency: "CHF" } || maps["programme-language"].Kind != "language")
            throw new ReconciliationFailure("ch-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("ch-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown")) throw new ReconciliationFailure("ch-missing-identity", 409);

        // Federal institutes and cantonal or intercantonal institutions are separate authorities.
        var level = Required("institution-level");
        var canton = Required("canton");
        var valid = level switch
        {
            "federal" => canton == "ch",
            "cantonal" or "intercantonal" => CantonCode().IsMatch(canton),
            _ => false
        };
        if (!valid) throw new ReconciliationFailure("ch-institution-level", 409);
        fields["institution-level"] = fields["institution-level"] with { Value = level };
        fields["canton"] = fields["canton"] with { Value = canton };

        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("ch-application-url", 409);
        var authority = fields["recognition-authority"].Value;
        var link = fields["recognition-url"].Value;
        if (authority != null && authority != "unknown" && !SourceTerms.SafeUrl(link) ||
            link != null && !SourceTerms.SafeUrl(link))
            throw new ReconciliationFailure("ch-recognition-evidence", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("ch-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("ch-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("ch-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "ch-date-" + status };

        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "ch-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }
}
