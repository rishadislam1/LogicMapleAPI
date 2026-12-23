using System.Text.Json;
using System.Text.Json.Nodes;
using LogicMaple.Modules.Admissions.Domain;

namespace LogicMaple.Modules.Admissions.Application;

// Change identifies the source event. Changes is a comma-separated list of codes for localized summaries.
public sealed record AdmissionAlert(Guid Member, string Kind, Guid Detail, string Change, string Title, string Changes);

public static class ChangeSummary
{
    // Re-verification alone moves source dates, so evidence is ignored when values are compared.
    public static string[] Programme(ProgrammeDraft before, ProgrammeDraft after)
    {
        var changes = new List<string>();
        void Compare(string code, object? a, object? b) { if (!Same(a, b)) changes.Add(code); }
        Compare("title", before.Title.Trim(), after.Title.Trim());
        Compare("fees", before.Fees, after.Fees);
        Compare("requirements", new { before.Rules, before.Exceptions, before.Eligibility }, new { after.Rules, after.Exceptions, after.Eligibility });
        Compare("deadlines", before.Intakes, after.Intakes);
        static object Rest(ProgrammeDraft d) => new
        {
            d.AcademicYearStart,
            d.Level,
            d.Modality,
            d.DurationMonths,
            d.Language,
            d.RequiredCredits,
            d.Field,
            d.Specializations,
            d.Categories
        };
        Compare("details", Rest(before), Rest(after));
        return changes.ToArray();
    }

    public static string[] Deadline(CalendarRound before, CalendarRound after)
    {
        var changes = new List<string>();
        if (before.Status != after.Status) changes.Add(after.Status is "cancelled" or "estimated" ? after.Status : "status");
        if ((before.Closes, before.Hour, before.OffsetMinutes, before.Zone) != (after.Closes, after.Hour, after.OffsetMinutes, after.Zone))
            changes.Add("date");
        if ((before.Title, before.Round, before.Opens, before.Wording, before.Action) != (after.Title, after.Round, after.Opens, after.Wording, after.Action))
            changes.Add("wording");
        return changes.ToArray();
    }

    // A date without a published hour counts from the start of that day in the official zone.
    public static DateTimeOffset? Cutoff(CalendarRound round, DateTimeOffset? instant)
    {
        if (round.Status is "cancelled" or "unannounced" || round.Closes is not { } day) return null;
        if (instant != null) return instant;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(round.Zone);
        var local = day.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(15);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    public static int? AlarmDays(DateTimeOffset cutoff, DateTimeOffset now) => (cutoff - now).TotalDays switch
    {
        <= 0 => null,
        <= 1 => 1,
        <= 7 => 7,
        _ => null
    };

    private static bool Same(object? a, object? b) => JsonNode.DeepEquals(Values(a), Values(b));

    private static JsonNode? Values(object? value)
    {
        static void Strip(JsonNode? node)
        {
            if (node is JsonObject item)
            {
                item.Remove("Source");
                foreach (var child in item) Strip(child.Value);
            }
            else if (node is JsonArray list) foreach (var child in list) Strip(child);
        }
        var result = JsonSerializer.SerializeToNode(value);
        Strip(result);
        return result;
    }
}
