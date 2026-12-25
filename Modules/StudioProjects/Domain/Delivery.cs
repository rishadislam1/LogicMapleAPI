using System.Text.RegularExpressions;

namespace LogicMaple.Modules.StudioProjects.Domain;

public static partial class DeliveryPolicy
{
    public const int FileBytes = 10 * 1024 * 1024, VersionsPerName = 50, FilesPerMilestone = 100, Collaborators = 20;
    public const string Planned = "planned", Active = "active", Review = "in-review", Changes = "changes-requested", Done = "done";

    /// <summary>Returns the next milestone state, or null when the step is not allowed.</summary>
    public static string? Next(string state, string action) => (state, action) switch
    {
        (Planned, "start") => Active,
        (Active or Changes, "review") => Review,
        (Review, "approve") => Done,
        (Review, "changes") => Changes,
        _ => null
    };

    /// <summary>A milestone may only depend on earlier ones, so a cycle cannot be written.</summary>
    public static bool ValidDependencies(int position, int[] depends) =>
        depends.Distinct().Count() == depends.Length && depends.All(x => x >= 1 && x < position);

    // Catches the usual shapes of a pasted secret. It is a safety net, not a guarantee.
    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY|\b(sk|rk)_(live|test)_[A-Za-z0-9]{8,}|\bgh[pousr]_[A-Za-z0-9]{20,}|\bAKIA[0-9A-Z]{16}\b|\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.|\b(password|passwd|pwd|secret|api[_-]?key|access[_-]?token)\s*[:=]\s*\S{4,}|://[^/\s:@]+:[^/\s@]+@",
        RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Secret();

    public static bool LooksSecret(string? text) => text != null && Secret().IsMatch(text);

    public static bool FileAllowed(string name, string type, ReadOnlySpan<byte> bytes) =>
        name is { Length: > 0 and <= 128 } && !name.Any(char.IsControl) && name.IndexOfAny(['/', '\\', ':', '"']) < 0 &&
        bytes.Length is >= 12 and <= FileBytes && Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".zip" => type is "application/zip" or "application/x-zip-compressed" && bytes.StartsWith("PK\u0003\u0004"u8),
            ".pdf" => type == "application/pdf" && bytes.StartsWith("%PDF-"u8),
            ".png" => type == "image/png" && bytes[0] == 137 && bytes[1..].StartsWith("PNG\r\n\u001a\n"u8),
            ".jpg" or ".jpeg" => type == "image/jpeg" && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255,
            _ => false
        };
}
