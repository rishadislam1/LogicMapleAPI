using System.Data;
using System.Text.Json;
using LogicMaple.Modules.Directory.Application;
using LogicMaple.Modules.Directory.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Modules.Directory.Infrastructure;

internal sealed class DestinationRecord
{
    public string Code { get; init; } = "";
    public string? SeedName { get; init; }
    public string Name { get; set; } = "";
    public string TerritoryCode { get; set; } = "";
    public string State { get; set; } = "unverified";
    public string? Payload { get; set; }
    public int Revision { get; set; } = 1;
}

internal sealed class InstitutionRecord
{
    public Guid Id { get; init; }
    public string DestinationCode { get; set; } = "";
    public string Payload { get; set; } = "";
    public string NameSearch { get; set; } = "";
    public string State { get; set; } = "draft";
    public int Revision { get; set; } = 1;
}

internal sealed record CatalogueRevision(string Kind, string Key, int Revision, Guid? Actor, DateTimeOffset At,
    string? PreviousState, string State);

public sealed class CatalogueStore(DirectoryDb db, TimeProvider clock)
{
    private const int PageSize = 25;
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    internal static void Configure(ModelBuilder model)
    {
        var destinations = model.Entity<DestinationRecord>();
        destinations.ToTable("destinations", table =>
        {
            table.HasCheckConstraint("ck_destination_code", """ "Code" ~ '^[A-Z]{2}$' AND "TerritoryCode" ~ '^[A-Z]{2}$' """);
            table.HasCheckConstraint("ck_destination_review", """ "State" IN ('unverified','draft','verified','archived') AND ("State" <> 'verified' OR "Payload" IS NOT NULL) """);
        });
        destinations.HasKey(d => d.Code);
        destinations.Property(d => d.Code).HasMaxLength(2).UseCollation("C");
        destinations.Property(d => d.TerritoryCode).HasMaxLength(2);
        destinations.Property(d => d.Name).HasMaxLength(200);
        destinations.Property(d => d.SeedName).HasMaxLength(200);
        destinations.Property(d => d.Payload).HasColumnType("jsonb");
        destinations.Property(d => d.Revision).IsConcurrencyToken();

        var institutions = model.Entity<InstitutionRecord>();
        institutions.ToTable("institutions", table =>
            table.HasCheckConstraint("ck_institution_state", """ "State" IN ('draft','verified','archived') """));
        institutions.HasKey(i => i.Id);
        institutions.HasIndex(i => new { i.DestinationCode, i.State, i.Id });
        institutions.HasOne<DestinationRecord>().WithMany().HasForeignKey(i => i.DestinationCode).OnDelete(DeleteBehavior.Restrict);
        institutions.Property(i => i.Payload).HasColumnType("jsonb");
        institutions.Property(i => i.Revision).IsConcurrencyToken();
        var history = model.Entity<CatalogueRevision>();
        history.ToTable("catalogue_revisions");
        history.HasKey(r => new { r.Kind, r.Key, r.Revision });
    }

    private static DestinationView View(DestinationRecord row, bool admin) =>
        admin || row.State == "verified"
            ? new(row.Code, row.Name, row.TerritoryCode, row.State,
                row.Payload is { } payload ? JsonSerializer.Deserialize<DestinationFacts>(payload, Json) : null, row.Revision)
            : new(row.Code, row.SeedName!, row.Code, "unverified", null, 0);

    private static InstitutionView View(InstitutionRecord row) =>
        new(row.Id, row.DestinationCode, JsonSerializer.Deserialize<InstitutionFacts>(row.Payload, Json)!, row.Revision, row.State);

    public async Task<DestinationPage> Destinations(string? query, string? after, bool admin, CancellationToken ct)
    {
        var term = Query(query);
        var rows = db.Set<DestinationRecord>().AsNoTracking()
            .Where(d => admin || d.State == "verified" || d.State != "archived" && d.SeedName != null);
        if (after != null)
        {
            var cursor = Country.NormalizeCode(after);
            rows = rows.Where(d => d.Code.CompareTo(cursor) > 0);
        }
        if (term.Length > 0) rows = rows.Where(d =>
            (admin || d.State == "verified" ? d.Name : d.SeedName!).ToLower().Contains(term) || d.Code.ToLower().Contains(term));
        var list = await rows.OrderBy(d => d.Code).Take(PageSize + 1).ToArrayAsync(ct);
        return new(list.Take(PageSize).Select(d => View(d, admin)).ToArray(), list.Length > PageSize ? list[PageSize - 1].Code : null);
    }

