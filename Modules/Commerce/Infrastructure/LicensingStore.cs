using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LogicMaple.Modules.Commerce.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Commerce.Infrastructure;

internal sealed record OfferRow(Guid Id, Guid Tool, string Title, int Seats, decimal PriceBdt, Guid[] Courses,
    bool Active, int Revision);
internal sealed record LicenceRow(Guid Id, Guid Order, Guid Line, Guid Tool, int Edition, Guid Member, int Seats,
    bool Paid, string Hold);
internal sealed record ActivationRow(Guid Id, Guid Licence, Guid Device, string Name, string TokenHash,
    DateTimeOffset Created, DateTimeOffset? Released);
internal sealed record CodeRow(string Hash, Guid Licence, Guid Member, DateTimeOffset Expires, bool Used);
internal sealed record LicenceAudit(Guid Id, Guid Licence, Guid? Actor, string Action, string Detail, DateTimeOffset Created);

public sealed record SellableTool(Guid Id, string Slug, string Title, int Revision, decimal PriceBdt);
public sealed record OfferView(LicenceOffer Offer, string Tool, string ToolTitle, int Edition, decimal ToolPrice);
public sealed record DeviceView(Guid Id, string Name, DateTimeOffset Activated);
public sealed record AuditView(string Action, string Detail, DateTimeOffset Created);
public sealed record LicenceView(Guid Id, Guid Order, Guid Member, Guid Tool, string Title, int Seats, bool Active,
    string State, DeviceView[] Devices, AuditView[] History);
public sealed record ActivationCode(string Code, DateTimeOffset Expires);
public sealed record DeviceActivation(string Code, string Tool, Guid Device, string Name);
public sealed record DeviceProof(string Tool, Guid Device, string Token);
public sealed record DeviceGrant(string? Token, string Tool, int Seats);
public sealed class SeatsExhausted : Exception;
public sealed class LicenceDenied : Exception;

public sealed class LicensingStore(CommerceDb db, TimeProvider clock)
{
    static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    void Audit(Guid licence, Guid? actor, string action, string detail = "") =>
        db.Add(new LicenceAudit(Guid.NewGuid(), licence, actor, action, detail, clock.GetUtcNow()));

    /// <summary>Tools whose newest released revision is still published.</summary>
    public async Task<Dictionary<Guid, SellableTool>> Sellable(CancellationToken ct)
    {
        var released = db.Set<ToolRow>().AsNoTracking().Where(x => x.State == "published" || x.State == "archived");
        return await released.Where(x => !released.Any(y => y.Id == x.Id && y.Revision > x.Revision) && x.State == "published")
            .Select(x => new SellableTool(x.Id, x.Slug, x.Title, x.Revision, x.PriceBdt)).ToDictionaryAsync(x => x.Id, ct);
    }

    static LicenceOffer Offer(OfferRow x) => new(x.Id, x.Tool, x.Title, x.Seats, x.PriceBdt, x.Courses, x.Active, x.Revision);

    public async Task<OfferView[]> Offers(bool all, CancellationToken ct)
    {
        var tools = await Sellable(ct);
        var rows = await db.Set<OfferRow>().AsNoTracking().Where(x => all || x.Active)
            .OrderBy(x => x.Title).ThenBy(x => x.Id).Take(500).ToListAsync(ct);
        return rows.Where(x => all || tools.ContainsKey(x.Tool)).Select(x =>
        {
            tools.TryGetValue(x.Tool, out var tool);
            return new OfferView(Offer(x), tool?.Slug ?? "", tool?.Title ?? "", tool?.Revision ?? 0, tool?.PriceBdt ?? 0);
        }).ToArray();
    }

    public async Task<LicenceOffer> Save(LicenceOffer input, CancellationToken ct)
    {
        input.Validate();
        if (!(await Sellable(ct)).ContainsKey(input.Tool)) throw new ArgumentException("Publish the tool first.");
        var id = input.Id == Guid.Empty ? Guid.NewGuid() : input.Id;
        var current = await db.Set<OfferRow>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if ((current?.Revision ?? 0) != input.Revision) throw new Application.CheckoutConflict();
        var next = new OfferRow(id, input.Tool, input.Title.Trim(), input.Seats, input.PriceBdt, input.Courses,
            input.Active, input.Revision + 1);
        if (current == null) db.Add(next);
        else db.Update(next);
        await db.SaveChangesAsync(ct);
        return Offer(next);
    }

