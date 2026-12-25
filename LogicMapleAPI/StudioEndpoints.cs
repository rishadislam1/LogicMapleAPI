using System.Security.Claims;
using System.Threading.RateLimiting;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.StudioProjects.Application;
using LogicMaple.Modules.StudioProjects.Domain;
using LogicMaple.Modules.StudioProjects.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal sealed class StudioScanner(IMalwareScanner scanner) : IStudioScanner
{
    public Task<bool> Clean(byte[] content, CancellationToken ct) => scanner.CleanAsync(content, ct);
}

internal static class StudioEndpoints
{
    static Guid Member(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    static bool Lead(ClaimsPrincipal user) => Access.HasRole(user, "administrator") || Access.HasRole(user, "owner");
    static Desk? DeskOf(ClaimsPrincipal user) =>
        Lead(user) || Access.HasRole(user, "project-manager") ? new(Member(user), Lead(user)) : null;

    public static void MapStudio(this WebApplication app, bool configured)
    {
        var root = app.MapGroup("/v1/studio").WithTags("Studio");
        root.AddEndpointFilter((context, next) => Guard(context, next, configured));
        root.MapGet("/services", (StudioStore store, CancellationToken ct) => store.Page(ct)).RequireRateLimiting("public-search");

        // Client enquiries are private: owner-only, never cached, and limited per address.
        var briefs = root.MapGroup("/briefs").RequireAuthorization().RequireRateLimiting("account");
        briefs.MapGet("/", (ClaimsPrincipal user, StudioStore store, CancellationToken ct) => store.Mine(Member(user), ct));
        briefs.MapPut("/{id:guid}", (Guid id, SaveBrief input, ClaimsPrincipal user, StudioStore store, CancellationToken ct) =>
            store.Save(Member(user), id, input, ct));
        briefs.MapPost("/{id:guid}/submit", (Guid id, SubmitBrief input, ClaimsPrincipal user, StudioStore store, CancellationToken ct) =>
            store.Submit(Member(user), id, input, ct));
        briefs.MapPost("/{id:guid}/withdraw", (Guid id, ReviseBrief input, ClaimsPrincipal user, StudioStore store, CancellationToken ct) =>
            store.Withdraw(Member(user), id, input, ct));
        briefs.MapPost("/{id:guid}/files", async (Guid id, IFormFile file, ClaimsPrincipal user, StudioStore store, CancellationToken ct) =>
        {
            if (file.Length > EnquiryPolicy.FileBytes) return Results.Problem(statusCode: 413, title: "Files can be up to 5 MB.");
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, ct);
            return Results.Ok(await store.Attach(Member(user), id, file.FileName, file.ContentType, buffer.ToArray(), ct));
        }).Produces<BriefView>().DisableAntiforgery() // The shared middleware already requires the CSRF header.
            .WithMetadata(new RequestSizeLimitAttribute(EnquiryPolicy.FileBytes + 64 * 1024));
        briefs.MapDelete("/{id:guid}/files/{file:guid}", (Guid id, Guid file, ClaimsPrincipal user, StudioStore store, CancellationToken ct) =>
            store.Detach(Member(user), id, file, ct));
        briefs.MapGet("/{id:guid}/files/{file:guid}", async (Guid id, Guid file, ClaimsPrincipal user, StudioStore store, CancellationToken ct) =>
        {
            var stored = await store.Download(Member(user), DeskOf(user), id, file, ct);
            return Results.File(stored.Content, stored.Type, stored.Name);
        });

        var quotes = root.MapGroup("/quotes").RequireAuthorization().RequireRateLimiting("account");
        quotes.MapGet("/", (ClaimsPrincipal user, QuoteStore store, CancellationToken ct) => store.Mine(Member(user), ct));
        quotes.MapPost("/{id:guid}/decision", (Guid id, QuoteDecision input, ClaimsPrincipal user, QuoteStore store, CancellationToken ct) =>
            store.Decide(Member(user), id, input, ct));

        var staff = app.MapGroup("/v1/admin/studio").WithTags("Studio").RequireAuthorization().RequireRateLimiting("public-search");
        staff.AddEndpointFilter((context, next) => DeskOf(context.HttpContext.User) != null
            ? Guard(context, next, configured) : ValueTask.FromResult<object?>(Results.Forbid()));
        staff.MapGet("/briefs", (string? state, ClaimsPrincipal user, StudioStore store, CancellationToken ct) =>
            store.Queue(DeskOf(user)!, state, ct));
        staff.MapPost("/briefs/{id:guid}", async (Guid id, TriageBrief input, ClaimsPrincipal user, StudioStore store,
            UserManager<Member> users, CancellationToken ct) =>
        {
            var desk = DeskOf(user)!;
            Guid? assignee = null;
            if (input.Action == "assign" && desk.Lead && await users.FindByEmailAsync(input.Email ?? "") is { EmailConfirmed: true } found
                && await users.IsInRoleAsync(found, "project-manager")) assignee = found.Id;
            return await store.Triage(desk, id, input, assignee, ct);
        });
        staff.MapGet("/briefs/{brief:guid}/quotes", (Guid brief, ClaimsPrincipal user, QuoteStore store, CancellationToken ct) =>
            store.ForBrief(DeskOf(user)!, brief, ct));
        staff.MapPut("/quotes/{id:guid}", (Guid id, SaveQuote input, ClaimsPrincipal user, QuoteStore store, CancellationToken ct) =>
            store.Save(DeskOf(user)!, id, input, ct));
        staff.MapPost("/quotes/{id:guid}", async (Guid id, QuoteStep input, ClaimsPrincipal user, QuoteStore store, CancellationToken ct) =>
            await store.Step(DeskOf(user)!, id, input, ct) is { } view ? Results.Ok(view) : Results.NoContent())
            .Produces<QuoteView>().Produces(204);
        var content = staff.MapGroup("");
        content.AddEndpointFilter((context, next) => Lead(context.HttpContext.User)
            ? next(context) : ValueTask.FromResult<object?>(Results.Forbid()));
        content.MapGet("/content", (StudioStore store, CancellationToken ct) => store.Content(ct));
        content.MapPut("/services", (ServiceView input, ClaimsPrincipal user, StudioStore store, CancellationToken ct) =>
            store.SaveService(Member(user), input, ct));
        content.MapPut("/samples/{id:guid}", (Guid id, SampleInput input, ClaimsPrincipal user, StudioStore store, CancellationToken ct) =>
            store.SaveSample(Member(user), id, input, ct));
    }

    static async ValueTask<object?> Guard(EndpointFilterInvocationContext context, EndpointFilterDelegate next, bool configured)
    {
        var response = context.HttpContext.Response;
        response.Headers.XContentTypeOptions = "nosniff";
        if (context.HttpContext.Request.Path != "/v1/studio/services") response.Headers.CacheControl = "private, no-store";
        if (!configured) return Results.Problem(statusCode: 503);
        try { return await next(context); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (UnauthorizedAccessException) { return Results.Forbid(); }
        catch (ArgumentException e) { return Results.Problem(statusCode: 400, title: e.Message); }
        catch (BriefLimit e) { return Results.Problem(statusCode: 429, title: e.Message); }
        catch (QuoteExpired) { return Results.Problem(statusCode: 410, title: "This quote has expired. Ask for a new one."); }
        catch (BriefConflict) { return Results.Problem(statusCode: 409, title: "This changed. Reload and try again."); }
        catch (DbUpdateConcurrencyException) { return Results.Problem(statusCode: 409, title: "This changed. Reload and try again."); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" })
        { return Results.Problem(statusCode: 409, title: "This changed. Reload and try again."); }
    }
}
