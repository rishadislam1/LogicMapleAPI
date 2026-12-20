namespace LogicMaple.Modules.Ingestion.Domain;

public sealed record BaselineCandidate(string Key, string Name, string? ProviderId, string? ProviderName,
    string Kind, string EvidenceStatus, string? OfficialLink, string[] Aliases, string[] Locations,
    string? Delivery, string? Qualification, string Pointer);

public sealed record BaselineChange(string Action, BaselineCandidate? Before, BaselineCandidate After);
public sealed record BaselineCounts(int Inserted, int Changed, int Unchanged, int Rejected);

public static class BaselineReconciliation
{
    public static BaselineChange[] Compare(IEnumerable<BaselineCandidate> candidates,
        IReadOnlyDictionary<string, BaselineCandidate> previous) => candidates.OrderBy(c => c.Key, StringComparer.Ordinal)
        .Select(candidate =>
        {
            previous.TryGetValue(candidate.Key, out var before);
            var action = before == null ? "inserted" : SameFacts(before, candidate) ? "unchanged" : "changed";
            return new BaselineChange(action, before, candidate);
        }).ToArray();

    private static bool SameFacts(BaselineCandidate left, BaselineCandidate right) =>
        left.Name == right.Name && left.ProviderId == right.ProviderId && left.ProviderName == right.ProviderName &&
        left.Kind == right.Kind && left.EvidenceStatus == right.EvidenceStatus && left.OfficialLink == right.OfficialLink &&
        left.Delivery == right.Delivery && left.Qualification == right.Qualification &&
        left.Aliases.SequenceEqual(right.Aliases) && left.Locations.SequenceEqual(right.Locations);

    public static BaselineCounts Count(BaselineChange[] changes, int rejected) =>
        new(changes.Count(c => c.Action == "inserted"), changes.Count(c => c.Action == "changed"),
            changes.Count(c => c.Action == "unchanged"), rejected);
}
