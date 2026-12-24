using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class SloveniaEvidence
{
    private static readonly HashSet<string> Languages = System.Globalization.CultureInfo
        .GetCultures(System.Globalization.CultureTypes.NeutralCultures)
        .Select(culture => culture.TwoLetterISOLanguageName).Where(code => code.Length == 2 && code != "iv").ToHashSet();
    private static readonly string[] Offering = ["provider-id", "awarding-body-id", "degree-level", "campus-id", "track-id"];
    private static readonly string[] Call = [.. Offering, "round-reference", "application-id", "intake-round", "applicant-scope",
        "citizenship-scope", "residency-scope", "qualification-country", "prior-level"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "SI", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var listing = connector.Category == "programmes";
        if (connector.SubjectKind != "programme" || connector.CampusColumn == null ||
            !(listing ? Offering : Call).Concat(["teaching-languages"])
                .All(k => maps.TryGetValue(k, out var map) && map.Kind == "text") ||
            (listing ? !maps.ContainsKey("official-site") :
                !new[] { "application-url", "round-url", "recognition-route", "recognition-url", "recognition-authority", "date-status", "opens", "cutoff", "tuition", "tuition-status", "fee-period" }.All(maps.ContainsKey) ||
                maps["opens"] is not { Kind: "date", Zone: "Europe/Ljubljana" } ||
                maps["cutoff"] is not { Kind: "date", Zone: "Europe/Ljubljana" } ||
                maps["tuition"] is not { Kind: "fee", Currency: "EUR" }))
            throw new ReconciliationFailure("si-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value?.Trim().ToLowerInvariant() is { Length: > 0 and <= 100 } value
            && value is not ("unknown" or "n/a") ? value : throw new ReconciliationFailure("si-scope-required", 409);
        var listing = profile.Category == "programmes";
        var keys = listing ? Offering : Call;
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus))
            throw new ReconciliationFailure("si-missing-identity", 409);

        // Source locale and required language tests do not establish the teaching language.
        var languages = fields["teaching-languages"].Value?.ToLowerInvariant()
            .Split('|', StringSplitOptions.TrimEntries).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (languages != null && languages.Any(code => !Languages.Contains(code)))
            throw new ReconciliationFailure("si-language-evidence", 409);
        var language = languages == null ? null : string.Join("|", languages);
        fields["teaching-languages"] = fields["teaching-languages"] with { Value = language };
        if (!SourceTerms.SafeUrl(fields[listing ? "official-site" : "application-url"].Value))
            throw new ReconciliationFailure("si-invalid-url", 409);
        // The public rule describes how to request recognition. No applicant decision is inferred.
        string? route = null;
        if (!listing)
        {
            if (Required("round-reference") != Required("intake-round") ||
                !SourceTerms.SafeUrl(fields["round-url"].Value))
                throw new ReconciliationFailure("si-round-evidence", 409);
            route = fields["recognition-route"].Value?.Trim().ToLowerInvariant() ?? "unknown";
            var proof = fields["recognition-url"].Value;
            if (route is not ("evs-with-application" or "prior-decision" or "institution" or "unknown") ||
                proof != null && !SourceTerms.SafeUrl(proof) ||
                route != "unknown" && (proof == null || Required("recognition-authority") == "none"))
                throw new ReconciliationFailure("si-recognition-evidence", 409);
            fields["recognition-route"] = fields["recognition-route"] with { Value = route };
        }

        ExtractedSubject Result()
        {
            var identity = JsonSerializer.SerializeToUtf8Bytes(new
            {
                subject.ExternalId,
                Campus = NormalizeEvidence.Key(subject.Campus),
                profile.Cycle,
                Scope = keys.Select(Required).ToArray(),
                language,
                route
            });
            return subject with { ExternalId = "si-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
        }
        if (listing) return Result();
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("si-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("si-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";

        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("si-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "si-date-" + status };

        return Result();
    }
}
