using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class MaltaEvidence
{
    private static readonly string[] Offering = ["provider-id", "licence-id", "degree-level", "teaching-languages"];
    private static readonly string[] Call = [.. Offering, "application-id", "intake-round", "applicant-scope",
        "citizenship-scope", "residency-scope", "qualification-country", "prior-level"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "MT", SubjectKind: "programme", Category: "admissions" or "fees" or "programmes" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var programme = connector.Category == "programmes";
        var scope = programme ? Offering : Call;
        if (connector.CampusColumn == null ||
            !scope.Concat(["provider-status","provider-valid-until","provider-evidence-url","awarding-body-id",
                "award-country","award-status","award-evidence-url"]).All(maps.ContainsKey) ||
            maps["provider-valid-until"].Kind != "date" ||
            (programme ? !maps.ContainsKey("official-site") :
                !new[] { "application-url", "date-status", "opens", "cutoff", "tuition", "tuition-status", "fee-period" }.All(maps.ContainsKey) ||
                maps["opens"] is not { Kind: "date", Zone: "Europe/Malta" } ||
                maps["cutoff"] is not { Kind: "date", Zone: "Europe/Malta" } ||
                maps["tuition"] is not { Kind: "fee", Currency: "EUR" }))
            throw new ReconciliationFailure("mt-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("mt-scope-required", 409);
        var programme = profile.Category == "programmes";
        var keys = programme ? Offering : Call;
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            keys.Any(k => Required(k) is "unknown" or "n/a")) throw new ReconciliationFailure("mt-missing-identity", 409);
        var provider = Required("provider-status");
        var until = fields["provider-valid-until"].Value;
        var licensed = provider == "licensed";
        if (provider is not ("licensed" or "lapsed" or "suspended" or "unknown") ||
            !SourceTerms.SafeUrl(fields["provider-evidence-url"].Value) ||
            licensed && (until == null || string.CompareOrdinal(until, 0, $"{profile.Cycle}-01-01", 0, 10) < 0))
            throw new ReconciliationFailure("mt-provider-evidence", 409);
        fields["provider-status"] = fields["provider-status"] with { Value = provider };

        var award = fields["award-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        var issuer = fields["awarding-body-id"].Value?.Trim().ToLowerInvariant();
        var country = fields["award-country"].Value?.Trim().ToUpperInvariant();
        var proof = fields["award-evidence-url"].Value;
        var verified = award is "self" or "external";
        if (award is not ("self" or "external" or "unknown") ||
            proof != null && !SourceTerms.SafeUrl(proof) ||
            country != null && (country.Length != 2 || !country.All(char.IsAsciiLetterUpper)) ||
            verified && (issuer is null or "unknown" or "n/a" || country == null || proof == null ||
                (award == "self") != (issuer == Required("provider-id"))) ||
            award == "self" && country != "MT")
            throw new ReconciliationFailure("mt-award-evidence", 409);
        fields["award-status"] = fields["award-status"] with { Value = award };
        fields["award-country"] = fields["award-country"] with { Value = country };
        if (!SourceTerms.SafeUrl(fields[programme ? "official-site" : "application-url"].Value))
            throw new ReconciliationFailure("mt-invalid-url", 409);
        ExtractedSubject Result()
        {
            var identity = JsonSerializer.SerializeToUtf8Bytes(new
            {
                subject.ExternalId,
                Campus = NormalizeEvidence.Key(subject.Campus),
                profile.Cycle,
                Scope = keys.Select(Required).ToArray(),
                issuer,
                country
            });
            return subject with { ExternalId = "mt-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
        }
        if (programme) return Result();
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("mt-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("mt-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        // A delivery licence cannot substantiate the degree or its deadline.
        if (status == "confirmed" && (!licensed || !verified)) status = "disputed";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("mt-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "mt-date-" + status };

        return Result();
    }
}
