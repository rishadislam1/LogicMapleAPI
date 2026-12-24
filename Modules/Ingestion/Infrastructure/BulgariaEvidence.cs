using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class BulgariaEvidence
{
    private static readonly HashSet<string> Languages = System.Globalization.CultureInfo
        .GetCultures(System.Globalization.CultureTypes.NeutralCultures)
        .Select(culture => culture.TwoLetterISOLanguageName).Where(code => code.Length == 2 && code != "iv").ToHashSet();
    private static readonly string[] Offering = ["provider-id", "awarding-body-id", "degree-level", "campus-id", "track-id"];
    private static readonly string[] Call = [.. Offering, "application-id", "intake-round", "applicant-scope",
        "citizenship-scope", "residency-scope", "qualification-country", "prior-level"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "BG", Category: "institutions" or "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (!new[] { "cyrillic-alias", "latin-alias" }.All(k => maps.TryGetValue(k, out var alias) && alias.Kind == "text"))
            throw new ReconciliationFailure("bg-alias-mapping-required");
        if (connector.Category == "institutions")
        {
            if (connector.SubjectKind != "institution" || !maps.ContainsKey("campus-id") ||
                maps.Keys.Any(k => k.StartsWith("accreditation-", StringComparison.Ordinal)))
                throw new ReconciliationFailure("bg-institution-scope");
            return;
        }
        var listing = connector.Category == "programmes";
        if (connector.SubjectKind != "programme" || connector.CampusColumn == null ||
            !(listing ? Offering : Call).Concat(["teaching-languages", "accreditation-status", "accreditation-track-id", "accreditation-url"])
                .All(k => maps.TryGetValue(k, out var map) && map.Kind == "text") ||
            (listing ? !maps.ContainsKey("official-site") :
                !new[] { "application-url", "date-status", "opens", "cutoff", "tuition", "tuition-status", "fee-period" }.All(maps.ContainsKey) ||
                maps["opens"] is not { Kind: "date", Zone: "Europe/Sofia" } ||
                maps["cutoff"] is not { Kind: "date", Zone: "Europe/Sofia" } ||
                maps["tuition"] is not { Kind: "fee", Currency: "EUR" }))
            throw new ReconciliationFailure("bg-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value?.Trim().ToLowerInvariant() is { Length: > 0 and <= 100 } value
            && value is not ("unknown" or "n/a") ? value : throw new ReconciliationFailure("bg-scope-required", 409);
        // Preserve source spelling and evidence. Never transliterate or use a display alias as a join key.
        var native = fields["cyrillic-alias"].Value?.Normalize();
        var latin = fields["latin-alias"].Value?.Normalize();
        if (native == null || !native.Any(c => c is >= '\u0400' and <= '\u04ff' && char.IsLetter(c)) ||
            latin != null && (!latin.Any(char.IsAsciiLetter) || latin.Any(c => c is >= '\u0400' and <= '\u04ff')) ||
            subject.Name.Normalize() != native && subject.Name.Normalize() != latin)
            throw new ReconciliationFailure("bg-alias-evidence", 409);
        fields["cyrillic-alias"] = fields["cyrillic-alias"] with { Value = native };
        fields["latin-alias"] = fields["latin-alias"] with { Value = latin };
        var institution = profile.Category == "institutions";
        var listing = profile.Category == "programmes";
        string[] keys = institution ? ["campus-id"] : listing ? Offering : Call;
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus))
            throw new ReconciliationFailure("bg-missing-identity", 409);

        string? language = null;
        if (institution) return Result();
        // Source locale and required language tests do not establish the teaching language.
        var languages = fields["teaching-languages"].Value?.ToLowerInvariant()
            .Split('|', StringSplitOptions.TrimEntries).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (languages != null && languages.Any(code => !Languages.Contains(code)))
            throw new ReconciliationFailure("bg-language-evidence", 409);
        language = languages == null ? null : string.Join("|", languages);
        fields["teaching-languages"] = fields["teaching-languages"] with { Value = language };
        if (!SourceTerms.SafeUrl(fields[listing ? "official-site" : "application-url"].Value))
            throw new ReconciliationFailure("bg-invalid-url", 409);
        var statusKey = "accreditation-status";
        var accreditation = fields[statusKey].Value?.Trim().ToLowerInvariant() ?? "unknown";
        var proof = fields["accreditation-url"].Value;
        var reference = fields["accreditation-track-id"].Value?.Trim().ToLowerInvariant();
        if (accreditation is not ("verified" or "expired" or "disputed" or "unknown" or "institution-only") ||
            proof != null && !SourceTerms.SafeUrl(proof) ||
            accreditation != "unknown" && proof == null ||
            reference != null && reference != Required("track-id") ||
            accreditation is "verified" or "expired" && reference == null ||
            accreditation == "institution-only" && reference != null)
            throw new ReconciliationFailure("bg-programme-accreditation", 409);
        fields[statusKey] = fields[statusKey] with { Value = accreditation };

        ExtractedSubject Result()
        {
            var identity = JsonSerializer.SerializeToUtf8Bytes(new
            {
                subject.ExternalId,

                profile.Cycle,
                Scope = keys.Select(Required).ToArray(),
                language
            });
            return subject with { ExternalId = "bg-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
        }
        if (listing) return Result();
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("bg-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("bg-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";

        if (status == "confirmed" && accreditation != "verified") status = "disputed";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("bg-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "bg-date-" + status };

        return Result();
    }
}
