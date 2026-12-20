using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ghostman.Core.Models;
using static Ghostman.Core.Variables.VariableResolver;

namespace Ghostman.Core.Http;

/// <summary>
/// Result of an OAuth 2.0 token request.
/// </summary>
public record OAuth2TokenResult(bool Success, string AccessToken, string TokenType, string RefreshToken, int? ExpiresIn, string Error);

/// <summary>Abstraction for OAuth 2.0 token acquisition so Views/ViewModels reuse a managed <see cref="HttpClient"/> (ADR 0092).</summary>
public interface IOAuth2TokenClient
{
    Task<OAuth2TokenResult> RequestTokenAsync(
        AuthDef auth,
        EnvironmentSet? env,
        string? authorizationCode = null,
        string? codeVerifier = null,
        CancellationToken ct = default);
}

/// <summary>DI-friendly <see cref="IOAuth2TokenClient"/> backed by a shared <see cref="HttpClient"/>.</summary>
public sealed class OAuth2TokenClientService(HttpClient http) : IOAuth2TokenClient
{
    public Task<OAuth2TokenResult> RequestTokenAsync(
        AuthDef auth,
        EnvironmentSet? env,
        string? authorizationCode = null,
        string? codeVerifier = null,
        CancellationToken ct = default) =>
        OAuth2TokenClient.RequestTokenAsync(auth, env, authorizationCode, codeVerifier, http, ct);
}

/// <summary>
/// Acquires OAuth 2.0 access tokens for Client Credentials, Password Credentials,
/// Authorization Code (with or without PKCE), and Refresh Token flows.
/// </summary>
public static class OAuth2TokenClient
{
    public static string BuildAuthorizationUrl(AuthDef auth, EnvironmentSet? env, out string? codeVerifier)
    {
        codeVerifier = null;
        var authUrl = Resolve(auth.OAuth2AuthUrl, env).Trim();
        var clientId = Resolve(auth.OAuth2ClientId, env).Trim();
        var redirectUrl = Resolve(auth.OAuth2RedirectUrl, env).Trim();
        var scope = Resolve(auth.OAuth2Scope, env).Trim();
        var state = Resolve(auth.OAuth2State, env).Trim();
        var grant = (auth.OAuth2GrantType ?? "").Trim().ToLowerInvariant();

        var pairs = new List<(string Key, string Value)>
        {
            ("response_type", grant == "implicit" ? "token" : "code"),
            ("client_id", clientId),
        };
        if (redirectUrl.Length > 0) pairs.Add(("redirect_uri", redirectUrl));
        if (scope.Length > 0) pairs.Add(("scope", scope));
        if (state.Length > 0) pairs.Add(("state", state));

        if (grant == "authorization_code_with_pkce")
        {
            codeVerifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
            pairs.Add(("code_challenge", challenge));
            pairs.Add(("code_challenge_method", "S256"));
        }

        var query = string.Join("&", pairs.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        return RequestBuilder.AppendQuery(authUrl, query);
    }

    public static async Task<OAuth2TokenResult> RequestTokenAsync(
        AuthDef auth,
        EnvironmentSet? env,
        string? authorizationCode = null,
        string? codeVerifier = null,
        HttpClient? http = null,
        CancellationToken ct = default)
    {
        var tokenUrl = Resolve(auth.OAuth2TokenUrl, env).Trim();
        if (string.IsNullOrWhiteSpace(tokenUrl))
            return new(false, "", "", "", null, "Access Token URL is required.");

        var grant = (auth.OAuth2GrantType ?? "client_credentials").Trim().ToLowerInvariant();
        var clientId = Resolve(auth.OAuth2ClientId, env).Trim();
        var clientSecret = Resolve(auth.OAuth2ClientSecret, env);
        var scope = Resolve(auth.OAuth2Scope, env).Trim();
        var redirectUrl = Resolve(auth.OAuth2RedirectUrl, env).Trim();
        var clientInHeader = !string.Equals(auth.OAuth2ClientAuth, "body", StringComparison.OrdinalIgnoreCase);

        var form = new List<KeyValuePair<string, string>>();
        switch (grant)
        {
            case "client_credentials":
                form.Add(new("grant_type", "client_credentials"));
                break;
            case "password" or "password_credentials":
                form.Add(new("grant_type", "password"));
                form.Add(new("username", Resolve(auth.OAuth2Username, env)));
                form.Add(new("password", Resolve(auth.OAuth2Password, env)));
                break;
            case "authorization_code" or "authorization_code_with_pkce":
                form.Add(new("grant_type", "authorization_code"));
                form.Add(new("code", authorizationCode ?? ""));
                if (redirectUrl.Length > 0) form.Add(new("redirect_uri", redirectUrl));
                if (!string.IsNullOrEmpty(codeVerifier)) form.Add(new("code_verifier", codeVerifier));
                break;
            case "refresh_token":
                form.Add(new("grant_type", "refresh_token"));
                form.Add(new("refresh_token", Resolve(auth.OAuth2RefreshToken, env)));
                break;
            default:
                return new(false, "", "", "", null, $"Grant type '{grant}' does not use a token endpoint.");
        }

        if (scope.Length > 0) form.Add(new("scope", scope));
        if (!clientInHeader || clientSecret.Length == 0)
        {
            if (clientId.Length > 0) form.Add(new("client_id", clientId));
            if (!clientInHeader && clientSecret.Length > 0) form.Add(new("client_secret", clientSecret));
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, tokenUrl)
        {
            Content = new FormUrlEncodedContent(form),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (clientInHeader && clientId.Length > 0)
        {
            var creds = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}"));
            req.Headers.Authorization = new("Basic", creds);
        }

        using var owned = http == null ? new HttpClient() : null;
        var client = http ?? owned!;
        try
        {
            using var res = await client.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (!res.IsSuccessStatusCode)
            {
                var err = root.TryGetProperty("error", out var e) ? e.GetString() : $"HTTP {(int)res.StatusCode}";
                var desc = root.TryGetProperty("error_description", out var d) ? d.GetString() : null;
                return new(false, "", "", "", null, string.IsNullOrWhiteSpace(desc) ? err ?? "Token request failed." : $"{err}: {desc}");
            }

            var accessToken = root.TryGetProperty("access_token", out var at) ? at.GetString() ?? "" : "";
            var tokenType = root.TryGetProperty("token_type", out var tt) ? tt.GetString() ?? "Bearer" : "Bearer";
            var refreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() ?? "" : "";
            int? expiresIn = root.TryGetProperty("expires_in", out var ei) && ei.ValueKind == JsonValueKind.Number && ei.TryGetInt32(out var exp) ? exp : null;

            if (string.IsNullOrEmpty(accessToken))
                return new(false, "", "", "", null, "Token response did not contain access_token.");

            return new(true, accessToken, tokenType, refreshToken, expiresIn, "");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or UriFormatException)
        {
            return new(false, "", "", "", null, ex.Message);
        }
    }

    static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
