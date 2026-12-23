using System.Text.Json;
using LogicMaple.Modules.Learning.Application;
using LogicMaple.Modules.Learning.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Learning.Infrastructure;

public sealed partial class AcademyStore(LearningDb db, ICourseMedia media, TimeProvider clock)
{
    IQueryable<EditionRow> Rows => db.Set<EditionRow>().AsNoTracking();
    static CourseDraft Draft(EditionRow row) => JsonSerializer.Deserialize<CourseDraft>(row.Content)!;
    static CourseVersion Version(EditionRow r) => new(r.Id, r.Title, r.Revision, r.State, r.Written, r.Release, r.Feedback);
    async Task Authorize(AcademyActor actor, Guid instructor, CancellationToken ct)
    {
        if (!actor.Admin && (!actor.Instructor || actor.Id != instructor ||
            !await db.Set<TeacherRow>().AnyAsync(t => t.Id == instructor && t.Active, ct)))
            throw new UnauthorizedAccessException();
    }

    public async Task<TeacherProfile> Teacher(AcademyActor actor, TeacherProfile profile, CancellationToken ct)
    {
        if (!actor.Admin) throw new UnauthorizedAccessException();
        if (profile.Id == Guid.Empty || string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 120 ||
            profile.Bio is not { Length: <= 1500 }) throw new ArgumentException("Invalid instructor profile.");
        var row = await db.Set<TeacherRow>().FindAsync([profile.Id], ct);
        if ((row?.Revision ?? 0) != profile.Revision) throw new StaleCourse();
        var next = new TeacherRow(profile.Id, profile.Name, profile.Bio, profile.Active, profile.Revision + 1, actor.Id);
        if (row == null) db.Add(next);
        else db.Entry(row).CurrentValues.SetValues(next);
        await db.SaveChangesAsync(ct);
        return profile with { Revision = next.Revision };
    }

    public async Task<CourseWorkspace> Studio(AcademyActor actor, CancellationToken ct)
    {
        await Authorize(actor, actor.Id, ct);
        var teachers = await db.Set<TeacherRow>().Where(t => actor.Admin || t.Id == actor.Id)
            .OrderBy(t => t.Name).Select(t => new TeacherProfile(t.Id, t.Name, t.Bio, t.Active, t.Revision)).ToArrayAsync(ct);
        var versions = await Rows.Where(r => actor.Admin || r.Instructor == actor.Id)
            .OrderByDescending(r => r.Written).Select(r => new CourseVersion(r.Id, r.Title, r.Revision, r.State, r.Written, r.Release, r.Feedback)).ToArrayAsync(ct);
        return new(actor.Admin, teachers, versions);
    }

    public async Task<CourseDraft> Inspect(AcademyActor actor, Guid id, int revision, CancellationToken ct)
    {
        var row = await Rows.SingleOrDefaultAsync(r => r.Id == id && r.Revision == revision, ct) ?? throw new KeyNotFoundException();
        await Authorize(actor, row.Instructor, ct);
        return Draft(row);
    }

    public async Task<CourseAsset[]> Assets(AcademyActor actor, Guid id, CancellationToken ct)
    {
        var last = await Rows.Where(r => r.Id == id).OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
        await Authorize(actor, last.Instructor, ct);
        return await media.Choices(id, ct);
    }

    async Task Quality(CourseDraft item, CancellationToken ct)
    {
        if (item.Includes.Length > 0)
        {
            var offers = await Catalogue(ct);
            if (item.Includes.Any(id => !offers.Any(o => o.Id == id && o.Includes.Length == 0)))
                throw new ArgumentException("Only released courses can be bundled.");
            return;
        }
        var files = (await media.Choices(item.Id, ct)).Select(a => (a.Id, a.Kind)).ToHashSet();
        if (!files.Contains((item.Preview!.Value, "preview"))) throw new ArgumentException("Select a public preview.");
        foreach (var lesson in item.Sections.SelectMany(s => s.Lessons))
            if (lesson.Video is Guid video && !files.Contains((video, "lesson")) ||
                lesson.Resources.Any(id => !files.Contains((id, "resource"))))
                throw new ArgumentException("Choose ready, paid assets scoped to this course.");
    }

