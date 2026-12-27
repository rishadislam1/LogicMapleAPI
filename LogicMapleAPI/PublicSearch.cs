using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using NpgsqlTypes;

namespace LogicMaple.Api;

public sealed class SearchFilters
{
    [FromQuery(Name = "q")] public string? Query { get; init; }
    [FromQuery(Name = "kind")] public string? Kind { get; init; }
    [FromQuery(Name = "degree")] public int? Degree { get; init; }
    [FromQuery(Name = "field")] public string? Field { get; init; }
    [FromQuery(Name = "country")] public string? Country { get; init; }
    [FromQuery(Name = "city")] public string? City { get; init; }
    [FromQuery(Name = "intake")] public string? Intake { get; init; }
    [FromQuery(Name = "maxCost")] public decimal? MaxCost { get; init; }
    [FromQuery(Name = "currency")] public string? Currency { get; init; }
    [FromQuery(Name = "basis")] public string? Basis { get; init; }
    [FromQuery(Name = "cgpa")] public decimal? Cgpa { get; init; }
    [FromQuery(Name = "scale")] public string? Scale { get; init; }
    [FromQuery(Name = "language")] public string? Language { get; init; }
    [FromQuery(Name = "locale")] public string? Locale { get; init; }
    [FromQuery(Name = "applicant")] public string? Applicant { get; init; }
    [FromQuery(Name = "moi")] public bool? Moi { get; init; }
    [FromQuery(Name = "publicOnly")] public bool? PublicOnly { get; init; }
    [FromQuery(Name = "funding")] public bool? Funding { get; init; }
    [FromQuery(Name = "openNow")] public bool? OpenNow { get; init; }
    [FromQuery(Name = "closesBy")] public DateOnly? ClosesBy { get; init; }
    [FromQuery(Name = "sort")] public string? Sort { get; init; }
    [FromQuery(Name = "after")] public string? After { get; init; }
}

public sealed record SearchResult(string Kind, string Id, string Title, string Url, string? Country,
    string? Institution, string? Language, int? Degree, string? Field, string? FieldName, DateTimeOffset? Closes,
    DateOnly? CheckedOn, bool Open, bool Funded, bool MoiConfirmed);
public sealed record SearchGroup(string Kind, SearchResult[] Items, string? Next);
public sealed record SearchFacet(string Kind, string Value, string Label, int Count);
public sealed record SearchPage(SearchGroup[] Groups, SearchFacet[] Facets);
public sealed record SearchHome(SearchResult[] ClosingSoon, SearchResult[] Scholarships, SearchResult[] CountryGuides);

