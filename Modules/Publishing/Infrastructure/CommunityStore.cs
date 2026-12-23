using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Publishing.Infrastructure;

public sealed class CommunityStore(PublishingDb db, TimeProvider clock, ICommunityCourses courses, ArticleStore articles, HubStore videos)
{
    DbSet<PostRow> Posts => db.Set<PostRow>();
    DbSet<Interaction> Actions => db.Set<Interaction>();
    DbSet<CommunityBlock> Blocks => db.Set<CommunityBlock>();

    async Task<(bool Teacher, bool Allowed)> Access(Participant user, string kind, Guid topic, CancellationToken ct)
    {
        var signed = user.Id != Guid.Empty;
        if (kind is "qa" or "review")
        {
            var teacher = user.Instructor && await courses.Instructor(user.Id, topic, ct);
            var paid = signed && await courses.Purchased(user.Id, topic, ct);
            if (kind == "qa" && !teacher && !paid) throw new UnauthorizedAccessException();
            if (kind == "review" && !await courses.Available(topic, ct)) throw new KeyNotFoundException();
            return (teacher, kind == "qa" || paid && !teacher && !await courses.Instructor(user.Id, topic, ct));
        }
        var exists = kind switch
        {
            "article" => await articles.Published(topic, ct),
            "tutorial" => await db.Set<TutorialRow>().AnyAsync(x => x.Id == topic && x.Live != null, ct),
            "video" => (await videos.Browse(ct)).Videos.Any(x => x.Id == topic),
            "story" or "experience" or "correction" => topic == Guid.Empty,
            _ => false
        };
        if (!exists) throw new KeyNotFoundException();
        return (false, signed);
    }

    async Task<bool> Visible(PostRow post, CancellationToken ct)
    {
        for (var depth = 0; depth <= 5; depth++)
        {
            if (post.State != "approved" || await Blocks.AnyAsync(x => x.Member == post.Author, ct)) return false;
            if (post.Parent == null) return true;
            post = await Posts.SingleAsync(x => x.Id == post.Parent, ct);
        }
        return false;
    }

    public async Task<ThreadPage> Read(Participant user, string kind, Guid topic, CancellationToken ct)
    {
        var access = await Access(user, kind, topic, ct);
        var signed = user.Id != Guid.Empty;
        var blocked = signed && await Blocks.AnyAsync(x => x.Member == user.Id, ct);
        if (blocked && kind == "qa") throw new UnauthorizedAccessException();
        var rows = Posts.Where(x => x.Kind == kind && x.Topic == topic);
        var summary = kind == "experience" ? await rows.Where(x => x.State == "approved" && !Blocks.Any(b => b.Member == x.Author))
            .GroupBy(x => x.Body).Select(g => new ExperienceCount(g.Key, g.Count())).ToArrayAsync(ct) : [];
        var personal = kind is "experience" or "correction";
        var list = await rows.Where(x => x.Author == user.Id || !personal && x.State == "approved")
            .OrderByDescending(x => x.Created).Take(100).ToListAsync(ct);
        var ids = list.Select(p => p.Id).ToArray();
        var actions = await Actions.Where(x => ids.Contains(x.Post)).Select(x => new { x.Post, x.Kind, x.Member }).ToListAsync(ct);
        var entries = new List<ThreadEntry>();
        foreach (var p in list)
        {
            var mine = p.Author == user.Id;
            if (!mine && !await Visible(p, ct)) continue;
            var interactions = actions.Where(x => x.Post == p.Id).ToArray();
            entries.Add(new(p.Id, p.Parent, p.Body, p.State, p.Revision, p.Rating, p.Instructor, mine,
                interactions.Count(x => x.Kind == "like"), interactions.Any(x => x.Kind == "like" && x.Member == user.Id),
                interactions.Any(x => x.Kind == "report" && x.Member == user.Id), p.Created));
        }
        return new(signed, blocked, !blocked && access.Allowed, entries.ToArray(), summary);
    }

    void Audit(PostRow p, Guid actor, string action, string reason) =>
        db.Add(new Decision(p.Id, p.Revision, actor, action, reason, clock.GetUtcNow()));

