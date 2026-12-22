using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class SwedenEvidence
{
    private static readonly string[] Scope = ["authority-id", "application-id", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "intake-round", "degree-level", "tuition-status", "application-fee-status"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "SE", SubjectKind: "programme", Category: "admissions" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["fee-deadline", "exemption-deadline", "tuition", "fee-period", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff", "fee-deadline", "exemption-deadline" }.Any(key => maps[key] is not { Kind: "date", Zone: "Europe/Stockholm" }) ||
            maps["tuition"] is not { Kind: "fee", Currency: "SEK" })
            throw new ReconciliationFailure("se-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("se-scope-required", 409);
        var round = Required("intake-round") switch
        {
            "1" or "first" => "first",
            "2" or "second" => "second",
            _ => throw new ReconciliationFailure("se-invalid-round", 409)
        };
        fields["intake-round"] = fields["intake-round"] with { Value = round };
        foreach (var key in new[] { "application-fee-status", "tuition-status" })
        {
            var liability = fields[key].Value?.Trim().ToLowerInvariant() ?? "unknown";
            if (liability is not ("liable" or "exempt" or "unknown"))
                throw new ReconciliationFailure("se-invalid-fee-status", 409);
            fields[key] = fields[key] with { Value = liability };
        }
        if (fields["tuition"].Value != null && Required("tuition-status") != "liable")
            throw new ReconciliationFailure("se-unsubstantiated-tuition", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Required("application-id") == "unknown")
            throw new ReconciliationFailure("se-missing-identity", 409);
        if (!SourceTerms.SafeUrl(fields["application-url"].Value))
            throw new ReconciliationFailure("se-invalid-url", 409);
        if (fields["tuition"].Value != null && fields["fee-period"].Value == null)
            throw new ReconciliationFailure("se-missing-period", 409);
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("se-invalid-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } opens && fields["cutoff"].Value is { } cutoff)
        {
            var precision = Math.Min(opens.Length, cutoff.Length) == 10 ? 10 : 16;
            if (string.CompareOrdinal(opens, 0, cutoff, 0, precision) > 0)
                throw new ReconciliationFailure("se-reversed-window", 409);
        }
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff", "fee-deadline", "exemption-deadline" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "se-date-" + status };
        return subject with
        {
            ExternalId = "se-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