    public async Task<HashSet<ProductRef>> Owned(Guid member, CancellationToken ct) =>
        (await db.Set<LicenceRow>().Where(x => x.Member == member && x.Paid && x.Hold != LicencePolicy.Revoked)
            .Select(x => x.Tool).ToArrayAsync(ct)).Select(x => new ProductRef(RetailKind.ToolLicence, x)).ToHashSet();

    async Task<LicenceView[]> Views(IQueryable<LicenceRow> query, bool history, CancellationToken ct)
    {
        var rows = await query.AsNoTracking().OrderBy(x => x.Id).Take(50).ToListAsync(ct);
        var ids = rows.Select(x => x.Id).ToArray();
        var tools = rows.Select(x => x.Tool).ToArray();
        var names = await db.Set<ToolRow>().AsNoTracking().Where(x => tools.Contains(x.Id))
            .Select(x => new { x.Id, x.Revision, x.Title }).ToListAsync(ct);
        var devices = await db.Set<ActivationRow>().AsNoTracking()
            .Where(x => ids.Contains(x.Licence) && x.Released == null).OrderBy(x => x.Created).ToListAsync(ct);
        var audit = history
            ? await db.Set<LicenceAudit>().AsNoTracking().Where(x => ids.Contains(x.Licence)).OrderBy(x => x.Created).ToListAsync(ct)
            : [];
        return rows.Select(x => new LicenceView(x.Id, x.Order, x.Member, x.Tool,
            names.Where(n => n.Id == x.Tool).MaxBy(n => n.Revision)?.Title ?? "", x.Seats,
            LicencePolicy.Usable(x.Paid, x.Hold), x.Hold != LicencePolicy.Open ? x.Hold : x.Paid ? "active" : "payment-withdrawn",
            devices.Where(d => d.Licence == x.Id).Select(d => new DeviceView(d.Id, d.Name, d.Created)).ToArray(),
            audit.Where(a => a.Licence == x.Id).Select(a => new AuditView(a.Action, a.Detail, a.Created)).ToArray())).ToArray();
    }

    public Task<LicenceView[]> Mine(Guid member, CancellationToken ct) =>
        Views(db.Set<LicenceRow>().Where(x => x.Member == member), false, ct);

    public Task<LicenceView[]> Inspect(Guid? query, CancellationToken ct) =>
        Views(query is Guid id ? db.Set<LicenceRow>().Where(x => x.Id == id || x.Order == id || x.Member == id)
            : db.Set<LicenceRow>(), true, ct);

    async Task<LicenceRow> Locked(Guid id, CancellationToken ct) =>
        (await db.Set<LicenceRow>().FromSqlInterpolated($"SELECT * FROM commerce.licences WHERE \"Id\" = {id} FOR UPDATE")
            .AsNoTracking().ToListAsync(ct)).SingleOrDefault() ?? throw new KeyNotFoundException();

