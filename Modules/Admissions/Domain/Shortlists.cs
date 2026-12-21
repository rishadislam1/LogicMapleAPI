namespace LogicMaple.Modules.Admissions.Domain;

public sealed record SavedTarget(string Kind, string Key)
{
    public bool Valid() => Kind switch
    {
        "countries" => Key is { Length: 2 } && Key.All(char.IsAsciiLetterUpper),
        "universities" or "programmes" or "scholarships" => Guid.TryParseExact(Key, "D", out var id) && id != Guid.Empty && Key == id.ToString("D"),
        _ => false
    };
}

public sealed record SavedChoice(SavedTarget Target, string? Note);
public sealed record SavedFolder(string Name, SavedTarget[] Targets);
public sealed record SavedQuery(string Name, string Url);
public sealed record Shortlist(SavedChoice[] Choices, SavedFolder[] Folders, SavedQuery[] Searches)
{
    public static Shortlist Empty => new([], [], []);

    public Shortlist Merge(SavedTarget[] incoming) => this with
    {
        Choices = Choices.Concat(incoming.Select(t => new SavedChoice(t, null))).DistinctBy(x => x.Target).ToArray()
    };
}
