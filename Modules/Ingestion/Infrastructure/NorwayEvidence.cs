using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class NorwayEvidence
{
    private static readonly string[] Scope = ["authority-id", "application-id", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "fee-cohort", "applicant-status", "degree-level", "programme-language"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "NO", SubjectKind: "programme", Category: "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["tuition-status", "tuition", "fee-period", "semester-fee", "fee-exception", "fee-deadline",
                "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff", "fee-deadline" }.Any(k => maps[k] is not { Kind: "date", Zone: "Europe/Oslo" }) ||
            new[] { "tuition", "semester-fee" }.Any(k => maps[k] is not { Kind: "fee", Currency: "NOK" or "EUR" }) ||
            maps["programme-language"].Kind != "language")
            throw new ReconciliationFailure("no-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("no-scope-required", 409);
        if (string.IsNullOrWhiteSpace(subject.ExternalId) || string.IsNullOrWhiteSpace(subject.Campus) ||
            Scope.Any(k => Required(k) == "unknown")) throw new ReconciliationFailure("no-missing-identity", 409);
        var cohort = Required("fee-cohort");
        if (cohort is not ("pre-2023-continuing" or "2023-onwards"))
            throw new ReconciliationFailure("no-invalid-cohort", 409);
        fields["fee-cohort"] = fields["fee-cohort"] with { Value = cohort };
        var applicantStatus = Required("applicant-status");
        if (applicantStatus is not ("degree-seeking" or "exchange" or "doctoral" or "scheme-exempt" or "resident-exempt"))
            throw new ReconciliationFailure("no-invalid-applicant-status", 409);
        fields["applicant-status"] = fields["applicant-status"] with { Value = applicantStatus };
        if (!SourceTerms.SafeUrl(fields["application-url"].Value)) throw new ReconciliationFailure("no-application-url", 409);
        var feeState = fields["tuition-status"].Value?.Trim().ToLowerInvariant() ?? "unknown";
        if (feeState is not ("charged" or "exempt" or "unknown"))
            throw new ReconciliationFailure("no-fee-status", 409);
        if (feeState == "charged" && (cohort == "pre-2023-continuing" || applicantStatus == "doctoral"))
            throw new ReconciliationFailure("no-cohort-fee-contradiction", 409);
        fields["tuition-status"] = fields["tuition-status"] with { Value = feeState };
        if (fields["tuition"].Value is { } amount &&
            (feeState != "charged" || amount.EndsWith(" 0", StringComparison.Ordinal) || fields["fee-period"].Value == null) ||
            fields["tuition"].Value == null && !string.IsNullOrWhiteSpace(fields["tuition"].Original))
            throw new ReconciliationFailure("no-tuition-evidence", 409);
        if (fields["semester-fee"].Value == null && !string.IsNullOrWhiteSpace(fields["semester-fee"].Original))
            throw new ReconciliationFailure("no-semester-fee-evidence", 409);
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("no-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        if (status == "confirmed" && fields["opens"].Value is { } start && fields["cutoff"].Value is { } end)
        {
            var precision = Math.Min(start.Length, end.Length) == 10 ? 10 : 16;
            if (string.CompareOrdinal(start, 0, end, 0, precision) > 0)
                throw new ReconciliationFailure("no-reversed-window", 409);
        }
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var k in new[] { "opens", "cutoff", "fee-deadline" })
                fields[k] = fields[k] with { Value = null, Confidence = 0, Issue = "no-date-" + status };
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            subject.ExternalId,
            Campus = NormalizeEvidence.Key(subject.Campus),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        return subject with
        {
            ExternalId = "no-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
