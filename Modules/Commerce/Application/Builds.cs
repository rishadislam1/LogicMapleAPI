namespace LogicMaple.Modules.Commerce.Application;

public interface IBuildScanner
{
    /// <summary>False means the file is unsafe. Throws IOException when no verdict is available.</summary>
    Task<bool> Clean(byte[] content, CancellationToken ct);
}

public sealed record BuildView(Guid Id, Guid Tool, string Version, string Changes, string Guide, string FileName,
    int Size, string Sha256, string State, string Reason, DateTimeOffset Created, DateTimeOffset? Released);
public sealed record LibraryBuild(Guid Id, string Version, string Changes, string Guide, string FileName, int Size,
    string Sha256, DateTimeOffset Released, bool Eligible, bool Withdrawn);
public sealed record LibraryItem(Guid Licence, Guid Tool, string Title, string Slug, bool Active, string State,
    DateTimeOffset Purchased, DateTimeOffset UpdatesUntil, int Seats, int Devices, LibraryBuild[] Builds);
public sealed record DownloadFile(string Name, string Sha256, byte[] Content);
public sealed record BuildAction(string Action, string Reason);
public sealed record UpdateTarget(Guid Member, Guid Licence);
public sealed record UpdateTargets(Guid Build, string Title, UpdateTarget[] Members);
public sealed class DownloadDenied : Exception;
