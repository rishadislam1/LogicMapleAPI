using System.Text.RegularExpressions;

namespace LogicMaple.Modules.Commerce.Domain;

public sealed record Automation(string Title, string Summary, string Category, string UseCase, string[] Systems,
    string[] Formats, decimal PriceBdt, string Compatibility, string Prerequisites, string Permissions,
    string Licence, string Updates, int SupportMonths, string DemoInput, string DemoOutput,
    string Version, string Changes, string[] Screenshots, Guid[] Tutorials)
{
    public void Validate(bool release)
    {
        string[] values = [Title, Summary, Category, UseCase, Compatibility, Prerequisites, Permissions, Licence,
            Updates, DemoInput, DemoOutput, Version, Changes];
        if (values.Any(s => s == null || s.Length > 4000 || s.Contains('\0')) ||
            string.IsNullOrWhiteSpace(Title) || Title.Length > 100 || Category.Length > 80 || UseCase.Length > 120 ||
            PriceBdt is < 0 or > 99999999 || decimal.Round(PriceBdt, 2) != PriceBdt || SupportMonths is < 0 or > 600 ||
            Systems == null || Systems.Length > 3 || Systems.Any(x => x is not ("Windows" or "macOS" or "Linux")) ||
            Formats == null || Formats.Length > 20 || Formats.Any(x => x == null || !Regex.IsMatch(x, @"\A[a-z0-9][a-z0-9.+-]{0,15}\z")) ||
            Tutorials == null || Tutorials.Length > 10 || Tutorials.Contains(Guid.Empty) ||
            Screenshots == null || Screenshots.Length > 4 || Screenshots.Any(x => !Png(x)))
            throw new ArgumentException("Invalid product, platform, file type, price or screenshot.");
        if (release && (values.Any(string.IsNullOrWhiteSpace) || Systems.Length == 0 || Formats.Length == 0 ||
            Screenshots.Length == 0 || PriceBdt == 0 || SupportMonths == 0 ||
            !Regex.IsMatch(Version, @"\A[0-9]+\.[0-9]+\.[0-9]+\z") || Version.Length > 32))
            throw new ArgumentException("Complete all release fields, including version, screenshot and support period.");
    }

    static bool Png(string? value)
    {
        const string prefix = "data:image/png;base64,";
        if (value == null || value.Length > 350000 || !value.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var bytes = new byte[value.Length];
        return Convert.TryFromBase64String(value[prefix.Length..], bytes, out var size) && size >= 45 &&
            bytes.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) &&
            bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8) && bytes.AsSpan(size - 8, 4).SequenceEqual("IEND"u8);
    }
}

public static class ToolWorkflow
{
    public static string Next(string? state, string action, bool independent) => (state, action) switch
    {
        (null or "draft" or "published" or "archived", "save") => "draft",
        ("draft", "submit") => "review",
        ("review", "return") => "draft",
        ("review", "publish") when independent => "published",
        ("published", "archive") => "archived",
        _ => throw new ArgumentException("Invalid transition or independent reviewer required.")
    };
}
