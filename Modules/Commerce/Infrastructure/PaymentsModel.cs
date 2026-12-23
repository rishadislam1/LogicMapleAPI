namespace LogicMaple.Modules.Commerce.Infrastructure;

internal sealed class PaymentRow
{
    public Guid Order { get; init; }
    public required string Gateway { get; init; }
    public required string Transaction { get; init; }
    public string? Bank { get; set; }
    public string? Session { get; set; }
    public string? Redirect { get; set; }
    public string State { get; set; } = "pending";
    public string? Simulated { get; set; }
    public int Revision { get; set; }
}
internal sealed record RightRow(Guid Order, Guid Line, Guid Product, int Edition, Guid Member, bool Active);
internal sealed record PaymentEvent(Guid Id, Guid Order, Guid? Actor, string Kind, string? External, decimal Amount, DateTimeOffset Created);
internal sealed record ReceiptMessage(Guid Id, Guid Order, Guid Member, DateTimeOffset Due, int Attempts, bool Sent);
internal sealed class RefundRow
{
    public Guid Id { get; init; }
    public Guid Order { get; init; }
    public Guid? Line { get; init; }
    public Guid Actor { get; init; }
    public decimal Amount { get; init; }
    public string? Reference { get; set; }
    public string State { get; set; } = "requested";
}
