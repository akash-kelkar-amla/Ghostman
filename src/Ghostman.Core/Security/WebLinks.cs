namespace Ghostman.Core.Security;

/// <summary>
/// The check every URL passes before the app hands it to the OS shell or loads it in the preview (issue #235,
/// ADR 0075): only absolute http / https URLs, so <c>file:</c>, UNC paths, <c>javascript:</c> and custom protocols
/// are never opened or fetched.
/// </summary>
public static class WebLinks
{
    /// <summary>The URL when it is an absolute http or https URL; otherwise null.</summary>
    public static Uri? Web(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? u : null;

    /// <summary>The release page of an update: https on github.com only; otherwise null.</summary>
    public static Uri? UpdatePage(string? url) =>
        Web(url) is { } u && u.Scheme == Uri.UriSchemeHttps && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ? u : null;
}
