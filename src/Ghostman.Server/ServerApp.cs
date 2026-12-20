using System.Security.Claims;
using System.Threading.RateLimiting;
using Ghostman.Core.Sharing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Ghostman.Server;

/// <summary>
/// One issuer the server trusts (ADR 0033, point 6): its tokens must carry <see cref="Audience"/>, and the user key is
/// the issuer plus <see cref="SubjectClaim"/>. <see cref="EmailClaim"/> lists claim names, space separated, the first
/// present one wins. <see cref="EmailVerifiedClaim"/> must be "true" for the address to claim an invite; empty means
/// the issuer's addresses are trusted as they are (an Entra tenant, whose tokens carry no such claim).
/// </summary>
public record IssuerSettings(string Issuer, string Audience, string SubjectClaim = "sub", string EmailClaim = "email", string? EmailVerifiedClaim = "email_verified")
{
    /// <summary>The single Entra tenant a server trusted before ADR 0033: subject is <c>oid</c>, the value its seats already hold (point 10).</summary>
    public static IssuerSettings Entra(string authority, string audience) => new(authority, audience, "oid", "email preferred_username", null);
}

public class SyncState
{
    public bool KillSwitch { get; set; }
    public string? MinClientVersion { get; set; }
    /// <summary>Global override enabling personal workspace sync for all authenticated accounts (ADR 0068). Off by default.</summary>
    public bool PersonalSyncEnabled { get; set; }
    /// <summary>Per-account allow-list (user key or verified email, or "*") for personal workspace sync (ADR 0068).</summary>
    public HashSet<string> PersonalSyncUsers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Teams is enabled by default with no appsettings required; can still be disabled or allow-listed via Sync:TeamsEnabled.</summary>
    public bool TeamsEnabled { get; set; } = true;
    /// <summary>Per-account allow-list (user key or verified email, or "*") for Teams (ADR 0071).</summary>
    public HashSet<string> TeamsUsers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsPersonalSyncEnabledFor(User user) => IsFeatureEnabledFor(user, PersonalSyncEnabled, PersonalSyncUsers);

    public bool IsTeamsEnabledFor(User user) => IsFeatureEnabledFor(user, TeamsEnabled, TeamsUsers);

    static bool IsFeatureEnabledFor(User user, bool globalFlag, HashSet<string> allowList)
    {
        if (globalFlag) return true;
        if (allowList.Count == 0) return false;
        if (allowList.Contains("*")) return true;
        if (allowList.Contains($"{User.NormIssuer(user.Issuer)}|{user.Subject}")) return true;
        if (allowList.Contains(user.Subject)) return true;
        if (user.EmailVerified && !string.IsNullOrWhiteSpace(user.Email) && allowList.Contains(user.Email)) return true;
        return false;
    }
}

/// <summary>The HTTP surface (ADR 0020). Every route needs a signed-in user; the rules live in <see cref="ISharedStore"/>.</summary>
public static class ServerApp
{
    static readonly JsonWebTokenHandler TokenReader = new();
    const long HealthCacheMs = 5000;

    /// <summary>
    /// The server's settings: <c>appsettings.json</c>, then <c>appsettings.{environment}.json</c>, then environment
    /// variables (e.g. <c>Auth__Issuers__0__Issuer</c>). The shipped <c>appsettings.json</c> trusts no issuer; the
    /// development tenant is only in <c>appsettings.Development.json</c> (issue #232).
    /// </summary>
    public static IConfiguration LoadConfig(string environment, string? baseDir = null) =>
        new ConfigurationBuilder().SetBasePath(baseDir ?? AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environment}.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

