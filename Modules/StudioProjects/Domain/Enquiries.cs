namespace LogicMaple.Modules.StudioProjects.Domain;

/// <summary>What a client states about the work they want. Nothing here comes from a student profile.</summary>
public sealed record Enquiry(string ProjectType, string Goal, string Features, string Currency, decimal? BudgetFrom,
    decimal? BudgetTo, DateOnly? TargetDate, string ContactMethod, string Contact);

public static class EnquiryPolicy
{
    public const int FileBytes = 5 * 1024 * 1024, FilesPerBrief = 5, OpenDrafts = 10, SubmissionsPerDay = 3;
    public static readonly string[] Types = ["website", "web-app", "automation"];
    public static readonly string[] Currencies = ["BDT", "USD", "EUR", "GBP"];
    public static readonly string[] Methods = ["email", "phone", "whatsapp"];

    /// <summary>A draft may be incomplete but never oversized or outside the offered choices.</summary>
    public static bool ValidDraft(Enquiry e) =>
        (e.ProjectType == "" || Types.Contains(e.ProjectType)) && e.Goal is { Length: <= 2000 } &&
        e.Features is { Length: <= 4000 } && Currencies.Contains(e.Currency) && Methods.Contains(e.ContactMethod) &&
        e.Contact is { Length: <= 254 } && !e.Contact.Any(char.IsControl) &&
        Money(e.BudgetFrom) && Money(e.BudgetTo) && !(e.BudgetFrom > e.BudgetTo);

    private static bool Money(decimal? value) => value is null or >= 0 and <= 1_000_000_000m && (value is null || value.Value.Scale <= 2);

    /// <summary>The first missing answer, or null when the brief can be sent.</summary>
    public static string? Missing(Enquiry e, DateOnly today) =>
        !Types.Contains(e.ProjectType) ? "Choose a project type."
        : e.Goal.Trim().Length < 20 ? "Describe the goal in at least 20 characters."
        : e.Features.Trim().Length == 0 ? "List the features you need."
        : e.TargetDate < today ? "The target date is in the past."
        : e.ContactMethod == "email" && !(e.Contact.Trim().IndexOf('@') > 0) ? "Enter the email address to use."
        : e.ContactMethod != "email" && e.Contact.Count(char.IsAsciiDigit) < 6 ? "Enter the phone number to use."
        : null;

    public static bool Editable(string state) => state is "draft" or "needs-info";

    /// <summary>Returns the next state, or null when the step is not allowed.</summary>
    public static string? Next(string state, string action) => (state, action) switch
    {
        ("draft" or "needs-info", "submit") => "submitted",
        ("submitted", "review") => "in-review",
        ("submitted" or "in-review", "ask") => "needs-info",
        ("submitted" or "in-review" or "needs-info", "decline") => "declined",
        ("draft" or "submitted" or "in-review" or "needs-info", "withdraw") => "withdrawn",
        _ => null
    };

    public static bool FileAllowed(string name, string type, ReadOnlySpan<byte> bytes) =>
        name is { Length: > 0 and <= 128 } && !name.Any(char.IsControl) && name.IndexOfAny(['/', '\\', ':', '"']) < 0 &&
        bytes.Length is >= 12 and <= FileBytes && Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" => type == "application/pdf" && bytes.StartsWith("%PDF-"u8),
            ".png" => type == "image/png" && bytes[0] == 137 && bytes[1..].StartsWith("PNG\r\n\u001a\n"u8),
            ".jpg" or ".jpeg" => type == "image/jpeg" && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255,
            _ => false
        };
}
