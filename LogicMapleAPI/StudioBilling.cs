using System.Security.Claims;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.StudioProjects.Application;
using LogicMaple.Modules.StudioProjects.Infrastructure;

namespace LogicMaple.Api;

/// <summary>Studio charges go through the same provider as retail, without touching retail orders.</summary>
internal sealed class StudioPayments(IPaymentGateway gateway) : IStudioPayments
{
    private static GatewayOrder Order(StudioCharge c) => new(c.Id, c.Transaction, c.Amount, c.Currency);
    public string Name => gateway.Name;
    public async Task<(string Session, string? Redirect)> Start(StudioCharge charge, CancellationToken ct)
    {
        var session = await gateway.Start(Order(charge), ct);
        return (session.Session, session.Redirect);
    }
    public async Task<StudioPayment> Verify(StudioCharge charge, string? validation, string? simulated, CancellationToken ct)
    {
        var x = await gateway.Verify(Order(charge), validation, simulated, ct);
        return new(x.State, x.Transaction, x.Bank, x.Amount, x.Currency);
    }
    public async Task<(string Reference, string State)> Refund(StudioCharge charge, string bank, string request, decimal amount,
        string? reference, CancellationToken ct)
    {
        var x = await gateway.Refund(Order(charge), bank, request, amount, reference, ct);
        return (x.Reference, x.State);
    }
}

/// <summary>Runs daily only when a retention period has been configured. There is no default period.</summary>
internal sealed class StudioRetention(IServiceScopeFactory scopes, int days, ILogger<StudioRetention> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var count = await scope.ServiceProvider.GetRequiredService<BillingStore>().Retain(days, stoppingToken);
                if (count > 0) log.LogInformation("Studio retention removed content from {Count} closed projects", count);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Studio retention deferred ({Type})", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromDays(1), stoppingToken);
        }
    }
}

internal static class StudioBillingEndpoints
{
    public static void Map(RouteGroupBuilder projects, RouteGroupBuilder studio)
    {
        studio.MapGet("/finance", (ClaimsPrincipal user, BillingStore store, CancellationToken ct) =>
            store.Reconciliation(StudioEndpoints.Who(user), ct)).RequireAuthorization().RequireRateLimiting("public-search");

        projects.MapGet("/{id:guid}/account", (Guid id, ClaimsPrincipal user, BillingStore store, CancellationToken ct) =>
            store.View(StudioEndpoints.Who(user), id, ct));

        void Post<T>(string path, Func<BillingStore, Person, Guid, HttpContext, T, CancellationToken, Task> work, string? gate = null) where T : class
        {
            var route = projects.MapPost("/{id:guid}/" + path, async (Guid id, T input, ClaimsPrincipal user, HttpContext context, BillingStore store,
                ProjectSignals signals, CancellationToken ct) =>
            {
                var who = StudioEndpoints.Who(user);
                await work(store, who, id, context, input, ct);
                if (store.Published is { } change) await signals.Send(change);
                return await store.View(who, id, ct);
            }).Produces<ProjectAccount>();
            if (gate != null) route.Gate(gate);
        }

        static Guid Route(HttpContext context, string name) => Guid.Parse((string)context.Request.RouteValues[name]!);

        Post<RaiseInvoice>("invoices", (s, who, id, _, x, ct) => s.Raise(who, id, x, ct));
        Post<StartPayment>("invoices/{invoice:guid}/payments", (s, who, id, c, x, ct) => s.Pay(who, id, Route(c, "invoice"), x, ct), ReleaseGates.InvoicePayment);
        Post<PaymentAction>("payments/{payment:guid}", (s, who, id, c, x, ct) => s.Act(who, id, Route(c, "payment"), x, ct));
        Post<HandoverStep>("handover/{item}", (s, who, id, c, x, ct) => s.Hand(who, id, (string)c.Request.RouteValues["item"]!, x, ct), ReleaseGates.ProjectHandover);
        Post<AcceptHandover>("acceptance", (s, who, id, _, x, ct) => s.Accept(who, id, x, ct), ReleaseGates.ProjectHandover);
        Post<OpenIssue>("issues", (s, who, id, _, x, ct) => s.Raise(who, id, x, ct));
        Post<IssueStep>("issues/{issue:guid}", (s, who, id, c, x, ct) => s.Resolve(who, id, Route(c, "issue"), x, ct));
        Post<CloseProject>("close", (s, who, id, _, x, ct) => s.Close(who, id, x, ct));
    }
}
