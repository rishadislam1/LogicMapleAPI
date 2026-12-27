using System.Text.Json;
using System.Globalization;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

internal sealed class ExtractionReview
{
    public Guid Id { get; init; }
    public Guid SourceId { get; init; }
    public int Revision { get; init; }
    public Guid RunId { get; init; }
    public int Position { get; init; }
    public string Batch { get; init; } = "";
    public int Ordinal { get; init; }
    public string Destination { get; init; } = "";
    public Guid? Institution { get; init; }
    public string Kind { get; init; } = "";
    public string Category { get; init; } = "";
    public int Cycle { get; init; }
    public string Digest { get; init; } = "";
    public string Url { get; init; } = "";
    public string Captured { get; init; } = "{}";
    public Guid? Target { get; set; }
    public string State { get; set; } = "pending";
    public int Version { get; set; } = 1;
}

internal sealed class ReconciledSubject
{
    public Guid Id { get; init; }
    public string Destination { get; init; } = "";
    public Guid? Institution { get; init; }
    public string Kind { get; init; } = "";
    public string Name { get; init; } = "";
    public string Campus { get; init; } = "";
    public string CampusKey { get; init; } = "";
    public string[] Aliases { get; set; } = [];
    public string Values { get; set; } = "[]";
    public int Version { get; set; }
    public bool Active { get; set; }
}

internal sealed class ReconciledIdentity
{
    public Guid SourceId { get; init; }
    public string Kind { get; init; } = "";
    public string ExternalId { get; init; } = "";
    public Guid SubjectId { get; set; }
    public bool Withdrawn { get; set; }
}

internal sealed record ExtractionEvent(Guid ReviewId, int Version, string Action, Guid Actor, DateTimeOffset At,
    string Note, string? Previous, int? TargetVersion);
internal sealed record ReconciledValue(string Category, int Cycle, string Field, string Value, bool Override, Guid Review);
internal sealed record ReconciledBefore(bool Active, string[] Aliases, string Values, Guid? BoundTo, bool Withdrawn, string ReviewState);
internal sealed record ReviewCapture(ExtractedSubject Subject, DateTimeOffset CapturedAt, int? MappingVersion = null,
    string? ConnectorAttribution = null, bool StableIdentityOnly = false);
internal sealed record PreparedExtraction(AcquisitionRun Run, AcquisitionPage Page, Snapshot Snapshot, Source Source,
    SourceTerms Terms, string Batch, ExtractedSubject[] Records, Guid[] Existing);

public sealed class ReconciliationStore(IngestionDb db, SnapshotExtractor extractor, TimeProvider clock)
{
    private const int PageSize = 20;
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private static string Write<T>(T value) => JsonSerializer.Serialize(value, Json);
    private static T Read<T>(string value) => JsonSerializer.Deserialize<T>(value, Json)!;
    private static ReviewCapture Capture(ExtractionReview row) => Read<ReviewCapture>(row.Captured);

    internal static void Configure(ModelBuilder model)
    {
        var review = model.Entity<ExtractionReview>();
        review.ToTable("ExtractionReviews");
        review.HasKey(r => r.Id);
        review.HasIndex(r => new { r.Batch, r.Ordinal }).IsUnique();
        review.HasIndex(r => new { r.State, r.Id });
        review.HasIndex(r => r.Target);
        review.HasOne<AcquisitionPage>().WithMany().HasForeignKey(r => new { r.RunId, r.Position }).OnDelete(DeleteBehavior.Restrict);
        review.HasOne<SourceRevision>().WithMany().HasForeignKey(r => new { r.SourceId, Number = r.Revision }).OnDelete(DeleteBehavior.Restrict);
        review.Property(r => r.Captured).HasColumnType("jsonb");
        review.Property(r => r.Version).IsConcurrencyToken();
        review.Property(r => r.Digest).HasMaxLength(64);
        review.Property(r => r.Batch).HasMaxLength(64);
        var subject = model.Entity<ReconciledSubject>();
        subject.ToTable("ReconciledSubjects");
        subject.HasKey(s => s.Id);
        subject.HasIndex(s => new { s.Destination, s.Institution, s.Kind, s.CampusKey });
        subject.Property(s => s.Values).HasColumnType("jsonb");
        subject.Property(s => s.Version).IsConcurrencyToken();
        review.HasOne<ReconciledSubject>().WithMany().HasForeignKey(r => r.Target).OnDelete(DeleteBehavior.Restrict);
        var identity = model.Entity<ReconciledIdentity>();
        identity.ToTable("ReconciledIdentities");
        identity.HasKey(i => new { i.SourceId, i.Kind, i.ExternalId });
        identity.HasOne<ReconciledSubject>().WithMany().HasForeignKey(i => i.SubjectId).OnDelete(DeleteBehavior.Restrict);
        identity.HasOne<Source>().WithMany().HasForeignKey(i => i.SourceId).OnDelete(DeleteBehavior.Restrict);
        var audit = model.Entity<ExtractionEvent>();
        audit.ToTable("ExtractionEvents");
        audit.HasKey(e => new { e.ReviewId, e.Version });
        audit.HasOne<ExtractionReview>().WithMany().HasForeignKey(e => e.ReviewId).OnDelete(DeleteBehavior.Restrict);
        audit.Property(e => e.Previous).HasColumnType("jsonb");
        audit.Property(e => e.Note).HasMaxLength(500);
    }

