using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.StudioProjects.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Api;

internal sealed class CourseRights(PaidCourses rights) : ICourseRights
{
    public Task<Guid[]> List(Guid member, CancellationToken ct) => rights.List(member, ct);
    public Task<bool> Allows(Guid member, Guid product, CancellationToken ct) => rights.Allows(member, product, ct);
}

internal sealed class ReceiptDelivery(NoticePublisher notices) : IReceiptDelivery
{
    public async Task Deliver(Guid member, Guid order, Guid message, CancellationToken ct) =>
        await notices.PublishAsync(new(member, "order-receipt", order.ToString(), message), ct);
}

internal sealed class ReceiptWorker(IServiceScopeFactory scopes, ILogger<ReceiptWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<ReceiptRelay>().Send(stoppingToken)) continue;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Receipt relay deferred ({Type})", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}

internal static class PaymentHost
{
    public static void AddRetailPayments(this WebApplicationBuilder builder, string? connection)
    {
        var services = builder.Services;
        services.AddScoped<PaymentStore>();
        services.AddScoped<PaidCourses>();
        services.AddScoped<ICourseRights, CourseRights>();
        services.AddScoped<IReceiptDelivery, ReceiptDelivery>();
        services.AddScoped<ReceiptRelay>();
        var settings = builder.Configuration.GetSection("Payments");
        var local = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
        if (local && settings["Mode"] == "simulator")
            services.AddSingleton<IPaymentGateway, LocalGateway>();
        else if (local && settings["Mode"] == "ssl-sandbox" &&
            settings["StoreId"] is string store && !string.IsNullOrWhiteSpace(store) &&
            settings["Password"] is string secret && !string.IsNullOrWhiteSpace(secret) &&
            Uri.TryCreate(settings["PublicOrigin"], UriKind.Absolute, out var origin) && origin.Scheme == "https" &&
            origin.UserInfo.Length == 0 && !origin.IsLoopback)
        {
            services.AddKeyedSingleton("ssl-sandbox", (_, _) => new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            })
            { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 512000 });
            services.AddSingleton<IPaymentGateway>(s => new SslSandbox(s.GetRequiredKeyedService<HttpClient>("ssl-sandbox"), store, secret, origin));
        }
        else services.AddSingleton<IPaymentGateway, DisabledGateway>();
        if (!string.IsNullOrWhiteSpace(connection) && !builder.Environment.IsEnvironment("Testing") && local &&
            settings["Mode"] is "simulator" or "ssl-sandbox") services.AddHostedService<ReceiptWorker>();
    }

    public static void MapPaymentCallbacks(this WebApplication app)
    {
        // Unauthenticated provider callbacks never use cookies or accept a browser payment decision.
        app.MapMethods("/payments/ssl/return/{id:guid}", ["GET", "POST"], async (Guid id, HttpContext context, BillingStore studio,
            CancellationToken ct) =>
        {
            context.Response.Headers.Location = await studio.ProjectOf(id, ct) is Guid project
                ? $"/me/projects/account?id={project}" : $"/me/orders/{id}/invoice";
            return Results.StatusCode(StatusCodes.Status303SeeOther);
        }).ExcludeFromDescription();
        app.MapPost("/payments/ssl/ipn/{id:guid}", async Task<IResult> (Guid id, HttpRequest request,
            IPaymentGateway gateway, PaymentStore payments, BillingStore studio, CancellationToken ct) =>
        {
            if (gateway is not SslSandbox || !request.HasFormContentType) return Results.BadRequest();
            try
            {
                var form = await request.ReadFormAsync(ct);
                var validation = form["val_id"].ToString();
                if (string.IsNullOrWhiteSpace(validation) || validation.Length > 80) return Results.BadRequest();
                if (!await studio.Notify(id, validation, ct))
                    await payments.Apply(id, null, false, new(Guid.NewGuid(), "reconcile", null, null), ct, validation);
                return Results.Ok();
            }
            catch (VerificationFailed) { return Results.BadRequest(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (GatewayUnavailable) { return Results.StatusCode(503); }
            catch (DbUpdateException) { return Results.Conflict(); }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(32768))
          .RequireRateLimiting("public-search").ExcludeFromDescription();
    }
}
