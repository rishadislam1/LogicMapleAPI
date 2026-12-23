using System.Security.Cryptography;
using System.Text.Json;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

// Reads the append-only revision logs. Members see only changes to items they saved or track.
public sealed class AdmissionAlerts(AdmissionsDb db, IInstitutions institutions, IShortlistPrivacy privacy, TimeProvider clock)
{
    private sealed record Snapshot(ProgrammeDraft Draft);

    // Returns the number of shortlists that could not be read.
    public async Task<int> Programmes(DateTimeOffset since, Func<AdmissionAlert, CancellationToken, Task> publish, CancellationToken ct)
    {
        var recent = await db.Set<Revision>().AsNoTracking().Where(r => r.Written >= since && (r.Action == "publish" || r.Action == "archive"))
            .OrderBy(r => r.Written).ThenBy(r => r.Number).ToListAsync(ct);
        if (recent.Count == 0) return 0;
        var ids = recent.Select(r => r.ProgrammeId).Distinct().ToArray();
        var owners = await db.Set<Programme>().AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Department.InstitutionId }).ToDictionaryAsync(p => p.Id, p => p.InstitutionId, ct);
        var verified = (await institutions.Verified(owners.Values.Distinct().ToArray(), ct)).Select(i => i.Id).ToHashSet();
        var events = new List<(Guid Id, string Change, string Title, string Changes)>();
        foreach (var row in recent.Where(r => verified.Contains(owners[r.ProgrammeId])))
        {
            var earlier = db.Set<Revision>().AsNoTracking().Where(r => r.ProgrammeId == row.ProgrammeId && r.Number < row.Number);
            var last = await earlier.Where(r => r.Action == "publish" || r.Action == "archive").OrderByDescending(r => r.Number).FirstOrDefaultAsync(ct);
            var published = await earlier.Where(r => r.Action == "publish").OrderByDescending(r => r.Number).FirstOrDefaultAsync(ct);
            // A first publication has no followers. Archiving an unpublished draft changes nothing public.
            if (published == null || last == null || row.Action == "archive" && last.Action == "archive") continue;
            string[] changes = row.Action == "archive" ? ["archived"] :
                [.. last.Action == "archive" ? new[] { "available" } : [], .. ChangeSummary.Programme(Read(published), Read(row))];
            if (changes.Length > 0) events.Add((row.ProgrammeId, $"programme:{row.ProgrammeId:N}:{row.Number}", row.Title, string.Join(',', changes)));
        }
        if (events.Count == 0) return 0;
        var skipped = 0;
        var alerts = new List<AdmissionAlert>();
        await foreach (var saved in db.Set<SavedList>().AsNoTracking().AsAsyncEnumerable().WithCancellation(ct))
        {
            HashSet<string> keys;
            try
            {
                keys = privacy.Read(saved.Owner, saved.ProtectedData).Choices.Where(c => c.Target.Kind == "programmes").Select(c => c.Target.Key).ToHashSet();
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException) { skipped++; continue; }
            alerts.AddRange(events.Where(e => keys.Contains(e.Id.ToString("D")))
                .Select(e => new AdmissionAlert(saved.Owner, "programme-changed", e.Id, e.Change, e.Title, e.Changes)));
        }
        foreach (var alert in alerts) await publish(alert, ct);
        return skipped;
    }

    public async Task Deadlines(DateTimeOffset since, Func<AdmissionAlert, CancellationToken, Task> publish, CancellationToken ct)
    {
        var recent = await db.Set<CalendarRevision>().AsNoTracking().Where(r => r.Written >= since && r.Sequence > 1)
            .OrderBy(r => r.Written).ThenBy(r => r.Sequence).ToListAsync(ct);
        foreach (var row in recent)
        {
            var before = await db.Set<CalendarRevision>().AsNoTracking().SingleAsync(r => r.Id == row.Id && r.Sequence == row.Sequence - 1, ct);
            var round = Round(row);
            var changes = ChangeSummary.Deadline(Round(before), round);
            if (changes.Length == 0) continue;
            // A member who already reviewed this revision on the deadline page needs no alert.
            foreach (var member in await db.Set<CalendarWatch>().Where(w => w.Id == row.Id && w.Seen < row.Sequence).Select(w => w.Owner).ToListAsync(ct))
                await publish(new(member, "deadline-changed", row.Id, $"deadline:{row.Id:N}:{row.Sequence}", Name(round), string.Join(',', changes)), ct);
        }
    }

    // One alarm per tracked cutoff at 7 days and at 1 day. A moved date starts a new pair.
    public async Task Alarms(Func<AdmissionAlert, CancellationToken, Task> publish, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var latest = await db.Set<CalendarRevision>().AsNoTracking().Where(r => db.Set<CalendarWatch>().Any(w => w.Id == r.Id) &&
            !db.Set<CalendarRevision>().Any(n => n.Id == r.Id && n.Sequence > r.Sequence)).ToListAsync(ct);
        foreach (var row in latest)
        {
            var round = Round(row);
            if (ChangeSummary.Cutoff(round, row.Instant) is not { } cutoff || ChangeSummary.AlarmDays(cutoff, now) is not { } days) continue;
            var title = FormattableString.Invariant($"{Name(round)} · {round.Closes:yyyy-MM-dd}{(round.Hour is { } hour ? $" {hour:HH\\:mm}" : "")} {round.Zone}");
            var changes = $"due-{days}" + (round.Status == "estimated" ? ",estimated" : "");
            var change = $"alarm:{row.Id:N}:{cutoff.ToUnixTimeSeconds()}:{days}";
            foreach (var member in await db.Set<CalendarWatch>().Where(w => w.Id == row.Id).Select(w => w.Owner).ToListAsync(ct))
                await publish(new(member, "deadline-alarm", row.Id, change, title, changes), ct);
        }
    }

    private static string Name(CalendarRound round)
    {
        static string Cut(string value) => value.Length <= 120 ? value : value[..119] + "…";
        return $"{Cut(round.Title)} · {Cut(round.Round)}";
    }

    private static ProgrammeDraft Read(Revision row) => JsonSerializer.Deserialize<Snapshot>(row.Payload, JsonSerializerOptions.Web)!.Draft;
    private static CalendarRound Round(CalendarRevision row) => JsonSerializer.Deserialize<CalendarRound>(row.Payload)!;
}