    internal async Task<PreparedExtraction> PrepareAsync(ExtractRequest input, CountryConnector? connector, CancellationToken ct,
        bool reuseExisting = false)
    {
        var culture = SnapshotExtractor.Validate(input);
        var run = await db.Set<AcquisitionRun>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == input.Run, ct)
            ?? throw new ReconciliationFailure("snapshot-not-found", 404);
        var page = await db.Set<AcquisitionPage>().AsNoTracking().SingleOrDefaultAsync(p => p.RunId == input.Run && p.Position == input.Page, ct)
            ?? throw new ReconciliationFailure("snapshot-not-found", 404);
        var snapshot = Read<Snapshot>(page.Payload);
        var (source, terms) = await Rights(run.SourceId, run.RightsRevision, page.FinalUrl, ct);
        if (connector != null && (run.SourceId != connector.Source || source.Destination != connector.Country ||
            run.RightsRevision != connector.RightsRevision || page.FinalUrl != connector.EvidenceUrl ||
            !string.Equals(run.Format.ToString(), connector.Format, StringComparison.OrdinalIgnoreCase)))
            throw new ReconciliationFailure("connector-snapshot-mismatch", 409);
        ValidateScope(input, terms, culture);

        var body = page.Body;
        if (body == null && page.State == "unchanged")
            body = await (from retained in db.Set<AcquisitionPage>().AsNoTracking()
                          join previousRun in db.Set<AcquisitionRun>().AsNoTracking() on retained.RunId equals previousRun.Id
                          where previousRun.SourceId == run.SourceId && previousRun.RightsRevision == run.RightsRevision &&
                              previousRun.Format == run.Format && previousRun.Render == run.Render &&
                              retained.Requested == page.Requested && retained.FinalUrl == page.FinalUrl &&
                              retained.Body != null && retained.State == "acquired" && retained.At <= page.At
                          orderby retained.At descending
                          select retained.Body).FirstOrDefaultAsync(ct);
        if (body == null || page.State is not ("acquired" or "unchanged") || SnapshotExtractor.Hash(body) != snapshot.Digest)
            throw new ReconciliationFailure("snapshot-unavailable", 409);

