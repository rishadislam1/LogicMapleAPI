using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal static class NetherlandsEvidence
{
    private static readonly string[] Scope = ["authority-id", "rio-provider", "applicant-scope", "citizenship-scope",
        "residency-scope", "qualification-country", "intake-round", "degree-level", "rio-unit", "tuition-type"];

    public static bool Applies(CountryConnector? connector) =>
        connector is { Country: "NL", SubjectKind: "programme", Category: "admissions" };

    public static void Validate(CountryConnector connector)
    {
        if (!Applies(connector)) return;
        var maps = connector.Fields.ToDictionary(x => x.Field);
        if (connector.CampusColumn == null ||
            !Scope.Concat(["cap-status", "capacity", "tuition", "fee-period", "application-url", "date-status", "opens", "cutoff"]).All(maps.ContainsKey) ||
            new[] { "opens", "cutoff" }.Any(key => maps[key] is not { Kind: "date", Zone: "Europe/Amsterdam" }) ||
            maps["tuition"] is not { Kind: "fee", Currency: "EUR" })
            throw new ReconciliationFailure("nl-scope-mapping-required");
    }

    public static ExtractedSubject Normalize(ExtractedSubject subject, ExtractRequest profile)
    {
        var fields = subject.Fields.ToDictionary(x => x.Field);
        string Required(string key) => fields[key].Value is { Length: > 0 and <= 100 } value
            ? value.Trim().ToLowerInvariant() : throw new ReconciliationFailure("nl-scope-required", 409);
        static bool Rio(string? value, char marker, int digits) =>
            value != null && value.Length == 2 * digits + 1 && char.ToLowerInvariant(value[digits]) == marker &&
            value[..digits].All(char.IsAsciiDigit) && value[(digits + 1)..].All(char.IsAsciiDigit);

        if (!Rio(Required("authority-id"), 'b', 3) || !Rio(Required("rio-provider"), 'a', 3) ||
            !Rio(Required("rio-unit"), 'o', 4) || !Rio(subject.Campus, 'x', 3) ||
            !Guid.TryParseExact(subject.ExternalId, "D", out var offer) || offer == Guid.Empty)
            throw new ReconciliationFailure("nl-invalid-rio-scope", 409);
        var cap = Required("cap-status") switch
        {
            "numerus fixus" or "capped" => "capped",
            "uncapped" => "uncapped",
            "unknown" => "unknown",
            _ => throw new ReconciliationFailure("nl-invalid-cap", 409)
        };
        if (fields["capacity"].Value is { } seats &&
            (cap != "capped" || !seats.All(char.IsAsciiDigit) || !int.TryParse(seats, out var count) || count <= 0))
            throw new ReconciliationFailure("nl-invalid-capacity", 409);
        fields["cap-status"] = fields["cap-status"] with { Value = cap };
        var tuition = Required("tuition-type");
        if (tuition is not ("institutional" or "statutory" or "unknown") ||
            fields["tuition"].Value != null && (tuition == "unknown" || fields["fee-period"].Value == null))
            throw new ReconciliationFailure("nl-invalid-tuition", 409);
        if (!SourceTerms.SafeUrl(fields["application-url"].Value))
            throw new ReconciliationFailure("nl-invalid-url", 409);
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Offer = offer,
            Campus = subject.Campus!.ToUpperInvariant(),
            profile.Cycle,
            Scope = Scope.Select(Required).ToArray()
        });
        var status = Required("date-status");
        if (status is not ("confirmed" or "expected" or "unknown" or "expired" or "disputed"))
            throw new ReconciliationFailure("nl-invalid-date-status", 409);
        if (status == "confirmed" && fields["cutoff"].Value == null) status = "unknown";
        fields["date-status"] = fields["date-status"] with { Value = status };
        if (status != "confirmed")
            foreach (var key in new[] { "opens", "cutoff" })
                fields[key] = fields[key] with { Value = null, Confidence = 0, Issue = "nl-date-" + status };
        return subject with
        {
            ExternalId = "nl-v1-" + SnapshotExtractor.Hash(identity),
            Fields = subject.Fields.Select(f => fields[f.Field]).ToArray()
        };
    }
}
