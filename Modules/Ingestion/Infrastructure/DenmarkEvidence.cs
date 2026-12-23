using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class DenmarkEvidence
{
    private static readonly string[] Scope = ["authority-id", "application-id", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "intake", "admission-route", "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "DK", SubjectKind: "programme", Category: "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["tuition-status", "tuition", "fee-period", "application-fee-status", "application-fee",
                "fee-exception", "fee-deadline", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff", "fee-deadline" }.Any(k => maps[k] is not { Kind: "date", Zone: "Europe/Copenhagen" }) ||
            new[] { "tuition", "application-fee" }.Any(k => maps[k] is not { Kind: "fee", Currency: "DKK" or "EUR" }) ||
            maps["programme-language"].Kind != "language")
            throw new ReconciliationFailure("dk-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("dk-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown")) throw new ReconciliationFailure("dk-missing-identity", 409);
        var intake = Required("intake");
        if (intake is not ("september" or "february")) throw new ReconciliationFailure("dk-invalid-intake", 409);
        fields["intake"] = fields["intake"] with { Value = intake };
        var route = Required("admission-route");
        if (route is not ("kot-quota-1" or "kot-quota-2" or "institutional-direct"))
            throw new ReconciliationFailure("dk-invalid-route", 409);
        fields["admission-route"] = fields["admission-route"] with { Value = route };
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("dk-application-url", 409);
        foreach (var key in new[] { "tuition-status", "application-fee-status" })
        {
            var feeState = fields[key].Value?.Trim().ToLowerInvariant() ?? "unknown";
            if (feeState is not ("charged" or "exempt" or "unknown"))
                throw new ReconciliationFailure("dk-fee-status", 409);
            fields[key] = fields[key] with { Value = feeState };
        }
        if (fields["tuition"].Value is { } amount &&
            (fields["tuition-status"].Value != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("dk-tuition-evidence", 409);
        if (fields["application-fee"].Value is { } appFee &&
            (fields["application-fee-status"].Value != "charged" || appFee.EndsWith(" 0", StringComparison.Ordinal)) ||
            fields["application-fee"].Value == null && !string.IsNullOrWhiteSpace(fields["application-fee"].Original))
            throw new ReconciliationFailure("dk-application-fee-evidence", 409);
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("dk-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end)
        {
            var precision = Math.Min(start.Length, end.Length) == 10 ? 10 : 16;
            if (string.CompareOrdinal(start, 0, end, 0, precision) > 0)
                throw new ReconciliationFailure("dk-reversed-window", 409);
        }
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff", "fee-deadline" })
                fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "dk-date-" + status };
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with
        {
            ExternalId = "dk-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
