using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ghostman.Tests;

/// <summary>
/// Stub Bearer scheme: the token is "oid|email" or "oid|email|scope" instead of an Entra JWT, issued by <see cref="Issuer"/>,
/// which <see cref="Issuers"/> lists as an Entra-style issuer (subject oid, addresses trusted).
/// </summary>
class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory l, UrlEncoder e)
    : AuthenticationHandler<AuthenticationSchemeOptions>(o, l, e)
{
    public const string Issuer = "https://issuer.test";
    public static readonly IReadOnlyList<Ghostman.Server.IssuerSettings> Issuers = [Ghostman.Server.IssuerSettings.Entra(Issuer, "test")];

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var h = Request.Headers.Authorization.ToString();
        if (!h.StartsWith("Bearer ")) return Task.FromResult(AuthenticateResult.NoResult());
        var parts = h["Bearer ".Length..].Split('|');
        var claims = new List<Claim> { new("iss", Issuer), new("oid", parts[0]), new("email", parts[1]) };
        if (parts.Length > 2) claims.Add(new("scp", parts[2]));
        var id = new ClaimsIdentity(claims, "Bearer");
        return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(id), "Bearer")));
    }
}
