using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class CyprusEvidence
{
    private static readonly string[] Offering = ["provider-id", "awarding-body-id", "degree-level", "teaching-languages"];
    private static readonly string[] Call = [.. Offering, "application-id", "intake-round", "applicant-scope",
        "citizenship-scope", "residency-scope", "qualification-country", "prior-level"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "CY", Category: "institutions" or "programmes" or "admissions" or "fees" };

    private static readonly string[] Campus = ["campus-id", "campus-jurisdiction", "recognition-campus-id",
        "recognition-jurisdiction", "recognition-authority", "recognition-status", "recognition-url"];

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        var institution = connector.Category == "institutions";
        var listing = institution || connector.Category == "programmes";
        if (connector.SubjectKind != (institution ? "institution" : "programme") ||
            connector.CampusColumn == null || !Campus.All(k => maps.TryGetValue(k, out var field) && field.Kind == "text") ||
            !institution && !(listing ? Offering : Call).All(maps.ContainsKey) ||
            (listing ? !maps.ContainsKey("official-site") :
                !new[] { "application-url", "date-status", "opens", "cutoff", "tuition", "tuition-status", "fee-period" }.All(maps.ContainsKey) ||
                maps["opens"] is not { Kind: "date", Zone: "Asia/Nicosia" } ||
                maps["cutoff"] is not { Kind: "date", Zone: "Asia/Nicosia" } ||
                maps["tuition"] is not { Kind: "fee", Currency: "EUR" }))
            throw new ReconciliationFailure("cy-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value?.Trim().ToLowerInvariant() is { Length: > 0 and <= 100 } value
            && value is not ("unknown" or "n/a") ? value : throw new ReconciliationFailure("cy-scope-required", 409);
        var listing = profile.Category is "institutions" or "programmes";
        string[] keys = profile.Category == "institutions" ? [] : listing ? Offering : Call;
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus))
            throw new ReconciliationFailure("cy-missing-identity", 409);
        var campusId = Required("campus-id");
        var jurisdiction = Required("campus-jurisdiction");
        var statusKey = "recognition-status";
        var recognition = fields[statusKey].Value?.Trim().ToLowerInvariant() ?? "unknown";
        var proof = fields["recognition-url"].Value;
        var verified = recognition == "verified";
        // A parent institution's decision cannot be inherited by a branch.
        if (recognition is not ("verified" or "unknown" or "disputed" or "expired") ||
            proof != null && !SourceTerms.SafeUrl(proof) ||
            verified && (proof == null || Required("recognition-campus-id") != campusId ||
                Required("recognition-jurisdiction") != jurisdiction || Required("recognition-authority") == "none"))
            throw new ReconciliationFailure("cy-recognition-evidence", 409);
        fields[statusKey] = fields[statusKey] with { Value = recognition };
        if (!SourceTerms.SafeUrl(fields[listing ? "official-site" : "application-url"].Value))
            throw new ReconciliationFailure("cy-invalid-url", 409);
        ExtractedSubject Result()
        {
            var identity = JsonSerializer.SerializeToUtf8Bytes(new
            {
                subject.ExternalId,
                Campus = NormalizeEvidence.Key(subject.Campus),
                profile.Cycle,
                Scope = keys.Select(Required).ToArray(),
                campusId,
                jurisdiction
            });
            return subject with { ExternalId = "cy-v1-" + SnapshotExtractor.Hash(identity), Fields = subject.Fields.Select(f => fields[f.Field]).ToArray() };
        }
        if (listing) return Result();
        var fee = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (fee is not ("charged" or "waived" or "unknown") ||
            fields["tuition"].Value is { } amount && (fee != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("cy-tuition-evidence", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = fee };

        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("cy-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && !verified) status = "disputed";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end &&
            string.CompareOrdinal(start, 0, end, 0, Math.Min(16, Math.Min(start.Length, end.Length))) > 0)
            throw new ReconciliationFailure("cy-reversed-window", 409);
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff" }) fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "cy-date-" + status };

        return Result();
    }
}