    public async Task<DestinationView?> Destination(string code, bool admin, CancellationToken ct)
    {
        var normalized = Country.NormalizeCode(code);
        var row = await db.Set<DestinationRecord>().AsNoTracking().SingleOrDefaultAsync(
            d => d.Code == normalized && (admin || d.State == "verified" || d.State != "archived" && d.SeedName != null), ct);
        return row == null ? null : View(row, admin);
    }

    private IQueryable<InstitutionRecord> Institutions(bool admin) => db.Set<InstitutionRecord>().AsNoTracking()
        .Where(i => admin || i.State == "verified" && db.Set<DestinationRecord>()
            .Any(d => d.Code == i.DestinationCode && d.State == "verified"));

    public async Task<InstitutionPage> Institutions(string? query, string? code, Guid? after, bool admin, CancellationToken ct)
    {
        var term = Query(query);
        var rows = Institutions(admin);
        if (code != null)
        {
            var normalized = Country.NormalizeCode(code);
            rows = rows.Where(i => i.DestinationCode == normalized);
        }
        if (after is { } cursor) rows = rows.Where(i => i.Id.CompareTo(cursor) > 0);
        if (term.Length != 0) rows = rows.Where(i => i.NameSearch.Contains(term));
        var list = await rows.OrderBy(i => i.Id).Take(PageSize + 1).ToArrayAsync(ct);
        return new(list.Take(PageSize).Select(View).ToArray(), list.Length > PageSize ? list[PageSize - 1].Id : null);
    }

    public async Task<InstitutionView?> Institution(Guid id, bool admin, CancellationToken ct)
    {
        var row = await Institutions(admin).SingleOrDefaultAsync(i => i.Id == id, ct);
        return row == null ? null : View(row);
    }

    public async Task<InstitutionView[]> VerifiedInstitutions(Guid[] ids, CancellationToken ct) =>
        ids.Length == 0 ? [] : (await Institutions(false).Where(i => ids.Contains(i.Id)).ToArrayAsync(ct))
            .Select(View).ToArray();

    public async Task<InstitutionView[]> InstitutionsForSources(Guid[] ids, CancellationToken ct) =>
        ids.Length == 0 ? [] : (await Institutions(true).Where(i => ids.Contains(i.Id) && i.State != "archived").ToArrayAsync(ct))
            .Select(View).ToArray();

