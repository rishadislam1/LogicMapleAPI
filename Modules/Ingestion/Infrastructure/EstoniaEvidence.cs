using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class EstoniaEvidence
{
    private static readonly string[] Scope = ["application-system", "authority-id", "application-id", "intake-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level", "programme-language"];

    private static string SystemOf(string url)
    {
        var host = new Uri(url).IdnHost.ToLowerInvariant();
        bool Under(string domain) => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
        return Under("sais.ee") ? "sais" : Under("dreamapply.com") ? "dreamapply" : Under("studyinestonia.ee") ? "portal" : "institution";
    }

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "EE", SubjectKind: "programme", Category: "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["tuition-status", "tuition", "fee-period", "fee-exception", "recognition-authority",
                "recognition-url", "application-url", "portal-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            maps["opens"] is not { Kind: "date", Zone: "Europe/Tallinn" } ||
            maps["cutoff"].Kind != "date" || maps["cutoff"].Zone != maps["opens"].Zone ||
            maps["tuition"] is not { Kind: "fee", Currency: "EUR" } || maps["programme-language"].Kind != "language")
            throw new ReconciliationFailure("ee-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("ee-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown")) throw new ReconciliationFailure("ee-missing-identity", 409);

        // Study in Estonia informs; applications go through SAIS, DreamApply or the institution.
        var system = Required("application-system");
        var link = fields["application-url"].Value;
        var portal = fields["portal-url"].Value;
        if (!SourceTerms.SafeUrl(link) || portal != null && !SourceTerms.SafeUrl(portal))
            throw new ReconciliationFailure("ee-application-url", 409);
        var actual = SystemOf(link!);
        if (system is not ("sais" or "dreamapply" or "institution") || actual != system ||
            portal != null && SystemOf(portal) is "sais" or "dreamapply")
            throw new ReconciliationFailure("ee-portal-application-mismatch", 409);
        fields["application-system"] = fields["application-system"] with { Value = system };

        var authority = fields["recognition-authority"].Value;
        var recognition = fields["recognition-url"].Value;
        if (authority != null && authority != "unknown" && !SourceTerms.SafeUrl(recognition) ||
            recognition != null && !SourceTerms.SafeUrl(recognition))
            throw new ReconciliationFailure("ee-recognition-evidence", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("ee-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("ee-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("ee-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "ee-date-" + status };

        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "ee-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }
}
