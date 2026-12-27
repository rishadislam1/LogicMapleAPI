namespace LogicMaple.Modules.StudioProjects.Domain;

public sealed record Milestone(string Title, decimal Amount, DateOnly PaymentDue);

/// <summary>Everything a client agrees to. It is frozen once sent.</summary>
public sealed record QuoteTerms(string Title, string[] Deliverables, string[] Exclusions, int Revisions, DateOnly Starts,
    DateOnly Delivers, Milestone[] Milestones, string Currency, decimal Subtotal, decimal TaxPercent, decimal Tax,
    decimal Total, DateOnly ValidUntil, string Zone, bool HandoverAfterPayment = false);

public static class QuotePolicy
{
    public static decimal TaxOn(decimal subtotal, decimal percent) =>
        Math.Round(subtotal * percent / 100m, 2, MidpointRounding.AwayFromZero);

    private static bool Money(decimal value) => value is >= 0 and <= 1_000_000_000m && decimal.Round(value, 2) == value;
    private static bool Lines(string[]? lines, int most) => lines is { Length: > 0 } && lines.Length <= most &&
        lines.All(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 300);

    /// <summary>The first problem with the terms, or null. Totals are checked, never silently corrected.</summary>
    public static string? Problem(QuoteTerms q)
    {
        if (string.IsNullOrWhiteSpace(q.Title) || q.Title.Length > 120) return "Give the quote a title.";
        if (!Lines(q.Deliverables, 30) || !Lines(q.Exclusions, 30)) return "List the deliverables and the exclusions.";
        if (q.Revisions is < 0 or > 20) return "Allow between 0 and 20 revision rounds.";
        if (q.Delivers < q.Starts) return "Delivery cannot be before the start date.";
        if (!EnquiryPolicy.Currencies.Contains(q.Currency)) return "Choose a supported currency.";
        if (q.Milestones is not { Length: > 0 and <= 20 } || q.Milestones.Any(m => m is null || string.IsNullOrWhiteSpace(m.Title) ||
            m.Title.Length > 120 || !Money(m.Amount) || m.Amount == 0)) return "Each milestone needs a title and an amount above zero.";
        if (q.TaxPercent is < 0 or > 100 || decimal.Round(q.TaxPercent, 2) != q.TaxPercent) return "Check the tax rate.";
        if (!Money(q.Subtotal) || q.Milestones.Sum(m => m.Amount) != q.Subtotal) return "The milestones do not add up to the subtotal.";
        if (q.Tax != TaxOn(q.Subtotal, q.TaxPercent)) return "The tax does not match the rate.";
        if (q.Total != q.Subtotal + q.Tax) return "The total does not match the subtotal and tax.";
        return TimeZoneInfo.TryFindSystemTimeZoneById(q.Zone ?? "", out var zone) && zone.HasIanaId ? null : "Choose a time zone such as Asia/Dhaka.";
    }

    /// <summary>A quote stays open until the end of its last valid day in its stated zone.</summary>
    public static DateTimeOffset ExpiresAt(DateOnly validUntil, string zone)
    {
        var info = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var midnight = validUntil.AddDays(1).ToDateTime(TimeOnly.MinValue);
        // Some zones skip midnight when clocks move forward.
        while (info.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(30);
        return new DateTimeOffset(midnight, info.GetUtcOffset(midnight)).ToUniversalTime();
    }
}
