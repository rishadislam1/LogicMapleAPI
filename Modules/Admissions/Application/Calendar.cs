using System.Globalization;
using System.Text;
using LogicMaple.Modules.Admissions.Domain;

namespace LogicMaple.Modules.Admissions.Application;

public sealed record CalendarWrite(Guid? Id, int Sequence, CalendarRound Details);
public sealed record CalendarItem(Guid Id, int Sequence, CalendarRound Details, DateTimeOffset? Instant,
    DateTimeOffset Written, bool Tracked, bool Changed);
public sealed record CalendarList(CalendarItem[] Items, bool SignedIn, bool Subscribed);
public sealed record Subscription(string? Token);

public static class CalendarExport
{
    static string Escape(string text) => text.Replace("\\", "\\\\").Replace(",", "\\,").Replace(";", "\\;")
        .Replace("\r", "").Replace("\n", "\\n");

    public static string Render(IEnumerable<CalendarItem> events)
    {
        var result = new StringBuilder();
        void Line(string text)
        {
            int count = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (count + rune.Utf8SequenceLength > 75)
                {
                    result.Append("\r\n ");
                    count = 1;
                }
                result.Append(rune.ToString());
                count += rune.Utf8SequenceLength;
            }
            result.Append("\r\n");
        }
        static string Utc(DateTimeOffset date) => date.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//LogicMaple//Admissions//EN");
        foreach (var item in events)
        {
            var d = item.Details;
            if (d.Closes is not { } day) continue;
            Line("BEGIN:VEVENT");
            Line($"UID:{item.Id:D}@logicmaple");
            Line($"SEQUENCE:{item.Sequence}");
            Line("DTSTAMP:" + Utc(item.Written));
            Line(item.Instant is { } instant ? "DTSTART:" + Utc(instant) :
                "DTSTART;VALUE=DATE:" + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            Line("STATUS:" + (d.Status switch { "confirmed" => "CONFIRMED", "cancelled" => "CANCELLED", _ => "TENTATIVE" }));
            Line("SUMMARY:" + Escape($"{d.Title} — {d.Round} ({d.Status})"));
            Line("DESCRIPTION:" + Escape($"{d.Zone} {d.Wording}\n{d.Action}" + (d.Hour == null ? "\nClosing hour unknown" : "")));
            Line("URL:" + d.Source.AbsoluteUri);
            if (d.Status != "cancelled")
                foreach (int days in new[] { 7, 1 })
                {
                    Line("BEGIN:VALARM");
                    Line("ACTION:DISPLAY");
                    Line($"TRIGGER:-P{days}D");
                    Line("DESCRIPTION:" + Escape(d.Title));
                    Line("END:VALARM");
                }
            Line("END:VEVENT");
        }
        Line("END:VCALENDAR");
        return result.ToString();
    }
}
