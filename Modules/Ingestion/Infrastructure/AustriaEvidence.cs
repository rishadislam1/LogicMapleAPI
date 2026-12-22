using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class AustriaEvidence
{
    private static readonly string[] Scope = ["authority-id", "region", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "intake-round"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "AT", SubjectKind: "programme", Category: "admissions" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["institution-type", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff" }.Any(key => maps[key] is not { Kind: "date", Zone: "Europe/Vienna" }))
            throw new ReconciliationFailure("at-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("at-scope-required", 409);
        var sector = Required("institution-type") switch
        {
            "universität" or "university" => "university",
            "fh" or "fachhochschule" or "university of applied sciences" => "fachhochschule",
            _ => throw new ReconciliationFailure("at-unknown-sector", 409)
        };
        if (subject.ExternalId == null || string.IsNullOrWhiteSpace(subject.Campus))
            throw new ReconciliationFailure("at-stable-identity-required", 409);
        var scope = Scope.Select(Required).ToArray();
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Sector = sector,
            Scope = scope
        });
        fields["institution-type"] = fields["institution-type"] with { Value = sector };
        var link = fields["application-url"].Value;
        if (!SourceTerms.SafeUrl(link)) throw new ReconciliationFailure("at-wrong-portal", 409);
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("at-invalid-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "at-date-" + status };
        return subject with
        {
            ExternalId = "at-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
