using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class LatviaEvidence
{
    private static readonly string[] Scope = ["authority-id", "application-id", "intake-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "LV", SubjectKind: "programme", Category: "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["tuition-status", "tuition", "fee-period", "fee-exception", "recognition-authority",
                "recognition-url", "licence-status", "licence-number", "licence-valid-until",
                "licence-url", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            maps["opens"] is not { Kind: "date", Zone: "Europe/Riga" } ||
            maps["cutoff"].Kind != "date" || maps["cutoff"].Zone != maps["opens"].Zone ||
            maps["tuition"] is not { Kind: "fee", Currency: "EUR" } || maps["programme-language"].Kind != "language")
            throw new ReconciliationFailure("lv-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("lv-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown")) throw new ReconciliationFailure("lv-missing-identity", 409);

        // A programme is offered only under a current licence or accreditation, stated per teaching language.
        var licence = Required("licence-status");
        if (licence is not ("valid" or "expired" or "revoked" or "unknown"))
            throw new ReconciliationFailure("lv-licence-status", 409);
        var proof = fields["licence-url"].Value;
        var until = fields["licence-valid-until"].Value;
        if (proof != null && !SourceTerms.SafeUrl(proof) ||
            licence == "valid" && (proof == null || string.IsNullOrWhiteSpace(fields["licence-number"].Value) ||
                until != null && string.CompareOrdinal(until, 0, $"{profile.Cycle}-01-01", 0, 10) < 0))
            throw new ReconciliationFailure("lv-licence-evidence", 409);
        fields["licence-status"] = fields["licence-status"] with { Value = licence };

        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("lv-application-url", 409);
        var authority = fields["recognition-authority"].Value;
        var link = fields["recognition-url"].Value;
        if (authority != null && authority != "unknown" && !SourceTerms.SafeUrl(link) ||
            link != null && !SourceTerms.SafeUrl(link))
            throw new ReconciliationFailure("lv-recognition-evidence", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("lv-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("lv-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        // Without a valid licence no date is presented as confirmed.
        if (status == "confirmed" && licence != "valid") status = "disputed";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("lv-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "lv-date-" + status };

        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "lv-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }
}
