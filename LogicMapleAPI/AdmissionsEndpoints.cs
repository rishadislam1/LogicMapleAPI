using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Modules.Ingestion.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal sealed class CatalogueInstitutions(CatalogueStore directory) : IInstitutions
{
    public async Task<InstitutionLabel[]> Verified(Guid[] ids, CancellationToken ct) =>
        (await directory.VerifiedInstitutions(ids, ct)).Select(row =>
            new InstitutionLabel(row.Id, row.Facts.Names.FirstOrDefault(n => n.Language == "en")?.Name ??
                row.Facts.Names[0].Name, row.DestinationCode)).ToArray();
}

internal static class AdmissionsEndpoints
{
    public static void AddAdmissions(this IServiceCollection services, string? connection)
    {
        services.AddDbContext<AdmissionsDb>(o => { if (!string.IsNullOrWhiteSpace(connection)) AdmissionsDb.Configure(o, connection); });
        services.AddScoped<IInstitutions, CatalogueInstitutions>();
        services.AddScoped<ProgrammeCatalogue>();
        services.AddScoped<IToolCipher, ToolCipher>();
        services.AddScoped<IToolEvidence, ToolEvidence>();
        services.AddScoped<StudentToolStore>();
        services.AddScoped<EligibilityStorage>();
        services.AddScoped<GradeLibrary>();
        services.AddScoped<ShortlistStore>();
        services.AddScoped<ScholarshipStore>();
        services.AddScoped<CalendarStore>();
        services.AddScoped<StudyCostStore>();
        services.AddScoped<PlannerStore>();
        services.AddScoped<IPlanPrivacy, PlanPrivacy>();
        services.AddScoped<IShortlistPrivacy, ShortlistPrivacy>();
    }

    public static void MapAdmissions(this WebApplication app, bool configured)
    {
        var root = app.MapGroup("/v1/admissions").WithTags("Programme catalogue");
        root.AddEndpointFilter(async (context, next) =>
        {
            var ctx = context.HttpContext;
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.Request.Path.StartsWithSegments("/v1/admissions/admin") && !CanEdit(ctx.User))
                return Results.Problem(statusCode: 403);
            if (!configured) return Results.Problem(statusCode: 503);
            try { return await next(context); }
            catch (ToolLimit) { return Results.Problem(statusCode: 429); }
            catch (ToolDisabled) { return Results.Problem(statusCode: 503); }
            catch (InvalidProgramme error) { return Results.Problem(statusCode: 400, title: error.Message); }
            catch (ArgumentException error) { return Results.Problem(statusCode: 400, title: error.Message); }
            catch (TimeZoneNotFoundException) { return Results.Problem(statusCode: 400, title: "Unknown time zone."); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ProgrammeConflict error) { return Results.Problem(statusCode: 409, title: error.Message); }
            catch (DbUpdateConcurrencyException) { return Results.Problem(statusCode: 409, title: "Reload the latest revision."); }
            catch (Exception error) when ((error as PostgresException ?? error.InnerException as PostgresException)?.SqlState is
                PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.SerializationFailure)
            { return Results.Problem(statusCode: 409, title: "A matching record exists or the revision changed."); }
            catch (Exception error) when (error is NpgsqlException or TimeoutException || error.InnerException is NpgsqlException)
            { return Results.Problem(statusCode: 503); }
        });

        root.MapStudentTools();
        root.MapGet("/programmes", (Guid? institution, string? q, Guid? after, ProgrammeCatalogue catalogue, CancellationToken ct) =>
            catalogue.List(false, institution, q, after, ct));
        root.MapGet("/programmes/{id:guid}", async (Guid id, ProgrammeCatalogue catalogue, CancellationToken ct) =>
            Reply(await catalogue.Detail(id, false, null, ct))).Produces<ProgrammeView>();
        root.MapGet("/programmes/{id:guid}/evidence", (Guid id, int revision, ISourceRegistry registry, CancellationToken ct) =>
            registry.ProgrammeEvidenceAsync(id, revision, ct));

        var admin = root.MapGroup("/admin");
        root.MapEligibility(admin);
        root.MapGrades(admin);
        root.MapShortlists();
        root.MapScholarships(admin);
        root.MapCalendar(admin);
        root.MapStudyCosts(admin);
        root.MapPlanner();
        admin.MapGet("/access", (HttpContext ctx) => new AdmissionsPermissions(true, CanPublish(ctx.User)));
        admin.MapGet("/departments", (Guid institution, ProgrammeCatalogue catalogue, CancellationToken ct) => catalogue.Departments(institution, ct));
        admin.MapPost("/departments", (DepartmentInput input, ProgrammeCatalogue catalogue, CancellationToken ct) =>
            catalogue.AddDepartment(input, ct)).ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);
        admin.MapGet("/programmes", (Guid? institution, string? q, Guid? after, ProgrammeCatalogue catalogue, CancellationToken ct) =>
            catalogue.List(true, institution, q, after, ct));
        admin.MapGet("/programmes/{id:guid}", async (Guid id, int? revision, ProgrammeCatalogue catalogue, CancellationToken ct) =>
            Reply(await catalogue.Detail(id, true, revision, ct))).Produces<ProgrammeView>();
        admin.MapGet("/programmes/{id:guid}/history", (Guid id, int? before, ProgrammeCatalogue catalogue, CancellationToken ct) =>
            catalogue.History(id, before, ct));
        admin.MapPost("/programmes", (ProgrammeWrite input, HttpContext ctx, ProgrammeCatalogue catalogue, CancellationToken ct) =>
            Save(null, input, ctx, catalogue, ct)).Produces<ProgrammeView>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);
        admin.MapPut("/programmes/{id:guid}", (Guid id, ProgrammeWrite input, HttpContext ctx, ProgrammeCatalogue catalogue, CancellationToken ct) =>
            Save(id, input, ctx, catalogue, ct)).Produces<ProgrammeView>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);
    }

    private static IResult Reply(ProgrammeView? result) => result == null ? Results.NotFound() : Results.Ok(result);
    internal static bool CanPublish(ClaimsPrincipal user) =>
        Access.HasRole(user, "reviewer") || Access.HasRole(user, "administrator") || Access.HasRole(user, "owner");
    private static bool CanEdit(ClaimsPrincipal user) => CanPublish(user) || Access.CanManageDirectory(user);

    private static async Task<IResult> Save(Guid? id, ProgrammeWrite input, HttpContext ctx, ProgrammeCatalogue catalogue, CancellationToken ct)
    {
        var actor = Guid.TryParse(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier), out var subject) ? subject : (Guid?)null;
        var value = await catalogue.Save(id, input, CanPublish(ctx.User), actor, ct);
        return value == null ? Results.Problem(statusCode: 403) : Results.Ok(value);
    }
}
