namespace LogicMaple.Modules.Admissions.Domain;

public sealed record PlanStep(string Kind, string Title, DateOnly? Due, DateOnly? Remind, bool Done, Guid? Document);
public sealed record PlanDetails(Guid? Programme, Guid? Round, string Target, string Intake, Uri Apply,
    string Status, DateOnly? Deadline, string Notes, string Offer, DateOnly? RespondBy, string Outcome, PlanStep[] Steps);
public sealed record PlanChange(DateTimeOffset At, string Status, DateOnly? Deadline);
public sealed record PersonalPlan(PlanDetails Details, PlanChange[] History)
{
    public static PersonalPlan Revise(PersonalPlan? previous, PlanDetails input, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Programme.HasValue != input.Round.HasValue ||
            previous != null && (previous.Details.Programme != input.Programme || previous.Details.Round != input.Round) ||
            string.IsNullOrWhiteSpace(input.Target) || input.Target.Length > 300 ||
            string.IsNullOrWhiteSpace(input.Intake) || input.Intake.Length > 300 ||
            !StudyCosts.Link(input.Apply) || input.Status is not ("planning" or "preparing" or "applied" or "offer" or "closed") ||
            input.Notes is not { Length: <= 5000 } || input.Offer is not { Length: <= 2000 } ||
            input.Outcome is not { Length: <= 1000 } || input.Steps is not { Length: <= 100 } ||
            input.Steps.Any(s => s == null || string.IsNullOrWhiteSpace(s.Title) || s.Title.Length > 300 ||
                s.Kind is not ("task" or "visa" or "document") || s.Document != null && s.Kind != "document" ||
                s.Remind > s.Due))
            throw new ArgumentException("Check target, intake, HTTPS link and reminder dates.");
        var history = previous?.History ?? [];
        if (previous?.Details.Status != input.Status || previous.Details.Deadline != input.Deadline)
            history = [.. history, new(now, input.Status, input.Deadline)];
        return new(input, history);
    }
}
