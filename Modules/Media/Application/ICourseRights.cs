namespace LogicMaple.Modules.Media.Application;

public interface ICourseRights
{
    Task<Guid[]> List(Guid member, CancellationToken ct);
    Task<bool> Allows(Guid member, Guid product, CancellationToken ct);
}
