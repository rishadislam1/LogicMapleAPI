using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using LogicMaple.Modules.Media.Application;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using SkiaSharp;

namespace LogicMaple.Modules.Media.Infrastructure;

public sealed class SignedAccess(IDataProtectionProvider provider, TimeProvider clock) : ISignedAccess
{
    private readonly IDataProtector protector = provider.CreateProtector("LogicMaple.Media.Link.v1");

    // Fragments are never sent in HTTP request lines or referrers.
    public SignedLink Issue(Ticket ticket) => new("/media/open#" + protector.Protect(JsonSerializer.Serialize(ticket)));

    public Ticket? Read(string token)
    {
        if (token.Length is 0 or > 2048) return null;
        try
        {
            var ticket = JsonSerializer.Deserialize<Ticket>(protector.Unprotect(token));
            return ticket?.Until > clock.GetUtcNow() ? ticket : null;
        }
        catch (CryptographicException) { return null; }
    }
}

public sealed class ClamScanner(IConfiguration config) : IMalwareScanner
{
    public async Task<bool> CleanAsync(byte[] content, CancellationToken ct)
    {
        var host = config["Media:ClamHost"];
        if (string.IsNullOrWhiteSpace(host)) throw new IOException("Scanner unavailable");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        using var client = new TcpClient();
        await client.ConnectAsync(host, 3310, token);
        await using var stream = client.GetStream();
        await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), token);
        var length = new byte[4];
        for (int offset = 0; offset < content.Length; offset += 65536)
        {
            var size = Math.Min(65536, content.Length - offset);
            BinaryPrimitives.WriteInt32BigEndian(length, size);
            await stream.WriteAsync(length, token);
            await stream.WriteAsync(content.AsMemory(offset, size), token);
        }
        await stream.WriteAsync(new byte[4], token);
        var reply = new byte[1024];
        for (int index = 0; index < reply.Length; index++)
        {
            await stream.ReadExactlyAsync(reply.AsMemory(index, 1), token);
            if (reply[index] != 0) continue;
            var verdict = System.Text.Encoding.ASCII.GetString(reply, 0, index);
            if (verdict == "stream: OK") return true;
            if (verdict.EndsWith(" FOUND", StringComparison.Ordinal)) return false;
            break;
        }
        throw new IOException("No scan verdict");
    }
}

internal static class Pictures
{
    public static Blob[] Render(Asset asset, byte[] content)
    {
        using var codec = SKCodec.Create(new MemoryStream(content));
        if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
            (long)codec.Info.Width * codec.Info.Height > 12_000_000 ||
            codec.EncodedFormat != (asset.Type == "image/png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg))
            throw new InvalidDataException();
        using var original = new SKBitmap(codec.Info.Width, codec.Info.Height);
        if (codec.GetPixels(original.Info, original.GetPixels()) != SKCodecResult.Success) throw new InvalidDataException();
        Blob Resize(string variant, int edge)
        {
            var scale = Math.Min(1d, (double)edge / Math.Max(original.Width, original.Height));
            using var bitmap = new SKBitmap(Math.Max(1, (int)(original.Width * scale)), Math.Max(1, (int)(original.Height * scale)));
            using var canvas = new SKCanvas(bitmap);
            using var image = SKImage.FromBitmap(original);
            canvas.Clear(SKColors.White);
            canvas.DrawImage(image, new SKRect(0, 0, bitmap.Width, bitmap.Height), new SKSamplingOptions(SKFilterMode.Linear));
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
            return new(asset.Id, variant, encoded.ToArray());
        }
        return [Resize("thumb", 240), Resize("preview", 1200)];
    }
}
