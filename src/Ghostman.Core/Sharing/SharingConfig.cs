using System.Text.Json;

namespace Ghostman.Core.Sharing;

/// <summary>
/// Where the sharing server is and how to sign in to it (ADR 0033): any OpenID Connect issuer and the desktop
/// client registered there. <see cref="Redirect"/> is the callback address, with {0} for the port.
/// </summary>
public record SharingConfig(string Server, string Issuer, string ClientId, string Scope, string? Audience = null,
    string Redirect = SharingConfig.LoopbackRedirect)
{
    public const string LoopbackRedirect = "http://127.0.0.1:{0}/callback";

    /// <summary>
    /// Built-in configuration for the Ghostman hosted service (ADR 0033, ADR 0070): used when no
    /// <c>sharing.json</c> override is present. Constructing or using this makes no network call until sign-in.
    /// </summary>
    public static readonly SharingConfig Hosted = new(
        Server: "https://ghostman-api.azurewebsites.net",
        Issuer: "https://dev-odfsvxv3n6n4zi14.us.auth0.com/",
        ClientId: "Ke3K9LeNVCzIUGqELuMrA5wTnO2GhYUG",
        Scope: "profile email",
        Audience: "https://api.ghostman.dev");

    /// <summary>Public URLs for the server's Terms of Service and Privacy Policy (RQ-L5).</summary>
    public string TermsUrl => Server.TrimEnd('/') + "/legal/terms";
    public string PrivacyUrl => Server.TrimEnd('/') + "/legal/privacy";

    /// <summary>%APPDATA%\Ghostman\sharing.json, or the file named by GHOSTMAN_SHARING.</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("GHOSTMAN_SHARING") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ghostman", "sharing.json");

    record Stored(string? Server, string? Issuer, string? TenantId, string? ClientId, string? Scope, string? Audience);

    /// <summary>
    /// Loads sharing config from <paramref name="path"/> (or <c>GHOSTMAN_SHARING</c>), then
    /// <c>appsettings.{env}.json</c> / <c>appsettings.json</c> in <see cref="AppContext.BaseDirectory"/>,
    /// then <see cref="DefaultPath"/>, falling back to <see cref="Hosted"/> (ADR 0033 point 5).
    /// </summary>
    public static SharingConfig LoadOrDefault(string? path = null)
    {
        if (path != null) return Load(path) ?? Hosted;
        if (Environment.GetEnvironmentVariable("GHOSTMAN_SHARING") is { Length: > 0 } custom)
            return Load(custom) ?? Hosted;
        return LoadFromAppSettings() ?? Load(DefaultPath) ?? Hosted;
    }

    /// <summary>Reads the <c>Sharing</c> section from <c>appsettings.{env}.json</c> or <c>appsettings.json</c>.</summary>
    public static SharingConfig? LoadFromAppSettings(string? baseDir = null, string? environment = null)
    {
        var dir = baseDir ?? AppContext.BaseDirectory;
        var env = environment
            ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(env))
            candidates.Add(Path.Combine(dir, $"appsettings.{env}.json"));
        candidates.Add(Path.Combine(dir, "appsettings.json"));

        foreach (var file in candidates)
        {
            if (!File.Exists(file)) continue;
            if (LoadAppSettingsFile(file) is { } cfg) return cfg;
        }
        return null;
    }

    static SharingConfig? LoadAppSettingsFile(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            if (!doc.RootElement.TryGetProperty("Sharing", out var sec) || sec.ValueKind != JsonValueKind.Object)
                return null;
            var c = sec.Deserialize<Stored>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (c is not { Server.Length: > 0 }) return null;

            var entra = string.IsNullOrEmpty(c.Issuer) && !string.IsNullOrEmpty(c.TenantId);
            var issuer = entra ? $"https://login.microsoftonline.com/{c.TenantId}/v2.0" : (c.Issuer ?? Hosted.Issuer);
            var clientId = string.IsNullOrEmpty(c.ClientId) ? Hosted.ClientId : c.ClientId;
            var scope = string.IsNullOrEmpty(c.Scope) ? Hosted.Scope : c.Scope;
            var audience = c.Audience ?? Hosted.Audience;
            return Safe(c.Server) && Safe(issuer)
                ? new(c.Server, issuer, clientId, scope, audience, entra ? "http://localhost:{0}" : LoopbackRedirect)
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The configuration, or null when the file is missing, unreadable or incomplete (sharing is then switched off).</summary>
    public static SharingConfig? Load(string path)
    {
        try
        {
            var c = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (c is not { Server.Length: > 0, ClientId.Length: > 0, Scope.Length: > 0 }) return null;
            // A file written for the Entra-only sign-in names a tenant: that is Entra as the issuer, with the
            // callback address those app registrations already have.
            var entra = string.IsNullOrEmpty(c.Issuer) && !string.IsNullOrEmpty(c.TenantId);
            var issuer = entra ? $"https://login.microsoftonline.com/{c.TenantId}/v2.0" : c.Issuer;
            return Safe(c.Server) && Safe(issuer)
                ? new(c.Server, issuer!, c.ClientId, c.Scope, c.Audience, entra ? "http://localhost:{0}" : LoopbackRedirect)
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    static bool Safe(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsSafe(uri);

    /// <summary>Tokens may only travel over https; plain http only to a loopback host (a local dev server).</summary>
    public static bool IsSafe(Uri server) =>
        server.Scheme == Uri.UriSchemeHttps || (server.Scheme == Uri.UriSchemeHttp && server.IsLoopback);
}

/// <summary>The signed-in account behind the sharing client.</summary>
public interface ISignIn
{
    /// <summary>Display name of the signed-in account; null when nobody is signed in.</summary>
    string? Account { get; }
    /// <summary>Interactive sign-in (opens the system browser).</summary>
    Task SignInAsync();
    /// <summary>An access token without any prompt; throws <see cref="NotSignedInException"/> when the user has to sign in first.</summary>
    Task<string> TokenAsync();
    /// <summary>The issuer of the signed-in account; with <see cref="Subject"/> it names the account's profile (ADR 0034).</summary>
    string Issuer { get; }
    /// <summary>The issuer's id for the signed-in account; null when nobody is signed in or the issuer did not say.</summary>
    string? Subject { get; }
    /// <summary>Writes the current sign-in to another profile's session file, encrypted with that profile's key.</summary>
    void Remember(string sessionPath, Storage.IDeviceKeyStore keys);
    /// <summary>Forgets the sign-in in this process and in its own session file.</summary>
    void SignOut();
    /// <summary>Revokes the sign-in at the issuer where it can (best effort), then does <see cref="SignOut"/>.</summary>
    Task SignOutAsync();
}

public class NotSignedInException() : Exception("Sign in to sync shared collections.");
