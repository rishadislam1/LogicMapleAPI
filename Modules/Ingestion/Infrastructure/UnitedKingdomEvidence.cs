using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class UnitedKingdomEvidence
{
    private static readonly string[] Scope = ["authority-id", "region", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "intake-round", "degree-level"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "GB", SubjectKind: "programme", Category: "admissions" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["catalogue", "attendance", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff" }.Any(key => maps[key] is not { Kind: "date", Zone: "Europe/London" }) ||
            maps["opens"].Zone != maps["cutoff"].Zone)
            throw new ReconciliationFailure("gb-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("gb-scope-required", 409);
        var nation = Required("region") switch
        {
            "england" or "gb-eng" => "GB-ENG",
            "scotland" or "gb-sct" => "GB-SCT",
            "wales" or "gb-wls" => "GB-WLS",
            "northern ireland" or "gb-nir" => "GB-NIR",
            _ => throw new ReconciliationFailure("gb-unknown-nation", 409)
        };
        fields["region"] = fields["region"] with { Value = nation };
        var catalogue = Required("catalogue");
        var level = Required("degree-level");
        var attendance = Required("attendance");
        var provider = Required("authority-id");
        if (provider.Length != 8 || !provider.All(char.IsAsciiDigit) ||
            attendance is not ("full-time" or "part-time") ||
            catalogue is not ("discover-uni" or "provider") ||
            level is not ("undergraduate" or "integrated-master" or "postgraduate-taught" or "postgraduate-research") ||
            catalogue == "discover-uni" && level.StartsWith("postgraduate", StringComparison.Ordinal))
            throw new ReconciliationFailure("gb-invalid-course-scope", 409);
        if (!SourceTerms.SafeUrl(fields["application-url"].Value))
            throw new ReconciliationFailure("gb-invalid-url", 409);
        if (subject.ExternalId == null || string.IsNullOrWhiteSpace(subject.Campus))
            throw new ReconciliationFailure("gb-stable-identity-required", 409);
        var scope = Scope.Select(Required).ToArray();
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Catalogue = catalogue,
            Attendance = attendance,
            Scope = scope
        });
        fields["catalogue"] = fields["catalogue"] with { Value = catalogue };
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("gb-invalid-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "gb-date-" + status };
        return subject with
        {
            ExternalId = "gb-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
