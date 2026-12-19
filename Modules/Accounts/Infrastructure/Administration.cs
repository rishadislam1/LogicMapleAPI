using System.Security.Claims;
using System.Text;
using LogicMaple.Modules.Accounts.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Accounts.Infrastructure;

public sealed class Administration(AccountsDb db, UserManager<Member> users, RoleManager<IdentityRole<Guid>> roles, TimeProvider clock)
{
    private DateTimeOffset Now => clock.GetUtcNow();
    private static Guid Actor(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private IQueryable<Guid> Members(string role) =>
        from link in db.UserRoles
        join r in db.Roles on link.RoleId equals r.Id
        where r.Name == role
        select link.UserId;

    public async Task<AdminRow[]> Inbox(ClaimsPrincipal user, CancellationToken ct)
    {
        var id = Actor(user);
        return await db.Invitations.Where(i => i.MemberId == id && i.Expires > Now)
            .Select(i => new AdminRow(i.Id, i.Role, "pending")).ToArrayAsync(ct);
    }

    public async Task<Workspace?> Read(ClaimsPrincipal user, string section, int page, string? query, CancellationToken ct)
    {
        var sections = AdminPolicy.Sections(user);
        if (!sections.Contains(section) || page is < 0 or > 100000 || query?.Length > 100) return null;
        var now = Now;
        var sessions = db.Sessions.Where(s => s.Expires > now);
        var invites = db.Invitations.Where(i => i.Expires > now);
        var options = await db.Options.ToDictionaryAsync(o => o.Key, o => o.Value, ct);
        var skip = page * 25;
        var search = query?.Trim().ToUpperInvariant() ?? "";
        var rows = new List<AdminRow>();
        if (section is "users" or "staff" or "roles" or "invitations")
        {
            var members = db.Users.Where(m => m.EmailConfirmed && m.NormalizedEmail!.Contains(search));
            if (section == "staff")
                members = members.Where(m => db.UserRoles.Any(l => l.UserId == m.Id &&
                    db.Roles.Any(r => r.Id == l.RoleId && Access.Staff.Contains(r.Name!))));
            if (section == "invitations")
                rows = await (from i in invites
                              join m in members on i.MemberId equals m.Id
                              orderby i.Expires, i.Id
                              select new AdminRow(i.Id, m.Email!, i.Role)).Skip(skip).Take(26).ToListAsync(ct);
            else
            {
                var list = await members.OrderBy(m => m.NormalizedEmail).Skip(skip).Take(26).ToArrayAsync(ct);
                var ids = list.Select(m => m.Id).ToArray();
                var assigned = await (from l in db.UserRoles
                                      join r in db.Roles on l.RoleId equals r.Id
                                      where ids.Contains(l.UserId)
                                      select new { l.UserId, r.Name }).ToListAsync(ct);
                rows = list.Select(m => new AdminRow(m.Id, m.Email!,
                    string.Join(", ", assigned.Where(r => r.UserId == m.Id).Select(r => r.Name)))).ToList();
            }
        }
        if (section == "sessions")
        {
            var list = await (from s in sessions
                              join m in db.Users on s.MemberId equals m.Id
                              where m.NormalizedEmail!.Contains(search)
                              orderby s.Started descending, s.Id
                              select new { s.Id, m.Email, s.Started }).Skip(skip).Take(26).ToListAsync(ct);
            rows = list.Select(s => new AdminRow(s.Id, s.Email!, s.Started.ToString("u"))).ToList();
        }
        if (section is "history" or "audit")
        {
            var events = db.Changes.Where(c => c.Action.ToUpper().Contains(search));
            if (section == "history") events = events.Where(c => c.Action == "login" || c.Action == "logout" || c.Action == "terminate");
            var list = await events.OrderByDescending(c => c.At).ThenBy(c => c.Id).Skip(skip).Take(26).ToListAsync(ct);
            rows = list.Select(c => new AdminRow(c.Id, $"{c.At:u} · {c.Action}",
                $"{c.Actor} → {c.Target} · {c.Before} → {c.After}")).ToList();
        }
        if (section == "permissions")
            foreach (var role in Access.Staff)
            {
                var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, role), new Claim("amr", "mfa")], "matrix");
                rows.Add(new(Guid.Empty, role, string.Join(", ", AdminPolicy.Sections(new(identity)))));
            }
        return new(sections, Access.Staff, await db.Users.CountAsync(m => m.EmailConfirmed, ct),
            await sessions.CountAsync(ct), await invites.CountAsync(ct), sections.Contains("settings") || options.GetValueOrDefault("banner") == "on"
                ? options.GetValueOrDefault("notice", "") : "",
            options.GetValueOrDefault("banner") == "on", rows.Take(25).ToArray(), rows.Count > 25);
    }

    public async Task<int> Write(ClaimsPrincipal user, AdminChange input, CancellationToken ct)
    {
        var actor = Actor(user);
        var accepting = input.Action == "accept";
        var required = input.Action switch
        {
            "grant" or "remove" => "roles",
            "invite" or "cancel" => "invitations",
            "terminate" => "sessions",
            "notice" => "settings",
            "banner" => "flags",
            _ => ""
        };
        if (!accepting && !AdminPolicy.Sections(user).Contains(required)) return 403;
        if (!user.HasClaim("amr", "mfa")) return 403;
        if (input.Value is null || input.Value.Length > 160) return 400;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Serialize changes and recheck privilege after waiting for a concurrent demotion.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(701007)", ct);
        if (!accepting && !await Members("owner").ContainsAsync(actor, ct) &&
            (required is "roles" or "invitations" || !await Members("administrator").ContainsAsync(actor, ct))) return 403;
        var target = input.Id;
        string before = "none", after = "none";
        AccountEvent? outgoing = null;
        AccountEvent Event(Guid member, string kind, string detail, Guid? session = null) =>
            new() { Id = Guid.NewGuid(), MemberId = member, Kind = kind, Detail = detail, SessionId = session, At = Now };
        var value = input.Value.Trim();
        if (input.Action is "notice" or "banner")
        {
            if (input.Action == "banner" && value is not ("on" or "off")) return 400;
            target = Guid.Empty;
            var option = await db.Options.FindAsync([input.Action], ct);
            if (option == null) db.Options.Add(new() { Key = input.Action, Value = value });
            else { before = option.Value; option.Value = value; }
            after = value;
        }
        else if (input.Action == "terminate")
        {
            var session = await db.Sessions.FindAsync([target], ct);
            if (session == null) return 404;
            target = session.MemberId;
            before = "active";
            after = "revoked";
            db.Sessions.Remove(session);
            outgoing = Event(session.MemberId, "session-ended", "", session.Id);
        }
        else
        {
            if (accepting || input.Action == "cancel")
            {
                var invite = await db.Invitations.SingleOrDefaultAsync(i => i.Id == target, ct);
                if (invite == null || invite.Expires <= Now) return 404;
                if (accepting && (invite.MemberId != actor || !await Members("owner").ContainsAsync(invite.Issuer, ct))) return 403;
                if (!accepting) db.Invitations.Remove(invite);
                target = invite.MemberId;
                value = invite.Role;
                before = "pending " + value;
            }
            if (!Access.Staff.Contains(value)) return 400;
            var member = await db.Users.SingleOrDefaultAsync(m => m.Id == target && m.EmailConfirmed, ct);
            if (member == null) return 404;
            if (input.Action == "invite")
            {
                if (await users.IsInRoleAsync(member, value)) return 409;
                if (await db.Invitations.AnyAsync(i => i.MemberId == target && i.Role == value && i.Expires > Now, ct)) return 409;
                await db.Invitations.Where(i => i.MemberId == target && i.Role == value).ExecuteDeleteAsync(ct);
                db.Invitations.Add(new(Guid.NewGuid(), target, actor, value, Now.AddDays(7)));
                after = "pending " + value;
                outgoing = Event(target, "invited", value);
            }
            else if (input.Action != "cancel")
            {
                if (input.Action == "remove")
                {
                    if (value == "owner" && await Members("owner").CountAsync(ct) <= 1) return 409;
                    if (!(await users.RemoveFromRoleAsync(member, value)).Succeeded) return 409;
                    before = value;
                    if (value == "owner") await db.Invitations.Where(i => i.Issuer == target).ExecuteDeleteAsync(ct);
                }
                else
                {
                    if (!member.TwoFactorEnabled) return 409;
                    if (!await roles.RoleExistsAsync(value) && !(await roles.CreateAsync(new(value))).Succeeded) return 409;
                    if (!(await users.AddToRoleAsync(member, value)).Succeeded) return 409;
                    after = value;
                }
                await db.Invitations.Where(i => i.MemberId == target && i.Role == value).ExecuteDeleteAsync(ct);
                await db.Sessions.Where(s => s.MemberId == target).ExecuteDeleteAsync(ct);
                outgoing = Event(target, "role-changed", value);
            }
        }
        if (input.Action == "notice")
        {
            before = before == "none" ? "unset" : $"{before.Length} characters";
            after = $"{after.Length} characters";
        }
        db.Changes.Add(new(Guid.NewGuid(), actor, target, input.Action, before, after, Now));
        if (outgoing != null) db.Events.Add(outgoing);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return 204;
    }

    public static byte[] Csv(AdminRow[] rows)
    {
        static string Cell(string text)
        {
            var safe = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            if (safe.TrimStart() is [ '=' or '+' or '-' or '@', .. ]) safe = "'" + safe;
            return "\"" + safe.Replace("\"", "\"\"") + "\"";
        }
        return Encoding.UTF8.GetBytes("Item,Detail\r\n" +
            string.Join("\r\n", rows.Select(row => Cell(row.Label) + "," + Cell(row.Detail))));
    }
}
