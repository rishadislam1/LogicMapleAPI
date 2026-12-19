using LogicMaple.Modules.Directory.Application;
using LogicMaple.Modules.Directory.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal sealed class CountryAccess(IHttpContextAccessor accessor) : ICountryAccess
{
    public bool CanManage => accessor.HttpContext?.User.Identities.Any(identity =>
        identity.IsAuthenticated && identity.HasClaim("permission", "directory.countries.manage")) == true;
}

internal static class CountryEndpoints
{
    public static void MapCountries(this WebApplication app, bool configured)
    {
        var group = app.MapGroup("/v1/countries").WithTags("Directory");
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                if (!HttpMethods.IsGet(context.HttpContext.Request.Method) &&
                    !context.HttpContext.RequestServices.GetRequiredService<ICountryAccess>().CanManage)
                    return Results.Problem(statusCode: 403);
                if (!configured)
                    return Results.Problem(statusCode: 503);
                return await next(context);
            }
            catch (InvalidCountry error)
            {
                return Results.Problem(statusCode: 400, title: error.Message);
            }
            catch (CountryFailure error)
            {
                var status = error.Reason switch
                {
                    Failure.Invalid => 400,
                    Failure.Forbidden => 403,
                    Failure.Missing => 404,
                    Failure.Duplicate or Failure.Stale => 409,
                    _ => 503
                };
                return Results.Problem(statusCode: status, title: error.Reason.ToString());
            }
            catch (Exception error) when (error is NpgsqlException or TimeoutException ||
                error is DbUpdateException or InvalidOperationException &&
                error.InnerException is NpgsqlException or TimeoutException)
            {
                return Results.Problem(statusCode: 503);
            }
        });
        group.MapGet("/", (Countries service, string? after, int? limit, CancellationToken token) =>
            service.ListAsync(after, limit ?? 20, token))
            .WithName("ListCountries").ProducesProblem(400).ProducesProblem(503);
        group.MapPost("/", (Countries service, CreateCountry input, CancellationToken token) =>
            service.CreateAsync(input, token))
            .WithName("CreateCountry").ProducesProblem(400).ProducesProblem(403)
            .ProducesProblem(409).ProducesProblem(503);
        group.MapPut("/{code}", (Countries service, string code, ReviseCountry input, CancellationToken token) =>
            service.ReviseAsync(code, input, token))
            .WithName("ReviseCountry").ProducesProblem(400).ProducesProblem(403)
            .ProducesProblem(404).ProducesProblem(409).ProducesProblem(503);
    }
}
