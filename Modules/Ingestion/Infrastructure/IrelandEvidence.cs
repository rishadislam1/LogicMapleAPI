using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class IrelandEvidence
{
    private static readonly string[] Scope = ["authority-id", "application-id", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "application-channel", "intake-round", "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "IE", SubjectKind: "programme", Category: "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["tuition-status", "tuition", "fee-period", "student-contribution", "application-fee",
                "fee-exception", "application-url", "date-status", "opens", "cutoff", "change-of-mind-cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff", "change-of-mind-cutoff" }.Any(k => maps[k] is not { Kind: "date", Zone: "Europe/Dublin" }) ||
            new[] { "tuition", "student-contribution", "application-fee" }.Any(k => maps[k] is not { Kind: "fee", Currency: "EUR" }) ||
            maps["programme-language"].Kind != "language")
            throw new ReconciliationFailure("ie-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("ie-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown")) throw new ReconciliationFailure("ie-missing-identity", 409);
        var channel = Required("application-channel");
        if (channel is not ("cao-central" or "direct-institution" or "pac-postgraduate"))
            throw new ReconciliationFailure("ie-invalid-channel", 409);
        fields["application-channel"] = fields["application-channel"] with { Value = channel };
        var level = Required("degree-level");
        var undergraduate = level is "undergraduate" or "bachelor";
        var postgraduate = level is "higher-diploma" or "postgraduate-diploma" or "master" or "doctoral";
        if (!undergraduate && !postgraduate) throw new ReconciliationFailure("ie-invalid-degree-level", 409);
        if (channel == "cao-central" && !undergraduate || channel == "pac-postgraduate" && !postgraduate)
            throw new ReconciliationFailure("ie-channel-level-mismatch", 409);
        fields["degree-level"] = fields["degree-level"] with { Value = level };
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("ie-application-url", 409);
        var feeState = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (feeState is not ("charged" or "free-fees-initiative" or "exempt" or "unknown"))
            throw new ReconciliationFailure("ie-fee-status", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = feeState };
        if (fields["tuition"].Value is { } amount &&
            (feeState != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("ie-tuition-evidence", 409);
        foreach (var extraFee in new[] { "student-contribution", "application-fee" })
            if (fields[extraFee].Value is { } v && v.EndsWith(" 0", StringComparison.Ordinal) ||
                fields[extraFee].Value == null && !string.IsNullOrWhiteSpace(fields[extraFee].Original))
                throw new ReconciliationFailure("ie-auxiliary-fee-evidence", 409);
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("ie-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end)
        {
            var precision = Math.Min(start.Length, end.Length) == 10 ? 10 : 16;
            if (string.CompareOrdinal(start, 0, end, 0, precision) > 0)
                throw new ReconciliationFailure("ie-reversed-window", 409);
        }
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff", "change-of-mind-cutoff" })
                fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "ie-date-" + status };
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with
        {
            ExternalId = "ie-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
