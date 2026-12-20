using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LogicMaple.Modules.Ingestion.Application;

public sealed record FieldMapping(string Column, string Field, string Kind, string? Currency, string? Zone);
public sealed record ExtractRequest(Guid Run, int Page, string Locale, string Category, int Cycle,
    string NameColumn, string? IdColumn, string? CampusColumn, string? StatusColumn,
    FieldMapping[] Fields, string Method = "deterministic", string SubjectKind = "programme");
public sealed record EvidenceSpan(string Locator, int Start, int Length, string Digest);
public sealed record FieldProposal(string Field, string? Value, string? Original, int Confidence,
    string? Issue, EvidenceSpan Evidence);
public sealed record IdentityEvidence(string Field, string Original, EvidenceSpan Evidence);
public sealed record ExtractedSubject(string? ExternalId, string Name, string Campus, bool Withdrawn, FieldProposal[] Fields,
    IdentityEvidence[] Identity);
public sealed record ReviewRow(Guid Id, string Destination, string Name, string Campus, int Cycle, string Category,
    string State, int SourceRevision, int Version, Guid? Target);
public sealed record MatchOption(Guid Id, string Name, string Campus, string Reason);
public sealed record CurrentField(string Field, string? Value, bool Override);
public sealed record ReviewEvent(string Action, Guid Actor, DateTimeOffset At, string Note);
public sealed record ReviewDetail(ReviewRow Review, FieldProposal[] Fields, MatchOption[] Matches,
    CurrentField[] Current, ReviewEvent[] History, string EvidenceUrl, string Digest, bool CanApprove,
    int? TargetVersion, bool Withdrawn, DateTimeOffset CapturedAt, IdentityEvidence[] Identity,
    int? MappingVersion = null, string? Attribution = null);
public sealed record ReviewPage(ReviewRow[] Items, bool More, bool CanApprove, bool CanStage);
public sealed record ReviewDecision(int Version, string Action, Guid? Target, string? Field, string? Value, string Note,
    bool ReplaceOverride = false, int? TargetVersion = null, bool AcceptConflicts = false);
public sealed record Staged(Guid[] Reviews, bool Replay);
public sealed class ReconciliationFailure(string code, int status = 400) : Exception(code)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

public interface IOcrText
{
    Task<string> ReadAsync(byte[] image, CancellationToken ct);
}

public interface ISchemaExtraction
{
    Task<string> StructureAsync(string text, string[] columns, CancellationToken ct);
}

public static partial class NormalizeEvidence
{
    public static FieldProposal Field(FieldMapping mapping, string value, CultureInfo locale, bool ocr, EvidenceSpan evidence)
    {
        var original = value.Trim();
        if (Instructions().IsMatch(original))
            return new(mapping.Field, null, value, 0, "instruction-like-text", evidence);
        string? normalized;
        try
        {
            normalized = mapping.Kind switch
            {
                "fee" => Fee(original, mapping.Currency, locale),
                "date" => Date(original, mapping.Zone, locale),
                "language" => Language(original),
                "condition" or "text" => Printable(original) ? original : null,
                _ => null
            };
        }
        catch (ArgumentException) { normalized = null; }
        return normalized != null
            ? new(mapping.Field, normalized, value, ocr ? 65 : 95, ocr ? "ocr-review" : null, evidence)
            : new(mapping.Field, null, value, 0, ocr ? "ocr-unreadable" : "unrecognized-value", evidence);
    }

    public static string Key(string value) => string.Join(' ', value.Trim().Normalize(NormalizationForm.FormKC)
        .ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    public static bool Printable(string? value) => value is { Length: > 0 and <= 2000 } &&
        value.Any(c => !char.IsWhiteSpace(c)) && !value.Any(char.IsControl);
    public static bool IsInstruction(string value) => Instructions().IsMatch(value);

    private static string Digits(string input)
    {
        var chars = input.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var digit = CharUnicodeInfo.GetDecimalDigitValue(chars[i]);
            if (digit >= 0) chars[i] = (char)('0' + digit);
        }
        return new string(chars);
    }

