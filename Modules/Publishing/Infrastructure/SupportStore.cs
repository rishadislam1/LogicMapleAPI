using LogicMaple.Modules.Publishing.Application;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace LogicMaple.Modules.Publishing.Infrastructure;

internal sealed record MenuRevision(int Version, Guid Actor, string[] Header, string[] Footer);
internal sealed record TicketRow(Guid Id, Guid Owner, int Version, string Status, string Payload, DateTimeOffset Updated, Guid? Licence = null);
internal sealed record TicketAudit(Guid Ticket, int Version, Guid Actor, DateTimeOffset At);

public sealed class SupportStore(PublishingDb db, ISupportCipher cipher, TimeProvider clock)
{
    public async Task<SiteMenu> Menu(CancellationToken ct) =>
        await db.Set<MenuRevision>().OrderByDescending(x => x.Version).Select(x => new SiteMenu(x.Version, x.Header, x.Footer)).FirstOrDefaultAsync(ct) ?? SiteMenu.Default;
    public async Task<SiteMenu> Publish(Guid actor, SiteMenu input, CancellationToken ct)
    {
        input.Validate();
        if ((await Menu(ct)).Version != input.Version) throw new RevisionConflict();
        db.Add(new MenuRevision(input.Version + 1, actor, input.Header, input.Footer));
        await db.SaveChangesAsync(ct);
        return input with { Version = input.Version + 1 };
    }
    SupportTicket Read(TicketRow row) => JsonSerializer.Deserialize<SupportTicket>(cipher.Open(row.Id, row.Payload))!;
    public async Task<SupportTicket[]> List(Guid user, bool staff, int? page, bool? resolved, CancellationToken ct, bool toolsOnly = false)
    {
        if (page is < 0 or > 10000) throw new ArgumentException("Invalid page.");
        var rows = await db.Set<TicketRow>().AsNoTracking().Where(x => staff || x.Owner == user).Where(x => !toolsOnly || x.Licence != null)
            .Where(x => resolved == null || (x.Status == "resolved") == resolved)
            .OrderByDescending(x => x.Updated).ThenBy(x => x.Id).Skip((page ?? 0) * 10).Take(10).ToArrayAsync(ct);
        return rows.Select(Read).ToArray();
    }
    public async Task<SupportTicket> Write(Guid user, bool staff, TicketChange input, CancellationToken ct, string? context = null,
        bool toolsOnly = false)
    {
        input.Validate(staff);
        var now = clock.GetUtcNow();
        var old = input.Id == null ? null : await db.Set<TicketRow>().SingleOrDefaultAsync(x => x.Id == input.Id && (staff || x.Owner == user) && (!toolsOnly || x.Licence != null), ct) ?? throw new KeyNotFoundException();
        if (old != null && (old.Version != input.Version || old.Version >= 100)) throw new RevisionConflict();
        var previous = old == null ? null : Read(old);
        var ticket = new SupportTicket(old?.Id ?? Guid.NewGuid(), input.Version + 1, previous?.Subject ?? input.Subject.Trim(),
            input.Resolve ? "resolved" : staff ? "answered" : "open", [.. previous?.Messages ?? [], new(staff, input.Message.Trim(), now)],
            previous == null ? context : previous.Context);
        var row = new TicketRow(ticket.Id, old?.Owner ?? user, ticket.Version, ticket.Status, cipher.Seal(ticket.Id, JsonSerializer.Serialize(ticket)), now,
            old == null ? (context == null ? null : input.Licence) : old.Licence);
        if (old == null) db.Add(row);
        else db.Entry(old).CurrentValues.SetValues(row);
        db.Add(new TicketAudit(ticket.Id, ticket.Version, user, now));
        await db.SaveChangesAsync(ct);
        return ticket;
    }
}
