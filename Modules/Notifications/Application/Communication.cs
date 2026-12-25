using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LogicMaple.Modules.Notifications.Application;

public static class Topics
{
    public static readonly string[] All = ["account", "payments", "processing", "programmes", "deadlines", "learning", "videos", "news", "tools", "projects"];
    // Security and payment records always reach the inbox.
    public static readonly string[] Required = ["account", "payments"];

    public static string Of(string kind) => kind switch
    {
        "role-invited" or "role-changed" or "session-ended" => "account",
        "order-receipt" => "payments",
        "processing-finished" => "processing",
        "programme-changed" => "programmes",
        "deadline-changed" or "deadline-alarm" => "deadlines",
        "study-reminder" or "chapter-added" => "learning",
        "video-added" => "videos",
        "news" => "news",
        "tool-update" => "tools",
        "project-update" => "projects",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static string[] Kinds(string topic) => NoticeKinds.All.Where(k => Of(k) == topic).ToArray();
}

public static class ChangeKey
{
    // One change produces one key per member, so a redelivered event cannot create a second notice.
    public static Guid For(Guid change, Guid member) => From($"{change:N}:{member:N}");
    public static Guid From(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));
}

public sealed record ContactChoices(string Language, string Zone, TimeOnly? QuietFrom, TimeOnly? QuietTo,
    string Cadence, int DigestHour, string[] InboxOff, string[] Email)
{
    // Email and platform news stay off until the member turns them on.
    public static ContactChoices Default => new("en", "UTC", null, null, "instant", 9, ["news"], []);

    public void Validate()
    {
        static bool Bad(string[]? topics) => topics == null || topics.Distinct().Count() != topics.Length || topics.Except(Topics.All).Any();
        if (Language is not ("en" or "bn") || Cadence is not ("instant" or "daily" or "weekly") || DigestHour is < 0 or > 23 ||
            Zone is not { Length: > 0 and <= 100 } || !TimeZoneInfo.TryFindSystemTimeZoneById(Zone, out _))
            throw new ArgumentException("Check the language, schedule and time zone.");
        if (QuietFrom.HasValue != QuietTo.HasValue || QuietFrom.HasValue && QuietFrom == QuietTo)
            throw new ArgumentException("Set different start and end times for quiet hours.");
        if (Bad(InboxOff) || Bad(Email) || InboxOff.Intersect(Topics.Required).Any())
            throw new ArgumentException("Check the selected topics. Account and payment updates stay in the inbox.");
    }
}

public static class MailSchedule
{
    // First instant at or after now when mail may leave. Deadline alarms skip the digest but respect quiet hours.
    public static DateTimeOffset Next(ContactChoices choices, string kind, DateTimeOffset now)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(choices.Zone);
        var due = now.ToUniversalTime();
        if (kind != "deadline-alarm" && choices.Cadence != "instant")
        {
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(due, zone).DateTime);
            for (; ; day = day.AddDays(1))
            {
                if (choices.Cadence == "weekly" && day.DayOfWeek != DayOfWeek.Monday) continue;
                if (After(day, new TimeOnly(choices.DigestHour, 0), zone, due) is { } slot) { due = slot; break; }
            }
        }
        return QuietEnd(choices, due) ?? due;
    }

    public static DateTimeOffset? QuietEnd(ContactChoices choices, DateTimeOffset at)
    {
        if (choices is not { QuietFrom: { } from, QuietTo: { } to }) return null;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(choices.Zone);
        var local = TimeZoneInfo.ConvertTime(at, zone).DateTime;
        // IsBetween handles ranges that cross midnight. The end is exclusive.
        if (!TimeOnly.FromDateTime(local).IsBetween(from, to)) return null;
        for (var day = DateOnly.FromDateTime(local); ; day = day.AddDays(1))
            if (After(day, to, zone, at) is { } end) return end;
    }

    // Resolves a wall time across clock changes. A skipped time moves forward. A repeated time uses the next occurrence.
    private static DateTimeOffset? After(DateOnly day, TimeOnly time, TimeZoneInfo zone, DateTimeOffset after)
    {
        var local = day.ToDateTime(time);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(15);
        var offsets = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local) : [zone.GetUtcOffset(local)];
        return offsets.Select(o => new DateTimeOffset(local, o).ToUniversalTime()).Order()
            .Select(x => (DateTimeOffset?)x).FirstOrDefault(x => x > after);
    }
}

public sealed record ContactSettings(int Revision, ContactChoices Choices, bool EmailAvailable, string? Suppressed);
public sealed record SaveContact(int Revision, ContactChoices Choices);
public sealed record MailRecord(Guid Id, string State, int Notices, int Attempts, DateTimeOffset Created, DateTimeOffset? Finished, string? Reason);
public sealed record MailRecordPage(MailRecord[] Items, bool More);
public sealed record MailLogEntry(MailRecord Mail, Guid Member);
public sealed record MailLog(MailLogEntry[] Items, bool More, Dictionary<string, int> Totals, int OptedIn, int Suppressed, int OptOuts);
public sealed record MailPreview(string Subject, string Text, string Html);
public sealed record MailFeedback(Guid Delivery, string Type);
public sealed partial record NewsDraft(Guid Id, string English, string Bangla, string Path)
{
    public void Validate()
    {
        static bool Bad(string? text) => string.IsNullOrWhiteSpace(text) || text.Length > 160 || text.Any(char.IsControl);
        if (Id == Guid.Empty || Bad(English) || Bad(Bangla) || Path is not { Length: > 1 and <= 200 } || !PublicPage().IsMatch(Path))
            throw new ArgumentException("Write both languages and choose a public LogicMaple page.");
    }

    // Broadcasts link only to public sections, never to account, admin or tokenized pages.
    [GeneratedRegex(@"\A/(articles|tutorials|videos|courses|programmes|scholarships|countries|universities|tools|deadlines)(/[A-Za-z0-9-]+)*\z")]
    private static partial Regex PublicPage();
}
public sealed record NewsPreview(int Audience, int EmailAudience, MailPreview English, MailPreview Bangla);
public sealed record NewsEntry(Guid Id, string English, string Path, string State, int Reached, DateTimeOffset Created);

public sealed record OutgoingMail(Guid Id, string Address, MailPreview Content, string OneClick);
public enum MailOutcome { Sent, Retry, HardBounce }
public sealed record MailResult(MailOutcome Outcome, string? Reason = null);

public interface IMailTransport
{
    bool Enabled { get; }
    Task<MailResult> SendAsync(OutgoingMail mail, CancellationToken token);
}

// Confirmed addresses stay in Accounts and are read only at send time.
public interface IMailDirectory
{
    Task<string?> AddressAsync(Guid member, CancellationToken token);
}

public interface IMailLinks
{
    string Page(string path);
    string Unsubscribe(string token);
    string OneClick(string token);
}
