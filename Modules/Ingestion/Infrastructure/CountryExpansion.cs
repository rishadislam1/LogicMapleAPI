using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic.FileIO;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed class ExpansionCountries
{
    private sealed record Seed(string Code, string Name, string Focus);
    private static readonly Seed[] Seeds = ReadSeeds();
    private readonly IReadOnlyDictionary<string, string[]> groups;

    public ExpansionCountries(IReadOnlyDictionary<string, string[]> groups)
    {
        if (groups.Any(group => !SourceTerms.Text(group.Key, 60) || group.Key.Any(char.IsControl) ||
            group.Value.Length == 0 || group.Value.Any(code => !Contains(code))))
            throw new InvalidOperationException("Invalid country expansion grouping.");
        this.groups = groups;
    }

    public bool Contains(string code) => Seeds.Any(row => row.Code == code);

    public ExpansionQueue Apply(IReadOnlyDictionary<string, ExpansionCountry> activity) => new(Seeds.Select(seed =>
    {
        var countryGroups = groups.Where(g => g.Value.Contains(seed.Code)).Select(g => g.Key).Order().ToArray();
        return activity.TryGetValue(seed.Code, out var row)
            ? row with { Name = seed.Name, Focus = seed.Focus, Groups = countryGroups }
            : new(seed.Code, seed.Name, seed.Focus, countryGroups, 0, 0, 0, 0, 0, 0, null, null, "no-sources", []);
    }).ToArray(), groups.Keys.Order().ToArray());

    private static Seed[] ReadSeeds()
    {
        using var stream = typeof(ExpansionCountries).Assembly.GetManifestResourceStream("Ingestion.ExpansionCountries.csv")
            ?? throw new InvalidOperationException("Country expansion seed list is missing.");
        using var csv = new TextFieldParser(stream);
        csv.SetDelimiters(",");
        if (!(csv.ReadFields() ?? []).SequenceEqual(["code", "name", "research_domains", "focus"]))
            throw new InvalidOperationException("Invalid country expansion seed header.");
        var rows = new Dictionary<string, Seed>(StringComparer.Ordinal);
        while (!csv.EndOfData)
        {
            var row = csv.ReadFields();
            if (row is not { Length: 4 } || row[0].Length != 2 || !row[0].All(char.IsAsciiLetterUpper) ||
                !rows.TryAdd(row[0], new(row[0], row[1], row[3])))
                throw new InvalidOperationException("Invalid or duplicate country expansion seed.");
        }
        return rows.Values.OrderBy(row => row.Code, StringComparer.Ordinal).ToArray();
    }
}

