using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ghostman.Core.Storage;

namespace Ghostman.Core.Sharing;

/// <summary>
/// Sign-in against any OpenID Connect issuer (ADR 0033): authorization code with PKCE in the system browser, the
/// answer coming back to a loopback listener. The refresh token is remembered in <c>session.json</c>, encrypted
/// with the device key (ADR 0034); the access token is only ever in memory.
/// </summary>
public class OidcSignIn : ISignIn
{
    /// <summary>The loopback ports tried in order. Each must be registered at the issuer as a callback URL (ADR 0033, point 4).</summary>
    public static readonly int[] DefaultPorts = [17823, 27823, 37823];

    static readonly TimeSpan Margin = TimeSpan.FromSeconds(60); // renew this long before the access token runs out

    readonly SharingConfig config;
    readonly HttpClient http;
    readonly Action<string> openBrowser;
    readonly string? sessionPath;
    readonly IDeviceKeyStore keys;
    readonly Func<DateTime> now;
    readonly int[] ports;
    readonly TimeSpan wait;
    readonly SemaphoreSlim gate = new(1, 1); // refresh tokens rotate: two renewals at once would look like theft

    string? refreshToken, accessToken, subject;
    DateTime expires;
    Endpoints? endpoints;

    /// <param name="openBrowser">Opens a URL in the system browser; set by the front end.</param>
    /// <param name="sessionPath">Where the sign-in is remembered, in the profile folder; null remembers it nowhere (the local profile, ADR 0034 point 1).</param>
    /// <param name="wait">How long to wait for the browser to come back; five minutes by default.</param>
    public OidcSignIn(SharingConfig config, HttpClient http, Action<string> openBrowser, string? sessionPath, IDeviceKeyStore keys,
        Func<DateTime>? now = null, int[]? ports = null, TimeSpan? wait = null)
    {
        (this.config, this.http, this.openBrowser, this.sessionPath, this.keys) = (config, http, openBrowser, sessionPath, keys);
        this.now = now ?? (() => DateTime.UtcNow);
        this.ports = ports ?? DefaultPorts;
        this.wait = wait ?? TimeSpan.FromMinutes(5);
        LoadSession();
    }

    public string? Account { get; private set; }
    public string Issuer => config.Issuer;
    public string? Subject => subject;

    /// <summary>The access token was refused by the server: the next <see cref="TokenAsync"/> renews it instead of handing it out again.</summary>
    public void Rejected() => accessToken = null;

    public async Task SignInAsync()
    {
        var at = await Discover();
        using var listener = Listen(out var port);
        var redirect = string.Format(config.Redirect, port);
        var verifier = Random(32);
        var state = Random(16);

        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = config.ClientId,
            ["redirect_uri"] = redirect,
            ["scope"] = $"openid offline_access {config.Scope}",
            ["state"] = state,
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
            ["prompt"] = "login",
        };
        if (!string.IsNullOrEmpty(config.Audience)) query["audience"] = config.Audience;
        openBrowser(at.Authorize + (at.Authorize.Contains('?') ? "&" : "?") + Form(query));

