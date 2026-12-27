namespace LogicMaple.Api;

/// <summary>
/// Independent switches for actions that move money or hand something over. Outside Development and Testing each one
/// stays closed until the operator sets its own `Gates:Name` to true. Read on every call, so a gate can be closed
/// without touching the others.
/// </summary>
internal static class ReleaseGates
{
    public const string ToolRelease = "ToolRelease", InvoicePayment = "InvoicePayment", Downloads = "Downloads",
        ProjectHandover = "ProjectHandover";

    public static readonly string[] All = [ToolRelease, InvoicePayment, Downloads, ProjectHandover];

    public static bool Open(IServiceProvider services, string gate)
    {
        var environment = services.GetRequiredService<IHostEnvironment>();
        return services.GetRequiredService<IConfiguration>().GetValue<bool?>("Gates:" + gate)
            ?? (environment.IsDevelopment() || environment.IsEnvironment("Testing"));
    }

    public static IResult Closed() => Results.Problem(statusCode: 503, title: "This action is not switched on yet.");

    public static RouteHandlerBuilder Gate(this RouteHandlerBuilder route, string gate) => route.AddEndpointFilter(
        async (context, next) => Open(context.HttpContext.RequestServices, gate) ? await next(context) : Closed());
}
