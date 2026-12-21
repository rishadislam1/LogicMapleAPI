using System.Security.Claims;

namespace LogicMaple.Modules.Accounts.Application;

public static class Access
{
    public static readonly string[] Members = ["student", "buyer", "client"];
    public static readonly string[] Staff = ["editor", "author", "instructor", "reviewer", "moderator", "data-steward",
        "finance", "support", "administrator", "owner", "product-manager", "project-manager", "developer"];

    public static bool HasRole(ClaimsPrincipal user, string role) =>
        user.Identity?.IsAuthenticated == true && user.IsInRole(role) &&
        (Members.Contains(role) || (Staff.Contains(role) && user.HasClaim("amr", "mfa")));

    public static bool Owns(ClaimsPrincipal user, Guid id) =>
        user.Identity?.IsAuthenticated == true && user.HasClaim(ClaimTypes.NameIdentifier, id.ToString());

    public static bool CanManageDirectory(ClaimsPrincipal user) =>
        HasRole(user, "data-steward") || HasRole(user, "administrator") || HasRole(user, "owner");
}

public enum ScopeKind { Product, Project }
public sealed record Scope(ScopeKind Kind, Guid Id);
public interface IScopedAccess
{
    Task<bool> AllowsAsync(ClaimsPrincipal principal, Scope scope, string role, CancellationToken token);
}
public interface IAccountMail
{
    Task SendAsync(string address, string purpose, string code, CancellationToken token);
}

public sealed record Registration(string Email, string Password);
public sealed record Address(string Email);
public sealed record Verify(string Email, string Token);
public sealed record Reset(string Email, string Token, string Password);
public sealed record Login(string Email, string Password, string? Code, bool Recovery = false);
public sealed record Reauthenticate(string Password, string? Code);
public sealed record Preferences(string DisplayName, bool Analytics, bool Ai);
public sealed record SessionInfo(Guid Id, DateTimeOffset Started, DateTimeOffset Expires, bool Current);
public sealed record Profile(Guid Id, string Email, string DisplayName, bool Analytics, bool Ai, bool Mfa,
    string[] Roles, SessionInfo[] Sessions);
public sealed record AccountReply(string Status, string? Key = null, string[]? RecoveryCodes = null);
public sealed record Csrf(string Token);

public sealed record SiteNotice(string Message);
public sealed record AdminChange(string Action, Guid Id, string Value);
public sealed record AdminRow(Guid Id, string Label, string Detail);
public sealed record Workspace(string[] Sections, string[] Roles, int Users, int Sessions, int Invitations,
    string Notice, bool ShowNotice, AdminRow[] Rows, bool More);

public static class AdminPolicy
{
    public static string[] Sections(ClaimsPrincipal user)
    {
        if (!Access.Staff.Any(role => Access.HasRole(user, role))) return [];
        if (Access.HasRole(user, "owner"))
            return ["dashboard", "users", "staff", "roles", "invitations", "permissions", "sessions", "history", "audit", "flags", "settings", "jobs", "sources", "coverage", "expansion", "reconciliation", "quality", "directory", "admissions"];
        if (Access.HasRole(user, "administrator"))
            return ["dashboard", "users", "staff", "permissions", "sessions", "history", "audit", "flags", "settings", "jobs", "sources", "coverage", "expansion", "reconciliation", "quality", "directory", "admissions"];
        string[] extra = Access.HasRole(user, "data-steward") ? ["jobs", "sources", "coverage", "expansion", "reconciliation", "quality", "directory", "admissions"]
            : Access.HasRole(user, "reviewer") ? ["sources", "coverage", "expansion", "reconciliation", "quality", "directory", "admissions"] : [];
        if (Access.HasRole(user, "reviewer")) return ["dashboard", "permissions", "history", "audit", .. extra];
        return ["dashboard", "permissions", .. extra];
    }
}