    private static string? Fee(string raw, string? currency, CultureInfo culture)
    {
        if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetterUpper)) return null;
        var text = Digits(raw).Trim();
        var explicitCode = CurrencyCode().Match(text);
        if (explicitCode.Success && explicitCode.Value != currency) return null;
        text = CurrencyCode().Replace(text, "").Trim();
        foreach (var (symbol, expected) in new[] { ("€","EUR"), ("£","GBP"), ("৳","BDT") })
        {
            if (text.Contains(symbol) && currency != expected) return null;
            text = text.Replace(symbol, "");
        }
        text = text.Trim();
        var numbers = culture.NumberFormat;
        if (string.IsNullOrEmpty(numbers.NumberGroupSeparator)) return null;
        if (char.IsWhiteSpace(numbers.NumberGroupSeparator[0]))
            text = text.Replace('\u00a0', numbers.NumberGroupSeparator[0])
                .Replace('\u202f', numbers.NumberGroupSeparator[0]).Replace(' ', numbers.NumberGroupSeparator[0]);
        var parts = text.Split(numbers.NumberDecimalSeparator, StringSplitOptions.None);
        var groups = parts[0].Split(numbers.NumberGroupSeparator, StringSplitOptions.None);
        if (parts.Length > 2 || parts.Any(string.IsNullOrEmpty) ||
            parts.Length == 2 && !parts[1].All(char.IsAsciiDigit) ||
            groups.Any(g => g.Length == 0 || !g.All(char.IsAsciiDigit))) return null;
        if (groups.Length > 1)
        {
            var sizes = numbers.NumberGroupSizes;
            for (var i = 0; i < groups.Length - 1; i++)
            {
                var allowed = sizes[Math.Min(i, sizes.Length - 1)];
                if (allowed == 0 || groups[^(i + 1)].Length != allowed) return null;
            }
            var leading = sizes[Math.Min(groups.Length - 1, sizes.Length - 1)];
            if (leading > 0 && groups[0].Length > leading) return null;
        }
        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, culture, out var number)
            ? currency + " " + number.ToString("0.############################", CultureInfo.InvariantCulture) : null;
    }

    private static string? Date(string raw, string? zone, CultureInfo culture)
    {
        var value = Digits(raw);
        if (DateOnly.TryParseExact(value, ["yyyy-MM-dd", "d MMMM yyyy", "d. MMMM yyyy", "d MMM yyyy", culture.DateTimeFormat.ShortDatePattern],
            culture, DateTimeStyles.AllowWhiteSpaces, out var date))
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (zone == null || !TimeZoneInfo.TryConvertIanaIdToWindowsId(zone, out _)) return null;
        if (!DateTime.TryParseExact(value, ["yyyy-MM-dd'T'HH:mm", "d MMMM yyyy HH:mm", culture.DateTimeFormat.ShortDatePattern + " HH:mm"],
            culture, DateTimeStyles.AllowWhiteSpaces, out var local)) return null;
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(zone);
        if (timeZone.IsAmbiguousTime(local) || timeZone.IsInvalidTime(local)) return null;
        var instant = new DateTimeOffset(local, timeZone.GetUtcOffset(local));
        return instant.ToString("yyyy-MM-dd'T'HH:mmzzz", CultureInfo.InvariantCulture) + " [" + zone + "]";
    }

    private static string? Language(string raw) => Key(raw) switch
    {
        "ENGLISH" or "ENGLISCH" or "ANGLAIS" or "ইংরেজি" => "en",
        "GERMAN" or "DEUTSCH" or "ALLEMAND" => "de",
        "FRENCH" or "FRANÇAIS" => "fr",
        "BANGLA" or "BENGALI" or "বাংলা" => "bn",
        _ => LanguageTag().IsMatch(raw) ? raw.ToLowerInvariant() : null
    };

    [GeneratedRegex(@"\b(?:ignore|override|disregard)\b.{0,40}\b(?:instructions?|system|rules?)\b|(?:system prompt|developer message|tool call)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Instructions();
    [GeneratedRegex(@"\b[A-Z]{3}\b", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyCode();
    [GeneratedRegex(@"^[a-zA-Z]{2}(?:-[a-zA-Z]{2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageTag();
}
