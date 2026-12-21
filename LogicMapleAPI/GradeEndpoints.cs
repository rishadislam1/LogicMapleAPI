using System.Security.Claims;
using System.Text.Json;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace LogicMaple.Api;

internal static class GradeEndpoints
{
    private static Guid Subject(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private static IDataProtector Protector(IDataProtectionProvider keys, Guid owner) =>
        keys.CreateProtector("LogicMaple.Transcripts.v1", owner.ToString("D"));

    public static void MapGrades(this RouteGroupBuilder root, RouteGroupBuilder admin)
    {
        var tools = root.MapGroup("/grades").RequireRateLimiting("public-search")
            .WithMetadata(new RequestSizeLimitAttribute(196608));
        tools.MapGet("/templates", (string? q, int? page, GradeLibrary library, CancellationToken ct) =>
            library.List(false, q, page, ct));
        tools.MapPost("/calculate", (TranscriptDraft input, GradeLibrary library, CancellationToken ct) =>
            library.Calculate(input, ct));
        admin.MapGet("/equivalences", (string? q, int? page, GradeLibrary library, CancellationToken ct) =>
            library.List(true, q, page, ct));
        admin.MapPost("/equivalences", async (GradeWrite input, ClaimsPrincipal user, GradeLibrary library, CancellationToken ct) =>
            Subject(user) != Guid.Empty && AdmissionsEndpoints.CanPublish(user)
                ? Results.Ok(await library.Publish(input, Subject(user), ct)) : Results.Forbid())
            .WithMetadata(new RequestSizeLimitAttribute(16384)).Produces<GradeTemplate>();

        var saved = tools.MapGroup("/transcript").RequireAuthorization();
        saved.AddEndpointFilter(async (context, next) =>
        {
            var user = context.HttpContext.User;
            return Subject(user) != Guid.Empty && Access.HasRole(user, "student") ? await next(context) : Results.Forbid();
        });
        saved.MapGet("/", async (ClaimsPrincipal user, AdmissionsDb db, IDataProtectionProvider keys, CancellationToken ct) =>
        {
            var id = Subject(user);
            var row = await db.Set<PrivateTranscript>().FindAsync([id], ct);
            return row == null ? new TranscriptRecord(null, null) :
                new TranscriptRecord(JsonSerializer.Deserialize<TranscriptDraft>(Protector(keys, id).Unprotect(row.Ciphertext)), row.Version);
        });
        saved.MapPut("/", async (TranscriptWrite input, ClaimsPrincipal user, AdmissionsDb db, GradeLibrary library,
            IDataProtectionProvider keys, CancellationToken ct) =>
        {
            await library.Calculate(input.Draft, ct);
            var id = Subject(user);
            var row = await db.Set<PrivateTranscript>().FindAsync([id], ct);
            if (row?.Version != input.Version) throw new ProgrammeConflict("Reload the transcript.");
            row ??= db.Add(new PrivateTranscript { Owner = id }).Entity;
            row.Ciphertext = Protector(keys, id).Protect(JsonSerializer.Serialize(input.Draft));
            row.Version = Guid.NewGuid();
            await db.SaveChangesAsync(ct);
            return new TranscriptRecord(input.Draft, row.Version);
        });
        saved.MapDelete("/", async (Guid version, ClaimsPrincipal user, AdmissionsDb db, CancellationToken ct) =>
        {
            var row = await db.Set<PrivateTranscript>().FindAsync([Subject(user)], ct);
            if (row == null || row.Version != version) throw new ProgrammeConflict("Reload the transcript.");
            db.Remove(row);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).Produces(204);
    }
}
