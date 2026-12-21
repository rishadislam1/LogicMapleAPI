using System.Security.Cryptography;
using LogicMaple.Modules.Ingestion.Application;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed class AcquisitionRunner(IAcquisitionRights gate, IAcquisitionTransport transport,
    IAcquisitionState state, IOfflineRenderer renderer, TimeProvider clock)
{
    private const int MaxPages = 100;
    private const long RawBudget = 24 * 1024 * 1024;

    public async Task<AcquisitionResult> StartAsync(AcquisitionPlan plan, CancellationToken ct, Action<Guid>? started = null)
        => await StartAsync(plan, Guid.NewGuid(), null, ct, started);

    internal async Task<AcquisitionResult> StartAsync(AcquisitionPlan plan, Guid run, int? rightsRevision,
        CancellationToken ct, Action<Guid>? started = null)
    {
        var rights = await gate.RequireAsync(plan, plan.Entry, rightsRevision, false, ct);
        var checkpoint = new Checkpoint(run, plan, rights.Revision, plan.Entry.AbsoluteUri, 0, null, "pending");
        await state.CreateAsync(checkpoint, ct);
        started?.Invoke(checkpoint.Id);
        return await Continue(checkpoint, ct);
    }

    public async Task<AcquisitionResult> ResumeAsync(Guid id, CancellationToken ct)
    {
        var checkpoint = await state.ReadAsync(id, ct) ?? throw new AcquisitionFailure("run-not-found");
        if (checkpoint.Status != "pending" && checkpoint.Status != "retry")
            return new(id, checkpoint.Status, checkpoint.Position, checkpoint.RetryAt);
        if (checkpoint.RetryAt > clock.GetUtcNow())
            return new(id, "retry", checkpoint.Position, checkpoint.RetryAt);
        return await Continue(checkpoint, ct);
    }

    private async Task<AcquisitionResult> Continue(Checkpoint checkpoint, CancellationToken ct)
    {
        while (checkpoint.Next != null)
        {
            ct.ThrowIfCancellationRequested();
            var plan = checkpoint.Plan;
            var requested = new Uri(checkpoint.Next);
            Downloaded? payload = null;
            try
            {
                if (checkpoint.Position >= MaxPages) throw new AcquisitionFailure("page-limit");
                if (await state.SeenAsync(checkpoint.Id, requested.AbsoluteUri, ct)) throw new AcquisitionFailure("pagination-loop");
                var rights = await gate.RequireAsync(plan, requested, checkpoint.RightsRevision, false, ct);
                var previous = await state.PreviousAsync(checkpoint, requested.AbsoluteUri, ct);
                var validator = previous?.Validator;
                if (validator?.ETag == null && validator?.LastModified == null) validator = null;
                payload = await transport.GetAsync(plan, requested, rights, validator, ct);
                await gate.RequireAsync(plan, payload.FinalUrl, checkpoint.RightsRevision, false, ct);
                if (requested != payload.FinalUrl && await state.SeenAsync(checkpoint.Id, payload.FinalUrl.AbsoluteUri, ct))
                    throw new AcquisitionFailure("pagination-loop");
                Snapshot snapshot;
                if (payload.Unchanged && previous != null)
                {
                    snapshot = previous with { Run = checkpoint.Id, Position = checkpoint.Position, State = "unchanged",
                        At = clock.GetUtcNow(), Body = null };
                }
                else
                {
                    if (payload.Unchanged) throw new AcquisitionFailure("unexpected-304");
                    var document = plan.Render ? await renderer.RenderAsync(payload.Content, ct) : payload.Content;
                    var parsed = FeedParser.Parse(plan.Format, document);
                    if (parsed.Items > 100_000) throw new AcquisitionFailure("record-limit");
                    var next = parsed.Next is { } continuation ? Resolve(payload.FinalUrl, continuation)
                        ?? throw new AcquisitionFailure("invalid-next") : null;
                    var candidates = parsed.Candidates.Select(value => Resolve(payload.FinalUrl, value))
                        .OfType<string>().Distinct().ToArray();
                    var digest = Digest(payload.Content);
                    // Fixed per-run retention bound applies across resumes without relying on process memory.
                    var keep = rights.Terms.RetainSnapshots && checkpoint.Position < RawBudget / AcquisitionHttp.MaxBytes;
                    snapshot = new(checkpoint.Id, checkpoint.Position, requested.AbsoluteUri, payload.FinalUrl.AbsoluteUri,
                        digest, payload.Content.Length, parsed.Items, next, candidates, payload.Validator,
                        previous?.Digest == digest ? "unchanged" : "acquired", clock.GetUtcNow(),
                        keep && previous?.Digest != digest ? payload.Content : null);
                }
                await gate.RequireAsync(plan, payload.FinalUrl, checkpoint.RightsRevision, false, ct);
                var nextState = checkpoint with { Next = snapshot.Next, Position = checkpoint.Position + 1,
                    Status = snapshot.Next == null ? "complete" : "pending", RetryAt = null };
                await state.SaveAsync(checkpoint, nextState, snapshot, ct);
                checkpoint = nextState;
            }
            catch (AcquisitionFailure error)
            {
                var retryAt = error.Retryable ? error.RetryAt ?? clock.GetUtcNow().AddSeconds(30) : (DateTimeOffset?)null;
                var next = checkpoint with { Status = error.Retryable ? "retry" : error.Code, RetryAt = retryAt };
                await state.SaveAsync(checkpoint, next, error.Retryable || payload == null ? null
                    : Rejected(checkpoint, payload.Content, requested.AbsoluteUri, payload.FinalUrl.AbsoluteUri), ct);
                return new(checkpoint.Id, error.Code, checkpoint.Position, retryAt);
            }
        }
        return new(checkpoint.Id, "complete", checkpoint.Position);
    }

    public async Task<AcquisitionResult> UploadAsync(AcquisitionPlan plan, Stream input,
        Func<byte[], CancellationToken, Task<bool>> scan, CancellationToken ct)
    {
        var rights = await gate.RequireAsync(plan, plan.Entry, null, true, ct);
        var bytes = await AcquisitionHttp.ReadBounded(input, AcquisitionHttp.MaxBytes, ct);
        var checkpoint = new Checkpoint(Guid.NewGuid(), plan, rights.Revision, null, 0, null, "pending");
        await state.CreateAsync(checkpoint, ct);
        Snapshot snapshot;
        string status;
        try
        {
            bool clean;
            try { clean = await scan(bytes, ct); }
            catch (Exception error) when (!ct.IsCancellationRequested &&
                error is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
            { throw new AcquisitionFailure("scanner-unavailable"); }
            if (!clean) throw new AcquisitionFailure("scan-rejected");
            var parsed = FeedParser.Parse(plan.Format, bytes);
            if (parsed.Next != null || parsed.Items > 100_000) throw new AcquisitionFailure("invalid-upload");
            await gate.RequireAsync(plan, plan.Entry, rights.Revision, true, ct);
            snapshot = new(checkpoint.Id, 0, plan.Entry.AbsoluteUri, plan.Entry.AbsoluteUri, Digest(bytes), bytes.Length,
                parsed.Items, null, [], new(null, null), "acquired", clock.GetUtcNow(), rights.Terms.RetainSnapshots ? bytes : null);
            status = "complete";
        }
        catch (AcquisitionFailure error)
        {
            snapshot = Rejected(checkpoint, bytes, plan.Entry.AbsoluteUri, plan.Entry.AbsoluteUri);
            status = error.Code;
        }
        await state.SaveAsync(checkpoint, checkpoint with { Status = status, Position = status == "complete" ? 1 : 0 }, snapshot, ct);
        return new(checkpoint.Id, status, status == "complete" ? 1 : 0);
    }

    private Snapshot Rejected(Checkpoint cp, byte[] bytes, string requested, string final) =>
        new(cp.Id, cp.Position, requested, final, Digest(bytes), bytes.Length, 0, null, [],
            new(null, null), "quarantined", clock.GetUtcNow());

    private static string? Resolve(Uri current, string href) =>
        Uri.TryCreate(current, href, out var absolute) && Domain.SourceTerms.SafeUrl(absolute.AbsoluteUri) ? absolute.AbsoluteUri : null;

    private static string Digest(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));
}
