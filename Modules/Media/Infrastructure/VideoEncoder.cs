using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using LogicMaple.Modules.Media.Application;
using Microsoft.Extensions.Configuration;

namespace LogicMaple.Modules.Media.Infrastructure;

public sealed class VideoEncoder(IConfiguration config) : IVideoEncoder
{
    public static bool Allowed(string file) =>
        Regex.IsMatch(file, @"\A(master\.m3u8|poster\.jpg|captions\.vtt|(360|720)(\.m3u8|-\d{3}\.ts))\z");

    public async Task<Dictionary<string, byte[]>> Encode(byte[] source, int poster, CancellationToken ct)
    {
        var dir = config["Media:CodecDirectory"] ?? throw new IOException("Codec directory missing");
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = Path.GetFullPath(dir),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.Environment.Remove("NODE_OPTIONS");
        foreach (var arg in new[] { "--permission", "--allow-fs-read=.", "--max-old-space-size=192", "codec.cjs", poster.ToString() })
            start.ArgumentList.Add(arg);
        using var child = Process.Start(start) ?? throw new IOException("Cannot start encoder");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        var token = deadline.Token;
        try
        {
            await child.StandardInput.BaseStream.WriteAsync(source, token);
            child.StandardInput.Close();
            var output = new Dictionary<string, byte[]>();
            var stream = child.StandardOutput.BaseStream;
            var one = new byte[1];
            var budget = 200 * 1024 * 1024;
            while (await stream.ReadAsync(one, token) > 0)
            {
                var header = new StringBuilder();
                while (one[0] != 10)
                {
                    if (header.Length > 64) throw new InvalidDataException();
                    header.Append((char)one[0]);
                    await stream.ReadExactlyAsync(one, token);
                }
                var fields = header.ToString().Split(' ');
                if (fields.Length != 2 || !Allowed(fields[0]) || !int.TryParse(fields[1], out var size) ||
                    size is <= 0 or > 16777216 || (budget -= size) < 0 || output.ContainsKey(fields[0]))
                    throw new InvalidDataException();
                var bytes = new byte[size];
                await stream.ReadExactlyAsync(bytes, token);
                output.Add(fields[0], bytes);
            }
            await child.WaitForExitAsync(token);
            if (child.ExitCode != 0 || !output.ContainsKey("poster.jpg")) throw new InvalidDataException();
            foreach (var quality in new[] { "360", "720" })
            {
                if (!output.TryGetValue(quality + ".m3u8", out var playlist)) throw new InvalidDataException();
                var lines = Encoding.UTF8.GetString(playlist).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (!lines.Contains("#EXT-X-ENDLIST") || !output.ContainsKey(quality + "-000.ts") ||
                    lines.Any(l => l.Contains("URI=") || (!l.StartsWith('#') && (!l.StartsWith(quality + "-") || !output.ContainsKey(l)))))
                    throw new InvalidDataException();
            }
            output["master.m3u8"] = Encoding.UTF8.GetBytes("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900000\n360.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=2200000\n720.m3u8\n");
            return output;
        }
        finally { if (!child.HasExited) child.Kill(true); }
    }
}
