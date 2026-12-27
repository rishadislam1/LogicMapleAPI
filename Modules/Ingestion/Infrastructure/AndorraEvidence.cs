using System.Globalization;
using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class AndorraEvidence
{
    // The page's own language is deliberately absent: a translated page is the same programme.
    private static readonly string[] Scope = ["authority-id", "award-type", "andorra-award", "partner-country", "partner-authority",
        "partner-award", "delivery", "application-round", "applicant-scope", "citizenship-scope", "residency-scope",
        "qualification-country", "prior-level", "degree-level", "programme-language"];
    private static readonly string[] Partner = ["partner-country", "partner-authority", "partner-award"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "AD", SubjectKind: "programme", Category: "programmes" or "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var required = Scope.Append("page-language");
        if (connector.Category != "programmes")
            required = required.Concat(["credits", "tuition-status", "tuition", "fee-period", "partner-fee", "recognition-authority",
                "recognition-url", "application-url", "date-status", "opens", "cutoff"]);
        if (connector.CampusColumn == null || !required.All(maps.ContainsKey) || maps["programme-language"].Kind != "language" ||
            maps["page-language"].Kind != "language" || connector.Category != "programmes" &&
            (maps["opens"] is not { Kind: "date", Zone: "Europe/Andorra" } || maps["cutoff"] is not { Kind: "date", Zone: "Europe/Andorra" } ||
             maps["tuition"] is not { Kind: "fee", Currency: "EUR" }))
            throw new ReconciliationFailure("ad-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("ad-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Append("page-language").Any(k => Required(k) == "unknown"))
            throw new ReconciliationFailure("ad-missing-identity", 409);

        // A cross-border award names a second, foreign authority. A single award names none.
        var type = Required("award-type");
        var partners = Partner.Select(Required).ToArray();
        var single = type == "single" && partners.All(x => x == "none");
        var shared = type is "double" or "joint" && partners.All(x => x != "none") &&
            partners[0].Length == 2 && partners[0].All(char.IsAsciiLetterLower) && partners[0] != "ad" &&
            partners[1] != Required("authority-id");
        if (!single && !shared) throw new ReconciliationFailure("ad-award-evidence", 409);
        fields["award-type"] = fields["award-type"] with { Value = type };
        if (shared) fields["partner-country"] = fields["partner-country"] with { Value = partners[0].ToUpperInvariant() };
        if (Required("delivery") is not ("presential" or "virtual" or "blended")) throw new ReconciliationFailure("ad-delivery", 409);
        if (single && fields.TryGetValue("partner-credits", out var extra) && extra.Value != null)
            throw new ReconciliationFailure("ad-award-evidence", 409);
        foreach (var key in new[] { "credits", "partner-credits" })
            if (fields.TryGetValue(key, out var credits) && credits.Value != null &&
                !(int.TryParse(credits.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 480))
                throw new ReconciliationFailure("ad-credits", 409);

        if (fields.ContainsKey("date-status"))
        {
            if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("ad-application-url", 409);
            var authority = fields["recognition-authority"].Value;
            var link = fields["recognition-url"].Value;
            if (authority != null && authority != "unknown" && !SourceTerms.SafeUrl(link) || link != null && !SourceTerms.SafeUrl(link))
                throw new ReconciliationFailure("ad-recognition-evidence", 409);
            var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
            if (fee is not ("charged" or "waived" or "unknown") ||
                fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
                fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
                throw new ReconciliationFailure("ad-tuition-evidence", 409);
            fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

            var status = Required("date-status");
            if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
                throw new ReconciliationFailure("ad-date-status", 409);
            if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
            if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
                string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
                throw new ReconciliationFailure("ad-reversed-window", 409);
            fields["date-status"] = fields["date-status"] with { Value = status };
            if (status != "confirmed")
                foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "ad-date-" + status };
        }

        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with { ExternalId = "ad-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
    }
}
