using System.Net;
using System.Net.Http.Headers;
using LogicMaple.Modules.Ingestion.Application;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed class DeqarReader(HttpClient http)
{
    private const int MaxPageBytes = 2 * 1024 * 1024;

    public static HttpClient CreateClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    public static Uri Page(int countryId, int offset)
    {
        if (countryId < 1 || offset is < 0 or > 50_000) throw new BaselineFailure("invalid-deqar-page");
        return new Uri(FormattableString.Invariant(
            $"https://backend.deqar.eu/webapi/v2/browse/institutions/?country_id={countryId}&other_provider=false&limit=50&offset={offset}"));
    }

    public async Task<MemoryStream> FetchAsync(int countryId, int offset, string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new BaselineFailure("deqar-credentials-pending");
        if (token.Length > 512 || !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            throw new BaselineFailure("invalid-deqar-token");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, Page(countryId, offset));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new("application/json"));
        request.Headers.UserAgent.ParseAdd("LogicMaple/1.0");
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new BaselineFailure("deqar-access-denied");
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new BaselineFailure("deqar-rate-limited");
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json")
                throw new BaselineFailure("deqar-unavailable");
            if (response.Content.Headers.ContentLength > MaxPageBytes) throw new BaselineFailure("deqar-page-size");
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, deadline.Token)) != 0)
            {
                if (output.Length + count > MaxPageBytes) throw new BaselineFailure("deqar-page-size");
                output.Write(buffer, 0, count);
            }
            return new MemoryStream(output.ToArray(), writable: false);
        }
        catch (HttpRequestException) { throw new BaselineFailure("deqar-unavailable"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new BaselineFailure("deqar-timeout"); }
    }
}
