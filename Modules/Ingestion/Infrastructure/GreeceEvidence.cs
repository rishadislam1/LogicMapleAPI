using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class GreeceEvidence
{
    private static readonly HashSet<string> Languages = System.Globalization.CultureInfo
        .GetCultures(System.Globalization.CultureTypes.NeutralCultures)
        .Select(culture => culture.TwoLetterISOLanguageName).Where(code => code.Length == 2 && code != "iv").ToHashSet();
    private static readonly string[] Offering = ["provider-id", "awarding-body-id", "degree-level", "campus-id", "department-id", "track-id"];
    private static readonly string[] Call = [.. Offering, "application-id", "intake-round", "applicant-scope",
        "citizenship-scope", "residency-scope", "qualification-country", "prior-level"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "GR", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var listing = connector.Category == "programmes";
        if (connector.SubjectKind != "programme" || connector.CampusColumn == null ||
            !(listing ? Offering : Call).Concat(["teaching-languages", "language-url"])
                .All(k => maps.TryGetValue(k, out var map) && map.Kind == "text") ||
            (listing ? !maps.ContainsKey("official-site") :
                !new[] { "application-url", "call-status", "call-url", "call-reference", "date-status", "opens", "cutoff", "tuition", "tuition-status", "fee-period" }.All(maps.ContainsKey) ||
                maps["opens"] is not { Kind: "date", Zone: "Europe/Athens" } ||
                maps["cutoff"] is not { Kind: "date", Zone: "Europe/Athens" } ||
                maps["tuition"] is not { Kind: "fee", Currency: "EUR" }))
            throw new ReconciliationFailure("gr-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value?.Trim().ToLowerInvariant() is { Length: > 0 and <= 100 } value
            && value is not ("unknown" or "n/a") ? value : throw new ReconciliationFailure("gr-scope-required", 409);
        var listing = profile.Category == "programmes";
        var keys = listing ? Offering : Call;
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus))
            throw new ReconciliationFailure("gr-missing-identity", 409);

        // Source locale and required language tests do not establish the teaching language.
        var languages = fields["teaching-languages"].Value?.ToLowerInvariant()
            .Split('|', StringSplitOptions.TrimEntries).Distinct().Order(StringComparer.Ordinal).ToArray();
        var languageUrl = fields["language-url"].Value;
        if (languageUrl != null && !SourceTerms.SafeUrl(languageUrl) ||
            languages != null && (languageUrl == null || languages.Any(code =>
                !Languages.Contains(code))))
            throw new ReconciliationFailure("gr-language-evidence", 409);
        var language = languages == null ? null : string.Join("|", languages);
        fields["teaching-languages"] = fields["teaching-languages"] with { Value = language };
        if (!SourceTerms.SafeUrl(fields[listing ? "official-site" : "application-url"].Value))
            throw new ReconciliationFailure("gr-invalid-url", 409);
        ExtractedSubject Result()
        {
            var identity = JsonSerializer.SerializeToUtf8Bytes(new
            {
                subject.ExternalId,
                Campus = NormalizeEvidence.Key(subject.Campus),
                profile.Cycle,
                Scope = keys.Select(Required).ToArray(),
                language
            });
            return subject with { ExternalId = "gr-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
        }
        if (listing) return Result();
        var call = fields["call-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        var proof = fields["call-url"].Value;
        var reference = fields["call-reference"].Value?.Trim().ToLowerInvariant();
        if (call is not ("verified" or "expected" or "unknown" or "expired" or "disputed") ||
            proof != null && !SourceTerms.SafeUrl(proof) ||
            reference != null && reference != Required("application-id") ||
            call == "verified" && (proof == null || reference == null))
            throw new ReconciliationFailure("gr-call-evidence", 409);
        fields["call-status"] = fields["call-status"] with { Value = call };
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("gr-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("gr-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && call != "verified") status = call;
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("gr-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "gr-date-" + status };

        return Result();
    }
}