    public async Task<ActivationCode> Code(Guid member, Guid licence, CancellationToken ct)
    {
        var row = await db.Set<LicenceRow>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == licence && x.Member == member, ct)
            ?? throw new KeyNotFoundException();
        if (!LicencePolicy.Usable(row.Paid, row.Hold)) throw new LicenceDenied();
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        var expires = clock.GetUtcNow().AddMinutes(10);
        db.Add(new CodeRow(Hash(code), row.Id, member, expires, false));
        Audit(row.Id, member, "code");
        await db.SaveChangesAsync(ct);
        return new(code, expires);
    }

    async Task<SellableTool> Released(LicenceRow licence, string slug, CancellationToken ct)
    {
        // An archived tool stays usable for its buyers, so match any revision of the licensed product.
        var tool = await db.Set<ToolRow>().AsNoTracking().Where(x => x.Id == licence.Tool && x.Slug == slug)
            .Select(x => new SellableTool(x.Id, x.Slug, x.Title, x.Revision, x.PriceBdt)).FirstOrDefaultAsync(ct);
        return tool ?? throw new LicenceDenied();
    }

    public async Task<DeviceGrant> Activate(DeviceActivation input, CancellationToken ct)
    {
        if (input.Device == Guid.Empty || input.Code is not { Length: 16 } || input.Tool is not { Length: <= 80 } ||
            string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 80 || Regex.IsMatch(input.Name, @"\p{C}"))
            throw new ArgumentException("Check the code and device name.");
        var hash = Hash(input.Code.ToUpperInvariant());
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var found = await db.Set<CodeRow>().AsNoTracking().SingleOrDefaultAsync(x => x.Hash == hash, ct) ?? throw new LicenceDenied();
        // The row lock serialises every seat decision for this licence, including use of the code.
        var licence = await Locked(found.Licence, ct);
        var code = await db.Set<CodeRow>().AsNoTracking().SingleAsync(x => x.Hash == hash, ct);
        var now = clock.GetUtcNow();
        if (code.Used || code.Expires <= now || code.Member != licence.Member || !LicencePolicy.Usable(licence.Paid, licence.Hold))
            throw new LicenceDenied();
        await Released(licence, input.Tool, ct);
        var live = await db.Set<ActivationRow>().AsNoTracking().Where(x => x.Licence == licence.Id && x.Released == null).ToListAsync(ct);
        var same = live.SingleOrDefault(x => x.Device == input.Device);
        if (same == null && live.Count >= licence.Seats) throw new SeatsExhausted();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        if (same != null) db.Update(same with { TokenHash = Hash(token), Name = input.Name });
        else db.Add(new ActivationRow(Guid.NewGuid(), licence.Id, input.Device, input.Name, Hash(token), now, null));
        db.Update(code with { Used = true });
        Audit(licence.Id, licence.Member, "activate", input.Name);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(token, input.Tool, licence.Seats);
    }

    async Task<(ActivationRow, LicenceRow)> Device(DeviceProof input, CancellationToken ct)
    {
        if (input.Token is not { Length: 64 } || input.Tool is not { Length: <= 80 }) throw new LicenceDenied();
        var hash = Hash(input.Token);
        var activation = await db.Set<ActivationRow>().AsNoTracking().SingleOrDefaultAsync(x => x.TokenHash == hash &&
            x.Device == input.Device && x.Released == null, ct) ?? throw new LicenceDenied();
        var licence = await db.Set<LicenceRow>().AsNoTracking().SingleAsync(x => x.Id == activation.Licence, ct);
        await Released(licence, input.Tool, ct);
        return (activation, licence);
    }

    public async Task<DeviceGrant> Check(DeviceProof input, CancellationToken ct)
    {
        var (_, licence) = await Device(input, ct);
        if (!LicencePolicy.Usable(licence.Paid, licence.Hold)) throw new LicenceDenied();
        return new(null, input.Tool, licence.Seats);
    }

    public async Task Deactivate(DeviceProof input, CancellationToken ct)
    {
        var (activation, licence) = await Device(input, ct);
        await Release(licence.Member, activation.Id, ct);
    }

    public async Task Release(Guid member, Guid activation, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var found = await db.Set<ActivationRow>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == activation, ct)
            ?? throw new KeyNotFoundException();
        var licence = await Locked(found.Licence, ct);
        if (licence.Member != member) throw new KeyNotFoundException();
        var row = await db.Set<ActivationRow>().AsNoTracking().SingleAsync(x => x.Id == activation, ct);
        if (row.Released != null) return;
        var now = clock.GetUtcNow();
        var since = now.AddDays(-30);
        var recent = await db.Set<LicenceAudit>().CountAsync(x => x.Licence == licence.Id && x.Action == "deactivate" && x.Created > since, ct);
        if (!LicencePolicy.ReleaseAllowed(recent, licence.Seats)) throw new SeatsExhausted();
        db.Update(row with { Released = now });
        Audit(licence.Id, member, "deactivate", row.Name);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Staff suspension, restoration, revocation, seat recovery and account transfer, each with a reason.</summary>
    public async Task<LicenceView> Manage(Guid actor, Guid licence, string action, string reason, Guid? recipient, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 300 || reason.Contains('\0'))
            throw new ArgumentException("Give a reason of up to 300 characters.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await Locked(licence, ct);
        var next = row with { Hold = LicencePolicy.Hold(row.Hold, action) };
        if (action == "transfer")
        {
            if (recipient is not Guid member || member == row.Member) throw new ArgumentException("Choose another account.");
            next = next with { Member = member };
        }
        if (action is "transfer" or "recover" or "revoke")
        {
            var now = clock.GetUtcNow();
            await db.Set<ActivationRow>().Where(x => x.Licence == licence && x.Released == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Released, now), ct);
        }
        db.Update(next);
        Audit(licence, actor, action, reason);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await Views(db.Set<LicenceRow>().Where(x => x.Id == licence), true, ct)).Single();
    }
}
