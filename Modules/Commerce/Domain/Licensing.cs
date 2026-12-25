namespace LogicMaple.Modules.Commerce.Domain;

/// <summary>A purchasable tool variant. With courses attached it is a course-plus-tool bundle.</summary>
public sealed record LicenceOffer(Guid Id, Guid Tool, string Title, int Seats, decimal PriceBdt, Guid[] Courses,
    bool Active, int Revision)
{
    public void Validate()
    {
        if (Tool == Guid.Empty || string.IsNullOrWhiteSpace(Title) || Title.Length > 100 || Seats is < 1 or > 100 ||
            PriceBdt is <= 0 or > 99999999 || decimal.Round(PriceBdt, 2) != PriceBdt || Courses == null ||
            Courses.Length > 10 || Courses.Contains(Guid.Empty) || Courses.Distinct().Count() != Courses.Length)
            throw new ArgumentException("Check the variant title, seats, price and courses.");
    }
}

public static class LicencePolicy
{
    public const string Open = "none", Suspended = "suspended", Revoked = "revoked";

    public static bool Usable(bool paid, string hold) => paid && hold == Open;

    /// <summary>Each seat may be moved three times in thirty days; staff recovery is not limited.</summary>
    public static bool ReleaseAllowed(int recentReleases, int seats) => recentReleases < seats * 3;

    public static string Hold(string current, string action) => (current, action) switch
    {
        (Open, "suspend") => Suspended,
        (Suspended, "restore") => Open,
        (Open or Suspended, "revoke") => Revoked,
        (Open or Suspended, "recover" or "transfer") => current,
        _ => throw new ArgumentException("That action is not available for this licence.")
    };
}
