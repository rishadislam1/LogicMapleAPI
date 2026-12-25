namespace LogicMaple.Modules.StudioProjects.Application;

public sealed record StudioCharge(Guid Id, string Transaction, decimal Amount, string Currency);
public sealed record StudioPayment(string State, string Transaction, string? Bank, decimal Amount, string Currency);

/// <summary>The payment provider, supplied by the host. Amounts are always what the server stored.</summary>
public interface IStudioPayments
{
    string Name { get; }
    Task<(string Session, string? Redirect)> Start(StudioCharge charge, CancellationToken ct);
    Task<StudioPayment> Verify(StudioCharge charge, string? validation, string? simulated, CancellationToken ct);
    Task<(string Reference, string State)> Refund(StudioCharge charge, string bank, string request, decimal amount, string? reference, CancellationToken ct);
}

public sealed record RefundView(Guid Id, decimal Amount, string State, string Reason, DateTimeOffset Created);
public sealed record PaymentLine(Guid Id, decimal Amount, string State, string? Redirect, DateTimeOffset Created, DateTimeOffset? Paid,
    RefundView[] Refunds);
public sealed record MoneyEvent(Guid Invoice, Guid? Payment, string Kind, decimal Amount, string? Note, DateTimeOffset At);
public sealed record InvoiceView(Guid Id, string Number, Guid Milestone, string Title, decimal Amount, decimal Tax, decimal Total,
    DateOnly Due, DateTimeOffset Issued, decimal Paid, decimal Refunded, decimal Outstanding, decimal Credit, string State, bool Overdue,
    PaymentLine[] Payments);
public sealed record Invoiceable(Guid Milestone, string Title, decimal Total, DateOnly Due);
public sealed record HandoverItem(string Key, string State, string? Note);
public sealed record IssueView(Guid Id, string Title, string State, string? Resolution, DateTimeOffset Opened, DateTimeOffset? Resolved);
public sealed record AcceptedVersion(string Subject, int Version, string[] Items, string[] OpenIssues, string? Note, DateTimeOffset At);
public sealed record ProjectAccount(Guid Id, string Title, string Reference, string Role, string Currency, string Gateway,
    bool HandoverAfterPayment, InvoiceView[] Invoices, Invoiceable[] Ready, MoneyEvent[] History, int HandoverVersion,
    HandoverItem[] Handover, DateOnly? SupportStarts, DateOnly? SupportEnds, IssueView[] Issues, AcceptedVersion[] Accepted,
    bool Ready2Accept, DateTimeOffset? Closed, string? CloseNote, DateTimeOffset? Purged);
public sealed record FinanceRow(Guid Project, string Reference, string Title, string Number, decimal Total, decimal Paid,
    decimal Refunded, decimal Outstanding, string Currency, string State, DateOnly Due, bool Overdue, int Pending, bool Disputed);

public sealed record RaiseInvoice(Guid Milestone);
public sealed record StartPayment(Guid Key, decimal Amount);
public sealed record PaymentAction(Guid Key, string Action, decimal? Amount, string? Note);
public sealed record HandoverStep(int Version, string State, string? Note, DateOnly? SupportStarts, DateOnly? SupportEnds);
public sealed record AcceptHandover(int Version, bool Confirm, string? Note);
public sealed record OpenIssue(Guid Id, string Title);
public sealed record IssueStep(string Action, string? Note);
public sealed record CloseProject(bool Confirm, string? Note);
