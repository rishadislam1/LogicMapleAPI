namespace LogicMaple.Modules.Admissions.Domain;

public sealed record CostLine(string Kind, decimal Amount, string Period);
public sealed record BudgetInput(int Months, string Currency, string Target, CostLine[] Lines);
public sealed record BudgetPeriod(decimal Expenses, decimal Scholarship, decimal Net, decimal Refundable,
    decimal CashNeeded, decimal? Proof);
public sealed record StudyBudget(BudgetPeriod FirstYear, BudgetPeriod Degree, string Currency, string FxStatus,
    FxQuote? Quote, BudgetPeriod? ConvertedFirst, BudgetPeriod? ConvertedDegree);
public sealed record FxQuote(string Base, string Counter, decimal Rate, DateTimeOffset Observed, Uri Source, string Licence)
{
    public void Validate(DateTimeOffset now)
    {
        if (!StudyCosts.Code(Base, 3) || !StudyCosts.Code(Counter, 3) || Base == Counter ||
            Rate is < 0.000001m or > 1000000m || Observed > now || Observed.Year < 2000 ||
            !StudyCosts.Link(Source) || string.IsNullOrWhiteSpace(Licence) || Licence.Length > 300)
            throw new ArgumentException("Invalid FX pair, timestamp, source or permission reference.");
    }
}

public static class StudyCosts
{
    public static bool Code(string value, int length) => value?.Length == length && value.All(char.IsAsciiLetterUpper);
    public static bool Link(Uri url) => url is { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 }
        && url.AbsoluteUri.Length <= 2048;

    public static StudyBudget Calculate(BudgetInput input, FxQuote? quote, DateTimeOffset now)
    {
        var lines = input.Lines;
        if (!Code(input.Currency, 3) || !Code(input.Target, 3) || input.Months is < 1 or > 144 ||
            lines is not { Length: > 0 and <= 50 } || lines.Any(x => x == null ||
                x.Kind is not ("tuition" or "visa" or "tests" or "insurance" or "travel" or "rent" or "food" or "fees" or "deposit" or "scholarship" or "proof") ||
                x.Amount is < 0 or > 1000000000m || x.Period is not ("once" or "month" or "semester" or "year") ||
                x.Kind is "proof" or "deposit" && x.Period != "once") || lines.Count(x => x.Kind == "proof") > 1)
            throw new ArgumentException("Invalid duration, currency, amount or period.");

        BudgetPeriod Total(int months, decimal factor)
        {
            decimal Convert(decimal value) => Math.Round(value * factor, 2, MidpointRounding.AwayFromZero);
            decimal Sum(string category) => Convert(lines.Where(x => (x.Kind is "proof" or "deposit" or "scholarship" ? x.Kind : "expense") == category)
                .Sum(x => x.Amount * (x.Period switch
                {
                    "month" => months,
                    "semester" => (months + 5) / 6,
                    "year" => (months + 11) / 12,
                    _ => 1
                })));
            var gross = Sum("expense");
            var grant = Math.Min(gross, Sum("scholarship"));
            var deposit = Sum("deposit");
            return new(gross, grant, gross - grant, deposit, gross - grant + deposit,
                lines.Any(x => x.Kind == "proof") ? Sum("proof") : null);
        }

        var first = Math.Min(input.Months, 12);
        StudyBudget Result(string status, decimal? factor = null) =>
            new(Total(first, 1), Total(input.Months, 1), input.Currency, status, quote,
                factor is decimal rate ? Total(first, rate) : null, factor is decimal multiplier ? Total(input.Months, multiplier) : null);
        if (input.Currency == input.Target) return Result("same");
        if (quote == null) return Result("missing");
        quote.Validate(now);
        if (quote.Observed < now.AddHours(-72)) return Result("stale");
        if (quote.Base == input.Currency && quote.Counter == input.Target) return Result("current", quote.Rate);
        if (quote.Counter == input.Currency && quote.Base == input.Target) return Result("current", 1m / quote.Rate);
        throw new ArgumentException("Mismatched currency pair.");
    }
}

public sealed record GuideException(string Nationality, string Note, Uri Source);
public sealed record StudyGuide(string Country, string Language, int Cycle, string Scope, string Costs,
    string Documents, string Routes, string Housing, string Work, string PostStudy, string Family, Uri Visa,
    Uri Source, DateOnly CheckedOn, DateOnly ReviewBy, GuideException[] Exceptions)
{
    public void Validate(DateOnly today)
    {
        if (!StudyCosts.Code(Country, 2) || Language is not ("en" or "bn") || Cycle is < 2000 or > 2200 ||
            !StudyCosts.Link(Visa) || !StudyCosts.Link(Source) || CheckedOn > today || CheckedOn.Year < 2000 ||
            ReviewBy < CheckedOn || ReviewBy > CheckedOn.AddYears(1) ||
            new[] { Scope, Costs, Documents, Routes, Housing, Work, PostStudy, Family }.Any(string.IsNullOrWhiteSpace) ||
            Exceptions is not { Length: <= 100 } || Exceptions.Any(x => x == null || !StudyCosts.Code(x.Nationality, 2) ||
                !StudyCosts.Link(x.Source) || string.IsNullOrWhiteSpace(x.Note)))
            throw new ArgumentException("Check guide scope, chapters, links and review dates.");
    }

    public bool Outdated(DateOnly today) => today > ReviewBy || today.Year > Cycle;
}
