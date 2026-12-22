using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class PolandEvidence
{
    private static readonly string[] Scope = ["main-institution-uuid", "leading-institution-uuid", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "intake-round", "degree-level", "course-uuid", "study-mode"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "PL", SubjectKind: "programme", Category: "admissions" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null || !maps.ContainsKey("instance-uuid") || maps["instance-uuid"].Column != connector.IdColumn ||
            !Scope.Concat(["form-code", "instance-uuid", "tuition", "fee-period", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff" }.Any(key => maps[key] is not { Kind: "date", Zone: "Europe/Warsaw" }) ||
            maps["tuition"] is not { Kind: "fee", Currency: "PLN" })
            throw new ReconciliationFailure("pl-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("pl-scope-required", 409);
        foreach (var key in new[] { "main-institution-uuid", "leading-institution-uuid", "course-uuid", "instance-uuid" })
        {
            if (!Guid.TryParseExact(Required(key), "D", out var id) || id == Guid.Empty)
                throw new ReconciliationFailure("pl-invalid-uuid", 409);
            fields[key] = fields[key] with { Value = id.ToString("D") };
        }
        if (!Guid.TryParseExact(subject.ExternalId, "D", out var offer) ||
            offer.ToString("D") != Required("instance-uuid") || Required("course-uuid") == Required("instance-uuid") ||
            string.IsNullOrWhiteSpace(subject.Campus))
            throw new ReconciliationFailure("pl-invalid-instance", 409);
        var mode = (Required("form-code"), Required("study-mode")) switch
        {
            ("1", "stacjonarne" or "full-time") => "full-time",
            ("2", "niestacjonarne" or "part-time") => "part-time",
            _ => throw new ReconciliationFailure("pl-invalid-study-mode", 409)
        };
        fields["study-mode"] = fields["study-mode"] with { Value = mode };
        if (fields["tuition"].Value != null && fields["fee-period"].Value == null)
            throw new ReconciliationFailure("pl-missing-period", 409);
        if (!SourceTerms.SafeUrl(fields["application-url"].Value))
            throw new ReconciliationFailure("pl-invalid-url", 409);
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Offer = offer,
            Campus = subject.Campus!.ToUpperInvariant(),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("pl-invalid-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "pl-date-" + status };
        return subject with
        {
            ExternalId = "pl-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
