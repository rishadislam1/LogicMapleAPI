namespace LogicMaple.Modules.Commerce.Application;

public sealed record GatewayOrder(Guid Id, string Transaction, decimal Amount, string Currency);
public sealed record GatewaySession(string Session, string? Redirect);
public sealed record GatewayResult(string State, string Transaction, string? Bank, decimal Amount, string Currency);
public sealed record RefundResult(string Reference, string State);
public interface IPaymentGateway
{
    string Name { get; }
    Task<GatewaySession> Start(GatewayOrder order, CancellationToken ct);
    Task<GatewayResult> Verify(GatewayOrder order, string? validation, string? simulatorState, CancellationToken ct);
    Task<RefundResult> Refund(GatewayOrder order, string bank, string request, decimal amount, string? reference, CancellationToken ct);
}

public sealed record PaymentCommand(Guid Key, string Action, Guid? Line, decimal? Amount);
public sealed record PaymentLog(string Kind, decimal Amount, DateTimeOffset Created);
public sealed record PaymentView(string Gateway, string State, string? Redirect, string? Transaction, decimal Refunded,
    Guid? PendingRefund, PaymentLog[] History);
public sealed class GatewayUnavailable : Exception;
public sealed class VerificationFailed : Exception;
public interface IReceiptDelivery
{
    Task Deliver(Guid member, Guid order, Guid message, CancellationToken ct);
}
