using System.Text.Json;
using LogicMaple.Modules.Learning.Application;
using LogicMaple.Modules.Learning.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Learning.Infrastructure;

public sealed partial class AcademyStore
{
    IQueryable<Sitting> Attempts(ExamTarget t) => db.Set<Sitting>().Where(x => x.Product == t.Product && x.Edition == t.Edition && x.Lesson == t.Lesson);
    static ExamBank Bank(ExamRow row) => JsonSerializer.Deserialize<ExamBank>(row.Bank)!;
    async Task Manage(AcademyActor actor, ExamTarget t, CancellationToken ct)
    {
        if (t.Edition == 0)
        {
            if (!actor.Admin) throw new UnauthorizedAccessException();
            return;
        }
        var row = await Released().SingleOrDefaultAsync(x => x.Id == t.Product && x.Revision == t.Edition, ct) ?? throw new KeyNotFoundException();
        await Authorize(actor, row.Instructor, ct);
        if (!Draft(row).Sections.SelectMany(s => s.Lessons).Any(l => l.Id == t.Lesson)) throw new KeyNotFoundException();
    }

    public async Task<bool> Publish(AcademyActor actor, PublishExam input, CancellationToken ct)
    {
        var t = input.Target ?? throw new ArgumentException();
        if (t.Product == Guid.Empty || t.Lesson == Guid.Empty || input.Bank == null) throw new ArgumentException();
        await Manage(actor, t, ct);
        input.Bank.Validate();
        if (await db.Set<Enrollment>().AnyAsync(e => e.Product == t.Product && e.Edition == t.Edition, ct))
            throw new ArgumentException("Use a new edition once learning has started.");
        db.Add(new ExamRow(t.Lesson, t.Product, t.Edition, JsonSerializer.Serialize(input.Bank), actor.Id));
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<ExamView> Exam(Guid member, ExamTarget t, ExamChange? input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (t.Edition != 0 && (await Study(member, t.Product, t.Lesson, null, ct)).Card.Edition != t.Edition)
            throw new StaleCourse();
        var row = await db.Set<ExamRow>().FindAsync([t.Product, t.Edition, t.Lesson], ct) ?? throw new KeyNotFoundException();
        var bank = Bank(row);
        var last = await Attempts(t).Where(x => x.Member == member).OrderByDescending(x => x.Number).FirstOrDefaultAsync(ct);
        var now = clock.GetUtcNow();
        string State(Sitting? a) => a == null ? "ready" : a.Passed ? "passed" : a.Score != null ?
            (a.Score >= bank.Pass && bank.Rubric.Length > 0 && a.Reviewer == null ? "review" : "failed") : a.Until <= now ? "expired" : "active";
        if (input != null)
        {
            if (input.Number != (last?.Number ?? 0) || input.Revision != (last?.Revision ?? 0)) throw new StaleCourse();
            if (input.Action == "start")
            {
                if (State(last) is not ("ready" or "failed" or "expired") || input.Number >= bank.Limit) throw new StaleCourse();
                var indices = Enumerable.Range(0, bank.Questions.Length).ToArray();
                Random.Shared.Shuffle(indices);
                last = new Sitting(member, t.Lesson, t.Product, t.Edition, input.Number + 1, 1, now.AddMinutes(bank.Minutes),
                    JsonSerializer.Serialize(indices.Take(bank.Draw)), JsonSerializer.Serialize(Enumerable.Repeat(Array.Empty<string>(), bank.Draw)),
                    "", null, false, "", null);
                db.Add(last);
            }
            else
            {
                if (last == null || State(last) != "active" || input.Action is not ("save" or "submit")) throw new StaleCourse();
                var grade = bank.Grade(JsonSerializer.Deserialize<int[]>(last.Pool)!, input.Answers);
                var submit = input.Action == "submit";
                if (input.Assignment is not { Length: <= 8000 } || submit && bank.Rubric.Length > 0 && string.IsNullOrWhiteSpace(input.Assignment))
                    throw new ArgumentException("Check the assignment.");
                db.Entry(last).CurrentValues.SetValues(last with
                {
                    Revision = last.Revision + 1,
                    Responses = JsonSerializer.Serialize(input.Answers),
                    Assignment = input.Assignment,
                    Score = submit ? grade : null,
                    Passed = submit && grade >= bank.Pass && bank.Rubric.Length == 0
                });
            }
            await db.SaveChangesAsync(ct);
        }
        var state = State(last);
        var questions = last == null ? [] : JsonSerializer.Deserialize<int[]>(last.Pool)!.Select(i =>
        {
            var q = bank.Questions[i];
            return new ExamItem(q.Prompt, q.Kind, q.Choices, last.Score != null ? q.Explanation : null);
        }).ToArray();
        return new(bank.Limit, bank.Minutes, bank.Pass, bank.Rubric, last?.Number ?? 0, last?.Revision ?? 0, last?.Until, state, questions,
            last == null ? [] : JsonSerializer.Deserialize<string[][]>(last.Responses)!, last?.Assignment ?? "", last?.Score, last?.Feedback ?? "");
    }

    public async Task<bool> Mark(AcademyActor actor, MarkExam input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input.Target);
        var t = input.Target;
        await Manage(actor, t, ct);
        if (actor.Id == input.Member || string.IsNullOrWhiteSpace(input.Feedback) || input.Feedback.Length > 2000) throw new ArgumentException("Supply feedback for another learner.");
        var bank = Bank(await db.Set<ExamRow>().FindAsync([t.Product, t.Edition, t.Lesson], ct) ?? throw new KeyNotFoundException());
        var item = await Attempts(t).SingleOrDefaultAsync(x => x.Member == input.Member && x.Number == input.Number, ct) ?? throw new KeyNotFoundException();
        if (bank.Rubric.Length == 0 || item.Score == null || item.Score < bank.Pass || item.Reviewer != null) throw new StaleCourse();
        db.Entry(item).CurrentValues.SetValues(item with { Passed = input.Accept, Feedback = input.Feedback, Reviewer = actor.Id, Revision = item.Revision + 1 });
        await db.SaveChangesAsync(ct);
        return true;
    }
}
