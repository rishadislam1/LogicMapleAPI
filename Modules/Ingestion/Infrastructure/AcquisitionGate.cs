using LogicMaple.Modules.Ingestion.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed class AcquisitionGate(IngestionDb db, TimeProvider clock) : IAcquisitionRights
{
    public async Task<AcquisitionRights> RequireAsync(AcquisitionPlan plan, Uri url, int? revision, bool upload, CancellationToken ct)
    {
        if (!url.IsAbsoluteUri || !Domain.SourceTerms.SafeUrl(url.AbsoluteUri)) throw new AcquisitionFailure("blocked-url");
        var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == plan.SourceId, ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (source == null) throw new AcquisitionFailure("unknown-permission");
        if (plan.Scheduled && source.NextRun == null) throw new AcquisitionFailure("schedule-disabled");
        if (!source.Verified(today)) throw new AcquisitionFailure(source.State(today) is "pending" or "rejected"
            ? "unknown-permission" : source.State(today));
        var number = source.ApprovedRevision!.Value;
        if (revision != null && revision != number) throw new AcquisitionFailure("rights-changed");
        var terms = (await db.Revisions.AsNoTracking().SingleAsync(r => r.SourceId == source.Id && r.Number == number, ct)).Terms;
        if (!terms.Allows(url.AbsoluteUri)) throw new AcquisitionFailure("url-not-allowed");
        var allowedFormat = terms.Method switch
        {
            "api" => plan.Format is FeedFormat.Api or FeedFormat.Json,
            "bulk-file" => plan.Format is FeedFormat.Json or FeedFormat.Csv or FeedFormat.Xml or FeedFormat.Spreadsheet or FeedFormat.Pdf,
            "permitted-page" => plan.Format is FeedFormat.Html or FeedFormat.Sitemap or FeedFormat.Xml or FeedFormat.Pdf,
            "manual-import" => upload && plan.Format is not (FeedFormat.Api or FeedFormat.Sitemap),
            _ => false
        };
        if (!allowedFormat || (terms.Method == "manual-import") != upload) throw new AcquisitionFailure("method-not-approved");
        if (plan.Render && (!terms.AllowBrowser || plan.Format != FeedFormat.Html || upload))
            throw new AcquisitionFailure("renderer-not-approved");
        return new(number, terms);
    }
}