    public async Task<DestinationView?> SaveDestination(string code, DestinationWrite input, bool publisher, Guid? actor, CancellationToken ct)
    {
        code = Country.NormalizeCode(code);
        if (Country.NormalizeCode(input.Code) != code || !CatalogueRules.Short(input.Name))
            throw new InvalidCountry("Supply a matching destination code and name.");
        var territory = Country.NormalizeCode(input.TerritoryCode);
        if (input.Facts is { } facts) CatalogueRules.Validate(facts, Today);
        if (input.State == "verified" && input.Facts == null) throw new InvalidCountry("Verification needs evidence and facts.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var row = await db.Set<DestinationRecord>().FindAsync([code], ct);
        if (!Transition(row?.State, input.State, publisher)) return null;
        CheckRevision(row?.Revision, input.Revision);
        var previous = row?.State;
        if (row == null)
        {
            row = new() { Code = code };
            db.Add(row);
        }
        var cities = input.Facts?.Cities.Select(c => c.Code).ToHashSet() ?? [];
        var filter = JsonSerializer.Serialize(new { campuses = new[] { new { destinationCode = code } } });
        var referenced = db.Set<InstitutionRecord>().Where(i => EF.Functions.JsonContains(i.Payload, filter));
        if (input.State != "verified" && await db.Set<InstitutionRecord>().AnyAsync(i =>
            i.State == "verified" && (i.DestinationCode == code || EF.Functions.JsonContains(i.Payload, filter)), ct))
            throw new CatalogueConflict("Archive or relocate the verified institutions and campuses first.");
        await foreach (var payload in referenced.Select(i => i.Payload).AsAsyncEnumerable().WithCancellation(ct))
            if (JsonSerializer.Deserialize<InstitutionFacts>(payload, Json)!.Campuses
                .Any(c => c.DestinationCode == code && !cities.Contains(c.CityCode)))
                throw new CatalogueConflict("A campus still uses this city.");
        row.Name = input.Name.Trim();
        row.TerritoryCode = territory;
        row.State = input.State;
        row.Payload = input.Facts == null ? null : JsonSerializer.Serialize(input.Facts, Json);
        row.Revision = input.Revision + 1;
        db.Add(new CatalogueRevision("destination", row.Code, row.Revision, actor, clock.GetUtcNow(), previous, row.State));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return View(row, true);
    }

    public async Task<InstitutionView?> SaveInstitution(Guid? id, InstitutionWrite input, bool publisher, Guid? actor, CancellationToken ct)
    {
        if (input.Facts == null) throw new InvalidCountry("Supply institution facts.");
        CatalogueRules.Validate(input.Facts, Today);
        var code = Country.NormalizeCode(input.DestinationCode);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var row = id.HasValue ? await db.Set<InstitutionRecord>().FindAsync([id.Value], ct) : null;
        if (id.HasValue && row == null) throw new KeyNotFoundException();
        if (!Transition(row?.State, input.State, publisher)) return null;
        CheckRevision(row?.Revision, input.Revision);
        var previous = row?.State;
        var codes = input.Facts.Campuses.Select(c => c.DestinationCode).Append(code).Distinct().ToArray();
        var destinations = await db.Set<DestinationRecord>().Where(d => codes.Contains(d.Code)).ToDictionaryAsync(d => d.Code, ct);
        if (destinations.Count != codes.Length || input.State == "verified" && destinations.Values.Any(d => d.State != "verified"))
            throw new InvalidCountry("Register all destinations before saving. Public institutions require verified destinations.");
        foreach (var campus in input.Facts.Campuses)
        {
            var data = destinations[campus.DestinationCode].Payload;
            if (data == null || !JsonSerializer.Deserialize<DestinationFacts>(data, Json)!.Cities.Any(c => c.Code == campus.CityCode))
                throw new InvalidCountry("Select an existing city for each campus.");
        }
        if (row == null)
        {
            row = new() { Id = Guid.NewGuid() };
            db.Add(row);
        }
        row.DestinationCode = code;
        row.Payload = JsonSerializer.Serialize(input.Facts, Json);
        row.NameSearch = string.Join('\n', input.Facts.Names.Select(n => n.Name.ToLowerInvariant()));
        row.State = input.State;
        row.Revision = input.Revision + 1;
        db.Add(new CatalogueRevision("institution", row.Id.ToString(), row.Revision, actor, clock.GetUtcNow(), previous, row.State));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return View(row);
    }

    private static bool Transition(string? current, string next, bool publisher)
    {
        if (next is not ("draft" or "verified" or "archived")) throw new InvalidCountry("Invalid review state.");
        return publisher || next == "draft" && current is null or "unverified" or "draft";
    }

    private static string Query(string? query) => query is { Length: > 120 }
        ? throw new InvalidCountry("Search must be at most 120 characters.") : query?.Trim().ToLowerInvariant() ?? "";

    private static void CheckRevision(int? actual, int revision)
    {
        if ((actual ?? 0) != revision) throw new CatalogueConflict("The saved version changed. Reload before saving.");
    }

    public static async Task SeedAsync(DirectoryDb db, CancellationToken ct = default)
    {
        using var resource = typeof(CatalogueStore).Assembly.GetManifestResourceStream("Directory.DestinationSeeds.csv")
            ?? throw new InvalidOperationException("Destination seed list is missing.");
        using var csv = new Microsoft.VisualBasic.FileIO.TextFieldParser(resource);
        csv.SetDelimiters(",");
        if (!(csv.ReadFields() ?? []).SequenceEqual(["code", "name", "research_domains", "focus"]))
            throw new InvalidOperationException("Invalid destination seed header.");
        var seeds = new Dictionary<string, string>(StringComparer.Ordinal);
        while (!csv.EndOfData)
        {
            var row = csv.ReadFields();
            if (row is not { Length: 4 } || !CatalogueRules.Short(row[1]) || !seeds.TryAdd(Country.NormalizeCode(row[0]), row[1]))
                throw new InvalidOperationException("Invalid or duplicate destination seed.");
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO directory.destinations ("Code", "Name", "SeedName", "TerritoryCode", "State", "Revision")
            SELECT code, name, name, code, 'unverified', 1 FROM unnest({seeds.Keys.ToArray()}, {seeds.Values.ToArray()}) AS seed(code, name)
            ON CONFLICT ("Code") DO UPDATE SET "SeedName" = EXCLUDED."SeedName"
            WHERE destinations."SeedName" IS NULL AND destinations."State" = 'unverified'
            """, ct);
    }
}

public sealed class CatalogueConflict(string message) : Exception(message);
