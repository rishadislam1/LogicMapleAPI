using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class BelgiumEvidence
{
    private static readonly string[] Scope = ["community","authority-id","application-id","applicant-scope","citizenship-scope",
        "residency-scope","qualification-country","prior-level","intake-round","degree-level","programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "BE", SubjectKind: "programme", Category: "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (connector.Country != "BE") return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        // Visa rules are federal; every other category belongs to one language community.
        if (connector.Category != "visa" && !maps.ContainsKey("community"))
            throw new ReconciliationFailure("be-community-mapping-required");
        if (!Applies(connector)) return;
        if (connector.CampusColumn == null ||
            !Scope.Concat(["tuition-status","tuition","fee-period","fee-exception","recognition-authority",
                "recognition-url","application-url","date-status","opens","cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff" }.Any(k => maps[k] is not { Kind: "date", Zone: "Europe/Brussels" }) ||
            maps["tuition"] is not { Kind: "fee", Currency: "EUR" } || maps["programme-language"].Kind != "language")
            throw new ReconciliationFailure("be-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("be-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown")) throw new ReconciliationFailure("be-missing-identity", 409);
        var community = Required("community");
        var equivalence = community switch
        {
            "flemish" => "naric-vlaanderen",
            "french" => "fwb-equivalences",
            "german-speaking" => "dg-ostbelgien",
            _ => throw new ReconciliationFailure("be-community", 409)
        };
        fields["community"] = fields["community"] with { Value = community };
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("be-application-url", 409);
        var authority = fields["recognition-authority"].Value?.Trim().ToLowerInvariant();
        var link = fields["recognition-url"].Value;
        if (authority is not (null or "unknown") && (authority != equivalence || !SourceTerms.SafeUrl(link)) ||
            link != null && !SourceTerms.SafeUrl(link))
            throw new ReconciliationFailure("be-recognition-evidence", 409);
        fields["recognition-authority"] = fields["recognition-authority"] with { Value = authority };
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("be-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("be-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("be-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "be-date-" + status };
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "be-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }
}
