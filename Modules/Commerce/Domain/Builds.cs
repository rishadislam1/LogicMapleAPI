namespace LogicMaple.Modules.Commerce.Domain;

public static class BuildPolicy
{
    public const string Quarantined = "quarantined", Clean = "clean", Released = "released", Withdrawn = "withdrawn",
        Rejected = "rejected";
    public const int MaximumBytes = 20 * 1024 * 1024;

    /// <summary>Only a scanned build reaches buyers, and only a second person can put it there.</summary>
    public static string Next(string state, string action, bool independent) => (state, action) switch
    {
        (Clean, "release") when independent => Released,
        // Restoring a withdrawn release is a rollback of that withdrawal. It was scanned and approved before.
        (Withdrawn, "release") when independent => Released,
        (Released, "withdraw") => Withdrawn,
        (Quarantined or Clean, "discard") => Rejected,
        _ => throw new ArgumentException("That action needs another state or an independent reviewer.")
    };

    /// <summary>A licence covers every build released up to the end of its support period after purchase.</summary>
    public static bool Covers(DateTimeOffset purchased, int supportMonths, DateTimeOffset released) =>
        released <= purchased.AddMonths(supportMonths);
}
