using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class LuxembourgEvidence
{
    private static readonly string[] Scope = ["teaching-languages", "authority-id", "application-id", "intake-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level",
        "degree-level"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "LU", SubjectKind: "programme", Category: "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["tuition-status", "tuition", "fee-period", "fee-exception", "recognition-authority",
                "recognition-url", "provider-status", "provider-valid-until", "provider-evidence-url",
                "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            maps["opens"] is not { Kind: "date", Zone: "Europe/Luxembourg" } ||
            maps["cutoff"].Kind != "date" || maps["cutoff"].Zone != maps["opens"].Zone ||
            maps["tuition"] is not { Kind: "fee", Currency: "EUR" })
            throw new ReconciliationFailure("lu-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        // One programme can be taught in several languages: keep them as one ordered set.
        var languages = (fields["teaching-languages"].Value ?? "").ToLowerInvariant()
            .Split([',', ';', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        if (languages.Length == 0 || languages.Any(code => code is not ("de" or "en" or "fr" or "lb")))
            throw new ReconciliationFailure("lu-teaching-languages", 409);
        fields["teaching-languages"] = fields["teaching-languages"] with { Value = string.Join(",", languages) };
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("lu-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown")) throw new ReconciliationFailure("lu-missing-identity", 409);

        // Recognition belongs to the provider and programme; an accreditation has an end date.
        var provider = Required("provider-status");
        if (provider is not ("recognised" or "accredited" or "lapsed" or "unknown"))
            throw new ReconciliationFailure("lu-provider-status", 409);
        var proof = fields["provider-evidence-url"].Value;
        var until = fields["provider-valid-until"].Value;
        if (proof != null && !SourceTerms.SafeUrl(proof) ||
            provider is "recognised" or "accredited" && proof == null ||
            provider == "accredited" && (until == null || string.CompareOrdinal(until, 0, $"{profile.Cycle}-01-01", 0, 10) < 0))
            throw new ReconciliationFailure("lu-provider-evidence", 409);
        fields["provider-status"] = fields["provider-status"] with { Value = provider };

        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("lu-application-url", 409);
        var authority = fields["recognition-authority"].Value;
        var link = fields["recognition-url"].Value;
        if (authority != null && authority != "unknown" && !SourceTerms.SafeUrl(link) ||
            link != null && !SourceTerms.SafeUrl(link))
            throw new ReconciliationFailure("lu-recognition-evidence", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("lu-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("lu-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        // A lapsed or unverified provider confirms no date.
        if (status == "confirmed" && provider is not ("recognised" or "accredited")) status = "disputed";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("lu-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "lu-date-" + status };

        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "lu-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }
}
