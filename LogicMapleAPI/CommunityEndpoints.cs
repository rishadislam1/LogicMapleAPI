using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Infrastructure;
using LogicMaple.Modules.Learning.Infrastructure;
using LogicMaple.Modules.Commerce.Infrastructure;

namespace LogicMaple.Api;

internal sealed class CommunityCourses(AcademyStore academy, PaidCourses paid) : ICommunityCourses
{
    public Task<bool> Purchased(Guid member, Guid course, CancellationToken ct) => paid.Allows(member, course, ct);
    public Task<bool> Instructor(Guid member, Guid course, CancellationToken ct) => academy.Teaches(member, course, ct);
    public async Task<bool> Available(Guid course, CancellationToken ct) => (await academy.Catalogue(ct)).Any(x => x.Id == course && x.Includes.Length == 0);
}

internal static class CommunityEndpoints
{
    static Participant User(ClaimsPrincipal user) => new(Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty,
        new[] { "administrator", "owner", "moderator" }.Any(x => Access.HasRole(user, x)), Access.HasRole(user, "instructor"));

    public static void MapCommunity(this RouteGroupBuilder publishing)
    {
        var group = publishing.MapGroup("/community");
        group.MapGet("/{kind}/{topic:guid}", (string kind, Guid topic, ClaimsPrincipal user, CommunityStore store, CancellationToken ct) =>
            store.Read(User(user), kind, topic, ct));
        group.MapPost("/{kind}/{topic:guid}", (string kind, Guid topic, PostChange input, ClaimsPrincipal user, CommunityStore store, CancellationToken ct) =>
            store.Change(User(user), kind, topic, input, ct)).RequireAuthorization();
        group.MapGet("/queue", (string? state, string? search, int? page, ClaimsPrincipal user, CommunityStore store, CancellationToken ct) =>
            store.Queue(User(user), state, search, page ?? 0, ct)).RequireAuthorization();
        group.MapPost("/queue", (ModerationChange input, ClaimsPrincipal user, CommunityStore store, CancellationToken ct) =>
            store.Moderate(User(user), input, ct)).RequireAuthorization();
    }
}