    /// <summary>The trusted issuers (<c>Auth:Issuers</c>), or the single Entra tenant of the shape before ADR 0033 (<c>Auth:Authority</c>).</summary>
    public static List<IssuerSettings> ReadIssuers(IConfiguration cfg)
    {
        var issuers = cfg.GetSection("Auth:Issuers").GetChildren()
            .Select(e => new IssuerSettings(e["Issuer"] ?? "", e["Audience"] ?? "", e["SubjectClaim"] ?? "sub", e["EmailClaim"] ?? "email", e["EmailVerifiedClaim"] ?? "email_verified"))
            .ToList();
        if (issuers.Count == 0 && !string.IsNullOrEmpty(cfg["Auth:Authority"]))
            issuers.Add(IssuerSettings.Entra(cfg["Auth:Authority"]!, cfg["Auth:Audience"] ?? ""));
        return issuers;
    }
    /// <summary>
    /// Builds the app. <paramref name="auth"/> registers the "Bearer" scheme (<see cref="AddIssuers"/> in production, a stub
    /// in tests); a caller is read with the claim names of the <paramref name="issuers"/> entry its token's <c>iss</c> names,
    /// and refused if there is none. <paramref name="requiredScope"/>, if set, must be in the token's scp claim.
    /// </summary>
    public static WebApplication Build(
        string[] args,
        ISharedStore store,
        IReadOnlyList<IssuerSettings> issuers,
        Action<AuthenticationBuilder> auth,
        string? requiredScope = null,
        Action<RateLimiterOptions>? configureRateLimiting = null,
        bool? killSwitch = null,
        string? minClientVersion = null,
        SyncState? syncState = null,
        Action<ILoggingBuilder>? configureLogging = null,
        StoreLimits? limits = null,
        IInviteEmailSender? emailSender = null)
    {
        User Who(ClaimsPrincipal p) => Caller(p, issuers, requiredScope);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });
        // Suppress default Hosting.Diagnostics request/response logs which dump raw unsanitized query strings.
        // Structured logging is handled via HttpLogging with strict zero-body and sanitized headers (ADR 0050, ADR 0057).
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware", LogLevel.Warning);

        configureLogging?.Invoke(builder.Logging);
        // Forwarded headers (#233): only trusted senders may set the client IP and scheme. By default that is loopback.
        // ForwardedHeaders:KnownNetworks / KnownProxies (comma separated) name the front end; ForwardedHeaders:TrustAllProxies
        // (on by default on Azure App Service, where WEBSITE_SITE_NAME is set and only its front end reaches the app) trusts
        // any sender, and ForwardLimit 1 then reads only the right-most X-Forwarded-For entry, the one the front end added.
        var fwd = builder.Configuration.GetSection("ForwardedHeaders");
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            var networks = Split(fwd["KnownNetworks"]);
            var proxies = Split(fwd["KnownProxies"]);
            var trustAll = bool.TryParse(fwd["TrustAllProxies"], out var t) ? t : !string.IsNullOrEmpty(builder.Configuration["WEBSITE_SITE_NAME"]);
            if (trustAll || networks.Length > 0 || proxies.Length > 0)
            {
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            }
            foreach (var n in networks) options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(n));
            foreach (var ip in proxies) options.KnownProxies.Add(System.Net.IPAddress.Parse(ip));
        });
        static string[] Split(string? v) => (v ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        auth(builder.Services.AddAuthentication("Bearer"));
        builder.Services.AddAuthorization();

        var sync = syncState ?? new SyncState
        {
            KillSwitch = killSwitch ?? (bool.TryParse(builder.Configuration["Sync:KillSwitch"], out var ks) && ks),
            MinClientVersion = !string.IsNullOrWhiteSpace(minClientVersion) ? minClientVersion : builder.Configuration["Sync:MinClientVersion"],
            PersonalSyncEnabled = bool.TryParse(builder.Configuration["Sync:PersonalSyncEnabled"], out var pse) && pse,
            TeamsEnabled = !bool.TryParse(builder.Configuration["Sync:TeamsEnabled"], out var te) || te
        };
        if (syncState == null)
        {
            void AddAllowList(string key, HashSet<string> target)
            {
                foreach (var entry in builder.Configuration.GetSection(key).GetChildren())
                {
                    if (!string.IsNullOrWhiteSpace(entry.Value))
                        target.Add(entry.Value.Trim());
                }
                var raw = builder.Configuration[key];
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    foreach (var entry in raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        target.Add(entry);
                }
            }
            AddAllowList("Sync:PersonalSyncUsers", sync.PersonalSyncUsers);
            AddAllowList("Sync:TeamsUsers", sync.TeamsUsers);
        }
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(issuers);
        builder.Services.AddSingleton(sync);

        // Zero-body logging & sanitized headers (ADR 0050, ADR 0057):
        // Request and response bodies are strictly omitted from structured logs to protect credentials and sync payloads.
        // Query strings and sensitive auth headers (Authorization, Cookie, etc.) are sanitized; only approved operational headers are logged.
        builder.Services.AddHttpLogging(logging =>
        {
            logging.LoggingFields = HttpLoggingFields.RequestMethod
                | HttpLoggingFields.RequestPath
                | HttpLoggingFields.RequestScheme
                | HttpLoggingFields.RequestProtocol
                | HttpLoggingFields.ResponseStatusCode
                | HttpLoggingFields.Duration
                | HttpLoggingFields.RequestHeaders
                | HttpLoggingFields.ResponseHeaders;
            logging.CombineLogs = true;

            logging.RequestHeaders.Clear();
            logging.RequestHeaders.Add("X-Ghostman-Client-Version");
            logging.RequestHeaders.Add("Idempotency-Key");
            logging.RequestHeaders.Add("Content-Type");
            logging.RequestHeaders.Add("Accept");
            logging.RequestHeaders.Add("Host");
            logging.RequestHeaders.Add("User-Agent");

            logging.ResponseHeaders.Clear();
            logging.ResponseHeaders.Add("X-Ghostman-KillSwitch");
            logging.ResponseHeaders.Add("X-Ghostman-Min-Version");
            logging.ResponseHeaders.Add("X-Ghostman-Client-Outdated");
            logging.ResponseHeaders.Add("X-Ghostman-Upgrade-Required");
            logging.ResponseHeaders.Add("X-Ghostman-Full-Resync");
            logging.ResponseHeaders.Add("Retry-After");
            logging.ResponseHeaders.Add("Content-Type");
        });

        // In-box rate limiting (ADR 0050): fixed/sliding window answering 429 with Retry-After.
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, token) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    context.HttpContext.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
                else
                    context.HttpContext.Response.Headers.RetryAfter = "60";
                await context.HttpContext.Response.WriteAsync("Too many requests. Please try again later.", token);
            };

            // Every request, signed in or not, also counts against its client IP (#233), so floods of /health or of
            // refused tokens are throttled. Generous: many users can share one address behind a NAT.
            var ipLimit = int.TryParse(builder.Configuration["RateLimit:IpPermitLimit"], out var il) ? il : 600;
            var ipWindow = int.TryParse(builder.Configuration["RateLimit:WindowSeconds"], out var iw) ? iw : 60;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = ipLimit,
                    Window = TimeSpan.FromSeconds(ipWindow),
                    QueueLimit = 0
                }));

            if (configureRateLimiting != null)
            {
                configureRateLimiting(options);
            }
            else
            {
                var limit = int.TryParse(builder.Configuration["RateLimit:PermitLimit"], out var l) ? l : 100;
                var window = int.TryParse(builder.Configuration["RateLimit:WindowSeconds"], out var w) ? w : 60;
                options.AddPolicy("v1", httpContext =>
                {
                    var partitionKey = ResolveRateLimitPartitionKey(httpContext, issuers);
                    return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = limit,
                        Window = TimeSpan.FromSeconds(window),
                        QueueLimit = 0
                    });
                });
            }
        });

        var emailSettings = EmailSettings.FromConfig(builder.Configuration);
        if (emailSender != null)
            builder.Services.AddSingleton(emailSender);
        else if (emailSettings.IsConfigured)
        {
            builder.Services.AddSingleton(emailSettings);
            builder.Services.AddSingleton<IInviteEmailSender, SmtpInviteEmailSender>();
        }
        else
            builder.Services.AddSingleton<IInviteEmailSender, NoOpInviteEmailSender>();

        var app = builder.Build();
        app.UseForwardedHeaders();
        // Opt-in for self-hosting without a TLS-terminating front end (#233); App Service redirects by itself (ADR 0070).
        if (bool.TryParse(builder.Configuration["Https:Enforce"], out var enforceHttps) && enforceHttps)
        {
            app.UseHsts();
            app.UseHttpsRedirection();
        }
        app.UseHttpLogging();

        // Kill switch and client version enforcement on sync routes
        app.Use(async (ctx, next) =>
        {
            var p = ctx.Request.Path.Value ?? "";
            var isSyncRoute = p.StartsWith("/v1/collections", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/collections", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/v1/invitations", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/invitations", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/v1/scopes", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/scopes", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/v1/workspace", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/workspace", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/v1/teams", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/teams", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/v1/team-invitations", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/team-invitations", StringComparison.OrdinalIgnoreCase);

            if (isSyncRoute)
            {
                if (sync.KillSwitch)
                {
                    ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    ctx.Response.Headers["X-Ghostman-KillSwitch"] = "true";
                    await ctx.Response.WriteAsync("Sync is temporarily disabled for maintenance.");
                    return;
                }

                if (!string.IsNullOrWhiteSpace(sync.MinClientVersion))
                {
                    var clientVerHeader = ctx.Request.Headers["X-Ghostman-Client-Version"].FirstOrDefault();
                    if (string.IsNullOrWhiteSpace(clientVerHeader) || IsVersionLessThan(clientVerHeader, sync.MinClientVersion))
                    {
                        ctx.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                        ctx.Response.Headers["X-Ghostman-Min-Version"] = sync.MinClientVersion;
                        ctx.Response.Headers["X-Ghostman-Client-Outdated"] = "true";
                        ctx.Response.Headers["X-Ghostman-Upgrade-Required"] = "true";
                        await ctx.Response.WriteAsync($"App update required to sync. Minimum version is {sync.MinClientVersion}.");
                        return;
                    }
                }
            }

            await next();
        });

        // Authentication only reads the token (it never refuses), so the limiter can key signed-in callers by user and
        // everyone else by IP; authorization's 401 comes after the limiter, so refused tokens are throttled too (#233).
        app.UseAuthentication();
        app.UseRateLimiter();
        app.UseAuthorization();

        app.Use(async (ctx, next) =>
        {
            try { await next(); }
            catch (AccessDeniedException e) { await Fail(ctx, e.Message.StartsWith("No such") ? 404 : 403, e.Message); }
            catch (InvalidInputException e) { await Fail(ctx, 400, e.Message); }
            catch (TooLargeException e) { await Fail(ctx, 413, e.Message); }
            catch (EmailDeliveryException e) { await Fail(ctx, e.StatusCode, e.Message); }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "Unhandled exception processing {Method} {Path}", ctx.Request.Method, ctx.Request.Path.Value);
                if (!ctx.Response.HasStarted)
                {
                    ctx.Response.Clear();
                    await Results.Problem(
                        title: "An unexpected error occurred.",
                        statusCode: StatusCodes.Status500InternalServerError
                    ).ExecuteAsync(ctx);
                }
            }
        });

        // Health check endpoint (ADR 0050): unauthenticated, checks store/database health. The answer is reused for a few
        // seconds (#233), so a flood of /health never opens a database connection per request.
        var healthLock = new object();
        Task<bool>? health = null;
        long healthAt = 0;
        app.MapGet("/health", async (ISharedStore sharedStore) =>
        {
            Task<bool> check;
            lock (healthLock)
            {
                if (health == null || Environment.TickCount64 - healthAt > HealthCacheMs)
                {
                    health = sharedStore.CheckHealth(CancellationToken.None);
                    healthAt = Environment.TickCount64;
                }
                check = health;
            }
            return await check
                ? Results.Ok(new { status = "healthy" })
                : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        });

        // Status endpoint (ADR 0050, ADR 0071): unauthenticated, returns service status and caller-scoped feature flags
        foreach (var prefix in new[] { "/v1/status", "/status" })
        {
            app.MapGet(prefix, (HttpContext ctx) =>
            {
                var teamsEnabled = sync.TeamsEnabled;
                if (!teamsEnabled && ctx.User.Identity?.IsAuthenticated == true)
                {
                    try { teamsEnabled = sync.IsTeamsEnabledFor(Who(ctx.User)); }
                    catch (AccessDeniedException) { teamsEnabled = false; }
                }
                return Results.Ok(new
                {
                    status = sync.KillSwitch ? "maintenance" : "ok",
                    maintenance = sync.KillSwitch,
                    killSwitch = sync.KillSwitch,
                    minClientVersion = sync.MinClientVersion,
                    teamsEnabled
                });
            });
        }

        // Legal documents (ADR 0052, RQ-L5): unauthenticated, available even during maintenance.
        app.MapGet("/legal/terms", () => Results.Content(LegalPages.TermsHtml, "text/html; charset=utf-8"));
        app.MapGet("/legal/privacy", () => Results.Content(LegalPages.PrivacyHtml, "text/html; charset=utf-8"));

        // /v1 is the protocol (ADR 0049); the unversioned routes are the same v1, kept for clients installed before it.
        foreach (var prefix in new[] { "/v1", "" })
            Map(app.MapGroup(prefix).RequireRateLimiting("v1").WithMetadata(new RequestSizeLimitAttribute(MaxSmallBody)));
        return app;

        void Map(RouteGroupBuilder root)
        {
        var api = root.MapGroup("/collections").RequireAuthorization();
        api.MapPost("/", async (ClaimsPrincipal p, NameBody b, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(new { id = await sharedStore.Create(Who(p), b.Name, ct) }));
        api.MapGet("/", async (ClaimsPrincipal p, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(await sharedStore.List(Who(p), ct)));
        api.MapDelete("/{id}", async (ClaimsPrincipal p, string id, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.Delete(Who(p), id, ct); return Results.NoContent(); });
        api.MapGet("/{id}/members", async (ClaimsPrincipal p, string id, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(await sharedStore.Members(Who(p), id, ct)));
        api.MapPost("/{id}/members", async (ClaimsPrincipal p, string id, EmailBody b, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.Invite(Who(p), id, b.Email, ct); return Results.NoContent(); });
        // "me" stands for the caller, so a member can leave without knowing which address the token carries.
        api.MapDelete("/{id}/members/{email}", async (ClaimsPrincipal p, string id, string email, ISharedStore sharedStore, CancellationToken ct) =>
        {
            var user = Who(p);
            await sharedStore.RemoveMember(user, id, email == "me" ? null : email, ct);
            return Results.NoContent();
        });
        MapScopeSyncRoutes(api);

        var workspace = root.MapGroup("/workspace").RequireAuthorization();
        workspace.MapGet("/personal", async (ClaimsPrincipal p, ISharedStore sharedStore, CancellationToken ct) =>
        {
            var user = Who(p);
            if (!sync.IsPersonalSyncEnabledFor(user))
                return Results.Ok(new { id = "", name = "Personal Workspace", revision = 0L, enabled = false });
            var scope = await sharedStore.EnsurePersonalScope(user, ct);
            return Results.Ok(new { id = scope.Id, name = scope.Name, revision = scope.Revision, enabled = true });
        });

        var scopes = root.MapGroup("/scopes").RequireAuthorization();
        MapScopeSyncRoutes(scopes);

        var invites = root.MapGroup("/invitations").RequireAuthorization();
        invites.MapGet("/", async (ClaimsPrincipal p, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(await sharedStore.Invitations(Who(p), ct)));
        invites.MapPost("/{id}/accept", async (ClaimsPrincipal p, string id, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.Accept(Who(p), id, ct); return Results.NoContent(); });
        invites.MapDelete("/{id}", async (ClaimsPrincipal p, string id, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.Decline(Who(p), id, ct); return Results.NoContent(); });

        var account = root.MapGroup("/account").RequireAuthorization();
        account.MapGet("/export", async (ClaimsPrincipal p, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(await sharedStore.ExportAccount(Who(p), ct)));
        account.MapDelete("/", async (ClaimsPrincipal p, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.DeleteAccount(Who(p), ct); return Results.NoContent(); });

        // Collection-team links (ADR 0072, ADR 0073)
        api.MapGet("/{id}/teams", async (ClaimsPrincipal p, string id, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(await sharedStore.CollectionTeams(Who(p), id, ct)));
        api.MapPost("/{id}/teams", async (ClaimsPrincipal p, string id, TeamShareBody b, ISharedStore sharedStore, CancellationToken ct) =>
        {
            await sharedStore.ShareCollectionWithTeam(Who(p), id, b.TeamId, b.Role ?? "editor", ct);
            return Results.NoContent();
        });
        api.MapDelete("/{id}/teams/{teamId}", async (ClaimsPrincipal p, string id, string teamId, ISharedStore sharedStore, CancellationToken ct) =>
        {
            await sharedStore.UnshareCollectionWithTeam(Who(p), id, teamId, ct);
            return Results.NoContent();
        });

        // Teams & custom roles (ADR 0071, ADR 0073, ADR 0074)
        var teams = root.MapGroup("/teams").RequireAuthorization();
        teams.MapGet("/", async (ClaimsPrincipal p, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(await sharedStore.ListTeams(Who(p), ct)));
        teams.MapPost("/", async (ClaimsPrincipal p, NameBody b, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(await sharedStore.CreateTeam(Who(p), b.Name, ct)));
        teams.MapPatch("/{teamId}", async (ClaimsPrincipal p, string teamId, NameBody b, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.RenameTeam(Who(p), teamId, b.Name, ct); return Results.NoContent(); });
        teams.MapDelete("/{teamId}", async (ClaimsPrincipal p, string teamId, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.DeleteTeam(Who(p), teamId, ct); return Results.NoContent(); });
        teams.MapGet("/{teamId}/members", async (ClaimsPrincipal p, string teamId, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(await sharedStore.TeamMembers(Who(p), teamId, ct)));
        teams.MapPost("/{teamId}/invites", async (ClaimsPrincipal p, string teamId, InviteBody b, ISharedStore sharedStore, IInviteEmailSender mailer, CancellationToken ct) =>
        {
            var user = Who(p);
            var existing = await sharedStore.TeamMembers(user, teamId, ct);
            var normEmail = StoreRules.Norm(b.Email);
            var alreadyPresent = existing.Any(m => string.Equals(m.Email, normEmail, StringComparison.OrdinalIgnoreCase));
            await sharedStore.InviteTeamMember(user, teamId, b.Email, b.Role, ct);
            if (!alreadyPresent)
            {
                var teamName = (await sharedStore.ListTeams(user, ct)).FirstOrDefault(t => t.Id == teamId)?.Name ?? "a team";
                try { await mailer.SendTeamInviteAsync(normEmail, teamName, StoreRules.Norm(user.Email), ct); }
                catch (EmailDeliveryException) { } // Invite is already stored and claimable in-app.
            }
            return Results.NoContent();
        });
        teams.MapPost("/{teamId}/invites/resend", async (ClaimsPrincipal p, string teamId, EmailBody b, ISharedStore sharedStore, IInviteEmailSender mailer, CancellationToken ct) =>
        {
            var user = Who(p);
            var normEmail = StoreRules.Norm(b.Email);
            await sharedStore.InviteTeamMember(user, teamId, normEmail, ct: ct); // enforces member:invite & team existence
            var members = await sharedStore.TeamMembers(user, teamId, ct);
            if (!members.Any(m => string.Equals(m.Email, normEmail, StringComparison.OrdinalIgnoreCase) && string.Equals(m.Role, "invited", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidInputException("No pending invite for that email.");
            var teamName = (await sharedStore.ListTeams(user, ct)).FirstOrDefault(t => t.Id == teamId)?.Name ?? "a team";
            await mailer.SendTeamInviteAsync(normEmail, teamName, StoreRules.Norm(user.Email), ct);
            return Results.NoContent();
        });
        teams.MapPatch("/{teamId}/members/{email}", async (ClaimsPrincipal p, string teamId, string email, RoleBody b, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.UpdateTeamMemberRole(Who(p), teamId, email, b.Role, ct); return Results.NoContent(); });
        teams.MapPost("/{teamId}/transfer-ownership", async (ClaimsPrincipal p, string teamId, TransferOwnershipBody b, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.TransferTeamOwnership(Who(p), teamId, b.NewOwnerEmail, ct); return Results.NoContent(); });
        teams.MapDelete("/{teamId}/members/{email}", async (ClaimsPrincipal p, string teamId, string email, ISharedStore sharedStore, CancellationToken ct) =>
        {
            await sharedStore.RemoveTeamMember(Who(p), teamId, email == "me" ? null : email, ct);
            return Results.NoContent();
        });
        teams.MapPost("/{teamId}/invites/accept", async (ClaimsPrincipal p, string teamId, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.AcceptTeamInvitation(Who(p), teamId, ct); return Results.NoContent(); });
        teams.MapPost("/{teamId}/invites/decline", async (ClaimsPrincipal p, string teamId, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.DeclineTeamInvitation(Who(p), teamId, ct); return Results.NoContent(); });
        teams.MapGet("/{teamId}/roles", async (ClaimsPrincipal p, string teamId, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(await sharedStore.TeamRoles(Who(p), teamId, ct)));
        teams.MapPut("/{teamId}/roles/{roleName}", async (ClaimsPrincipal p, string teamId, string roleName, PermissionsBody b, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.UpsertTeamRole(Who(p), teamId, roleName, b.Permissions, ct); return Results.NoContent(); });
        teams.MapDelete("/{teamId}/roles/{roleName}", async (ClaimsPrincipal p, string teamId, string roleName, ISharedStore sharedStore, CancellationToken ct) => { await sharedStore.DeleteTeamRole(Who(p), teamId, roleName, ct); return Results.NoContent(); });

        var teamInvites = root.MapGroup("/team-invitations").RequireAuthorization();
        teamInvites.MapGet("/", async (ClaimsPrincipal p, ISharedStore sharedStore, CancellationToken ct) => Results.Ok(await sharedStore.TeamInvitations(Who(p), ct)));
        }

        void MapScopeSyncRoutes(RouteGroupBuilder group)
        {
            static string? IdempotencyKey(HttpRequest req) =>
                req.Headers["Idempotency-Key"].FirstOrDefault() is { Length: > 0 } key ? key : null;

            group.MapGet("/{id}/changes", async (ClaimsPrincipal p, string id, long? since, HttpResponse res, ISharedStore sharedStore, CancellationToken ct) =>
            {
                var changes = await sharedStore.Pull(Who(p), id, since ?? 0, ct);
                if (changes.FullResyncRequired)
                    res.Headers["X-Ghostman-Full-Resync"] = "true";
                return Results.Ok(changes);
            });
            // A push carries at most a whole collection (a first share), and a little JSON around it.
            var pushBody = new RequestSizeLimitAttribute((limits ?? StoreLimits.Default).MaxCollectionBytes + 1_000_000);
            group.MapPost("/{id}/changes", async (ClaimsPrincipal p, string id, List<ItemChange> changes, HttpRequest req, ISharedStore sharedStore, CancellationToken ct) =>
                Results.Ok(await sharedStore.Push(Who(p), id, changes, IdempotencyKey(req), ct))).WithMetadata(pushBody);
            group.MapPost("/{id}/push", async (ClaimsPrincipal p, string id, List<ItemChange> changes, HttpRequest req, ISharedStore sharedStore, CancellationToken ct) =>
                Results.Ok(await sharedStore.Push(Who(p), id, changes, IdempotencyKey(req), ct))).WithMetadata(pushBody);
            group.MapGet("/{id}/receipts/{key}", async (ClaimsPrincipal p, string id, string key, ISharedStore sharedStore, CancellationToken ct) =>
                await sharedStore.Receipt(Who(p), id, key, ct) is { } receipt ? Results.Ok(receipt) : Results.Text("No such push.", statusCode: 404));
        }
    }

    /// <summary>Body cap for every call but a push (#230): a name or an address, never megabytes.</summary>
    const long MaxSmallBody = 64_000;

    record NameBody(string Name);
    record EmailBody(string Email);
    record InviteBody(string Email, string? Role = null);
    record RoleBody(string Role);
    record TransferOwnershipBody(string NewOwnerEmail);
    record TeamShareBody(string TeamId, string? Role);
    record PermissionsBody(IReadOnlyList<string> Permissions);

    /// <summary>
    /// Production sign-in: one JWT Bearer scheme per issuer, each validating its own issuer, audience, lifetime and
    /// signing keys (from the issuer's discovery document), and a "Bearer" scheme that hands each token to the scheme
    /// of the issuer it names. A token from an unlisted issuer goes to the first scheme, whose issuer check refuses it.
    /// <paramref name="configure"/> runs last on each scheme's options (tests set a signing key instead of discovery).
    /// </summary>
    public static void AddIssuers(AuthenticationBuilder auth, IReadOnlyList<IssuerSettings> issuers, Action<JwtBearerOptions>? configure = null)
    {
        for (var i = 0; i < issuers.Count; i++)
        {
            var s = issuers[i];
            auth.AddJwtBearer($"issuer{i}", o =>
            {
                o.Authority = s.Issuer;
                o.Audience = s.Audience;
                o.TokenValidationParameters.ValidIssuer = s.Issuer;
                o.MapInboundClaims = false; // keep the issuer's own claim names (sub, oid, email)
                configure?.Invoke(o);
            });
        }
        var keys = issuers.Select(s => User.NormIssuer(s.Issuer)).ToList();
        auth.AddPolicyScheme("Bearer", "Bearer", o => o.ForwardDefaultSelector = ctx =>
        {
            var token = ctx.Request.Headers.Authorization.ToString() is var h && h.StartsWith("Bearer ") ? h["Bearer ".Length..] : "";
            var i = IssuerOf(token) is { } iss ? keys.IndexOf(User.NormIssuer(iss)) : -1;
            return $"issuer{Math.Max(i, 0)}";
        });
    }

    // The issuer a token names, or null when it is not a readable JWT. CanReadToken checks only the shape (three or
    // five parts), so "not.a.jwt" passes it and fails to decode: that must reach the scheme as a 401, not a 500 (#216).
    static string? IssuerOf(string token)
    {
        if (!TokenReader.CanReadToken(token)) return null;
        try { return TokenReader.ReadJsonWebToken(token).Issuer; }
        catch (ArgumentException) { return null; }   // SecurityTokenMalformedException is one
    }

    // The user key is the token's issuer plus the subject claim that issuer's entry names (ADR 0033, point 7). A token
    // without a subject or an address is refused (it would otherwise be one shared "nobody" identity; an address stays
    // required until personal sync, phase 4), and so is one without the required scope, if the server has one.
    static User Caller(ClaimsPrincipal p, IReadOnlyList<IssuerSettings> issuers, string? requiredScope)
    {
        var iss = User.NormIssuer(p.FindFirstValue("iss") ?? "");
        var entry = issuers.FirstOrDefault(i => User.NormIssuer(i.Issuer) == iss)
            ?? throw new AccessDeniedException("This server does not accept sign-ins from your token's issuer.");
        var subject = p.FindFirstValue(entry.SubjectClaim) ?? "";
        var email = entry.EmailClaim.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p.FindFirstValue).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "";
        if (subject == "" || email == "") throw new AccessDeniedException("Your token carries no subject or email address.");
        if (requiredScope != null && !(p.FindFirstValue("scp") ?? "").Split(' ').Contains(requiredScope))
            throw new AccessDeniedException($"Your token does not include the \"{requiredScope}\" scope.");
        var verified = string.IsNullOrEmpty(entry.EmailVerifiedClaim) || string.Equals(p.FindFirstValue(entry.EmailVerifiedClaim), "true", StringComparison.OrdinalIgnoreCase);
        return new(iss, subject, email, verified);
    }

    static string ResolveRateLimitPartitionKey(HttpContext httpContext, IReadOnlyList<IssuerSettings> issuers)
    {
        var p = httpContext.User;
        if (p.Identity?.IsAuthenticated == true)
        {
            var rawIss = p.FindFirstValue("iss");
            if (!string.IsNullOrEmpty(rawIss))
            {
                var iss = User.NormIssuer(rawIss);
                var entry = issuers.FirstOrDefault(i => User.NormIssuer(i.Issuer) == iss);
                if (entry != null)
                {
                    var subject = p.FindFirstValue(entry.SubjectClaim);
                    if (!string.IsNullOrEmpty(subject))
                        return $"user:{iss}|{subject}";
                }
            }
        }

        return httpContext.Connection.RemoteIpAddress?.ToString() is { Length: > 0 } ip
            ? $"ip:{ip}"
            : "anonymous";
    }

    static Task Fail(HttpContext ctx, int status, string message)
    {
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsync(message);
    }

    static bool IsVersionLessThan(string clientVerStr, string minVerStr)
    {
        var clientVer = ParseVersion(clientVerStr);
        var minVer = ParseVersion(minVerStr);
        return clientVer < minVer;
    }

    static Version ParseVersion(string s)
    {
        var clean = s.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOfAny(['-', '+']);
        if (dash >= 0) clean = clean[..dash];
        var parts = clean.Split('.');
        int major = 0, minor = 0, build = 0, revision = 0;
        if (parts.Length > 0) int.TryParse(parts[0], out major);
        if (parts.Length > 1) int.TryParse(parts[1], out minor);
        if (parts.Length > 2) int.TryParse(parts[2], out build);
        if (parts.Length > 3) int.TryParse(parts[3], out revision);
        return new Version(major, minor, build, revision);
    }
}