    public async Task<CourseVersion> Change(AcademyActor actor, CourseChange command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command.Draft);
        var item = command.Draft;
        var previous = await Rows.Where(r => r.Id == item.Id).OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct);
        await Authorize(actor, previous?.Instructor ?? item.Instructor, ct);
        if ((previous?.Revision ?? 0) != command.Expected) throw new StaleCourse();
        var now = clock.GetUtcNow();
        var action = command.Action;
        if (action is "approve" or "return" or "archive")
        {
            if (!actor.Admin) throw new UnauthorizedAccessException();
            if (previous == null || action != "archive" && previous.State != "review") throw new StaleCourse();
            item = Draft(previous);
        }
        else if (action == "draft" && previous == null)
            item = item with { Id = Guid.NewGuid() };
        else if (previous == null || action is not ("draft" or "submit")) throw new ArgumentException("Save a draft first.");
        if (previous != null && item.Includes != null && (Draft(previous).Includes.Length > 0) != (item.Includes.Length > 0))
            throw new ArgumentException("Create a separate product to switch between a course and a bundle.");
        if (!actor.Admin && (item.Instructor != actor.Id || item.Rank != (previous == null ? 0 : Draft(previous).Rank) ||
            item.Includes is not { Length: 0 } || previous != null && Draft(previous).Includes.Length != 0))
            throw new UnauthorizedAccessException();
        if (action != "archive" && !await db.Set<TeacherRow>().AnyAsync(t => t.Id == item.Instructor && t.Active, ct))
            throw new ArgumentException("Choose an active instructor.");
        var review = action is "submit" or "approve";
        item.Validate(review);
        if (review) await Quality(item, ct);
        if (command.Feedback is not { Length: <= 1500 } || action == "return" && string.IsNullOrWhiteSpace(command.Feedback))
            throw new ArgumentException("Provide review feedback.");
        var state = action switch { "submit" => "review", "approve" => "approved", "return" => "returned", "archive" => "archived", _ => "draft" };
        var next = new EditionRow(item.Id, command.Expected + 1, item.Instructor, item.Title, state,
            JsonSerializer.Serialize(item), actor.Id, now, action == "approve" ? command.Release?.ToUniversalTime() ?? now : null, command.Feedback);
        db.Add(next);
        await db.SaveChangesAsync(ct);
        return Version(next);
    }

    public async Task<bool> Teaches(Guid member, Guid course, CancellationToken ct) =>
        await Released().Where(x => x.Id == course).OrderByDescending(x => x.Revision).Select(x => x.Instructor).FirstOrDefaultAsync(ct) == member &&
        await db.Set<TeacherRow>().AnyAsync(x => x.Id == member && x.Active, ct);

    IQueryable<EditionRow> Released()
    {
        var now = clock.GetUtcNow();
        return Rows.Where(r => r.State == "approved" && r.Release <= now &&
            !Rows.Any(n => n.Id == r.Id && n.Revision > r.Revision && n.State == "archived" && n.Written < r.Release));
    }

    public async Task<(string Title, int Revision, DateTimeOffset Release, CoursePrice[] Prices)[]> PriceHistory(Guid id, CancellationToken ct)
    {
        var versions = await Rows.Where(r => r.Id == id && r.State == "approved")
            .OrderByDescending(r => r.Revision).ToArrayAsync(ct);
        return versions.Select(r => (r.Title, r.Revision, r.Release!.Value, Draft(r).Prices)).ToArray();
    }

    public async Task<CourseOffer[]> Catalogue(CancellationToken ct)
    {
        var released = Released();
        var rows = await released.Where(r => !released.Any(n => n.Id == r.Id && n.Revision > r.Revision)
            && !Rows.Any(n => n.Id == r.Id && n.Revision > r.Revision && n.State == "archived"))
            .Join(db.Set<TeacherRow>(), r => r.Instructor, t => t.Id, (r, t) => new { Row = r, t.Name, t.Bio }).ToArrayAsync(ct);
        var items = rows.Select(x => (Course: Draft(x.Row), x.Name, x.Bio, x.Row.Revision)).ToArray();
        var minutes = items.Where(x => x.Course.Includes.Length == 0).ToDictionary(x => x.Course.Id,
            x => x.Course.Sections.SelectMany(s => s.Lessons).Sum(l => l.Minutes));
        return items.Where(x => x.Course.Includes.All(minutes.ContainsKey)).Select(x =>
        {
            var c = x.Course;
            return new CourseOffer(c.Id, x.Revision, x.Name, x.Bio, c.Title, c.Summary, c.Subject, c.Language,
                c.Level, c.Outcomes, c.Prerequisites, c.Faq, c.Prices, c.Includes.Length == 0 ? c.Preview : null,
                c.Sections.Select(s => new CourseOutline(s.Title, s.Lessons.Select(l => l.Title).ToArray())).ToArray(),
                c.Includes, c.Includes.Length > 0 ? c.Includes.Sum(id => minutes[id]) : minutes[c.Id], c.Rank);
        }).OrderByDescending(o => o.Rank).ThenBy(o => o.Title).ToArray();
    }

    public async Task<CourseDraft> Learn(Guid member, Guid id, int? edition, CancellationToken ct)
    {
        var view = await Study(member, id, null, null, ct);
        if (edition.HasValue && edition != view.Card.Edition) throw new KeyNotFoundException();
        return view.Course;
    }

    public async Task<Guid[]> Wishlist(Guid member, WishlistChange? input, CancellationToken ct)
    {
        var wishes = db.Set<Wish>();
        if (input != null)
        {
            var current = await wishes.FindAsync([member, input.Id], ct);
            if (!input.Save && current != null) db.Remove(current);
            if (input.Save && current == null)
            {
                if (!(await Catalogue(ct)).Any(o => o.Id == input.Id)) throw new KeyNotFoundException();
                db.Add(new Wish(member, input.Id));
            }
            await db.SaveChangesAsync(ct);
        }
        return await wishes.Where(w => w.Member == member).Select(w => w.Product).ToArrayAsync(ct);
    }
}
