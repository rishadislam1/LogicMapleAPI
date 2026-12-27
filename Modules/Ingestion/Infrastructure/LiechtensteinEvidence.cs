using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class LiechtensteinEvidence
{
    private static readonly string[] Delivery = ["provider-id", "campus-jurisdiction", "authority-id", "award-country", "degree-level"];
    private static readonly string[] Scope = [.. Delivery, "teaching-languages", "application-id", "intake-round",
        "applicant-scope", "citizenship-scope", "residency-scope", "qualification-country", "prior-level"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "LI", SubjectKind: "programme", Category: "admissions" or "fees" or "programmes" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.Category == "programmes")
        {
            if (connector.CampusColumn == null || !Delivery.Concat(["programme-language", "official-site"]).All(maps.ContainsKey))
                throw new ReconciliationFailure("li-programme-mapping-required");
            return;
        }
        if (connector.CampusColumn == null ||
            !Scope.Concat(["tuition-status", "tuition", "fee-period", "fee-exception", "recognition-authority",
                "recognition-url", "provider-status", "provider-valid-until", "provider-evidence-url",
                "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            maps["opens"] is not { Kind: "date", Zone: "Europe/Vaduz" } ||
            maps["cutoff"].Kind != "date" || maps["cutoff"].Zone != maps["opens"].Zone ||
            maps["tuition"] is not { Kind: "fee", Currency: "CHF" or "EUR" })
            throw new ReconciliationFailure("li-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Country(string key)
        {
            var code = fields[key].Value?.Trim().ToUpperInvariant();
            if (code is not { Length: 2 } || !code.All(char.IsAsciiLetterUpper))
                throw new ReconciliationFailure("li-jurisdiction-required", 409);
            try
            {
                if (new System.Globalization.RegionInfo(code).TwoLetterISORegionName != code)
                    throw new ArgumentException();
            }
            catch (ArgumentException) { throw new ReconciliationFailure("li-invalid-jurisdiction", 409); }
            fields[key] = fields[key] with { Value = code };
            return code;
        }
        var host = Country("campus-jurisdiction");
        var issuer = Country("award-country");
        // Residence, mobility and public sponsorship alone do not confer an LI award.
        if (host != "LI" && issuer != "LI") throw new ReconciliationFailure("li-no-delivery-or-award", 409);
        var programme = profile.Category == "programmes";
        string[] keys = programme ? [.. Delivery, "programme-language"] : Scope;
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("li-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            keys.Any(k => Required(k) is "unknown" or "n/a")) throw new ReconciliationFailure("li-missing-identity", 409);
        ExtractedSubject Result()
        {
            var identity = JsonSerializer.SerializeToUtf8Bytes(new
            {
                subject.ExternalId,
                Campus = NormalizeEvidence.Key(subject.Campus),
                profile.Cycle,
                Scope = keys.Select(Required).ToArray()
            });
            return subject with { ExternalId = "li-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
        }
        if (programme)
        {
            if (!SourceTerms.SafeUrl(fields["official-site"].Value)) throw new ReconciliationFailure("li-programme-url", 409);
            return Result();
        }
        // One programme can be taught in several languages: keep them as one ordered set.
        var languages = (fields["teaching-languages"].Value ?? "").ToLowerInvariant()
            .Split([',', ';', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        if (languages.Length == 0 || languages.Any(code => code.Length != 2 || !code.All(char.IsAsciiLetterLower) || !System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.NeutralCultures).Any(c => c.TwoLetterISOLanguageName == code)))
            throw new ReconciliationFailure("li-teaching-languages", 409);
        fields["teaching-languages"] = fields["teaching-languages"] with { Value = string.Join(",", languages) };
        // Recognition belongs to the provider and programme; an accreditation has an end date.
        var provider = Required("provider-status");
        if (provider is not ("recognised" or "accredited" or "lapsed" or "unknown"))
            throw new ReconciliationFailure("li-provider-status", 409);
        var proof = fields["provider-evidence-url"].Value;
        var until = fields["provider-valid-until"].Value;
        if (proof != null && !SourceTerms.SafeUrl(proof) ||
            provider is "recognised" or "accredited" && proof == null ||
            provider == "accredited" && until == null ||
            provider is "recognised" or "accredited" && until != null && string.CompareOrdinal(until, 0, $"{profile.Cycle}-01-01", 0, 10) < 0)
            throw new ReconciliationFailure("li-provider-evidence", 409);
        fields["provider-status"] = fields["provider-status"] with { Value = provider };

        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("li-application-url", 409);
        var authority = fields["recognition-authority"].Value;
        var link = fields["recognition-url"].Value;
        if (authority != null && authority != "unknown" && !SourceTerms.SafeUrl(link) ||
            link != null && !SourceTerms.SafeUrl(link))
            throw new ReconciliationFailure("li-recognition-evidence", 409);
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("li-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("li-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        // A lapsed or unverified provider confirms no date.
        if (status == "confirmed" && provider is not ("recognised" or "accredited")) status = "disputed";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("li-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "li-date-" + status };

        return Result();
    }
}
