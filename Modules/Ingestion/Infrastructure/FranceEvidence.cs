using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class FranceEvidence
{
    private static readonly string[] Scope = ["authority-id", "region", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "intake-round", "degree-level"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "FR", SubjectKind: "programme", Category: "admissions" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["application-route", "eef-country", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff" }.Any(key => maps[key] is not { Kind: "date", Zone: { Length: > 0 } }) ||
            maps["opens"].Zone != maps["cutoff"].Zone)
            throw new ReconciliationFailure("fr-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("fr-scope-required", 409);
        var route = Required("application-route");
        var country = fields["eef-country"].Value?.Trim().ToLowerInvariant();
        var level = Required("degree-level");
        var link = fields["application-url"].Value;
        if (!SourceTerms.SafeUrl(link)) throw new ReconciliationFailure("fr-invalid-url", 409);
        var host = new Uri(link!).IdnHost;
        var valid = route switch
        {
            "parcoursup" => level == "first-cycle-entry" &&
                host is "dossier.parcoursup.fr" or "dossierappel.parcoursup.fr" or "www.parcoursup.gouv.fr",
            "mon-master" => level == "m1" && host is "monmaster.gouv.fr" or "www.monmaster.gouv.fr",
            "etudes-en-france" => country is "ma" or "dz" && country == Required("residency-scope") &&
                host == "etudesenfrance.diplomatie.gouv.fr",
            _ => false
        };
        if (!valid || route != "etudes-en-france" && (country != null ||
            profile.Fields.Any(f => f.Field is "opens" or "cutoff" && f.Zone != "Europe/Paris")))
            throw new ReconciliationFailure("fr-route-scope-mismatch", 409);
        if (subject.ExternalId == null || string.IsNullOrWhiteSpace(subject.Campus))
            throw new ReconciliationFailure("fr-stable-identity-required", 409);
        var scope = Scope.Select(Required).ToArray();
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Route = route,
            ResidenceOffice = country,
            Scope = scope
        });
        fields["application-route"] = fields["application-route"] with { Value = route };
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("fr-invalid-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "fr-date-" + status };
        return subject with
        {
            ExternalId = "fr-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