internal sealed class PublicSearch(NpgsqlDataSource database, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private sealed record Cursor(string Key, string Id);
    private sealed record Ranked(SearchResult Result, string Key);
    private static readonly string[] Groups = ["programmes", "universities", "countries", "scholarships"];

    private static bool Text(string? value, int max = 120) => value is null ||
        value.Length <= max && !value.Any(char.IsControl);

    internal static bool Valid(SearchFilters f) => Text(f.Query) && Text(f.Field, 200) && Text(f.City, 40) &&
        Text(f.Language, 200) && Text(f.Intake, 200) && Text(f.Applicant, 200) && Text(f.Basis, 200) && Text(f.Scale, 200) &&
        f.Degree is null or (>= 0 and <= 4) && (f.Kind == null || Groups.Contains(f.Kind)) &&
        (f.Country == null || f.Country.Length == 2 && f.Country.All(char.IsAsciiLetter)) &&
        (f.Currency == null || f.Currency.Length == 3 && f.Currency.All(char.IsAsciiLetter)) &&
        f.Locale is null or "en" or "bn" && f.Sort is null or "relevance" or "title" or "closing" &&
        f.MaxCost is null or (>= 0 and <= 1_000_000_000) && f.Cgpa is null or (>= 0 and <= 100) &&
        (f.MaxCost == null || Present(f.Currency) && Present(f.Basis) && Present(f.Applicant)) &&
        (f.Cgpa == null || Present(f.Scale) && Present(f.Applicant)) &&
        (f.Moi != true || Present(f.Applicant)) &&
        (f.After == null || f.Kind != null && ReadCursor(f.After) != null);

    private static bool Present(string? value) => !string.IsNullOrWhiteSpace(value);
    private static string Encode(Cursor cursor) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(cursor, Json))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static Cursor? ReadCursor(string? encoded)
    {
        if (encoded is not { Length: > 0 and <= 1500 }) return null;
        try
        {
            var value = encoded.Replace('-', '+').Replace('_', '/');
            value = value.PadRight((value.Length + 3) / 4 * 4, '=');
            var cursor = JsonSerializer.Deserialize<Cursor>(Convert.FromBase64String(value), Json);
            return cursor is { Key.Length: <= 250, Id.Length: > 0 and <= 36 } && Text(cursor.Key, 250) && Text(cursor.Id, 36)
                ? cursor : null;
        }
        catch (Exception error) when (error is FormatException or JsonException) { return null; }
    }

    public async Task<SearchPage> RunAsync(SearchFilters f, int size, bool facets, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var cursor = ReadCursor(f.After);
        var programmesOnly = f.Degree != null || Present(f.Field) || Present(f.Intake) || f.MaxCost != null || f.Cgpa != null ||
            Present(f.Language) || f.Moi == true || f.Funding == true || f.OpenNow == true || f.ClosesBy != null;
        var query = f.Query?.Trim() ?? "";
        await using var command = database.CreateCommand(SearchSql.Query);
        command.CommandTimeout = 8;
        void Param(string name, NpgsqlDbType type, object? value) => command.Parameters.Add(name, type).Value = value ?? DBNull.Value;
        void String(string name, string? value) => Param(name, NpgsqlDbType.Text, Present(value) ? value!.Trim() : null);
        Param("q", NpgsqlDbType.Text, query);
        String("kind", f.Kind);
        String("country", f.Country?.ToUpperInvariant());
        String("city", f.City);
        String("field", f.Field);
        String("intake", f.Intake);
        String("language", f.Language);
        String("locale", f.Locale ?? "en");
        String("applicant", f.Applicant);
        String("currency", f.Currency?.ToUpperInvariant());
        String("basis", f.Basis);
        String("scale", f.Scale);
        String("sort", f.Sort ?? "relevance");
        String("key", cursor?.Key);
        String("id", cursor?.Id);
        Param("degree", NpgsqlDbType.Integer, f.Degree);
        Param("cost", NpgsqlDbType.Numeric, f.MaxCost);
        Param("cgpa", NpgsqlDbType.Numeric, f.Cgpa);
        Param("now", NpgsqlDbType.TimestampTz, now);
        Param("today", NpgsqlDbType.Date, DateOnly.FromDateTime(now.UtcDateTime));
        Param("closes", NpgsqlDbType.Date, f.ClosesBy);
        Param("limit", NpgsqlDbType.Integer, size + 1);
        Param("facets", NpgsqlDbType.Boolean, facets);
        Param("programmes", NpgsqlDbType.Boolean, programmesOnly);
        Param("moi", NpgsqlDbType.Boolean, f.Moi == true);
        Param("public", NpgsqlDbType.Boolean, f.PublicOnly == true);
        Param("funding", NpgsqlDbType.Boolean, f.Funding == true);
        Param("open", NpgsqlDbType.Boolean, f.OpenNow == true);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var hits = JsonSerializer.Deserialize<Ranked[]>(reader.GetString(0), Json)!;
        var counts = JsonSerializer.Deserialize<SearchFacet[]>(reader.GetString(1), Json)!;
        var groups = hits.GroupBy(hit => hit.Result.Kind).Select(group =>
        {
            var items = group.Take(size).ToArray();
            var next = group.Count() > size ? Encode(new(items[^1].Key, items[^1].Result.Id)) : null;
            return new SearchGroup(group.Key, items.Select(x => x.Result).ToArray(), next);
        }).ToArray();
        return new(groups, counts);
    }

    public async Task<SearchHome> HomeAsync(string? locale, CancellationToken ct)
    {
        var closing = await RunAsync(new() { Locale = locale, Kind = "programmes", OpenNow = true,
            ClosesBy = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(30), Sort = "closing" }, 4, false, ct);
        var shelves = await RunAsync(new() { Locale = locale, Kind = "countries", Sort = "title" }, 4, false, ct);
        var scholarships = await RunAsync(new() { Locale = locale, Kind = "scholarships", Sort = "title" }, 4, false, ct);
        return new(closing.Groups.FirstOrDefault()?.Items ?? [], scholarships.Groups.FirstOrDefault()?.Items ?? [],
            shelves.Groups.FirstOrDefault()?.Items ?? []);
    }
}

internal static class SearchEndpoints
{
    public static void MapPublicSearch(this WebApplication app, bool available)
    {
        var routes = app.MapGroup("/v1/search").RequireRateLimiting("public-search");
        routes.MapGet("/", async ([AsParameters] SearchFilters filters, IServiceProvider services, HttpContext context, CancellationToken ct) =>
        {
            if (!PublicSearch.Valid(filters)) return Results.BadRequest();
            if (!available) return Results.StatusCode(503);
            var page = await services.GetRequiredService<PublicSearch>().RunAsync(filters, filters.Kind == null ? 5 : 20, true, ct);
            if (page.Groups.All(group => group.Items.Length == 0)) await OperationsEndpoints.RecordGap(context, filters.Query, ct);
            return Results.Ok(page);
        }).Produces<SearchPage>();
        routes.MapGet("/suggest", async (string q, string? locale, string? kind, IServiceProvider services, CancellationToken ct) =>
        {
            var filters = new SearchFilters { Query = q, Locale = locale, Kind = kind };
            if (!PublicSearch.Valid(filters) || q.Trim().Length < 2) return Results.BadRequest();
            if (!available) return Results.StatusCode(503);
            return Results.Ok((await services.GetRequiredService<PublicSearch>().RunAsync(filters, 3, false, ct))
                .Groups.SelectMany(group => group.Items).Take(8).ToArray());
        }).Produces<SearchResult[]>();
        routes.MapGet("/home", async (string? locale, IServiceProvider services, CancellationToken ct) =>
            locale is not (null or "en" or "bn") ? Results.BadRequest() : !available ? Results.StatusCode(503) :
                Results.Ok(await services.GetRequiredService<PublicSearch>().HomeAsync(locale, ct))).Produces<SearchHome>();
    }
}
