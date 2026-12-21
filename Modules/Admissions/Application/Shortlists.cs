using LogicMaple.Modules.Admissions.Domain;

namespace LogicMaple.Modules.Admissions.Application;

public sealed record ShortlistState(Shortlist List, Guid? Version);
public sealed record MergeChoices(SavedTarget[] Targets);
public sealed record ShareSelection(SavedTarget[] Targets, int Days);
public sealed record ComparisonLink(Guid Token, DateTimeOffset Expires, SavedTarget[] Targets);
public sealed record ReadComparison(Guid Token);
public sealed record PublicComparison(SavedTarget[] Targets, DateTimeOffset Expires);

public static class ShortlistRules
{
    public static void Validate(SavedTarget[] targets, int min, int max)
    {
        if (targets == null || targets.Length < min || targets.Length > max ||
            targets.Any(t => t == null || !t.Valid()) || targets.Distinct().Count() != targets.Length)
            throw new InvalidProgramme("Check the selection and remove duplicates.");
    }

    public static void Validate(Shortlist list)
    {
        static bool Bad(string name) => string.IsNullOrWhiteSpace(name) || name.Length > 80 ||
            name.Trim() != name || name.Any(char.IsControl);
        if (list?.Choices == null || list.Folders == null || list.Searches == null ||
            list.Choices.Any(c => c == null || c.Note?.Length > 1000) || list.Folders.Length > 20 ||
            list.Searches.Length > 30 || list.Folders.Any(f => f == null || Bad(f.Name)) ||
            list.Searches.Any(s => s == null || Bad(s.Name) || s.Url == null || s.Url.Length > 1500 ||
                !(s.Url == "/search" || s.Url.StartsWith("/search?", StringComparison.Ordinal)) ||
                s.Url.Any(char.IsControl) || s.Url.Contains('#')) ||
            list.Folders.DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Count() != list.Folders.Length ||
            list.Searches.DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Count() != list.Searches.Length)
            throw new InvalidProgramme("Check collection names, saved searches and note lengths.");
        var targets = list.Choices.Select(c => c.Target).ToArray();
        Validate(targets, 0, 60);
        foreach (var folder in list.Folders)
        {
            Validate(folder.Targets, 0, 60);
            if (folder.Targets.Except(targets).Any()) throw new InvalidProgramme("Unknown favourite.");
        }
    }
}