    public async Task<bool> Change(Participant user, string kind, Guid topic, PostChange input, CancellationToken ct)
    {
        var member = user.Id;
        if (member == Guid.Empty) throw new UnauthorizedAccessException();
        var access = await Access(user, kind, topic, ct);
        var action = input.Action;
        if (await Blocks.AnyAsync(x => x.Member == member, ct) && action is not ("appeal" or "withdraw")) throw new UnauthorizedAccessException();
        var now = clock.GetUtcNow();
        var post = input.Post == null ? null : await Posts.SingleOrDefaultAsync(x => x.Id == input.Post && x.Kind == kind && x.Topic == topic, ct) ?? throw new KeyNotFoundException();
        if (post != null && post.Revision != input.Revision) throw new RevisionConflict();
        if (action == "post")
        {
            if (!access.Allowed) throw new UnauthorizedAccessException();
            if (post != null)
            {
                if (kind is "story" or "experience" or "correction" || !await Visible(post, ct)) throw new UnauthorizedAccessException();
                var parent = post;
                for (int i = 1; parent.Parent != null; i++)
                {
                    if (i >= 5) throw new ArgumentException("Reply depth exceeded.");
                    parent = await Posts.SingleAsync(x => x.Id == parent.Parent, ct);
                }
            }
            if (kind == "story" && !input.Consent) throw new ArgumentException("Public story consent required.");
            if (kind == "experience" && (!input.Consent || !Discussion.Experiences.Contains(input.Text))) throw new ArgumentException("Choose a topic and opt in.");
            if (kind == "review" && post == null && input.Rating is < 1 or > 5) throw new ArgumentException("Choose one to five.");
            var text = Discussion.Text(input.Text);
            if (await Posts.CountAsync(x => x.Author == member && x.Created > now.AddMinutes(-5), ct) >= 8 ||
               await Posts.AnyAsync(x => x.Author == member && x.Kind == kind && x.Topic == topic && x.Body == text && x.State != "withdrawn", ct))
                throw new ArgumentException("Duplicate or posting too quickly.");
            var row = new PostRow(Guid.NewGuid(), kind, topic, member, post?.Id, text, kind == "review" && post == null ? input.Rating : 0,
                access.Teacher, "pending", 1, now);
            Posts.Add(row);
            Audit(row, member, kind is "story" or "experience" ? "opt-in" : "post", "");
        }
        else if (post == null) throw new KeyNotFoundException();
        else if (action is "like" or "report")
        {
            if (kind is "experience" or "correction" || post.Author == member || !await Visible(post, ct)) throw new UnauthorizedAccessException();
            var old = await Actions.FindAsync([post.Id, member, action], ct);
            if (old != null && action == "like") Actions.Remove(old);
            else if (old == null)
            {
                Actions.Add(new(post.Id, member, action, action == "report" ? Discussion.Text(input.Text) : "", now));
                if (action == "report") Update(post, member, "reported", action, "", post.Body);
            }
            else throw new RevisionConflict();
        }
        else
        {
            if (post.Author != member) throw new UnauthorizedAccessException();
            if (action == "withdraw" && post.State != "withdrawn") Update(post, member, "withdrawn", action, "", "");
            else if (action == "appeal" && post.State == "rejected") Update(post, member, "appealed", action, Discussion.Text(input.Text), post.Body);
            else if (action == "edit" && kind is not ("experience" or "story") && post.State is "pending" or "approved")
                Update(post, member, "pending", action, "", Discussion.Text(input.Text));
            else throw new ArgumentException("Invalid action.");
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    void Update(PostRow row, Guid actor, string state, string action, string reason, string text)
    {
        var next = row with { State = state, Body = text, Revision = row.Revision + 1 };
        db.Entry(row).CurrentValues.SetValues(next);
        Audit(next, actor, action, reason);
    }

    public async Task<QueuePage> Queue(Participant user, string? state, string? search, int page, CancellationToken ct)
    {
        if (!user.Moderator) throw new UnauthorizedAccessException();
        if (page is < 0 or > 10000 || search?.Length > 100) throw new ArgumentException();
        var query = Posts.AsNoTracking().Where(x => x.State != "withdrawn" || state == "blocked");
        query = string.IsNullOrEmpty(state) ? query.Where(x => x.State == "pending" || x.State == "reported" || x.State == "appealed") :
            state == "blocked" ? query.Where(x => Blocks.Any(b => b.Member == x.Author)) : query.Where(x => x.State == state);
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(x => x.Body.Contains(search) || x.Kind == search);
        var rows = await query.OrderBy(x => x.Created).ThenBy(x => x.Id).Skip(page * 20).Take(21).ToArrayAsync(ct);
        var results = new List<QueueEntry>();
        foreach (var p in rows.Take(20))
        {
            var reports = await Actions.Where(x => x.Post == p.Id && x.Kind == "report").Select(x => x.Reason).ToArrayAsync(ct);
            var history = await db.Set<Decision>().Where(x => x.Post == p.Id).OrderBy(x => x.Revision)
                .Select(x => new HistoryItem(x.Action, x.Reason, x.Created)).ToArrayAsync(ct);
            results.Add(new(p.Id, p.Kind, p.Topic, p.Body, p.Rating, p.State, p.Revision, await Blocks.AnyAsync(x => x.Member == p.Author, ct), reports, history));
        }
        return new(results.ToArray(), rows.Length > 20);
    }

    public async Task<bool> Moderate(Participant user, ModerationChange change, CancellationToken ct)
    {
        if (!user.Moderator) throw new UnauthorizedAccessException();
        var p = await Posts.FindAsync([change.Post], ct) ?? throw new KeyNotFoundException();
        if (p.Author == user.Id) throw new UnauthorizedAccessException();
        if (change.Revision != p.Revision || p.State == "withdrawn" && change.Action != "unblock") throw new RevisionConflict();
        var reason = Discussion.Text(change.Reason);
        var state = p.State;
        var body = p.Body;
        var block = await Blocks.FindAsync([p.Author], ct);
        switch (change.Action)
        {
            case "block" when block == null: Blocks.Add(new(p.Author, user.Id, clock.GetUtcNow())); break;
            case "unblock" when block != null: Blocks.Remove(block); break;
            case "approve" when block == null && p.Kind != "correction" && state is "pending" or "reported" or "appealed":
                if (p.Kind == "review" && !await courses.Purchased(p.Author, p.Topic, ct)) throw new UnauthorizedAccessException();
                state = "approved"; break;
            case "resolve" when p.Kind == "correction": state = "resolved"; break;
            case "reject": state = "rejected"; break;
            case "redact" when p.Kind != "experience" && !string.IsNullOrWhiteSpace(change.Remove) && body.Contains(change.Remove):
                body = body.Replace(change.Remove, "[…]");
                state = "pending"; break;
            default: throw new ArgumentException("Invalid decision.");
        }
        Update(p, user.Id, state, change.Action, reason, body);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
