using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace LogicMaple.Tools.CsvCleanup;

/// <summary>
/// Activation with a one-time code from the signed-in web account. The file holds only this device's own
/// token; the program contains no secret, and the server decides on every export.
/// </summary>
public sealed class Licence(HttpClient http, string file)
{
    public const string Tool = "csv-cleanup";
    private sealed record Saved(string Server, Guid Device, string Token);
    private sealed record Grant(string? Token, string Tool, int Seats);

    public static string DefaultFile =>
        Environment.GetEnvironmentVariable("LOGICMAPLE_LICENCE_FILE") is { Length: > 0 } path ? path
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogicMaple", Tool + ".licence.json");

    static Uri Endpoint(string server, string action)
    {
        if (!Uri.TryCreate(server.TrimEnd('/') + "/", UriKind.Absolute, out var root) ||
            root.Scheme != Uri.UriSchemeHttps && !(root.Scheme == Uri.UriSchemeHttp && root.IsLoopback) || root.UserInfo.Length > 0)
            throw new ArgumentException("Use an https server address.");
        return new(root, "v1/licensing/device/" + action);
    }

    Saved? Load()
    {
        try { return JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(file)); }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    HttpResponseMessage Post(string server, string action, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(server, action)) { Content = JsonContent.Create(body) };
        return http.Send(request);
    }

    static string Refusal(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Forbidden => "No active licence. The code may be used or expired, or the licence suspended or refunded.",
        HttpStatusCode.Conflict => "No seat is free. Release a device in your account and try a new code.",
        _ => $"The licence server could not complete the request ({(int)status})."
    };

    /// <summary>Returns null on success, otherwise the reason.</summary>
    public string? Activate(string server, string code, string name)
    {
        var old = Load();
        var device = old?.Device ?? Guid.NewGuid();
        try
        {
            using var response = Post(server, "activate", new { code, tool = Tool, device, name });
            if (!response.IsSuccessStatusCode) return Refusal(response.StatusCode);
            var grant = JsonSerializer.Deserialize<Grant>(response.Content.ReadAsStream(), JsonSerializerOptions.Web);
            if (grant?.Token == null) return "The licence server sent an unexpected reply.";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var stream = new FileStream(file, options);
            JsonSerializer.Serialize(stream, new Saved(server, device, grant.Token));
            return null;
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException or JsonException)
        {
            return "The licence server cannot be reached.";
        }
    }

    /// <summary>Null when the server confirms the licence. Any doubt, including an outage, is a refusal.</summary>
    public string? Check() => Call("check");

    public string? Deactivate()
    {
        var problem = Call("deactivate");
        if (problem == null) File.Delete(file);
        return problem;
    }

    string? Call(string action)
    {
        var saved = Load();
        if (saved == null) return "This device is not activated. Run: logicmaple-csv activate --server URL --code CODE";
        try
        {
            using var response = Post(saved.Server, action, new { tool = Tool, device = saved.Device, token = saved.Token });
            return response.IsSuccessStatusCode ? null : Refusal(response.StatusCode);
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException)
        {
            return "The licence server cannot be reached. Previews with --dry-run still work.";
        }
    }
}
