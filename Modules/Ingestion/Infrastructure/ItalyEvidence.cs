using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class ItalyEvidence
{
    private static readonly string[] Scope = ["authority-id", "region", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "intake-round"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "IT", SubjectKind: "programme", Category: "admissions" or "scholarships" or "visa" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["procedure", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff" }.Any(key => maps[key] is not { Kind: "date", Zone: "Europe/Rome" }) ||
            connector.Category == "scholarships" && !maps.ContainsKey("award-conditions"))
            throw new ReconciliationFailure("it-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("it-scope-required", 409);
        var procedure = Required("procedure") switch
        {
            "preiscrizione" or "pre-enrolment" when profile.Category == "admissions" => "pre-enrolment",
            "bando di ammissione" or "admission-call" when profile.Category == "admissions" => "admission-call",
            "borsa regionale" or "regional-award" when profile.Category == "scholarships" => "regional-award",
            "visto" or "visa-rule" when profile.Category == "visa" => "visa-rule",
            _ => throw new ReconciliationFailure("it-procedure-mismatch", 409)
        };
        if (subject.ExternalId == null || string.IsNullOrWhiteSpace(subject.Campus))
            throw new ReconciliationFailure("it-stable-identity-required", 409);
        var scope = Scope.Select(Required).ToArray();
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Procedure = procedure,
            Scope = scope
        });
        fields["procedure"] = fields["procedure"] with { Value = procedure };
        var link = fields["application-url"].Value;
        if (!SourceTerms.SafeUrl(link) || (new Uri(link!).IdnHost is "universitaly.it" or "www.universitaly.it") !=
            (procedure == "pre-enrolment"))
            throw new ReconciliationFailure("it-wrong-portal", 409);
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("it-invalid-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "it-date-" + status };
        return subject with
        {
            ExternalId = "it-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
