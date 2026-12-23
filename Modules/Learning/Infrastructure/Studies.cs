using System.Text.Json;
using LogicMaple.Modules.Learning.Application;
using LogicMaple.Modules.Learning.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Learning.Infrastructure;

public sealed partial class AcademyStore
{
    public async Task<StudyCard[]> Library(Guid member, CancellationToken ct)
    {
        var ids = await media.Owned(member, ct);
        var available = await Released().Where(r => ids.Contains(r.Id)).Select(r => r.Id).Distinct().ToArrayAsync(ct);
        var cards = new List<StudyCard>();
        foreach (var id in available)
            cards.Add((await Study(member, id, null, null, ct)).Card);
        return cards.OrderBy(c => c.Title).ToArray();
    }

    public async Task<StudyView> Study(Guid member, Guid id, Guid? lesson, StudyCommand? command, CancellationToken ct)
    {
        if (!await media.HasAccess(member, id, ct)) throw new UnauthorizedAccessException();
        var set = db.Set<Enrollment>();
        var old = await set.FindAsync([member, id], ct);
        var released = Released().Where(r => r.Id == id);
        var latest = await released.OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
        var edition = old?.Edition ?? await media.Purchased(member, id, ct) ?? latest.Revision;
        var revision = old?.Revision ?? 0;
        if (command != null && (command.Revision != revision || command.Edition != edition)) throw new StaleCourse();
        var upgrade = command?.Action == "upgrade";
        if (upgrade)
        {
            if (latest.Revision <= edition) throw new StaleCourse();
            edition = latest.Revision;
        }
        var course = Draft(edition == latest.Revision ? latest :
            await released.SingleOrDefaultAsync(r => r.Revision == edition, ct) ?? throw new KeyNotFoundException());
        var lessons = course.Sections.SelectMany(s => s.Lessons).ToArray();
        if (lessons.Length == 0) throw new KeyNotFoundException();
        var work = old == null ? new StudyWork([], [], null) : JsonSerializer.Deserialize<StudyWork>(old.Work)!;
        if (upgrade) work = new([], work.Notes, null);
        if (lesson.HasValue && !work.Allowed(lesson.Value, lessons)) throw new UnauthorizedAccessException();
        var due = old?.Due;
        var zone = old?.Zone ?? "UTC";
        var reminder = old?.Reminder ?? Guid.Empty;
        if (command?.Action == "schedule")
        {
            zone = command.Zone ?? "UTC";
            if (zone.Length > 100 || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _) ||
                command.Due is { } date && (date <= clock.GetUtcNow() || date > clock.GetUtcNow().AddYears(2)))
                throw new ArgumentException("Choose a future time and valid time zone.");
            due = command.Due?.ToUniversalTime();
            reminder = Guid.NewGuid();
        }
        else if (command != null && !upgrade)
        {
            if (command.Action == "complete" && command.Lesson is Guid target &&
                await db.Set<ExamRow>().AnyAsync(x => x.Product == id && x.Edition == edition && x.Lesson == target, ct)
                && !await Attempts(new(id, edition, target)).AnyAsync(x => x.Member == member && x.Passed, ct))
                throw new ArgumentException("Pass the assessment before completing this lesson.");
            work = work.Record(command.Lesson ?? Guid.Empty, lessons, command.Action, command.Note);
        }
        if (work.Finished.Count == lessons.Length) due = null;
        if (command != null)
        {
            var entry = new Enrollment(member, id, edition, ++revision, JsonSerializer.Serialize(work), work.Finished.Count,
                lessons.Length, clock.GetUtcNow(), due, zone, reminder);
            if (old == null) set.Add(entry);
            else db.Entry(old).CurrentValues.SetValues(entry);
            await db.SaveChangesAsync(ct);
        }
        var next = work.Next(lessons);
        var card = new StudyCard(id, course.Title, edition, latest.Revision, revision, work.Finished.Count,
            lessons.Length, work.Last ?? next, due, zone);
        var safe = course with
        {
            Sections = course.Sections.Select(s => s with
            {
                Lessons = s.Lessons.Select(l => l.Id == next || work.Finished.Contains(l.Id) ? l :
                    l with { Body = "", Resources = [], Video = null, Book = null }).ToArray()
            }).ToArray()
        };
        return new(card, safe, work.Finished.ToArray(), work.Notes);
    }

    public async Task<ClassReport[]> Reports(AcademyActor actor, CancellationToken ct)
    {
        await Authorize(actor, actor.Id, ct);
        var rows = await (from e in db.Set<Enrollment>()
                          join r in Rows on new { Id = e.Product, Revision = e.Edition } equals new { r.Id, r.Revision }
                          where actor.Admin || r.Instructor == actor.Id
                          select new { e.Product, e.Edition, r.Title, e.Completed, e.Total }).ToArrayAsync(ct);
        return rows.GroupBy(r => new { r.Product, r.Title, r.Edition }).Select(g => new ClassReport(
            g.Key.Product, g.Key.Title, g.Key.Edition, g.Count(), g.Count(x => x.Completed == x.Total),
            decimal.Round(g.Average(x => 100m * x.Completed / x.Total), 1),
            g.Select(x => 100 * x.Completed / x.Total).Order().ToArray())).ToArray();
    }
}

public sealed class StudyReminders(LearningDb db, ICourseMedia media, TimeProvider clock)
{
    public async Task Send(Func<Guid, Guid, Guid, CancellationToken, Task> deliver, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await db.Set<Enrollment>().Where(e => e.Due <= now).OrderBy(e => e.Due).Take(25).ToListAsync(ct);
        foreach (var item in due)
        {
            if (await media.HasAccess(item.Member, item.Product, ct))
                await deliver(item.Member, item.Product, item.Reminder, ct);
            db.Entry(item).CurrentValues.SetValues(item with { Due = null, Revision = item.Revision + 1 });
            await db.SaveChangesAsync(ct);
        }
    }
}
