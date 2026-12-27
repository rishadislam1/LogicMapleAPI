using Microsoft.AspNetCore.HttpOverrides;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Net.Mail;
using System.Security.Claims;
using System.Threading.RateLimiting;

namespace LogicMaple.Api;

internal sealed class LocalMail(IConfiguration config) : IAccountMail
{
    public async Task SendAsync(string address, string purpose, string code, CancellationToken token)
    {
        if (!config.GetValue<bool>("AccountService:Mailpit")) throw new InvalidOperationException();
        using var smtp = new SmtpClient("mail", 1025);
        using var message = new MailMessage("accounts@logicmaple.test", address, $"LogicMaple · {purpose}", code);
        await smtp.SendMailAsync(message, token);
    }
}

internal sealed record ScopeRequirement(string Role) : IAuthorizationRequirement;

internal sealed class ScopeHandler(IScopedAccess access, IHttpContextAccessor http)
    : AuthorizationHandler<ScopeRequirement, Scope>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context,
        ScopeRequirement requirement, Scope resource)
    {
        if (await access.AllowsAsync(context.User, resource, requirement.Role, http.HttpContext?.RequestAborted ?? default))
            context.Succeed(requirement);
    }
}

internal static class AccountEndpoints
{
    public static void AddAccounts(this IServiceCollection services, string? connection)
    {
        services.AddDbContext<AccountsDb>(o => { if (connection != null) AccountsDb.Configure(o, connection); });
        services.AddScoped<AccountService>();
        services.AddScoped<Administration>();
        services.AddScoped<IScopedAccess>(s => s.GetRequiredService<AccountService>());
        services.AddScoped<IAccountMail, LocalMail>();
        services.AddIdentityCore<Member>(o =>
        {
            o.User.RequireUniqueEmail = true;
            o.Password.RequiredLength = 12;
            o.SignIn.RequireConfirmedEmail = true;
        }).AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<AccountsDb>().AddDefaultTokenProviders();
        services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromMinutes(30));
        services.AddAuthentication("account").AddCookie("account", o =>
        {
            o.Cookie.Name = "__Host-account";
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.HttpOnly = true;
            o.SlidingExpiration = false;
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
            o.Events.OnValidatePrincipal = async c =>
            {
                var id = Guid.Parse(c.Principal!.FindFirstValue("sid")!);
                if (!await Hydrate((ClaimsIdentity)c.Principal!.Identity!, id, c.HttpContext.RequestServices, c.HttpContext.RequestAborted))
                    c.RejectPrincipal();
            };
        });
        services.AddScoped<IAuthorizationHandler, ScopeHandler>();
        services.AddAuthorization(o =>
        {
            o.AddPolicy("visitor", p => p.RequireAssertion(_ => true));
            foreach (var role in Access.Members.Concat(Access.Staff))
                o.AddPolicy(role, p =>
                {
                    if (role is "developer" or "project-manager" or "product-manager")
                        p.AddRequirements(new ScopeRequirement(role));
                    else p.RequireAssertion(c => Access.HasRole(c.User, role));
                });
            o.AddPolicy("project-client", p => p.AddRequirements(new ScopeRequirement("client")));
        });
        services.AddAntiforgery(o => { o.Cookie.Name = "__Host-csrf"; o.HeaderName = "X-CSRF"; });
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = 429;
            // A ceiling on every state change, on top of the tighter named policies. Video chunks have their own quota.
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(c =>
                HttpMethods.IsGet(c.Request.Method) || HttpMethods.IsHead(c.Request.Method) || HttpMethods.IsOptions(c.Request.Method) ||
                c.Request.Path.StartsWithSegments("/v1/media/video")
                    ? RateLimitPartition.GetNoLimiter("unlimited")
                    : RateLimitPartition.GetFixedWindowLimiter(
                        c.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? c.Connection.RemoteIpAddress?.ToString() ?? "local",
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) }));
            o.AddPolicy("account", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "local",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
            o.AddPolicy("data-report", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "local",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(10) }));
            o.AddPolicy("public-search", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "local",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 90, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    // Shared by cookie validation and live socket revalidation so both apply the same session and MFA rules.
    internal static async Task<bool> Hydrate(ClaimsIdentity identity, Guid sid, IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AccountsDb>();
        var session = await db.Sessions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sid && s.Expires > DateTimeOffset.UtcNow, ct);
        if (session == null) return false;
        identity.AddClaim(new(ClaimTypes.NameIdentifier, session.MemberId.ToString()));
        if (session.Mfa) identity.AddClaim(new("amr", "mfa"));
        var users = services.GetRequiredService<UserManager<Member>>();
        var m = await users.FindByIdAsync(session.MemberId.ToString());
        if (m == null) return false;
        foreach (var role in await users.GetRolesAsync(m))
            if (session.Mfa || Access.Members.Contains(role)) identity.AddClaim(new(ClaimTypes.Role, role));
        return true;
    }

    internal const string SignedInHint = "lm-signed-in";
    private static Guid Sid(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue("sid")!);
    public static void MapAccounts(this WebApplication app)
    {
        // Behind the reverse proxy the caller's address arrives in X-Forwarded-For. Only the named network is believed.
        if (app.Configuration["Proxy:Network"] is { Length: > 0 } network)
        {
            var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor };
            forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            app.UseForwardedHeaders(forwarded);
        }
        app.UseRouting();
        app.UseCookiePolicy(new CookiePolicyOptions { Secure = CookieSecurePolicy.Always });
        app.UseAuthentication();
        app.UseRateLimiter();   // after authentication, so signed-in limits follow the member
        app.UseAuthorization();
        app.Use((ctx, next) =>
        {
            // Nothing answered to a signed-in member may be kept by a shared cache unless an endpoint says otherwise.
            if (ctx.User.Identity?.IsAuthenticated == true)
                ctx.Response.OnStarting(() =>
                {
                    if (string.IsNullOrEmpty(ctx.Response.Headers.CacheControl)) ctx.Response.Headers.CacheControl = "private, no-store";
                    return Task.CompletedTask;
                });
            return next(ctx);
        });
        app.Use(async (ctx, next) =>
        {
            if (!ctx.Request.Path.StartsWithSegments("/v1")) { await next(); return; }
            var csrf = ctx.RequestServices.GetRequiredService<IAntiforgery>();
            // Installed tools prove themselves with a one-time code or device token and never use the browser session.
            if (ctx.Request.Method is not ("GET" or "HEAD" or "OPTIONS") &&
                !ctx.Request.Path.StartsWithSegments("/v1/licensing/device") && !await csrf.IsRequestValidAsync(ctx))
            { ctx.Response.StatusCode = 403; return; }
            if (!ctx.Request.Path.StartsWithSegments("/v1/auth")) { await next(); return; }
            ctx.Response.Headers.CacheControl = "no-store";
            try { await next(); }
            catch (Exception ex) when (!app.Environment.IsEnvironment("Testing") && !ctx.Response.HasStarted && !ctx.RequestAborted.IsCancellationRequested)
            {
                app.Logger.LogWarning("Account request failed ({Type})", ex.GetType().Name);
                ctx.Response.StatusCode = ex is BadHttpRequestException ? 400 : 503;
            }
        });
        app.MapGet("/v1/site", async (AccountsDb db, CancellationToken ct) =>
            new SiteNotice(await db.Options.Where(o => o.Key == "notice" &&
                db.Options.Any(flag => flag.Key == "banner" && flag.Value == "on"))
                .Select(o => o.Value).SingleOrDefaultAsync(ct) ?? ""));
        var admin = app.MapGroup("/v1/auth/admin").RequireAuthorization().RequireRateLimiting("account");
        admin.MapGet("/inbox", (ClaimsPrincipal user, Administration service, CancellationToken ct) => service.Inbox(user, ct));
        admin.MapGet("/workspace", async (string section, int page, string? query, ClaimsPrincipal user, Administration service, CancellationToken ct) =>
            await service.Read(user, section, page, query, ct) is { } data ? Results.Ok(data) : Results.Forbid()).Produces<Workspace>();
        admin.MapGet("/export", async (string section, int page, string? query, ClaimsPrincipal user, Administration service, CancellationToken ct) =>
        {
            if (section is not ("users" or "staff" or "audit" or "history")) return Results.Forbid();
            var data = await service.Read(user, section, page, query, ct);
            return data == null ? Results.Forbid() : Results.File(Administration.Csv(data.Rows), "text/csv", section + ".csv");
        });
        admin.MapPost("/change", async (AdminChange input, ClaimsPrincipal user, Administration service, CancellationToken ct) =>
            Results.StatusCode(await service.Write(user, input, ct)));
        var g = app.MapGroup("/v1/auth").RequireRateLimiting("account");
        g.MapGet("/csrf", (HttpContext c, IAntiforgery csrf) => new Csrf(csrf.GetAndStoreTokens(c).RequestToken!));
        g.MapPost("/register", async (Registration input, AccountService a, CancellationToken ct) => new AccountReply(await a.Register(input, ct)));
        foreach (var action in new[] { "recover", "resend" })
            g.MapPost("/" + action, async (Address input, AccountService a, CancellationToken ct) =>
            {
                try { await a.Request(input.Email, action == "recover", ct); }
                catch (Exception ex) when (ex is SmtpException or InvalidOperationException)
                {
                    app.Logger.LogWarning("Account email delivery unavailable");
                }
                return new AccountReply("sent");
            });
        g.MapPost("/verify", async (Verify input, AccountService a) => new AccountReply(await a.Confirm(input) ? "ok" : "invalid"));
        g.MapPost("/reset", async (Reset input, AccountService a, CancellationToken ct) =>
            new AccountReply(await a.ResetPassword(input, ct) ? "ok" : "invalid"));
        g.MapPost("/login", async (Login input, AccountService a, HttpContext c, CancellationToken ct) =>
        {
            var (status, ticket) = await a.Authenticate(input, ct);
            if (ticket != null)
            {
                await c.SignInAsync("account", new ClaimsPrincipal(new ClaimsIdentity([new Claim("sid", ticket.Id.ToString())], "account")),
                    new AuthenticationProperties { ExpiresUtc = ticket.Expires });
                // Readable hint only. It lets the browser skip live-update probes for visitors and grants nothing.
                c.Response.Cookies.Append(SignedInHint, "1", new CookieOptions
                { Secure = true, HttpOnly = false, SameSite = SameSiteMode.Lax, Path = "/", Expires = ticket.Expires });
            }
            return new AccountReply(status);
        });
        var self = g.MapGroup("").RequireAuthorization();
        self.MapPost("/logout", async (HttpContext c, AccountsDb db, RealtimeSignals signals, CancellationToken ct) =>
        {
            var id = Sid(c.User);
            var actor = Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Sessions.Where(s => s.Id == id).ExecuteDeleteAsync(ct);
            db.Changes.Add(new(Guid.NewGuid(), actor, actor, "logout", "active", "signed out", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await c.SignOutAsync("account");
            c.Response.Cookies.Delete(SignedInHint, new CookieOptions { Secure = true, Path = "/" });
            await signals.RevokeAsync(new(null, id));
            return new AccountReply("ok");
        });
        self.MapGet("/me", async (ClaimsPrincipal user, UserManager<Member> users, AccountService a, CancellationToken ct) =>
        {
            var m = (await users.GetUserAsync(user))!;
            var id = Sid(user);
            return new Profile(m.Id, m.Email!, m.DisplayName, m.Analytics, m.Ai, m.TwoFactorEnabled,
                user.FindAll(ClaimTypes.Role).Select(r => r.Value).ToArray(),
                await a.Sessions(m).Where(s => s.Expires > DateTimeOffset.UtcNow)
                    .Select(s => new SessionInfo(s.Id, s.Started, s.Expires, s.Id == id)).ToArrayAsync(ct));
        });
        self.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, UserManager<Member> users) =>
        {
            if (!Access.Owns(user, id)) return Results.Forbid();
            var m = (await users.GetUserAsync(user))!;
            return Results.Ok(new Preferences(m.DisplayName, m.Analytics, m.Ai));
        });
        self.MapPut("/{id:guid}", async (Guid id, Preferences input, ClaimsPrincipal user, UserManager<Member> users, AccountsDb db, CancellationToken ct) =>
        {
            if (!Access.Owns(user, id)) return Results.Forbid();
            if (input.DisplayName is not { Length: <= 80 }) return Results.BadRequest();
            var m = (await users.GetUserAsync(user))!;
            (m.DisplayName, m.Analytics, m.Ai) = (input.DisplayName.Trim(), input.Analytics, input.Ai);
            db.AuditTrail.Add(new(Guid.NewGuid(), id, $"analytics={m.Analytics},ai={m.Ai}", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        self.MapDelete("/sessions/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountsDb db, RealtimeSignals signals, CancellationToken ct) =>
        {
            var owner = Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
            if (await db.Sessions.Where(s => s.Id == id && s.MemberId == owner).ExecuteDeleteAsync(ct) != 1) return Results.NotFound();
            await signals.RevokeAsync(new(null, id));
            return Results.NoContent();
        });
        self.MapPost("/mfa", async (Reauthenticate input, ClaimsPrincipal user, AccountService a, UserManager<Member> users,
            RealtimeSignals signals, CancellationToken ct) =>
        {
            var m = (await users.GetUserAsync(user))!;
            var reply = await a.Setup(m, input, ct);
            if (reply.Status == "enabled") await signals.RevokeAsync(new(m.Id, null));
            return reply;
        });
    }
}
