using LogicMaple.Modules.Learning.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Learning.Infrastructure;

public sealed partial class AcademyStore
{
    static CertificateView ViewAward(Award a, string title) => new(a.Token, title, a.Edition, a.Issued, a.Shared, a.RevokedBy != null);

    public async Task<ExamDesk> Desk(AcademyActor actor, CancellationToken ct)
    {
        await Authorize(actor, actor.Id, ct);
        var banks = await db.Set<ExamRow>().Where(b => actor.Admin || Rows.Any(e => e.Id == b.Product && e.Revision == b.Edition && e.Instructor == actor.Id))
            .AsNoTracking().ToListAsync(ct);
        var reviews = new List<ReviewItem>();
        var exams = new List<PublishExam>();
        foreach (var b in banks)
        {
            var bank = Bank(b);
            var target = new ExamTarget(b.Product, b.Edition, b.Lesson);
            exams.Add(new(target, bank));
            if (bank.Rubric.Length == 0) continue;
            var waiting = await Attempts(target).Where(a => a.Score >= bank.Pass && a.Reviewer == null)
                .Select(a => new { a.Member, a.Number, a.Assignment }).ToListAsync(ct);
            reviews.AddRange(waiting.Select(a => new ReviewItem(target, a.Member, a.Number, a.Assignment, bank.Rubric)));
        }
        var candidates = new List<Candidate>();
        if (actor.Admin)
        {
            var completed = await (from e in db.Set<Enrollment>()
                                   where e.Completed == e.Total
                                   join r in Rows on new { Id = e.Product, Revision = e.Edition } equals new { r.Id, r.Revision }
                                   select new { e.Product, e.Edition, e.Member, r.Title }).ToListAsync(ct);
            var issued = await (from a in db.Set<Award>()
                                join r in Rows on new { Id = a.Product, Revision = a.Edition } equals new { r.Id, r.Revision }
                                select new { Award = a, r.Title }).ToListAsync(ct);
            candidates.AddRange(issued.Select(x => new Candidate(x.Award.Member, x.Award.Product, x.Title, x.Award.Edition, ViewAward(x.Award, x.Title))));
            candidates.AddRange(completed.Where(e => !issued.Any(x => x.Award.Member == e.Member && x.Award.Product == e.Product && x.Award.Edition == e.Edition))
                .Select(e => new Candidate(e.Member, e.Product, e.Title, e.Edition, null)));
        }
        return new(actor.Admin, exams.ToArray(), reviews.ToArray(), candidates.ToArray());
    }

    public async Task<CertificateView> Certificate(AcademyActor actor, CertificateAction input, CancellationToken ct)
    {
        var member = input.Member == Guid.Empty ? actor.Id : input.Member;
        var admin = input.Action is "issue" or "revoke";
        if (admin ? !actor.Admin : member != actor.Id) throw new UnauthorizedAccessException();
        var a = await db.Set<Award>().FindAsync([member, input.Product, input.Edition], ct);
        var title = await Rows.Where(r => r.Id == input.Product && r.Revision == input.Edition).Select(r => r.Title).SingleOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException();
        if (input.Action == "issue" && a == null)
        {
            if (!await media.HasAccess(member, input.Product, ct) ||
                !await db.Set<Enrollment>().AnyAsync(e => e.Member == member && e.Product == input.Product && e.Edition == input.Edition && e.Completed == e.Total, ct)
                || await db.Set<ExamRow>().AnyAsync(b => b.Product == input.Product && b.Edition == input.Edition &&
                    !db.Set<Sitting>().Any(x => x.Member == member && x.Product == b.Product && x.Edition == b.Edition && x.Lesson == b.Lesson && x.Passed), ct))
                throw new UnauthorizedAccessException();
            a = new Award(member, input.Product, input.Edition, Guid.NewGuid(), clock.GetUtcNow(), actor.Id, false, null, 1);
            db.Add(a);
        }
        else if (a == null) throw new KeyNotFoundException();
        else if (input.Action == "revoke" && a.RevokedBy == null)
            db.Entry(a).CurrentValues.SetValues(a with { RevokedBy = actor.Id, Revision = a.Revision + 1 });
        else if (input.Action is "share" or "hide")
        {
            if (a.RevokedBy != null && input.Action == "share") throw new StaleCourse();
            db.Entry(a).CurrentValues.SetValues(a with { Shared = input.Action == "share", Revision = a.Revision + 1 });
        }
        else if (input.Action is not ("read" or "issue" or "revoke")) throw new ArgumentException();
        await db.SaveChangesAsync(ct);
        return ViewAward(a, title);
    }

    public async Task<Verification> Verify(Guid token, CancellationToken ct)
    {
        var result = await (from a in db.Set<Award>()
                            where a.Token == token && a.Shared
                            join r in Rows on new { Id = a.Product, Revision = a.Edition } equals new { r.Id, r.Revision }
                            select new { a.RevokedBy, a.Issued, r.Title }).SingleOrDefaultAsync(ct);
        return result == null ? new("unknown", null, null) : result.RevokedBy != null ? new("revoked", null, null) :
            new("valid", result.Title, result.Issued);
    }
}
