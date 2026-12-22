using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class FinlandEvidence
{
    private static readonly string[] Scope = ["authority-id", "application-id", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "intake-round", "degree-level", "period-id", "application-type"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "FI", SubjectKind: "programme", Category: "admissions" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["tuition", "fee-period", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff" }.Any(key => maps[key] is not { Kind: "date", Zone: "Europe/Helsinki" }) ||
            maps["tuition"] is not { Kind: "fee", Currency: "EUR" })
            throw new ReconciliationFailure("fi-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("fi-scope-required", 409);
        var route = Required("application-type") switch
        {
            "joint" or "yhteishaku" or "gemensam ansökan" => "joint",
            "separate" or "erillishaku" or "separat ansökan" => "separate",
            _ => throw new ReconciliationFailure("fi-invalid-application-type", 409)
        };
        fields["application-type"] = fields["application-type"] with { Value = route };
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Required("application-id") == "unknown" || Required("period-id") == "unknown")
            throw new ReconciliationFailure("fi-missing-identity", 409);
        if (!SourceTerms.SafeUrl(fields["application-url"].Value))
            throw new ReconciliationFailure("fi-invalid-url", 409);
        if (fields["tuition"].Value != null && fields["fee-period"].Value == null)
            throw new ReconciliationFailure("fi-missing-period", 409);
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("fi-invalid-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } opens && fields["cutoff"].Value is { } cutoff)
        {
            var precision = Math.Min(opens.Length, cutoff.Length) == 10 ? 10 : 16;
            if (string.CompareOrdinal(opens, 0, cutoff, 0, precision) > 0)
                throw new ReconciliationFailure("fi-reversed-window", 409);
        }
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "fi-date-" + status };
        return subject with
        {
            ExternalId = "fi-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
