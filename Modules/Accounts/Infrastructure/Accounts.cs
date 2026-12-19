using LogicMaple.Modules.Accounts.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace LogicMaple.Modules.Accounts.Infrastructure;

public sealed class AccountService(AccountsDb db, UserManager<Member> users, RoleManager<IdentityRole<Guid>> roles,
    IAccountMail mail, TimeProvider clock) : IScopedAccess
{
    private DateTimeOffset Now => clock.GetUtcNow();
    public Task<bool> AllowsAsync(ClaimsPrincipal principal, Scope scope, string role, CancellationToken token) =>
        Access.HasRole(principal, role) && Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        && (scope.Kind == ScopeKind.Product ? role == "product-manager" : role is "client" or "project-manager" or "developer")
        ? db.Grants.AnyAsync(g => g.MemberId == id && g.ResourceId == scope.Id && g.Kind == scope.Kind && g.Role == role, token)
        : Task.FromResult(false);

    private async Task Assign(Member member, string role)
    {
        if (!await roles.RoleExistsAsync(role))
            Check(await roles.CreateAsync(new(role)));
        Check(await users.AddToRoleAsync(member, role));
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded) throw new InvalidOperationException("Account update failed");
    }

    public async Task Bootstrap(string email)
    {
        var member = await users.FindByEmailAsync(email);
        if (member is not { EmailConfirmed: true, TwoFactorEnabled: true } || await db.AuditTrail.AnyAsync(a => a.Action == "bootstrap-owner"))
            throw new InvalidOperationException("Requires verified MFA account and unused bootstrap");
        await using var tx = await db.Database.BeginTransactionAsync();
        db.AuditTrail.Add(new(Guid.NewGuid(), member.Id, "bootstrap-owner", Now));
        await Assign(member, "owner");
        await Sessions(member).ExecuteDeleteAsync();
        await tx.CommitAsync();
    }

    public IQueryable<Session> Sessions(Member member) => db.Sessions.Where(s => s.MemberId == member.Id);
    public async Task<string> Register(Registration input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Email) || input.Email.Length > 254 || input.Password is not { Length: >= 12 and <= 256 }) return "invalid";
        var m = new Member { Email = input.Email.Trim(), UserName = input.Email.Trim() };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var result = await users.CreateAsync(m, input.Password);
        if (!result.Succeeded) return result.Errors.Any(e => e.Code.StartsWith("Duplicate")) ? "sent" : "invalid";
        await Assign(m, "student");
        await tx.CommitAsync(ct);
        await mail.SendAsync(m.Email, "Verify", await users.GenerateEmailConfirmationTokenAsync(m), ct);
        return "sent";
    }

    public async Task Request(string email, bool reset, CancellationToken ct)
    {
        if (await users.FindByEmailAsync(email) is { } m && m.EmailConfirmed == reset)
            await mail.SendAsync(m.Email!, reset ? "Reset" : "Verify", reset ?
                await users.GeneratePasswordResetTokenAsync(m) : await users.GenerateEmailConfirmationTokenAsync(m), ct);
    }

    public async Task<bool> Confirm(Verify input) =>
        await users.FindByEmailAsync(input.Email) is { EmailConfirmed: false } m &&
        (await users.ConfirmEmailAsync(m, input.Token)).Succeeded;

    public async Task<bool> ResetPassword(Reset input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (input.Password is not { Length: <= 256 } || await users.FindByEmailAsync(input.Email) is not { EmailConfirmed: true } m ||
            !(await users.ResetPasswordAsync(m, input.Token, input.Password)).Succeeded) return false;
        await Sessions(m).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<(string Status, Session? Ticket)> Authenticate(Login input, CancellationToken ct)
    {
        if (await users.FindByEmailAsync(input.Email) is not { EmailConfirmed: true } m || await users.IsLockedOutAsync(m))
            return ("invalid", null);
        if (input.Password is not { Length: <= 256 } || !await users.CheckPasswordAsync(m, input.Password))
        {
            await users.AccessFailedAsync(m);
            return ("invalid", null);
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (m.TwoFactorEnabled)
        {
            if (string.IsNullOrEmpty(input.Code)) return ("mfa", null);
            var valid = input.Recovery ? (await users.RedeemTwoFactorRecoveryCodeAsync(m, input.Code)).Succeeded :
                (m.LastOtp == null || m.LastOtp < Now.AddSeconds(-30)) &&
                await users.VerifyTwoFactorTokenAsync(m, TokenOptions.DefaultAuthenticatorProvider, input.Code);
            if (!valid)
            {
                await users.AccessFailedAsync(m);
                await tx.CommitAsync(ct);
                return ("invalid", null);
            }
            if (input.Recovery)
            {
                Check(await users.SetTwoFactorEnabledAsync(m, false));
                Check(await users.ResetAuthenticatorKeyAsync(m));
                await Sessions(m).ExecuteDeleteAsync(ct);
            }
            else m.LastOtp = Now;
        }
        else if (input.Recovery) return ("invalid", null);
        m.AccessFailedCount = 0;
        var ticket = new Session(Guid.NewGuid(), m.Id, Now, Now.AddHours(8), m.TwoFactorEnabled);
        db.Sessions.Add(ticket);
        db.Changes.Add(new(Guid.NewGuid(), m.Id, m.Id, "login", "signed out", ticket.Mfa ? "MFA" : "signed in", Now));
        Check(await users.UpdateAsync(m));
        await tx.CommitAsync(ct);
        return ("ok", ticket);
    }

    public async Task<AccountReply> Setup(Member m, Reauthenticate input, CancellationToken ct)
    {
        if (m.TwoFactorEnabled || await users.IsLockedOutAsync(m)) return new("invalid");
        if (input.Password is null || !await users.CheckPasswordAsync(m, input.Password))
        {
            await users.AccessFailedAsync(m);
            return new("invalid");
        }
        if (input.Code == null)
        {
            Check(await users.ResetAuthenticatorKeyAsync(m));
            return new("setup", await users.GetAuthenticatorKeyAsync(m));
        }
        if (!await users.VerifyTwoFactorTokenAsync(m, TokenOptions.DefaultAuthenticatorProvider, input.Code))
            return new("invalid");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Check(await users.SetTwoFactorEnabledAsync(m, true));
        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(m, 10);
        await Sessions(m).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return new("enabled", RecoveryCodes: codes!.ToArray());
    }
}
