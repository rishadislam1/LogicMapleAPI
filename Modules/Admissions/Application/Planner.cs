using LogicMaple.Modules.Admissions.Domain;

namespace LogicMaple.Modules.Admissions.Application;

public sealed record PlanWrite(Guid? Id, int Version, PlanDetails Details);
public sealed record PlanView(Guid Id, int Version, PersonalPlan Plan, Guid[] Unavailable);
public sealed record VaultFile(Guid Id, string Name);
public interface IPlanPrivacy
{
    string Protect(Guid owner, PersonalPlan value);
    PersonalPlan Read(Guid owner, string payload);
    Task<VaultFile[]> Available(Guid owner, CancellationToken ct);
}
