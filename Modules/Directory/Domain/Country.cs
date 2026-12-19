namespace LogicMaple.Modules.Directory.Domain;

public readonly record struct CountryId(Guid Value);
public enum CountryState { Draft, Published, Archived }

public sealed record CountryChanged(CountryId CountryId, int Revision, CountryState State, DateTimeOffset OccurredUtc);

public sealed class InvalidCountry(string message) : Exception(message);

public sealed class Country
{
    private Country() { }

    public CountryId Id { get; private set; }
    public string Code { get; private set; } = null!;
    public string English { get; private set; } = null!;
    public string Bangla { get; private set; } = null!;
    public CountryState State { get; private set; }
    public int Revision { get; private set; }
    public DateTimeOffset UpdatedUtc { get; private set; }
    private readonly List<CountryChanged> changes = [];
    public IReadOnlyList<CountryChanged> Changes => changes.AsReadOnly();

    public static string NormalizeCode(string? code)
    {
        var value = code?.Trim();
        if (value is not { Length: 2 } || !value.All(char.IsAsciiLetter))
            throw new InvalidCountry("Use two ASCII letters for the country code.");
        return value.ToUpperInvariant();
    }

    public static Country Create(string code, string english, string bangla, DateTimeOffset now)
    {
        var country = new Country { Id = new(Guid.NewGuid()), Code = NormalizeCode(code) };
        country.Revise(english, bangla, CountryState.Draft, now);
        return country;
    }

    public void Revise(string english, string bangla, CountryState state, DateTimeOffset now)
    {
        if (!Enum.IsDefined(state) || State == CountryState.Archived ||
            (State == CountryState.Published && state == CountryState.Draft) ||
            (State == CountryState.Draft && state == CountryState.Archived))
            throw new InvalidCountry("Invalid country lifecycle transition.");

        var en = Name(english);
        var bn = Name(bangla);
        Revision = checked(Revision + 1);
        English = en;
        Bangla = bn;
        State = state;
        UpdatedUtc = now.ToUniversalTime();
        changes.Add(new(Id, Revision, State, UpdatedUtc));
    }

    private static string Name(string? text)
    {
        var name = text?.Trim();
        return name is { Length: > 0 and <= 150 } && !name.Any(char.IsControl)
            ? name : throw new InvalidCountry("Both localized names must contain 1–150 printable characters.");
    }
}
