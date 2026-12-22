using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class HungaryEvidence
{
    private static readonly string[] Scope = ["authority-id", "region", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "intake-round"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "HU", SubjectKind: "programme", Category: "admissions" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["funding-route", "sending-partner", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff" }.Any(key => maps[key] is not { Kind: "date", Zone: { Length: > 0 } }) ||
            maps["opens"].Zone != maps["cutoff"].Zone)
            throw new ReconciliationFailure("hu-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("hu-scope-required", 409);
        var route = Required("funding-route");
        var partner = fields["sending-partner"].Value?.Trim().ToLowerInvariant();
        if (route == "sending-partner")
        {
            if (string.IsNullOrWhiteSpace(partner) || partner is "unknown" or "none" || partner.Length > 100)
                throw new ReconciliationFailure("hu-partner-required", 409);
        }
        else if (route is not ("self-funded" or "stipendium-hungaricum") || partner != null ||
            profile.Fields.Any(f => f.Field is "opens" or "cutoff" && f.Zone != "Europe/Budapest"))
            throw new ReconciliationFailure("hu-invalid-route", 409);
        if (subject.ExternalId == null || string.IsNullOrWhiteSpace(subject.Campus))
            throw new ReconciliationFailure("hu-stable-identity-required", 409);
        var scope = Scope.Select(Required).ToArray();
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Route = route,
            Partner = partner,
            Scope = scope
        });
        fields["funding-route"] = fields["funding-route"] with { Value = route };
        var link = fields["application-url"].Value;
        if (!SourceTerms.SafeUrl(link)) throw new ReconciliationFailure("hu-wrong-portal", 409);
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("hu-invalid-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "hu-date-" + status };
        return subject with
        {
            ExternalId = "hu-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
