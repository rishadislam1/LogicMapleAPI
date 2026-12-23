using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Publishing.Application;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private static async Task DiscussionChecks(Visitor buyer, Visitor other, Visitor teacher, Visitor moderator, Visitor guest, Guid course)
    {
        const string root = "v1/community/";
        const string queue = root + "queue";
        var qa = root + "qa/" + course;
        var review = root + "review/" + course;
        var stories = root + "experience/" + Guid.Empty;
        var correction = root + "correction/" + Guid.Empty;
        async Task<ThreadPage> Read(Visitor who, string path) =>
            (await (await who.Get(path)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ThreadPage>())!;
        async Task Decide(ThreadEntry post, string action, string remove = "") =>
            (await moderator.Post(queue, new ModerationChange(post.Id, post.Revision, action, "Policy review", remove))).EnsureSuccessStatusCode();
        var question = new PostChange("post", null, 0, "How do I draw shadows?", 0, false);
        Assert.False((await guest.Get(qa)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Post(qa, question)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Get(queue)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Post(review, question with { Rating = 5 })).StatusCode);
        (await buyer.Post(qa, question)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await buyer.Post(qa, question)).StatusCode);
        var post = Assert.Single((await Read(buyer, qa)).Entries);
        Assert.Empty((await Read(teacher, qa)).Entries);
        await Decide(post, "approve");
        post = Assert.Single((await Read(teacher, qa)).Entries);
        var reply = new PostChange("post", post.Id, post.Revision, "Start with soft edges.", 0, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.Post(qa, reply with { Action = "edit" })).StatusCode);
        (await teacher.Post(qa, reply)).EnsureSuccessStatusCode();
        var answer = (await Read(teacher, qa)).Entries.Single(x => x.Mine);
        Assert.True(answer.Instructor);
        await Decide(answer, "approve");
        Assert.Equal(2, (await Read(buyer, qa)).Entries.Length);
        (await teacher.Post(qa, reply with { Action = "like" })).EnsureSuccessStatusCode();
        Assert.Equal(1, (await Read(buyer, qa)).Entries.Single(x => x.Mine).Likes);
        (await teacher.Post(qa, reply with { Action = "report", Text = "Needs review" })).EnsureSuccessStatusCode();
        var flagged = Assert.Single((await Read(buyer, qa)).Entries);
        Assert.Equal("reported", flagged.State);
        await Decide(flagged, "reject");
        var rejected = Assert.Single((await Read(buyer, qa)).Entries);
        (await buyer.Post(qa, reply with { Action = "appeal", Revision = rejected.Revision, Text = "Please check again" })).EnsureSuccessStatusCode();
        var appealed = Assert.Single((await Read(buyer, qa)).Entries);
        await Decide(appealed, "redact", "shadows");
        var modified = Assert.Single((await Read(buyer, qa)).Entries);
        Assert.DoesNotContain("shadows", modified.Text);
        var audit = Assert.Single((await (await moderator.Get(queue)).Content.ReadFromJsonAsync<QueuePage>())!.Items);
        Assert.Contains(audit.History, x => x.Action == "appeal");
        await Decide(modified, "block");
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(qa)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Post(review, question with { Rating = 5 })).StatusCode);
        await Decide(modified with { Revision = modified.Revision + 1 }, "unblock");
        (await buyer.Post(review, question with { Rating = 5, Text = "Useful lessons" })).EnsureSuccessStatusCode();
        await Decide(Assert.Single((await Read(buyer, review)).Entries), "approve");
        Assert.Equal(5, Assert.Single((await Read(guest, review)).Entries).Rating);
        Assert.Equal(HttpStatusCode.BadRequest, (await buyer.Post(stories, question with { Text = "planning" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await buyer.Post(stories, question with { Consent = true, Text = "admission letter" })).StatusCode);
        var consent = question with { Consent = true, Text = "planning" };
        (await buyer.Post(stories, consent)).EnsureSuccessStatusCode();
        var story = Assert.Single((await Read(buyer, stories)).Entries);
        await Decide(story, "approve");
        var summary = await Read(guest, stories);
        Assert.Empty(summary.Entries);
        Assert.Equal(1, Assert.Single(summary.Summary).Count);
        (await buyer.Post(stories, consent with { Action = "withdraw", Post = story.Id, Revision = 2 })).EnsureSuccessStatusCode();
        Assert.Empty((await Read(guest, stories)).Summary);
        Assert.Equal(HttpStatusCode.BadRequest, (await buyer.Post(correction, question with { Text = "https://spam.test" })).StatusCode);
        (await buyer.Post(correction, question)).EnsureSuccessStatusCode();
        await Decide(Assert.Single((await Read(buyer, correction)).Entries), "resolve");
        Assert.Empty((await Read(guest, correction)).Entries);
    }
}
