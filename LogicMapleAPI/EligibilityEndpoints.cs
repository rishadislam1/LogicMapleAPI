using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Api;

internal sealed class EligibilityStorage(IDataProtectionProvider keys, AdmissionsDb db)
{
    private const string DraftCookie = "__Host-lm-assessment";
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web)
    { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    private ITimeLimitedDataProtector Guest => keys.CreateProtector("LogicMaple.Eligibility.Guest.v1").ToTimeLimitedDataProtector();
    private IDataProtector Member(Guid owner) => keys.CreateProtector("LogicMaple.Eligibility.Member.v1", owner.ToString("D"));
    private static CookieOptions Cookie() => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = Lifetime };

    public AssessmentDraftView ReadGuest(HttpContext ctx)
    {
        if (!ctx.Request.Cookies.TryGetValue(DraftCookie, out var value)) return new(null);
        try { return new(JsonSerializer.Deserialize<AssessmentDraft>(Guest.Unprotect(value), Json)); }
        catch (Exception error) when (error is CryptographicException or JsonException)
        {
            ClearGuest(ctx);
            return new(null, true);
        }
    }

    public AssessmentDraftView SaveGuest(HttpContext ctx, AssessmentDraft draft)
    {
        var protectedDraft = Guest.Protect(JsonSerializer.Serialize(EligibilityRules.Validate(draft), Json), Lifetime);
        if (protectedDraft.Length > 3500) throw new InvalidProgramme("The browser draft is too large.");
        ctx.Response.Cookies.Append(DraftCookie, protectedDraft, Cookie());
        return new(draft);
    }

    public static void ClearGuest(HttpContext ctx)
    {
        var options = Cookie();
        options.MaxAge = null;
        ctx.Response.Cookies.Delete(DraftCookie, options);
    }

    public async Task<EligibilityProfileView> Read(Guid owner, CancellationToken ct)
    {
        var row = await db.Set<SavedApplicantProfile>().AsNoTracking().SingleOrDefaultAsync(x => x.Owner == owner, ct);
        if (row == null) return new(null, null);
        try { return new(JsonSerializer.Deserialize<AssessmentDraft>(Member(owner).Unprotect(row.Payload), Json), row.Version); }
        catch (Exception error) when (error is CryptographicException or JsonException)
        { throw new ProgrammeConflict("The saved profile cannot be opened with the current application keys."); }
    }

    public async Task<EligibilityProfileView> Save(Guid owner, EligibilityProfileWrite input, CancellationToken ct)
    {
        var draft = EligibilityRules.Validate(input.Draft);
        var payload = Member(owner).Protect(JsonSerializer.Serialize(draft, Json));
        if (payload.Length > 4096) throw new InvalidProgramme("The saved profile is too large.");
        var row = await db.Set<SavedApplicantProfile>().FindAsync([owner], ct);
        if (row?.Version != input.ExpectedVersion) throw new ProgrammeConflict("Reload the saved profile before editing it.");
        if (row == null)
        {
            row = new SavedApplicantProfile { Owner = owner };
            db.Add(row);
        }
        row.Payload = payload;
        row.Version = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        return new(draft, row.Version);
    }

    public async Task Remove(Guid owner, Guid version, CancellationToken ct)
    {
        var row = await db.Set<SavedApplicantProfile>().FindAsync([owner], ct);
        if (row == null || row.Version != version) throw new ProgrammeConflict("Reload the saved profile before removing it.");
        db.Remove(row);
        await db.SaveChangesAsync(ct);
    }
}

internal static class EligibilityEndpoints
{
    public static void MapEligibility(this RouteGroupBuilder admissions, RouteGroupBuilder admin)
    {
        var eligibility = admissions.MapGroup("/eligibility").RequireRateLimiting("public-search");
        eligibility.WithMetadata(new RequestSizeLimitAttribute(16_384));
        eligibility.MapGet("/draft", (HttpContext ctx, EligibilityStorage storage) => storage.ReadGuest(ctx));
        eligibility.MapPut("/draft", (AssessmentDraft input, HttpContext ctx, EligibilityStorage storage) => storage.SaveGuest(ctx, input));
        eligibility.MapDelete("/draft", (HttpContext ctx) => { EligibilityStorage.ClearGuest(ctx); return Results.NoContent(); }).Produces(204);
        eligibility.MapPost("/assess", (AssessmentRequest input, ProgrammeCatalogue catalogue, CancellationToken ct) => catalogue.Assess(input, ct));

        var profile = eligibility.MapGroup("/profile").RequireAuthorization();
        profile.MapGet("/", async (ClaimsPrincipal user, EligibilityStorage storage, CancellationToken ct) =>
            Owner(user, out var owner) ? Results.Ok(await storage.Read(owner, ct)) : Results.Forbid()).Produces<EligibilityProfileView>();
        profile.MapPut("/", async (EligibilityProfileWrite input, ClaimsPrincipal user, EligibilityStorage storage, CancellationToken ct) =>
            Owner(user, out var owner) ? Results.Ok(await storage.Save(owner, input, ct)) : Results.Forbid()).Produces<EligibilityProfileView>();
        profile.MapDelete("/", async (Guid version, ClaimsPrincipal user, EligibilityStorage storage, CancellationToken ct) =>
        {
            if (!Owner(user, out var owner)) return Results.Forbid();
            await storage.Remove(owner, version, ct);
            return Results.NoContent();
        }).Produces(204);

        admin.MapPost("/programmes/{id:guid}/simulate", async (Guid id, RuleSimulation input, ProgrammeCatalogue catalogue, CancellationToken ct) =>
        {
            EligibilityRules.Validate(input.Applicant, input.Age);
            var programme = await catalogue.Detail(id, true, input.Revision, ct);
            return programme == null ? Results.NotFound() : Results.Ok(EligibilityRules.Evaluate(programme, input.Applicant, input.Age));
        }).WithMetadata(new RequestSizeLimitAttribute(16_384)).RequireRateLimiting("account").Produces<EligibilityMatch>();
        admin.MapGet("/programmes/{id:guid}/publications", (Guid id, int? before, ProgrammeCatalogue catalogue, CancellationToken ct) =>
            catalogue.EligibilityHistory(id, before, ct));
    }

    private static bool Owner(ClaimsPrincipal user, out Guid owner) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out owner) && owner != Guid.Empty && Access.HasRole(user, "student");
}
