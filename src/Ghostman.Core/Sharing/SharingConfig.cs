using System.Text.Json;

namespace Ghostman.Core.Sharing;

/// <summary>Where the sharing server is and how to sign in to it (Entra app registration of the desktop client).</summary>
public record SharingConfig(string Server, string TenantId, string ClientId, string Scope)
{
    /// <summary>%APPDATA%\Ghostman\sharing.json, or the file named by GHOSTMAN_SHARING.</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("GHOSTMAN_SHARING") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ghostman", "sharing.json");

    /// <summary>The configuration, or null when the file is missing, unreadable or incomplete (sharing is then switched off).</summary>
    public static SharingConfig? Load(string path)
    {
        try
        {
            var c = JsonSerializer.Deserialize<SharingConfig>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return c is { Server.Length: > 0, TenantId.Length: > 0, ClientId.Length: > 0, Scope.Length: > 0 } && Uri.TryCreate(c.Server, UriKind.Absolute, out var server) && IsSafe(server) ? c : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The bearer token may only travel over https; plain http only to a loopback host (a local dev server).</summary>
    public static bool IsSafe(Uri server) =>
        server.Scheme == Uri.UriSchemeHttps || (server.Scheme == Uri.UriSchemeHttp && server.IsLoopback);
}

/// <summary>The signed-in Entra account behind the sharing client.</summary>
public interface ISignIn
{
    /// <summary>Display name of the signed-in account; null when nobody is signed in.</summary>
    string? Account { get; }
    /// <summary>Interactive sign-in (opens the system browser).</summary>
    Task SignInAsync();
    /// <summary>An access token without any prompt; throws <see cref="NotSignedInException"/> when the user has to sign in first.</summary>
    Task<string> TokenAsync();
}

public class NotSignedInException() : Exception("Sign in to sync shared collections.");
