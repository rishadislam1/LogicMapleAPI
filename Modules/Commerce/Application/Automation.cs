using LogicMaple.Modules.Commerce.Domain;
namespace LogicMaple.Modules.Commerce.Application;

public sealed record ToolCommand(Guid? Id, string Slug, int Revision, string Action, Automation? Product);
public sealed record ToolCard(Guid Id, string Slug, string Title, string Summary, decimal PriceBdt, string Category,
    string UseCase, string[] Systems, string[] Formats, int Revision, string State);
public sealed record ToolRelease(string Version, string Changes, DateTimeOffset Published);
public sealed record ToolDetail(ToolCard Card, Automation Product, ToolRelease[] History);
public sealed record ToolPage(ToolCard[] Items, bool More);
public sealed record ToolActor(Guid Member, bool Manage, bool Review);
public sealed class ToolConflict : Exception;
public interface IToolTutorials
{
    Task Check(Guid id, CancellationToken ct);
}