        var code = await WaitForCode(listener, state);
        await gate.WaitAsync();
        try
        {
            Accept(await Token(at, new()
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirect,
                ["client_id"] = config.ClientId,
                ["code_verifier"] = verifier,
            }));
        }
        finally { gate.Release(); }
    }

    public async Task<string> TokenAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (accessToken != null && now() < expires - Margin) return accessToken;
            if (refreshToken == null) throw new NotSignedInException();
            var at = await Discover();
            JsonElement answer;
            try
            {
                answer = await Token(at, new()
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refreshToken,
                    ["client_id"] = config.ClientId,
                });
            }
            catch (SignInFailedException)
            {
                // Revoked, expired or used twice (ADR 0034, point 6): the session is over, the data is not touched.
                Forget();
                throw new NotSignedInException();
            }
            Accept(answer);
            return accessToken!;
        }
        finally { gate.Release(); }
    }

    // ---- the issuer ----

    record Endpoints(string Authorize, string Token, string? Revoke);

    async Task<Endpoints> Discover()
    {
        if (endpoints != null) return endpoints;
        using var res = await http.GetAsync(config.Issuer.TrimEnd('/') + "/.well-known/openid-configuration");
        res.EnsureSuccessStatusCode(); // an issuer that is down is "offline", not a refusal
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var found = new Endpoints(Text(doc.RootElement, "authorization_endpoint") ?? "", Text(doc.RootElement, "token_endpoint") ?? "",
            Text(doc.RootElement, "revocation_endpoint"));
        // The code, the verifier and the refresh token go to these addresses: never over plain http.
        if (!Safe(found.Authorize) || !Safe(found.Token)) throw new SignInFailedException("The sign-in service did not name usable https addresses.");
        if (found.Revoke != null && !Safe(found.Revoke)) found = found with { Revoke = null };
        return endpoints = found;
    }

    /// <summary>
    /// Asks the issuer to revoke the refresh token (RFC 7009) when it offers that, then forgets the sign-in (ADR 0034,
    /// point 9). Best effort: signing out offline, or from an issuer without revocation, still signs out here.
    /// </summary>
    public async Task SignOutAsync()
    {
        if (refreshToken is { } token)
        {
            try
            {
                if ((await Discover()).Revoke is { } revoke)
                    using (await http.PostAsync(revoke, new FormUrlEncodedContent(new Dictionary<string, string>
                           {
                               ["token"] = token,
                               ["token_type_hint"] = "refresh_token",
                               ["client_id"] = config.ClientId,
                           }))) { }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or SignInFailedException) { }
        }
        Forget();
    }

    static bool Safe(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && SharingConfig.IsSafe(uri);

    /// <summary>Calls the token endpoint. A refusal by the issuer is a <see cref="SignInFailedException"/>; an unreachable issuer stays an <see cref="HttpRequestException"/>.</summary>
    async Task<JsonElement> Token(Endpoints at, Dictionary<string, string> form)
    {
        using var res = await http.PostAsync(at.Token, new FormUrlEncodedContent(form));
        if ((int)res.StatusCode >= 500) res.EnsureSuccessStatusCode(); // the issuer is in trouble: offline, the session stays
        var body = await res.Content.ReadAsStringAsync();
        JsonElement json;
        try { json = JsonDocument.Parse(body).RootElement.Clone(); }
        catch (JsonException) { throw new SignInFailedException($"The sign-in service answered {(int)res.StatusCode}."); }
        if (!res.IsSuccessStatusCode || Text(json, "access_token") == null)
            throw new SignInFailedException(Text(json, "error_description") ?? Text(json, "error") ?? $"The sign-in service answered {(int)res.StatusCode}.");
        return json;
    }

    void Accept(JsonElement answer)
    {
        // A rotated refresh token is on disk before the new access token is used (ADR 0034, point 6).
        var rotated = Text(answer, "refresh_token");
        if (Text(answer, "id_token") is { } id && Claims(id) is { } claims)
        {
            subject = Text(claims, "sub") ?? subject;
            Account = Text(claims, "email") ?? Text(claims, "preferred_username") ?? Text(claims, "name") ?? subject ?? Account;
        }
        Account ??= "Signed in";
        if (rotated != null || refreshToken == null)
        {
            refreshToken = rotated;
            SaveSession();
        }
        expires = now().AddSeconds(answer.TryGetProperty("expires_in", out var s) && s.TryGetInt32(out var seconds) ? seconds : 300);
        accessToken = Text(answer, "access_token");
    }

    // The ID token came straight from the issuer over TLS, so it is read for display, not verified again.
    static JsonElement? Claims(string idToken)
    {
        var parts = idToken.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            return JsonDocument.Parse(Convert.FromBase64String(payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '='))).RootElement.Clone();
        }
        catch (Exception e) when (e is FormatException or JsonException) { return null; }
    }

    // ---- the loopback listener ----

    TcpListener Listen(out int port)
    {
        foreach (var candidate in ports)
        {
            // ponytail: IPv4 loopback only; add an IPv6 listener if a browser is ever seen resolving localhost to ::1 alone.
            var listener = new TcpListener(IPAddress.Loopback, candidate);
            try { listener.Start(); }
            catch (SocketException) { continue; }
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            return listener;
        }
        throw new SignInFailedException($"Sign-in needs one of the local ports {string.Join(", ", ports)}, and all are in use by other programs.");
    }

    async Task<string> WaitForCode(TcpListener listener, string state)
    {
        using var timeout = new CancellationTokenSource(wait);
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                using var stream = client.GetStream();
                var answer = Query(await RequestLine(stream, timeout.Token));
                // Anything that is not the answer to this sign-in (a favicon, an old tab, another program) is turned away and waiting goes on.
                if (answer.GetValueOrDefault("state") != state)
                {
                    await Reply(stream, "404 Not Found", "This page does not belong to a Ghostman sign-in in progress.");
                    continue;
                }
                if (answer.GetValueOrDefault("code") is { Length: > 0 } code)
                {
                    await Reply(stream, "200 OK", "You are signed in. You can close this tab and return to Ghostman.");
                    return code;
                }
                await Reply(stream, "200 OK", "Sign-in was not completed. You can close this tab and return to Ghostman.");
                throw new SignInFailedException(answer.GetValueOrDefault("error_description") ?? answer.GetValueOrDefault("error") ?? "The sign-in service sent no code.");
            }
        }
        catch (OperationCanceledException)
        {
            throw new SignInFailedException("The browser did not come back from signing in.");
        }
    }

    static async Task<string> RequestLine(NetworkStream stream, CancellationToken cancel)
    {
        var buffer = new byte[8192];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), cancel);
            if (n == 0) break;
            read += n;
            if (Encoding.ASCII.GetString(buffer, 0, read).Contains("\r\n")) break;
        }
        return Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n")[0];
    }

    // "GET /callback?code=..&state=.. HTTP/1.1" -> the query parameters.
    static Dictionary<string, string> Query(string requestLine)
    {
        var result = new Dictionary<string, string>();
        var parts = requestLine.Split(' ');
        var mark = parts.Length > 1 ? parts[1].IndexOf('?') : -1;
        if (mark < 0) return result;
        foreach (var pair in parts[1][(mark + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq > 0) result[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
        }
        return result;
    }

    static async Task Reply(NetworkStream stream, string status, string text)
    {
        var body = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=\"utf-8\"><title>Ghostman</title><p style=\"font:16px sans-serif;margin:3em\">{text}</p>");
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head);
        await stream.WriteAsync(body);
    }

    // ---- the remembered session ----

    record Session(string Issuer, string? Subject, string? Account, string RefreshToken);

    void LoadSession()
    {
        try
        {
            if (sessionPath == null || !File.Exists(sessionPath) || keys.Key() is not { } key) return;
            var saved = JsonSerializer.Deserialize<Session>(File.ReadAllText(sessionPath));
            // Another issuer's session, or one written with another key (a copied folder), is simply "not signed in".
            if (saved == null || saved.Issuer != config.Issuer || new SecretCipher(key).Unprotect(saved.RefreshToken) is not { } token) return;
            (refreshToken, subject, Account) = (token, saved.Subject, saved.Account ?? "Signed in");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    // Without a device key nothing is written: the sign-in then lasts until the app closes (ADR 0034, point 3).
    void SaveSession()
    {
        if (sessionPath != null) Remember(sessionPath, keys);
    }

    public void Remember(string path, IDeviceKeyStore store)
    {
        if (refreshToken == null || store.Key() is not { } key) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Session(config.Issuer, subject, Account, new SecretCipher(key).Protect(refreshToken))));
            Storage.SafeMove.Over(tmp, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still signed in for this run
    }

    public void SignOut() => Forget();

    void Forget()
    {
        (refreshToken, accessToken, subject, Account) = (null, null, null, null);
        if (sessionPath == null) return;
        try { File.Delete(sessionPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- small helpers ----

    static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static string Random(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static string Form(Dictionary<string, string> values) =>
        string.Join("&", values.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
}

/// <summary>Signing in did not complete; the message says why in the user's terms.</summary>
public class SignInFailedException(string message) : Exception(message);
