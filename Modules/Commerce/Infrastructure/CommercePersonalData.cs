using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Commerce.Infrastructure;

/// <summary>What this module holds about one member, and how it is removed. Both act on that member only.</summary>
public sealed class CommercePersonalData(CommerceDb db)
{
    public async Task<string> Export(Guid member, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""
            SELECT json_build_object(
                'orders', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Invoice", "Created", "Currency", "Total", "Payload"::json AS receipt FROM commerce.orders WHERE "Buyer" = {member}) t),
                'licences', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Id", "Tool", "Edition", "Seats", "Paid", "Hold" FROM commerce.licences WHERE "Member" = {member}) t),
                'devices', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT a."Name", a."Created", a."Released" FROM commerce.activations a JOIN commerce.licences l ON l."Id" = a."Licence" WHERE l."Member" = {member}) t),
                'downloads', (SELECT coalesce(json_agg(t), '[]') FROM (SELECT "Build", "At" FROM commerce.downloads WHERE "Member" = {member}) t))::text AS "Value"
            """).SingleAsync(ct);

    public async Task Erase(Guid member, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""UPDATE commerce.orders SET "Payload" = jsonb_set(jsonb_set("Payload", ARRAY['Billing','Address'], '"removed"'), ARRAY['Billing','Company'], 'null') WHERE "Buyer" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM commerce.quotes q WHERE q."Buyer" = {member} AND NOT EXISTS (SELECT 1 FROM commerce.orders o WHERE o."Id" = q."Id")""", ct);
        await db.Database.ExecuteSqlAsync($"""DELETE FROM commerce.activation_codes WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE commerce.activations SET "Name" = 'removed', "Released" = coalesce("Released", now()) WHERE "Licence" IN (SELECT "Id" FROM commerce.licences WHERE "Member" = {member})""", ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE commerce.licences SET "Hold" = 'revoked' WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE commerce.rights SET "Active" = false WHERE "Member" = {member}""", ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE commerce.receipt_outbox SET "Sent" = true WHERE "Member" = {member}""", ct);
    }
}
