using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class GermanyProgrammeEvidence
{
    private static readonly string[] States =
        ["BW", "BY", "BE", "BB", "HB", "HH", "HE", "MV", "NI", "NW", "RP", "SL", "SN", "ST", "SH", "TH"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "DE", SubjectKind: "programme", Category: "admissions" or "fees" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var required = connector.Category == "admissions"
            ? new[] { "state", "applicant-scope", "intake-round", "application-route", "application-url", "vpd-url" }
            : ["state", "applicant-scope", "intake-round", "tuition", "fee-period", "fee-basis", "fee-authority-url", "fee-exception"];
        if (connector.CampusColumn == null || !required.All(field => connector.Fields.Any(map => map.Field == field &&
            (field != "tuition" || map.Kind == "fee" && map.Currency == "EUR"))))
            throw new ReconciliationFailure("de-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(field => field.Field, StringComparer.Ordinal);
        string? Value(string field) => fields.GetValueOrDefault(field)?.Value;
        void Change(string field, string? value, string issue)
        {
            if (!fields.TryGetValue(field, out var before) || before.Value == null) return;
            fields[field] = before with
            {
                Value = value,
                Confidence = value == null ? 0 : before.Confidence,
                Issue = value == null ? issue : before.Issue
            };
        }

        var state = Value("state")?.Trim().ToUpperInvariant();
        var region = state is { Length: 5 } && state.StartsWith("DE-", StringComparison.Ordinal) ? state[3..] : state;
        var scope = ScopeKey(Value("applicant-scope"));
        var round = ScopeKey(Value("intake-round"));
        if (region == null || !States.Contains(region) || scope == null || round == null ||
            subject.ExternalId == null || string.IsNullOrEmpty(subject.Campus))
            throw new ReconciliationFailure("de-record-scope-required", 409);
        var stateCode = "DE-" + region;
        Change("state", stateCode, "unknown-state");
        Change("applicant-scope", scope, "invalid-applicant-scope");
        Change("intake-round", round, "invalid-intake-round");

        if (profile.Category == "admissions")
        {
            var route = Label(Value("application-route")) switch
            {
                "DIRECT" or "DIREKT" => "direct",
                "UNI-ASSIST" or "UNI-ASSIST STANDARD" => "uni-assist",
                "VPD" or "DIREKT MIT VPD" or "DIRECT WITH VPD" => "direct-with-vpd",
                _ => null
            };
            var apply = Portal(Value("application-url"));
            var vpd = Portal(Value("vpd-url"));
            var vpdProvided = HasOriginal(fields["vpd-url"]);
            var valid = route switch
            {
                "uni-assist" => IsUniAssist(apply) && !vpdProvided,
                "direct" => IsUniversityPortal(apply) && !vpdProvided,
                "direct-with-vpd" => IsUniversityPortal(apply) && IsUniAssist(vpd),
                _ => false
            };
            Change("application-route", valid ? route : null, "de-application-route-unresolved");
            Change("application-url", valid ? apply!.AbsoluteUri : null, "de-application-portal-unresolved");
            if (vpdProvided) Change("vpd-url", valid ? vpd?.AbsoluteUri : null, "de-vpd-portal-unresolved");
            else if (route is "direct" or "uni-assist")
                fields["vpd-url"] = fields["vpd-url"] with { Issue = null };
        }
        else
        {
            var basis = Label(Value("fee-basis")) switch
            {
                "LANDESGESETZ" or "STATE LAW" => "state-law",
                "HOCHSCHULSATZUNG" or "INSTITUTION STATUTE" => "institution-statute",
                _ => null
            };
            var period = Label(Value("fee-period")) switch
            {
                "SEMESTER" or "PRO SEMESTER" or "PER SEMESTER" => "semester",
                "JAHR" or "PRO JAHR" or "PER YEAR" => "year",
                "STUDIENGANG" or "GESAMT" or "PER PROGRAMME" => "programme",
                "EINMALIG" or "ONE TIME" => "one-time",
                _ => null
            };
            var authority = Portal(Value("fee-authority-url"));
            var feeResolved = Value("tuition") != null && basis != null && period != null && authority != null;
            Change("fee-basis", feeResolved ? basis : null, "de-fee-scope-incomplete");
            Change("fee-period", feeResolved ? period : null, "de-fee-scope-incomplete");
            Change("fee-authority-url", feeResolved ? authority?.AbsoluteUri : null, "de-fee-scope-incomplete");
            if (!feeResolved)
                Change("tuition", null, "de-fee-scope-incomplete");
        }

        // A programme identifier may occur in several jurisdictions, rounds or applicant cohorts.
        var identity = JsonSerializer.SerializeToUtf8Bytes(new object[]
            { subject.ExternalId, NormalizeEvidence.Key(subject.Campus), stateCode, profile.Cycle, scope, round });
        return subject with
        {
            ExternalId = "de-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(original => fields[original.Field]).ToArray()
        };
    }

    private static string Label(string? value) => value == null ? "" : NormalizeEvidence.Key(value);
    private static string? ScopeKey(string? value) =>
        value is { Length: > 0 and <= 64 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? value.ToLowerInvariant() : null;

    private static bool HasOriginal(FieldProposal field) => !string.IsNullOrWhiteSpace(field.Original);
    private static Uri? Portal(string? value) => SourceTerms.SafeUrl(value) ? new Uri(value!) : null;
    private static bool IsUniAssist(Uri? value) => value?.IdnHost == "my.uni-assist.de";
    private static bool IsUniversityPortal(Uri? value) => value != null && value.IdnHost is not ("uni-assist.de" or "hochschulstart.de") &&
        !value.IdnHost.EndsWith(".uni-assist.de", StringComparison.Ordinal) &&
        !value.IdnHost.EndsWith(".hochschulstart.de", StringComparison.Ordinal);

    public static bool ControlledField(string? field) => field is "state" or "applicant-scope" or "intake-round" or
        "application-route" or "application-url" or "vpd-url" or "tuition" or "fee-period" or "fee-basis" or "fee-authority-url";
}