public sealed class CountryExpansion(IngestionDb db, ReconciliationStore reviews, TimeProvider clock, ExpansionCountries countries)
{
    public async Task<ConnectorScope> VerifyAsync(CountryConnector connector, CancellationToken ct)
    {
        if (connector is null || connector.SchemaVersion != 1 || connector.MappingVersion < 1 ||
            !countries.Contains(connector.Country) || connector.Source == Guid.Empty || connector.RightsRevision < 1 ||
            !SourceTerms.SafeUrl(connector.EvidenceUrl) || string.IsNullOrWhiteSpace(connector.IdColumn) ||
            connector.Format?.ToLowerInvariant() is not ("csv" or "json" or "api" or "html" or "xml" or "pdf"))
            throw new ReconciliationFailure("invalid-connector");
        var culture = SnapshotExtractor.Validate(connector.Extraction(connector.Source, 0));
        GermanyProgrammeEvidence.Validate(connector);
        ItalyEvidence.Validate(connector);
        AustriaEvidence.Validate(connector);
        HungaryEvidence.Validate(connector);
        FranceEvidence.Validate(connector);
        UnitedKingdomEvidence.Validate(connector);
        NetherlandsEvidence.Validate(connector);
        PolandEvidence.Validate(connector);
        FinlandEvidence.Validate(connector);
        SwedenEvidence.Validate(connector);
        CzechiaEvidence.Validate(connector);
        BelgiumEvidence.Validate(connector);
        DenmarkEvidence.Validate(connector);
        NorwayEvidence.Validate(connector);
        MaltaEvidence.Validate(connector);
        LiechtensteinEvidence.Validate(connector);
        LuxembourgEvidence.Validate(connector);
        IcelandEvidence.Validate(connector);
        LithuaniaEvidence.Validate(connector);
        LatviaEvidence.Validate(connector);
        EstoniaEvidence.Validate(connector);
        AndorraEvidence.Validate(connector);
        ArmeniaEvidence.Validate(connector);
        AzerbaijanEvidence.Validate(connector);
        BelarusEvidence.Validate(connector);
        BosniaEvidence.Validate(connector);
        GeorgiaEvidence.Validate(connector);
        KazakhstanEvidence.Validate(connector);
        KosovoEvidence.Validate(connector);
        MoldovaEvidence.Validate(connector);
        MonacoEvidence.Validate(connector);
        MontenegroEvidence.Validate(connector);
        NorthMacedoniaEvidence.Validate(connector);
        RussiaEvidence.Validate(connector);
        SanMarinoEvidence.Validate(connector);
        SerbiaEvidence.Validate(connector);
        TurkiyeEvidence.Validate(connector);
        UkraineEvidence.Validate(connector);
        VaticanEvidence.Validate(connector);
        AlbaniaEvidence.Validate(connector);
        SwitzerlandEvidence.Validate(connector);
        SloveniaEvidence.Validate(connector);
        SlovakiaEvidence.Validate(connector);
        RomaniaEvidence.Validate(connector);
        BulgariaEvidence.Validate(connector);
        CroatiaEvidence.Validate(connector);
        GreeceEvidence.Validate(connector);
        CyprusEvidence.Validate(connector);
        PortugalEvidence.Validate(connector);
        IrelandEvidence.Validate(connector);
        SpainEvidence.Validate(connector);
        if (connector.Fields.Any(field => field.Kind == "fee" &&
            (field.Currency is not { Length: 3 } || !field.Currency.All(char.IsAsciiLetterUpper))))
            throw new ReconciliationFailure("invalid-connector-currency");
        var format = Enum.Parse<FeedFormat>(connector.Format, ignoreCase: true);
        var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == connector.Source, ct);
        if (source == null || source.Destination != connector.Country)
            throw new ReconciliationFailure("connector-source-disabled", 403);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (!source.Verified(today) || source.ApprovedRevision != connector.RightsRevision)
            throw new ReconciliationFailure("connector-source-disabled", 403);
        var terms = await db.Revisions.AsNoTracking().Where(r => r.SourceId == connector.Source && r.Number == connector.RightsRevision)
            .Select(r => r.Terms).SingleAsync(ct);
        try
        {
            var url = new Uri(connector.EvidenceUrl);
            await new AcquisitionGate(db, clock).RequireAsync(new(connector.Source, url, format), url,
                connector.RightsRevision, upload: terms.Method == "manual-import", ct);
        }
        catch (AcquisitionFailure error) { throw new ReconciliationFailure(error.Code, 403); }
        ReconciliationStore.ValidateScope(connector.Extraction(connector.Source, 0), terms, culture);
        return new(source.Destination, source.Id, connector.RightsRevision, source.Version, connector.MappingVersion,
            terms.Attribution, source.ReviewBy, source.CollectionRefusal(terms, today) == null);
    }

    public async Task<ConnectorPreview> PreviewAsync(CountryImport input, CancellationToken ct)
    {
        if (input.Limit is < 1 or > 25) throw new ReconciliationFailure("invalid-preview-limit");
        var scope = await VerifyAsync(input.Connector, ct);
        var extracted = await reviews.PrepareAsync(input.Connector.Extraction(input.Run, input.Page), input.Connector, ct);
        return new(scope, extracted.Batch, extracted.Snapshot.Digest, extracted.Snapshot.At, extracted.Records.Length,
            extracted.Records.Count(record => record.Fields.Any(field => field.Issue != null)), extracted.Records.Take(input.Limit).ToArray());
    }

    public async Task<Staged> StageAsync(CountryImport input, Guid actor, CancellationToken ct)
    {
        await VerifyAsync(input.Connector, ct);
        return await reviews.StageAsync(input.Connector.Extraction(input.Run, input.Page), actor, ct, input.Connector);
    }

    public async Task<ExpansionQueue> QueueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var sourceCounts = await db.Sources.AsNoTracking().GroupBy(s => s.Destination).Select(group => new
        {
            Code = group.Key, Total = group.Count(),
            Approved = group.Count(s => s.Permission == Permission.Granted && s.ApprovedRevision != null && !s.Paused && s.ReviewBy >= today),
            Scheduled = group.Count(s => s.Permission == Permission.Granted && s.ApprovedRevision != null && !s.Paused &&
                s.ReviewBy >= today && s.NextRun != null),
            NextReview = group.Min(s => s.Permission == Permission.Granted && !s.Paused && s.ReviewBy >= today ? s.ReviewBy : null)
        }).ToArrayAsync(ct);
        var captureRows = await (from run in db.Set<AcquisitionRun>().AsNoTracking()
                                 join source in db.Sources.AsNoTracking() on run.SourceId equals source.Id
                                 join page in db.Set<AcquisitionPage>().AsNoTracking() on run.Id equals page.RunId
                                 where page.State == "acquired" || page.State == "unchanged"
                                 group page by source.Destination into captures
                                 select new { Code = captures.Key, Last = captures.Max(page => page.At) }).ToArrayAsync(ct);
        var failedRuns = await (from run in db.Set<AcquisitionRun>().AsNoTracking()
                                join source in db.Sources.AsNoTracking() on run.SourceId equals source.Id
                                where run.State != "complete" && run.State != "pending" && run.State != "retry"
                                group run by source.Destination into failures
                                select new { Code = failures.Key, Count = failures.Count() }).ToDictionaryAsync(row => row.Code, ct);
        var reviewCounts = await (from row in db.Set<ExtractionReview>().AsNoTracking()
                                  join source in db.Sources.AsNoTracking() on new { row.SourceId, Revision = (int?)row.Revision }
                                      equals new { SourceId = source.Id, Revision = source.ApprovedRevision }
                                  where source.Permission == Permission.Granted && !source.Paused && source.ReviewBy >= today
                                  group row by new { row.Destination, row.Category } into g
                                  select new
                                  {
                                      g.Key.Destination, g.Key.Category,
                                      Pending = g.Count(row => row.State == "pending" || row.State == "resolved"),
                                      Reconciled = g.Count(row => row.State == "approved")
                                  }).ToArrayAsync(ct);
        var capturesByCountry = captureRows.ToDictionary(row => row.Code);
        var fieldsByCountry = reviewCounts.ToLookup(row => row.Destination);
        return countries.Apply(sourceCounts.ToDictionary(source => source.Code, source =>
        {
            var categories = fieldsByCountry[source.Code].ToDictionary(item => item.Category);
            var fields = Vocabulary.Categories.Select(category => categories.TryGetValue(category, out var item)
                ? new ExpansionFieldGroup(category, item.Pending, item.Reconciled) : new(category, 0, 0)).ToArray();
            var pending = fields.Sum(field => field.Pending);
            var approved = fields.Sum(field => field.Reconciled);
            var capture = capturesByCountry.GetValueOrDefault(source.Code);
            var state = pending > 0 ? "awaiting-review" : approved > 0 ? "reviewed-evidence" :
                source.Approved > 0 ? "ready-for-import" : "rights-required";
            return new ExpansionCountry(source.Code, "", "", [], source.Total, source.Approved, source.Scheduled,
                pending, approved, failedRuns.GetValueOrDefault(source.Code)?.Count ?? 0, capture?.Last, source.NextReview, state, fields);
        }, StringComparer.Ordinal));
    }
}
