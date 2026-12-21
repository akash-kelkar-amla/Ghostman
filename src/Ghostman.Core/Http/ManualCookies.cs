using System.Net;

namespace Ghostman.Core.Http;

/// <summary>
/// Adds and edits cookies by hand (#244, ADR 0077). A cookie is typed as a Set-Cookie line for a domain, as in Postman's
/// cookie editor ("sid=abc; Path=/; Expires=...; Secure; HttpOnly"), and the jar's own parser reads it.
/// </summary>
public static class ManualCookies
{
    /// <summary>The cookie as the Set-Cookie line that would put it back in the jar as it is.</summary>
    public static string Format(CookieContainer jar, Cookie c)
    {
        var line = $"{c.Name}={c.Value}; Path={c.Path}";
        if (!IsHostOnly(jar, c)) line += $"; Domain={c.Domain.TrimStart('.')}";
        if (c.Expires != DateTime.MinValue) line += $"; Expires={c.Expires.ToUniversalTime():R}";
        if (c.Secure) line += "; Secure";
        if (c.HttpOnly) line += "; HttpOnly";
        return line;
    }

    /// <summary>
    /// Puts the cookie(s) of <paramref name="setCookie"/> in the jar for <paramref name="domain"/>, replacing
    /// <paramref name="replacing"/> when one is being edited. Returns what is wrong, or null; on an error the jar is unchanged.
    /// </summary>
    public static string? Set(CookieContainer jar, string domain, string setCookie, Cookie? replacing = null)
    {
        domain = domain.Trim().TrimStart('.');
        if (domain.Length == 0 || Uri.CheckHostName(domain) == UriHostNameType.Unknown) return "Enter a domain, such as example.com.";
        var uri = new Uri($"https://{domain}/");
        var line = setCookie.Trim();

        var check = new CookieContainer();   // read it apart first, so a bad line leaves the jar as it was
        try { check.SetCookies(uri, line); }
        catch (CookieException) { return $"Not a cookie for {domain}. Write it as name=value; Path=/ (a Domain attribute must match {domain})."; }
        if (check.Count == 0) return "Write the cookie as name=value, with an expiry date that has not passed.";

        if (replacing != null) replacing.Expired = true;   // CookieContainer has no Remove; the jar drops expired cookies
        jar.SetCookies(uri, line);
        return null;
    }

    /// <summary>
    /// Whether the cookie was set without a Domain attribute (sent to its host only). <see cref="Cookie.Domain"/> shows both
    /// kinds alike; only whether the jar would also send it to a subdomain tells them apart.
    /// </summary>
    public static bool IsHostOnly(CookieContainer jar, Cookie c)
    {
        if (!Uri.TryCreate($"https://ghostman-probe.{c.Domain.TrimStart('.')}{(c.Path.StartsWith('/') ? c.Path : "/")}", UriKind.Absolute, out var probe)) return true;
        return !jar.GetCookies(probe).Any(o => o.Name == c.Name && o.Path == c.Path && o.Value == c.Value);
    }
}
