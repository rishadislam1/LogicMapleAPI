using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Ingestion.Application;
using Microsoft.AspNetCore.DataProtection;

namespace LogicMaple.Api;

internal sealed class ToolCipher(IDataProtectionProvider provider) : IToolCipher
{
    IDataProtector Key(Guid member) => provider.CreateProtector("student-tools.v1", member.ToString());
    public string Seal(Guid member, string text) => Key(member).Protect(text);
    public string Open(Guid member, string text) => Key(member).Unprotect(text);
}

internal sealed class ToolEvidence(ProgrammeCatalogue catalogue, ISourceRegistry registry) : IToolEvidence
{
    public async Task<ToolSource[]> Read(Guid programme, CancellationToken ct)
    {
        var detail = await catalogue.Detail(programme, false, null, ct);
        if (detail == null) return [];
        var facts = await registry.ProgrammeEvidenceAsync(programme, detail.Programme.Revision, ct);
        return facts.Select(x => new ToolSource(x.FieldId, x.Category + " · " + x.Field, x.Value, x.Url, x.CheckedOn, x.Attribution,
            detail.Programme.Year, x.Freshness)).ToArray();
    }
}

internal static class StudentToolEndpoints
{
    static Guid Member(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    public static void MapStudentTools(this RouteGroupBuilder root)
    {
        var tools = root.MapGroup("/tools").RequireRateLimiting("public-search");
        tools.MapPost("/filters", async ([Microsoft.AspNetCore.Mvc.FromBody] string text, StudentToolStore store, CancellationToken ct) =>
        {
            var f = await store.Parse(text, ct);
            if (!PublicSearch.Valid(new SearchFilters
            {
                Kind = "programmes",
                Query = f.GetValueOrDefault("q"),
                Country = f.GetValueOrDefault("country"),
                Language = f.GetValueOrDefault("language"),
                Degree = int.TryParse(f.GetValueOrDefault("degree"), out var degree) ? degree : null
            }))
                throw new ArgumentException("Invalid filters.");
            return f;
        });
        var member = tools.MapGroup("").RequireAuthorization();
        member.MapPost("/run", (ToolInput input, ClaimsPrincipal user, StudentToolStore store, CancellationToken ct) => store.Run(Member(user), input, ct));
        member.MapGet("/history", (ClaimsPrincipal user, StudentToolStore store, CancellationToken ct) => store.History(Member(user), ct));
        member.MapDelete("/history", (ClaimsPrincipal user, StudentToolStore store, CancellationToken ct) => store.Clear(Member(user), ct));
        var admin = member.MapGroup("/admin");
        admin.AddEndpointFilter((ctx, next) => Access.HasRole(ctx.HttpContext.User, "administrator") || Access.HasRole(ctx.HttpContext.User, "owner")
            ? next(ctx) : ValueTask.FromResult<object?>(Results.Forbid()));
        admin.MapGet("/", (StudentToolStore store, CancellationToken ct) => store.Admin(ct));
        admin.MapPost("/", (ToolSettings input, ClaimsPrincipal user, StudentToolStore store, CancellationToken ct) => store.Update(Member(user), input, ct));
        admin.MapPost("/evaluate", ([Microsoft.AspNetCore.Mvc.FromBody] string prompt) => StudentTools.Evaluate(prompt));
    }
}
