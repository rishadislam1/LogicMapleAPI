namespace LogicMaple.Modules.StudioProjects.Domain;

public static class BillingPolicy
{
    public static readonly string[] Handover = ["repository", "hosting", "documentation", "training", "support"];
    /// <summary>Items that transfer control, which an agreed release condition may hold until payment.</summary>
    public static readonly string[] Access = ["repository", "hosting"];
    public const int OpenIssues = 50, MinimumRetentionDays = 30;

    /// <summary>Tax for one quoted milestone. The last one absorbs rounding, so invoices add up to the accepted tax.</summary>
    public static decimal Tax(decimal[] quoted, int position, decimal agreedTax, decimal percent) =>
        position == quoted.Length
            ? agreedTax - quoted[..^1].Sum(x => QuotePolicy.TaxOn(x, percent))
            : QuotePolicy.TaxOn(quoted[position - 1], percent);

    /// <summary>A refund returns money; it does not turn a settled invoice back into a debt.</summary>
    public static (decimal Outstanding, decimal Credit, string State) Balance(decimal total, decimal paid, decimal refunded) =>
        (Math.Max(0, total - paid), Math.Max(0, paid - refunded - total),
         paid > 0 && refunded >= paid ? "refunded" : paid >= total ? "paid" : paid > 0 ? "part-paid" : "unpaid");
}