        var germanScope = GermanyProgrammeEvidence.Applies(connector);
        var italianScope = ItalyEvidence.Applies(connector);
        var profileIdentity = Write(new
        {
            run.SourceId, run.RightsRevision, run.Format, snapshot.Digest,
            Profile = input with { Run = Guid.Empty, Page = 0, Fields = input.Fields.OrderBy(f => f.Field, StringComparer.Ordinal).ToArray() }
        });
        var austrianScope = AustriaEvidence.Applies(connector);
        var hungarianScope = HungaryEvidence.Applies(connector);
        var frenchScope = FranceEvidence.Applies(connector);
        var britishScope = UnitedKingdomEvidence.Applies(connector);
        var dutchScope = NetherlandsEvidence.Applies(connector);
        var polishScope = PolandEvidence.Applies(connector);
        var finnishScope = FinlandEvidence.Applies(connector);
        var swedishScope = SwedenEvidence.Applies(connector);
        var czechScope = CzechiaEvidence.Applies(connector);
        var belgianScope = BelgiumEvidence.Applies(connector);
        var danishScope = DenmarkEvidence.Applies(connector);
        var norwegianScope = NorwayEvidence.Applies(connector);
        var malteseScope = MaltaEvidence.Applies(connector);
        var liechtensteinScope = LiechtensteinEvidence.Applies(connector);
        var luxembourgScope = LuxembourgEvidence.Applies(connector);
        var icelandicScope = IcelandEvidence.Applies(connector);
        var lithuanianScope = LithuaniaEvidence.Applies(connector);
        var latvianScope = LatviaEvidence.Applies(connector);
        var estonianScope = EstoniaEvidence.Applies(connector);
        var cyprusScope = CyprusEvidence.Applies(connector);
        var greekScope = GreeceEvidence.Applies(connector);
        var slovenianScope = SloveniaEvidence.Applies(connector);
        var slovakScope = SlovakiaEvidence.Applies(connector);
        var romanianScope = RomaniaEvidence.Applies(connector);
        var bulgarianScope = BulgariaEvidence.Applies(connector);
        var croatianScope = CroatiaEvidence.Applies(connector);
        var swissScope = SwitzerlandEvidence.Applies(connector);
        var albanianScope = AlbaniaEvidence.Applies(connector);
        var andorranScope = AndorraEvidence.Applies(connector);
        var armenianScope = ArmeniaEvidence.Applies(connector);
        var azerbaijaniScope = AzerbaijanEvidence.Applies(connector);
        var belarusianScope = BelarusEvidence.Applies(connector);
        var bosnianScope = BosniaEvidence.Applies(connector);
        var georgianScope = GeorgiaEvidence.Applies(connector);
        var kazakhScope = KazakhstanEvidence.Applies(connector);
        var kosovoScope = KosovoEvidence.Applies(connector);
        var moldovanScope = MoldovaEvidence.Applies(connector);
        var monegasqueScope = MonacoEvidence.Applies(connector);
        var montenegrinScope = MontenegroEvidence.Applies(connector);
        var macedonianScope = NorthMacedoniaEvidence.Applies(connector);
        var russianScope = RussiaEvidence.Applies(connector);
        var sammarineseScope = SanMarinoEvidence.Applies(connector);
        var serbianScope = SerbiaEvidence.Applies(connector);
        var turkishScope = TurkiyeEvidence.Applies(connector);
        var ukrainianScope = UkraineEvidence.Applies(connector);
        var vaticanScope = VaticanEvidence.Applies(connector);
        var portugueseScope = PortugalEvidence.Applies(connector);
        var irishScope = IrelandEvidence.Applies(connector);
        var spanishScope = SpainEvidence.Applies(connector);
        var prefix = malteseScope ? "mt-v1:" : liechtensteinScope ? "li-v1:" : luxembourgScope ? "lu-v1:" : icelandicScope ? "is-v1:" : lithuanianScope ? "lt-v1:" : latvianScope ? "lv-v1:" : estonianScope ? "ee-v1:" : spanishScope ? "es-v1:" : irishScope ? "ie-v1:" : belgianScope ? "be-v1:" : czechScope ? "cz-v1:" : albanianScope ? "al-v1:" : vaticanScope ? "va-v1:" : ukrainianScope ? "ua-v1:" : turkishScope ? "tr-v1:" : serbianScope ? "rs-v1:" : sammarineseScope ? "sm-v1:" : russianScope ? "ru-v1:" : macedonianScope ? "mk-v1:" : montenegrinScope ? "me-v1:" : monegasqueScope ? "mc-v1:" : moldovanScope ? "md-v1:" : kosovoScope ? "xk-v1:" : kazakhScope ? "kz-v1:" : georgianScope ? "ge-v1:" : bosnianScope ? "ba-v1:" : belarusianScope ? "by-v1:" : azerbaijaniScope ? "az-v1:" : armenianScope ? "am-v1:" : andorranScope ? "ad-v1:" : bulgarianScope ? "bg-v1:" : romanianScope ? "ro-v1:" : slovakScope ? "sk-v1:" : slovenianScope ? "si-v1:" : croatianScope ? "hr-v1:" : greekScope ? "gr-v1:" : cyprusScope ? "cy-v1:" : swissScope ? "ch-v1:" : portugueseScope ? "pt-v1:" : norwegianScope ? "no-v1:" : danishScope ? "dk-v1:" : swedishScope ? "se-v1:" : finnishScope ? "fi-v1:" : polishScope ? "pl-v1:" : dutchScope ? "nl-v1:" :
            britishScope ? "gb-v1:" : frenchScope ? "fr-v1:" :
            hungarianScope ? "hu-v1:" : austrianScope ? "at-v1:" :
            italianScope ? "it-v1:" : germanScope ? "de-v1:" : "";
        var batch = SnapshotExtractor.Hash(System.Text.Encoding.UTF8.GetBytes(prefix + profileIdentity));
        var existing = reuseExisting ? await Replay(batch, ct) : [];
        if (existing.Length > 0) return new(run, page, snapshot, source, terms, batch, [], existing);
        var records = await extractor.ExtractAsync(input, run.Format, body, snapshot.Digest, ct);
        if (germanScope) records = records.Select(record => GermanyProgrammeEvidence.Normalize(record, input)).ToArray();
        if (italianScope) records = records.Select(record => ItalyEvidence.Normalize(record, input)).ToArray();
        if (austrianScope) records = records.Select(record => AustriaEvidence.Normalize(record, input)).ToArray();
        if (hungarianScope) records = records.Select(record => HungaryEvidence.Normalize(record, input)).ToArray();
        if (frenchScope) records = records.Select(record => FranceEvidence.Normalize(record, input)).ToArray();
        if (britishScope) records = records.Select(record => UnitedKingdomEvidence.Normalize(record, input)).ToArray();
        if (dutchScope) records = records.Select(record => NetherlandsEvidence.Normalize(record, input)).ToArray();
        if (polishScope) records = records.Select(record => PolandEvidence.Normalize(record, input)).ToArray();
        if (finnishScope) records = records.Select(record => FinlandEvidence.Normalize(record, input)).ToArray();
        if (czechScope) records = records.Select(record => CzechiaEvidence.Normalize(record, input)).ToArray();
        if (belgianScope) records = records.Select(record => BelgiumEvidence.Normalize(record, input)).ToArray();
        if (swedishScope) records = records.Select(record => SwedenEvidence.Normalize(record, input)).ToArray();
        if (danishScope) records = records.Select(record => DenmarkEvidence.Normalize(record, input)).ToArray();
        if (norwegianScope) records = records.Select(record => NorwayEvidence.Normalize(record, input)).ToArray();
        if (malteseScope) records = records.Select(record => MaltaEvidence.Normalize(record, input)).ToArray();
        if (liechtensteinScope) records = records.Select(record => LiechtensteinEvidence.Normalize(record, input)).ToArray();
        if (luxembourgScope) records = records.Select(record => LuxembourgEvidence.Normalize(record, input)).ToArray();
        if (icelandicScope) records = records.Select(record => IcelandEvidence.Normalize(record, input)).ToArray();
        if (lithuanianScope) records = records.Select(record => LithuaniaEvidence.Normalize(record, input)).ToArray();
        if (latvianScope) records = records.Select(record => LatviaEvidence.Normalize(record, input)).ToArray();
        if (estonianScope) records = records.Select(record => EstoniaEvidence.Normalize(record, input)).ToArray();
        if (cyprusScope) records = records.Select(record => CyprusEvidence.Normalize(record, input)).ToArray();
        if (greekScope) records = records.Select(record => GreeceEvidence.Normalize(record, input)).ToArray();
        if (slovenianScope) records = records.Select(record => SloveniaEvidence.Normalize(record, input)).ToArray();
        if (slovakScope) records = records.Select(record => SlovakiaEvidence.Normalize(record, input)).ToArray();
        if (romanianScope) records = records.Select(record => RomaniaEvidence.Normalize(record, input)).ToArray();
        if (bulgarianScope) records = records.Select(record => BulgariaEvidence.Normalize(record, input)).ToArray();
        if (croatianScope) records = records.Select(record => CroatiaEvidence.Normalize(record, input)).ToArray();
        if (andorranScope) records = records.Select(record => AndorraEvidence.Normalize(record, input)).ToArray();
        if (armenianScope) records = records.Select(record => ArmeniaEvidence.Normalize(record, input)).ToArray();
        if (azerbaijaniScope) records = records.Select(record => AzerbaijanEvidence.Normalize(record, input)).ToArray();
        if (belarusianScope) records = records.Select(record => BelarusEvidence.Normalize(record, input)).ToArray();
        if (bosnianScope) records = records.Select(record => BosniaEvidence.Normalize(record, input)).ToArray();
        if (georgianScope) records = records.Select(record => GeorgiaEvidence.Normalize(record, input)).ToArray();
        if (kazakhScope) records = records.Select(record => KazakhstanEvidence.Normalize(record, input)).ToArray();
        if (kosovoScope) records = records.Select(record => KosovoEvidence.Normalize(record, input)).ToArray();
        if (moldovanScope) records = records.Select(record => MoldovaEvidence.Normalize(record, input)).ToArray();
        if (monegasqueScope) records = records.Select(record => MonacoEvidence.Normalize(record, input)).ToArray();
        if (montenegrinScope) records = records.Select(record => MontenegroEvidence.Normalize(record, input)).ToArray();
        if (macedonianScope) records = records.Select(record => NorthMacedoniaEvidence.Normalize(record, input)).ToArray();
        if (russianScope) records = records.Select(record => RussiaEvidence.Normalize(record, input)).ToArray();
        if (sammarineseScope) records = records.Select(record => SanMarinoEvidence.Normalize(record, input)).ToArray();
        if (serbianScope) records = records.Select(record => SerbiaEvidence.Normalize(record, input)).ToArray();
        if (turkishScope) records = records.Select(record => TurkiyeEvidence.Normalize(record, input)).ToArray();
        if (ukrainianScope) records = records.Select(record => UkraineEvidence.Normalize(record, input)).ToArray();
        if (vaticanScope) records = records.Select(record => VaticanEvidence.Normalize(record, input)).ToArray();
        if (albanianScope) records = records.Select(record => AlbaniaEvidence.Normalize(record, input)).ToArray();
        if (swissScope) records = records.Select(record => SwitzerlandEvidence.Normalize(record, input)).ToArray();
        if (portugueseScope) records = records.Select(record => PortugalEvidence.Normalize(record, input)).ToArray();
        if (irishScope) records = records.Select(record => IrelandEvidence.Normalize(record, input)).ToArray();
        if (spanishScope) records = records.Select(record => SpainEvidence.Normalize(record, input)).ToArray();
        if (records.Where(r => r.ExternalId != null).GroupBy(r => r.ExternalId).Any(g => g.Count() > 1))
            throw new ReconciliationFailure("duplicate-stable-id");
        if (connector != null && records.Any(record => record.ExternalId == null))
            throw new ReconciliationFailure("connector-stable-id-required", 409);
        return new(run, page, snapshot, source, terms, batch, records, []);
    }

    public async Task<Staged> StageAsync(ExtractRequest input, Guid actor, CancellationToken ct, CountryConnector? connector = null)
    {
        var (run, page, snapshot, source, terms, batch, records, existing) = await PrepareAsync(input, connector, ct,
            reuseExisting: connector == null);
        if (existing.Length > 0) return new(existing, true);
        await using var transaction = await BeginWrite(ct);
        await LockSource(run.SourceId, ct);
        await Rights(run.SourceId, run.RightsRevision, page.FinalUrl, ct);
        var previous = await Replay(batch, ct);
        if (previous.Length > 0) return new(previous, true);
        var rows = records.Select((record, ordinal) => new ExtractionReview
        {
            Id = Guid.NewGuid(), SourceId = source.Id, Revision = run.RightsRevision, RunId = run.Id, Position = page.Position,
            Batch = batch, Ordinal = ordinal, Destination = source.Destination, Institution = source.InstitutionId,
            Kind = input.SubjectKind, Category = input.Category, Cycle = input.Cycle, Digest = snapshot.Digest,
            Url = page.FinalUrl, Captured = Write(new ReviewCapture(record, snapshot.At, connector?.MappingVersion,
                connector == null ? null : terms.Attribution, GermanyProgrammeEvidence.Applies(connector) ||
                ItalyEvidence.Applies(connector) || AustriaEvidence.Applies(connector) ||
                HungaryEvidence.Applies(connector) || FranceEvidence.Applies(connector) ||
                UnitedKingdomEvidence.Applies(connector) || NetherlandsEvidence.Applies(connector) ||
                CzechiaEvidence.Applies(connector) || BelgiumEvidence.Applies(connector) || EstoniaEvidence.Applies(connector) || LatviaEvidence.Applies(connector) || LithuaniaEvidence.Applies(connector) || IcelandEvidence.Applies(connector) || MaltaEvidence.Applies(connector) || LiechtensteinEvidence.Applies(connector) || LuxembourgEvidence.Applies(connector) || IrelandEvidence.Applies(connector) || SpainEvidence.Applies(connector) ||
                PolandEvidence.Applies(connector) || FinlandEvidence.Applies(connector) || SwedenEvidence.Applies(connector) ||
                AndorraEvidence.Applies(connector) || ArmeniaEvidence.Applies(connector) || AzerbaijanEvidence.Applies(connector) || BelarusEvidence.Applies(connector) || BosniaEvidence.Applies(connector) || GeorgiaEvidence.Applies(connector) || KazakhstanEvidence.Applies(connector) || KosovoEvidence.Applies(connector) || MoldovaEvidence.Applies(connector) || MonacoEvidence.Applies(connector) || MontenegroEvidence.Applies(connector) || NorthMacedoniaEvidence.Applies(connector) || RussiaEvidence.Applies(connector) || SanMarinoEvidence.Applies(connector) || SerbiaEvidence.Applies(connector) || TurkiyeEvidence.Applies(connector) || UkraineEvidence.Applies(connector) || VaticanEvidence.Applies(connector) || AlbaniaEvidence.Applies(connector) || PortugalEvidence.Applies(connector) || CyprusEvidence.Applies(connector) || GreeceEvidence.Applies(connector) || SloveniaEvidence.Applies(connector) || SlovakiaEvidence.Applies(connector) || RomaniaEvidence.Applies(connector) || BulgariaEvidence.Applies(connector) || CroatiaEvidence.Applies(connector) || SwitzerlandEvidence.Applies(connector) || DenmarkEvidence.Applies(connector) || NorwayEvidence.Applies(connector)))
        }).ToArray();
        db.AddRange(rows);
        db.AddRange(rows.Select(row => new ExtractionEvent(row.Id, 1, "stage", actor, clock.GetUtcNow(), "", null, null)));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(rows.Select(r => r.Id).ToArray(), false);
    }

    private static IEnumerable<string> IdentityFields(ExtractRequest request)
    {
        yield return "name";
        if (request.IdColumn != null) yield return "stable-id";
        if (request.CampusColumn != null) yield return "campus";
        if (request.StatusColumn != null) yield return "status";
    }

    internal static void ValidateScope(ExtractRequest input, SourceTerms terms, CultureInfo culture)
    {
        if (!terms.RetainSnapshots || !terms.Categories.Contains(input.Category) || !terms.Cycles.Contains(input.Cycle) ||
            !terms.Languages.Contains(culture.TwoLetterISOLanguageName) ||
            !input.Fields.Select(f => f.Field).Concat(IdentityFields(input)).All(terms.Fields.Contains) ||
            input.Method == "schema" && !terms.AllowAiExtraction)
            throw new ReconciliationFailure("extraction-not-permitted", 403);
    }

    private Task<Guid[]> Replay(string batch, CancellationToken ct) => db.Set<ExtractionReview>().AsNoTracking()
        .Where(r => r.Batch == batch).OrderBy(r => r.Ordinal).Select(r => r.Id).ToArrayAsync(ct);

    public async Task<ReviewPage> ListAsync(int page, bool canApprove, bool canStage, CancellationToken ct, string? country = null)
    {
        if (page is < 0 or > 10_000 || country != null && (country.Length != 2 || !country.All(char.IsAsciiLetterUpper)))
            throw new ReconciliationFailure("invalid-review-filter");
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var sources = db.Sources.AsNoTracking();
        var rows = await (from r in db.Set<ExtractionReview>().AsNoTracking()
                          join s in sources on r.SourceId equals s.Id
                          where s.ApprovedRevision == r.Revision && s.Permission == Permission.Granted && !s.Paused && s.ReviewBy >= today &&
                              (country == null || r.Destination == country)
                          orderby r.State, r.Id
                          select r).Skip(page * PageSize).Take(PageSize + 1).ToArrayAsync(ct);
        return new(rows.Take(PageSize).Select(r => Row(r, Capture(r).Subject)).ToArray(), rows.Length > PageSize, canApprove, canStage);
    }

    public async Task<ReviewDetail> DetailAsync(Guid id, bool canApprove, CancellationToken ct)
    {
        var row = await Find(id, ct);
        await Rights(row.SourceId, row.Revision, row.Url, ct);
        var capture = Capture(row);
        var matches = await Matches(row, capture.Subject, ct);
        var target = await Target(row.Target, ct);
        var audit = await db.Set<ExtractionEvent>().Where(e => e.ReviewId == id).OrderByDescending(e => e.Version)
            .Select(e => new ReviewEvent(e.Action, e.Actor, e.At, e.Note)).ToArrayAsync(ct);
        return new(Row(row, capture.Subject), capture.Subject.Fields, matches, Current(row, target), audit,
            row.Url, row.Digest, canApprove, target?.Version, capture.Subject.Withdrawn, capture.CapturedAt, capture.Subject.Identity,
            capture.MappingVersion, capture.ConnectorAttribution);
    }

    public async Task DecideAsync(Guid id, ReviewDecision decision, Guid actor, CancellationToken ct)
    {
        if (decision.Note is not { Length: > 0 and <= 500 } || !NormalizeEvidence.Printable(decision.Note))
            throw new ReconciliationFailure("decision-note-required");
        await using var transaction = await BeginWrite(ct);
        var row = await Find(id, ct);
        if (row.Version != decision.Version) throw new ReconciliationFailure("review-changed", 409);
        await LockSource(row.SourceId, ct);
        if (decision.Action is "approve" or "override" &&
            await DataQualityStore.IsHeldAsync(db, row.SourceId, row.Category, row.Cycle, ct))
            throw new ReconciliationFailure("quality-hold", 409);
        if (decision.Action != "rollback") await Rights(row.SourceId, row.Revision, row.Url, ct);
        if (decision.Action is "approve" or "override" &&
            await db.Set<ExtractionEvent>().AnyAsync(e => e.ReviewId == row.Id && e.Version == 1 && e.Actor == actor, ct))
            throw new ReconciliationFailure("independent-reviewer-required", 403);
        var record = Capture(row);
        var capture = record.Subject;
        var existing = await Identity(row, capture, ct);
        var target = await Target(row.Target, ct);
        ReconciledBefore? previous = null;
        int? targetVersion = null;

        if (decision.Action is "merge" or "split")
        {
            if (row.State is not ("pending" or "resolved") || capture.Withdrawn && decision.Action == "split")
                throw new ReconciliationFailure("identity-decision-unavailable", 409);
            if (decision.Action == "merge")
            {
                var matches = await Matches(row, capture, ct);
                if (!matches.Any(m => m.Id == decision.Target) || capture.Withdrawn && existing?.SubjectId != decision.Target)
                    throw new ReconciliationFailure("target-out-of-scope", 409);
                row.Target = decision.Target;
            }
            else row.Target = null;
            row.State = "resolved";
        }
        else if (decision.Action is "approve" or "override")
        {
            var approve = decision.Action == "approve";
            if (approve ? row.State != "resolved" : row.State is not ("resolved" or "approved"))
                throw new ReconciliationFailure("review-decision-unavailable", 409);
            var establishes = row.State == "resolved";
            if (establishes && row.Target != null && !(await Matches(row, capture, ct)).Any(m => m.Id == row.Target))
                throw new ReconciliationFailure("target-out-of-scope", 409);
            if (target != null && target.Version != decision.TargetVersion)
                throw new ReconciliationFailure("target-changed", 409);
            if (target == null)
            {
                if (!establishes || capture.Withdrawn) throw new ReconciliationFailure("target-required", 409);
                target = new()
                {
                    Id = Guid.NewGuid(), Destination = row.Destination, Institution = row.Institution, Kind = row.Kind,
                    Name = capture.Name, Campus = capture.Campus, CampusKey = NormalizeEvidence.Key(capture.Campus)
                };
                db.Add(target);
                row.Target = target.Id;
            }
            if (capture.Withdrawn && (!approve || existing?.SubjectId != target.Id))
                throw new ReconciliationFailure("withdrawal-target-required", 409);
            previous = Before(row, target, existing);
            if (establishes)
            {
                if (!capture.Withdrawn)
                {
                    if (approve) ApproveValues(row, capture, target, decision.AcceptConflicts, record.StableIdentityOnly);
                    target.Active = true;
                    if (!record.StableIdentityOnly)
                        target.Aliases = target.Aliases.Append(NormalizeEvidence.Key(capture.Name)).Distinct().ToArray();
                }
                if (capture.ExternalId != null)
                {
                    if (existing == null)
                    {
                        existing = new() { SourceId = row.SourceId, Kind = row.Kind, ExternalId = capture.ExternalId };
                        db.Add(existing);
                    }
                    existing.SubjectId = target.Id;
                    existing.Withdrawn = capture.Withdrawn;
                }
                row.State = "approved";
            }
            if (!approve)
            {
                if (record.StableIdentityOnly && row.Destination == "ES")
                    throw new ReconciliationFailure("es-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "BE")
                    throw new ReconciliationFailure("be-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "CZ")
                    throw new ReconciliationFailure("cz-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "PT")
                    throw new ReconciliationFailure("pt-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "CY")
                    throw new ReconciliationFailure("cy-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "GR")
                    throw new ReconciliationFailure("gr-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "SI")
                    throw new ReconciliationFailure("si-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "SK")
                    throw new ReconciliationFailure("sk-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "RO")
                    throw new ReconciliationFailure("ro-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "BG")
                    throw new ReconciliationFailure("bg-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "HR")
                    throw new ReconciliationFailure("hr-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "CH")
                    throw new ReconciliationFailure("ch-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "EE")
                    throw new ReconciliationFailure("ee-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "LV")
                    throw new ReconciliationFailure("lv-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "LT")
                    throw new ReconciliationFailure("lt-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "IS")
                    throw new ReconciliationFailure("is-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "MT")
                    throw new ReconciliationFailure("mt-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "LI")
                    throw new ReconciliationFailure("li-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "LU")
                    throw new ReconciliationFailure("lu-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "SE")
                    throw new ReconciliationFailure("se-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "FI")
                    throw new ReconciliationFailure("fi-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "PL")
                    throw new ReconciliationFailure("pl-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "NL")
                    throw new ReconciliationFailure("nl-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "GB")
                    throw new ReconciliationFailure("gb-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "FR")
                    throw new ReconciliationFailure("fr-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "HU")
                    throw new ReconciliationFailure("hu-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "AT")
                    throw new ReconciliationFailure("at-correct-source-required", 409);
                if (record.StableIdentityOnly && row.Destination == "IT")
                    throw new ReconciliationFailure("it-correct-source-required", 409);
                if (record.StableIdentityOnly && GermanyProgrammeEvidence.ControlledField(decision.Field))
                    throw new ReconciliationFailure("de-correct-source-required", 409);
                OverrideValue(row, capture, target, decision);
            }
            targetVersion = ++target.Version;
        }
        else if (decision.Action == "rollback")
        {
            var last = await db.Set<ExtractionEvent>().SingleOrDefaultAsync(e => e.ReviewId == row.Id && e.Version == row.Version, ct);
            if (row.State != "approved" || target == null || last?.Previous == null ||
                last.TargetVersion != target.Version || decision.TargetVersion != target.Version ||
                capture.ExternalId != null && existing?.SubjectId != target.Id)
                throw new ReconciliationFailure("rollback-stale", 409);
            var restore = Read<ReconciledBefore>(last.Previous);
            target.Active = restore.Active;
            target.Aliases = restore.Aliases;
            target.Values = restore.Values;
            if (existing != null)
            {
                if (restore.BoundTo == null) db.Remove(existing);
                else
                {
                    existing.SubjectId = restore.BoundTo.Value;
                    existing.Withdrawn = restore.Withdrawn;
                }
            }
            targetVersion = ++target.Version;
            row.State = restore.ReviewState == "approved" ? "approved" : "rolled-back";
        }
        else throw new ReconciliationFailure("invalid-review-action");

        db.Add(new ExtractionEvent(row.Id, ++row.Version, decision.Action, actor, clock.GetUtcNow(),
            decision.Note.Trim(), previous == null ? null : Write(previous), targetVersion));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static void ApproveValues(ExtractionReview row, ExtractedSubject subject, ReconciledSubject target, bool acceptConflicts,
        bool stableIdentityOnly)
    {
        var values = Read<ReconciledValue[]>(target.Values).ToList();
        if (stableIdentityOnly && row.Destination is "BG" or "RO" or "SK" or "SI" or "HR" or "GR" or "CY" or "MT" or "LI" or "LU" or "IS" or "LT" or "LV" or "EE" or "CH" or "IT" or "PT" or "AT" or "HU" or "FR" or "GB" or "NL" or "PL" or "FI" or "SE" or "CZ" or "BE" or "ES")
        {
            foreach (var missing in subject.Fields.Where(f => f.Value == null &&
                (f.Field is "opens" or "cutoff" || row.Destination == "BG" && f.Field is "accreditation-url" or "accreditation-track-id" or "latin-alias" or "fee-exception" or "tuition" or "fee-period" || row.Destination == "RO" && f.Field is "prep-proof" or "prep-url" or "award-amount" or "award-coverage" or "award-conditions" or "fee-exception" or "tuition" or "fee-period" || row.Destination == "SK" && f.Field is "award-amount" or "award-coverage" or "award-conditions" or "fee-exception" or "tuition" or "fee-period" || row.Destination == "SI" && f.Field is "recognition-url" or "round-url" or "recognition-authority" or "fee-exception" or "tuition" or "fee-period" || row.Destination == "HR" && f.Field is "award-url" or "language-url" or "award-title" or "fee-exception" or "tuition" or "fee-period" || row.Destination == "GR" && f.Field is "call-url" or "language-url" or "call-reference" or "fee-exception" or "tuition" or "fee-period" || row.Destination == "CY" && f.Field is "recognition-authority" or "recognition-url" or "recognition-campus-id" or "fee-exception" or "tuition" or "fee-period" || row.Destination == "MT" && f.Field is "provider-valid-until" or "award-evidence-url" or "fee-exception" or "tuition" or "fee-period" ||
                 row.Destination == "LI" && f.Field is "provider-valid-until" or "provider-evidence-url" or "recognition-authority" or "recognition-url" or "fee-exception" or "tuition" or "fee-period" ||
                 row.Destination == "LU" && f.Field is "recognition-authority" or "recognition-url" or "fee-exception" or "tuition" or "fee-period" ||
                 row.Destination == "IS" && f.Field is "recognition-authority" or "recognition-url" or "fee-exception" or "tuition" or "fee-period" or "registration-fee" or "registration-fee-period" ||
                 row.Destination == "LT" && f.Field is "recognition-authority" or "recognition-url" or "fee-exception" or "tuition" or "fee-period" ||
                 row.Destination == "LV" && f.Field is "recognition-authority" or "recognition-url" or "fee-exception" or "tuition" or "fee-period" ||
                 row.Destination == "EE" && f.Field is "recognition-authority" or "recognition-url" or "fee-exception" or "tuition" or "fee-period" ||
                 row.Destination == "CH" && f.Field is "recognition-authority" or "recognition-url" or "fee-exception" or "tuition" or "fee-period" ||
                 row.Destination == "PT" && f.Field is "recognition-authority" or "recognition-url" or "fee-exception" or "tuition" or "fee-period" ||
                 row.Destination == "NL" && f.Field == "capacity" ||
                 row.Destination == "ES" && f.Field is "recognition-authority" or "recognition-url" or "fee-exception" or "tuition" or "fee-period" or "award-amount" ||
                 row.Destination == "BE" && f.Field is "recognition-authority" or "recognition-url" or "fee-exception" ||
                 row.Destination == "CZ" && f.Field is "recognition-route" or "recognition-authority" or "recognition-url" or "fee-exception" ||
                 row.Destination == "SE" && f.Field is "fee-deadline" or "exemption-deadline" ||
                 row.Destination is "NL" or "PL" or "FI" or "SE" or "CZ" or "BE" && f.Field is "tuition" or "fee-period")))
            {
                var previous = values.Find(v => v.Category == row.Category && v.Cycle == row.Cycle && v.Field == missing.Field);
                if (previous == null) continue;
                if (previous.Override || !acceptConflicts) throw new ReconciliationFailure("review-conflict", 409);
                values.Remove(previous);
            }
        }
        if (stableIdentityOnly && row.Destination == "DE" && row.Category == "admissions" &&
            subject.Fields.Any(field => field.Field == "application-route" && field.Value is "direct" or "uni-assist"))
        {
            var obsoleteVpd = values.Find(v => v.Category == row.Category && v.Cycle == row.Cycle && v.Field == "vpd-url");
            if (obsoleteVpd != null)
            {
                if (obsoleteVpd.Override) throw new ReconciliationFailure("de-protected-portal-conflict", 409);
                if (!acceptConflicts) throw new ReconciliationFailure("review-conflict", 409);
                values.Remove(obsoleteVpd);
            }
        }
        foreach (var proposal in subject.Fields.Where(f => f.Value != null))
        {
            var old = values.Find(v => v.Category == row.Category && v.Cycle == row.Cycle && v.Field == proposal.Field);
            if (old?.Override == true || old?.Value == proposal.Value) continue;
            if (old != null && !acceptConflicts) throw new ReconciliationFailure("review-conflict", 409);
            if (old != null) values.Remove(old);
            values.Add(new(row.Category, row.Cycle, proposal.Field, proposal.Value!, false, row.Id));
        }
        if (subject.Fields.All(f => f.Value == null)) throw new ReconciliationFailure("no-usable-evidence", 409);
        target.Values = Write(values);
    }

    private static void OverrideValue(ExtractionReview row, ExtractedSubject subject, ReconciledSubject target, ReviewDecision decision)
    {
        if (decision.Field == null || !subject.Fields.Any(f => f.Field == decision.Field) ||
            !NormalizeEvidence.Printable(decision.Value) || NormalizeEvidence.IsInstruction(decision.Value!))
            throw new ReconciliationFailure("invalid-override");
        var values = Read<ReconciledValue[]>(target.Values).ToList();
        var old = values.Find(v => v.Category == row.Category && v.Cycle == row.Cycle && v.Field == decision.Field);
        if (old?.Override == true && !decision.ReplaceOverride) throw new ReconciliationFailure("override-confirmation-required", 409);
        if (old != null) values.Remove(old);
        values.Add(new(row.Category, row.Cycle, decision.Field, decision.Value!.Trim(), true, row.Id));
        target.Values = Write(values);
    }

    private async Task<MatchOption[]> Matches(ExtractionReview row, ExtractedSubject subject, CancellationToken ct)
    {
        var identity = await Identity(row, subject, ct);
        var stable = identity == null ? null : await Target(identity.SubjectId, ct);
        if (subject.Withdrawn) return stable == null ? [] : [new(stable.Id, stable.Name, stable.Campus, "stable-id")];
        var alias = NormalizeEvidence.Key(subject.Name);
        var campus = NormalizeEvidence.Key(subject.Campus);
        if (stable != null) return [new(stable.Id, stable.Name, stable.Campus, "stable-id")];
        if (campus.Length == 0 || Capture(row).StableIdentityOnly) return [];
        return await db.Set<ReconciledSubject>().Where(t => t.Active && t.Destination == row.Destination &&
                t.Institution == row.Institution && t.Kind == row.Kind && t.CampusKey == campus && t.Aliases.Contains(alias))
            .OrderBy(t => t.Id).Take(20).Select(t => new MatchOption(t.Id, t.Name, t.Campus, "scoped-alias")).ToArrayAsync(ct);
    }

    private async Task<(Source Source, SourceTerms Terms)> Rights(Guid sourceId, int number, string url, CancellationToken ct)
    {
        var source = await db.Sources.AsNoTracking().SingleAsync(s => s.Id == sourceId, ct);
        var revision = await db.Revisions.AsNoTracking().SingleAsync(r => r.SourceId == sourceId && r.Number == number, ct);
        if (source.ApprovedRevision != number || !source.Verified(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)) ||
            !revision.Terms.RetainSnapshots || !revision.Terms.Allows(url))
            throw new ReconciliationFailure("extraction-rights-changed", 403);
        return (source, revision.Terms);
    }

    private Task<ReconciledIdentity?> Identity(ExtractionReview row, ExtractedSubject subject, CancellationToken ct) =>
        subject.ExternalId == null ? Task.FromResult<ReconciledIdentity?>(null) :
        db.Set<ReconciledIdentity>().SingleOrDefaultAsync(i =>
            i.SourceId == row.SourceId && i.Kind == row.Kind && i.ExternalId == subject.ExternalId, ct);

    private async Task<ExtractionReview> Find(Guid id, CancellationToken ct) =>
        await db.Set<ExtractionReview>().SingleOrDefaultAsync(r => r.Id == id, ct)
        ?? throw new ReconciliationFailure("review-not-found", 404);

    private Task<ReconciledSubject?> Target(Guid? id, CancellationToken ct) =>
        id == null ? Task.FromResult<ReconciledSubject?>(null) :
        db.Set<ReconciledSubject>().SingleOrDefaultAsync(t => t.Id == id, ct);

    private static ReviewRow Row(ExtractionReview row, ExtractedSubject subject) => new(row.Id, row.Destination,
        subject.Name, subject.Campus, row.Cycle, row.Category, row.State, row.Revision, row.Version, row.Target);

    private static CurrentField[] Current(ExtractionReview row, ReconciledSubject? target) => target == null ? [] :
        Read<ReconciledValue[]>(target.Values).Where(v => v.Category == row.Category && v.Cycle == row.Cycle)
            .Select(v => new CurrentField(v.Field, v.Value, v.Override)).ToArray();

    private static ReconciledBefore Before(ExtractionReview row, ReconciledSubject target, ReconciledIdentity? identity) =>
        new(target.Active, target.Aliases, target.Values, identity?.SubjectId, identity?.Withdrawn ?? false, row.State);

    private Task LockSource(Guid id, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM ingestion.\"Sources\" WHERE \"Id\" = {id} FOR UPDATE", ct);

    private async Task<IDbContextTransaction> BeginWrite(CancellationToken ct)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({140014}::bigint)", ct);
            return tx;
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }
}
