using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Learning.Application;
using LogicMaple.Modules.Learning.Infrastructure;
using LogicMaple.Modules.Media.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal sealed class CourseMedia(AcademyMedia media, LogicMaple.Modules.Commerce.Infrastructure.PaidCourses paid) : ICourseMedia
{
    public Task<Guid[]> Owned(Guid member, CancellationToken ct) => media.OwnedCourses(member, ct);
    public Task<int?> Purchased(Guid member, Guid product, CancellationToken ct) => paid.Purchased(member, product, ct);
    public async Task<CourseAsset[]> Choices(Guid product, CancellationToken ct) =>
        (await media.Choices(product, ct)).Select(a => new CourseAsset(a.Id, a.Label, a.Kind)).ToArray();
    public Task<bool> HasAccess(Guid member, Guid product, CancellationToken ct) => media.HasAccess(member, product, ct);
}

internal static class AcademyEndpoints
{
    static AcademyActor Actor(ClaimsPrincipal user) => new(Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!),
        Access.HasRole(user, "administrator") || Access.HasRole(user, "owner"), Access.HasRole(user, "instructor"));

    public static void MapAcademy(this WebApplication app, bool configured)
    {
        var group = app.MapGroup("/v1/courses").WithTags("Academy").RequireRateLimiting("public-search");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            if (!configured) return Results.Problem(statusCode: 503);
            try { return await next(context); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: ex.Message); }
            catch (StaleCourse) { return Results.Conflict(); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
            { return Results.Conflict(); }
        });
        group.MapGet("/", (AcademyStore store, CancellationToken ct) => store.Catalogue(ct));
        var member = group.MapGroup("").RequireAuthorization();
        group.MapGet("/verify/{token:guid}", (Guid token, AcademyStore store, CancellationToken ct) => store.Verify(token, ct));
        member.MapGet("/exams/{product:guid}/{edition:int}/{lesson:guid}", (Guid product, int edition, Guid lesson, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Exam(Actor(user).Id, new(product, edition, lesson), null, ct));
        member.MapPost("/exams", (ExamChange input, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Exam(Actor(user).Id, input.Target, input, ct));
        member.MapGet("/studio/exams", (ClaimsPrincipal user, AcademyStore store, CancellationToken ct) => store.Desk(Actor(user), ct));
        member.MapPost("/studio/exams", async (PublishExam input, ClaimsPrincipal user, AcademyStore store, LogicMaple.Modules.Publishing.Infrastructure.TutorialStore books, CancellationToken ct) =>
        {
            if (input.Target is { Edition: 0 } t)
            {
                if (!Actor(user).Admin) throw new UnauthorizedAccessException();
                var book = await books.Read(t.Product, false, ct);
                if (!book.Book.Parts.Any(p => p.Visible && p.Chapters.Any(c => c.Visible && c.Pages.Any(l => l.Visible && l.Id == t.Lesson))))
                    throw new KeyNotFoundException();
            }
            return await store.Publish(Actor(user), input, ct);
        });
        member.MapPost("/studio/mark", (MarkExam input, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) => store.Mark(Actor(user), input, ct));
        member.MapPost("/certificates", (CertificateAction input, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) => store.Certificate(Actor(user), input, ct));
        member.MapGet("/learning", (ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Library(Actor(user).Id, ct));
        member.MapGet("/learning/{id:guid}", (Guid id, Guid? lesson, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Study(Actor(user).Id, id, lesson, null, ct));
        member.MapPost("/learning/{id:guid}", (Guid id, StudyCommand input, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Study(Actor(user).Id, id, null, input, ct));
        member.MapGet("/studio/progress", (ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Reports(Actor(user), ct));
        member.MapGet("/{id:guid}/content", (Guid id, int? edition, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Learn(Actor(user).Id, id, edition, ct));
        member.MapGet("/wishlist", (ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Wishlist(Actor(user).Id, null, ct));
        member.MapPost("/wishlist", (WishlistChange input, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Wishlist(Actor(user).Id, input, ct));
        var studio = member.MapGroup("/studio");
        studio.MapGet("/", (ClaimsPrincipal user, AcademyStore store, CancellationToken ct) => store.Studio(Actor(user), ct));
        studio.MapGet("/{id:guid}/{revision:int}", (Guid id, int revision, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Inspect(Actor(user), id, revision, ct));
        studio.MapGet("/{id:guid}/assets", (Guid id, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Assets(Actor(user), id, ct));
        studio.MapPost("/instructors", (TeacherProfile input, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Teacher(Actor(user), input, ct));
        studio.MapPost("/", (CourseChange input, ClaimsPrincipal user, AcademyStore store, CancellationToken ct) =>
            store.Change(Actor(user), input, ct)).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2097152));
    }
}
