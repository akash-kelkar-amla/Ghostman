using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghostman.Core.Models;
using static Ghostman.Core.Variables.VariableResolver;

namespace Ghostman.Core.Http;

/// <summary>
/// Result of an OAuth 2.0 token request.
/// </summary>
public record OAuth2TokenResult(bool Success, string AccessToken, string TokenType, string RefreshToken, string Error);

/// <summary>Abstraction for OAuth 2.0 token acquisition so Views/ViewModels reuse a managed <see cref="HttpClient"/> (ADR 0092).</summary>
public interface IOAuth2TokenClient
{
    Task<OAuth2TokenResult> RequestTokenAsync(
        AuthDef auth,
        EnvironmentSet? env,
        CancellationToken ct = default);
}

/// <summary>DI-friendly <see cref="IOAuth2TokenClient"/> backed by a shared <see cref="HttpClient"/>.</summary>
public sealed class OAuth2TokenClientService(HttpClient http) : IOAuth2TokenClient
{
    public Task<OAuth2TokenResult> RequestTokenAsync(
        AuthDef auth,
        EnvironmentSet? env,
        CancellationToken ct = default) =>
        OAuth2TokenClient.RequestTokenAsync(auth, env, http, ct);
}

/// <summary>
/// Acquires OAuth 2.0 access tokens for the Client Credentials, Password Credentials and Refresh Token flows.
/// Authorization Code needs a browser sign-in, which does not exist yet.
/// </summary>
public static class OAuth2TokenClient
{
    public static async Task<OAuth2TokenResult> RequestTokenAsync(
        AuthDef auth,
        EnvironmentSet? env,
        HttpClient? http = null,
        CancellationToken ct = default)
    {
        var tokenUrl = Resolve(auth.OAuth2TokenUrl, env).Trim();
        if (string.IsNullOrWhiteSpace(tokenUrl))
            return new(false, "", "", "", "Access Token URL is required.");

        var grant = (auth.OAuth2GrantType ?? "client_credentials").Trim().ToLowerInvariant();
        var clientId = Resolve(auth.OAuth2ClientId, env).Trim();
        var clientSecret = Resolve(auth.OAuth2ClientSecret, env);
        var scope = Resolve(auth.OAuth2Scope, env).Trim();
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
                return new(false, "", "", "", "Getting a token with an authorization code is not supported yet. Paste an access token instead.");
            case "refresh_token":
                form.Add(new("grant_type", "refresh_token"));
                form.Add(new("refresh_token", Resolve(auth.OAuth2RefreshToken, env)));
                break;
            default:
                return new(false, "", "", "", $"Grant type '{grant}' does not use a token endpoint.");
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
                return new(false, "", "", "", string.IsNullOrWhiteSpace(desc) ? err ?? "Token request failed." : $"{err}: {desc}");
            }

            var accessToken = root.TryGetProperty("access_token", out var at) ? at.GetString() ?? "" : "";
            var tokenType = root.TryGetProperty("token_type", out var tt) ? tt.GetString() ?? "Bearer" : "Bearer";
            var refreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() ?? "" : "";

            if (string.IsNullOrEmpty(accessToken))
                return new(false, "", "", "", "Token response did not contain access_token.");

            return new(true, accessToken, tokenType, refreshToken, "");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or UriFormatException)
        {
            return new(false, "", "", "", ex.Message);
        }
    }
}
