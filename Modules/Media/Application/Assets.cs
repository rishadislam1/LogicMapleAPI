namespace LogicMaple.Modules.Media.Application;

public static class Library
{
    public const int Limit = 12 * 1024 * 1024;
    public const string Public = "public", Paid = "paid", Document = "document", Client = "client", Release = "release";
    public static bool Scoped(string kind) => kind is Paid or Client or Release;
    public static bool Valid(Details d, DateTimeOffset now) =>
        d.Folder is { Length: > 0 and <= 80 } && !string.IsNullOrWhiteSpace(d.Folder) &&
        d.Tags is { Length: <= 200 } && d.Alt is { Length: <= 300 } && d.Credit is { Length: <= 200 } &&
        (d.Expires == null || d.Expires > now);

    public static bool Matches(string name, string type, ReadOnlySpan<byte> bytes, string kind)
    {
        if (name is not { Length: > 0 and <= 128 } || name.Any(char.IsControl) ||
            name.IndexOfAny(['/', '\\', ':']) >= 0 || bytes.Length is < 12 or > Limit) return false;
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (kind == Release)
            return type == "application/zip" && extension == ".zip" && bytes.StartsWith("PK\u0003\u0004"u8);
        return type switch
        {
            "image/png" => extension == ".png" && bytes[0] == 137 && bytes[1..].StartsWith("PNG\r\n\u001a\n"u8),
            "image/jpeg" => extension is ".jpg" or ".jpeg" && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255,
            "application/pdf" => extension == ".pdf" && bytes.StartsWith("%PDF-"u8) && bytes.LastIndexOf("%%EOF"u8) >= bytes.Length - 1024 && bytes.IndexOf("%%EOF"u8) >= 0,
            "video/mp4" => extension == ".mp4" && bytes[4..].StartsWith("ftyp"u8) && bytes.IndexOf("moov"u8) >= 0,
            _ => false
        };
    }
}

public sealed record Details(string Folder, string Tags, string Alt, string Credit, DateTimeOffset? Expires);
public sealed record Item(Guid Id, string Name, string Kind, string Type, string State, Details Metadata,
    bool Referenced, bool Managed, DateTimeOffset Created);
public sealed record AssetPage(Item[] Items, bool More, bool Upload);
public sealed record SignedLink(string Url);
public sealed record Ticket(Guid Asset, Guid? Subject, string Variant, DateTimeOffset Until);
public interface ISignedAccess
{
    SignedLink Issue(Ticket ticket);
    Ticket? Read(string token);
}
public interface IMalwareScanner
{
    Task<bool> CleanAsync(byte[] content, CancellationToken ct);
}
public interface IVideoProcessor
{
    Task<Stream> TranscodeAsync(Stream source, string profile, CancellationToken ct);
}
public interface ICaptionProvider
{
    Task<Stream> WebVttAsync(Guid video, string language, CancellationToken ct);
}
public interface IAssetReferences
{
    Task AttachAsync(Guid asset, Guid resource, CancellationToken ct);
    Task DetachAsync(Guid asset, Guid resource, CancellationToken ct);
}
