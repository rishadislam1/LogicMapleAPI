using System.Security.Claims;
using System.Threading.RateLimiting;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.Notifications.Application;
using LogicMaple.Modules.StudioProjects.Application;
using LogicMaple.Modules.StudioProjects.Domain;
using LogicMaple.Modules.StudioProjects.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal sealed class StudioScanner(IMalwareScanner scanner) : IStudioScanner
{
    public Task<bool> Clean(byte[] content, CancellationToken ct) => scanner.CleanAsync(content, ct);
}

internal sealed record ProjectMember(string? Email, string? Role, bool Remove);

public sealed record ProjectSignal(int V, Guid Project, long Seq);
public interface IProjectClient
{
    Task Project(ProjectSignal signal);
}

/// <summary>Each connection joins a group of its own person within a project. A signal is addressed only to
/// the people who may see the change at that moment, so removing a member stops their signals at once.</summary>
public sealed class ProjectHub(ConnectionRegistry registry, WorkspaceStore store) : Hub<IProjectClient>
{
    internal static string Group(Guid project, Guid member) => $"project:{project:N}:{member:N}";

    public async Task<bool> Join(Guid project)
    {
        var user = Context.User!;
        var id = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var person = new Person(id, Access.HasRole(user, "administrator") || Access.HasRole(user, "owner"),
            Access.HasRole(user, "project-manager"), Access.HasRole(user, "developer"));
        if (!await store.Watches(person, project, Context.ConnectionAborted)) return false;
        // Administrators and owners are not listed as members; they share one group per project.
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(project, person.Lead ? Guid.Empty : id));
        return true;
    }

    public override async Task OnConnectedAsync()
    {
        registry.Add(Context, "projects");
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>Sends identifiers only, after the change is stored. Clients refetch over authorised HTTP.</summary>
public sealed class ProjectSignals(IHubContext<ProjectHub, IProjectClient> hub, NoticePublisher notices, ILogger<ProjectSignals> logger)
{
    public async Task Send(ProjectEventOut change)
    {
        try
        {
            await hub.Clients.Groups(change.Watchers.Append(Guid.Empty).Select(x => ProjectHub.Group(change.Project, x)).ToArray())
                .Project(new(1, change.Project, change.Seq));
            foreach (var member in change.Notify)
                await notices.PublishAsync(new(member, "project-update", change.Project.ToString(),
                    ChangeKey.For(change.Id, member)), CancellationToken.None);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // The project history is durable; only the live nudge or notice was lost.
            logger.LogWarning("Project signal failed ({Type})", error.GetType().Name);
        }
    }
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

        var projects = root.MapGroup("/projects").RequireAuthorization().RequireRateLimiting("public-search");
        projects.MapGet("/", (ClaimsPrincipal user, WorkspaceStore store, CancellationToken ct) => store.Mine(Who(user), ct));
        projects.MapGet("/work", (bool? late, ClaimsPrincipal user, WorkspaceStore store, CancellationToken ct) =>
            store.Work(Who(user), late ?? false, ct));
        projects.MapGet("/{id:guid}", (Guid id, ClaimsPrincipal user, WorkspaceStore store, CancellationToken ct) =>
            store.View(Who(user), id, ct));
        projects.MapPost("/{id:guid}/messages", async (Guid id, PostMessage input, ClaimsPrincipal user, WorkspaceStore store,
            ProjectSignals signals, CancellationToken ct) =>
        {
            await store.Say(Who(user), id, input, ct);
            return await Done(user, id, store, signals, ct);
        }).Produces<ProjectWorkspace>();
        projects.MapPost("/{id:guid}/milestones/{milestone:guid}", async (Guid id, Guid milestone, MilestoneStep input, ClaimsPrincipal user,
            WorkspaceStore store, ProjectSignals signals, CancellationToken ct) =>
        {
            await store.Step(Who(user), id, milestone, input, ct);
            return await Done(user, id, store, signals, ct);
        }).Produces<ProjectWorkspace>();
        projects.MapPost("/{id:guid}/milestones/{milestone:guid}/files", async (Guid id, Guid milestone, IFormFile file,
            [FromForm] string? note, ClaimsPrincipal user, WorkspaceStore store, ProjectSignals signals, CancellationToken ct) =>
        {
            if (file.Length > DeliveryPolicy.FileBytes) return Results.Problem(statusCode: 413, title: "Files can be up to 10 MB.");
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, ct);
            await store.Upload(Who(user), id, milestone, file.FileName, file.ContentType, buffer.ToArray(), note, ct);
            return Results.Ok(await Done(user, id, store, signals, ct));
        }).Produces<ProjectWorkspace>().DisableAntiforgery() // The shared middleware already requires the CSRF header.
            .WithMetadata(new RequestSizeLimitAttribute(DeliveryPolicy.FileBytes + 64 * 1024));
        projects.MapGet("/{id:guid}/files/{file:guid}", async (Guid id, Guid file, ClaimsPrincipal user, WorkspaceStore store, CancellationToken ct) =>
        {
            var stored = await store.Download(Who(user), id, file, ct);
            return Results.File(stored.Content, stored.Type, stored.Name);
        });
        projects.MapPost("/{id:guid}/changes", async (Guid id, ProposeChange input, ClaimsPrincipal user, WorkspaceStore store,
            ProjectSignals signals, CancellationToken ct) =>
        {
            await store.Propose(Who(user), id, input, ct);
            return await Done(user, id, store, signals, ct);
        }).Produces<ProjectWorkspace>();
        projects.MapPost("/{id:guid}/changes/{change:guid}", async (Guid id, Guid change, DecideChange input, ClaimsPrincipal user,
            WorkspaceStore store, ProjectSignals signals, CancellationToken ct) =>
        {
            await store.Decide(Who(user), id, change, input, ct);
            return await Done(user, id, store, signals, ct);
        }).Produces<ProjectWorkspace>();
        projects.MapPost("/{id:guid}/members", async (Guid id, ProjectMember input, ClaimsPrincipal user, WorkspaceStore store,
            UserManager<Member> users, ProjectSignals signals, CancellationToken ct) =>
        {
            var found = await users.FindByEmailAsync(input.Email ?? "");
            var role = input.Role ?? "";
            var needed = role is "manager" ? "project-manager" : role is "developer" ? "developer" : null;
            // Removal works even after the person has lost the staff role.
            if (found is not { EmailConfirmed: true } || !input.Remove && needed != null && !await users.IsInRoleAsync(found, needed))
                throw new ArgumentException("Choose a confirmed account with the matching role.");
            await store.SetMember(Who(user), id, found.Id, role, found.Email, input.Remove, ct);
            return await Done(user, id, store, signals, ct);
        }).Produces<ProjectWorkspace>();

        StudioBillingEndpoints.Map(projects, root);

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

    internal static Person Who(ClaimsPrincipal user) => new(Member(user), Lead(user),
        Access.HasRole(user, "project-manager"), Access.HasRole(user, "developer"), Access.HasRole(user, "finance"));

    static async Task<ProjectWorkspace> Done(ClaimsPrincipal user, Guid id, WorkspaceStore store, ProjectSignals signals, CancellationToken ct)
    {
        if (store.Published is { } change) await signals.Send(change);
        return await store.View(Who(user), id, ct);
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
        catch (GatewayUnavailable) { return Results.Problem(statusCode: 503, title: "The payment provider is not available."); }
        catch (VerificationFailed) { return Results.Problem(statusCode: 400, title: "The provider's answer did not match this payment."); }
        catch (DbUpdateConcurrencyException) { return Results.Problem(statusCode: 409, title: "This changed. Reload and try again."); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" })
        { return Results.Problem(statusCode: 409, title: "This changed. Reload and try again."); }
    }
}
