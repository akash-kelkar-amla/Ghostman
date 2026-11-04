namespace Ghostman.Core.Http;

/// <summary>Header names to offer while a header key is typed: the ones already used in the user's requests, then the common ones.</summary>
public static class HeaderNames
{
    public static readonly IReadOnlyList<string> Common =
    [
        "A-IM", "Accept", "Accept-Charset", "Accept-Datetime", "Accept-Encoding", "Accept-Language",
        "Access-Control-Request-Headers", "Access-Control-Request-Method", "Authorization", "Cache-Control",
        "Connection", "Content-Disposition", "Content-Encoding", "Content-Language", "Content-Length", "Content-MD5",
        "Content-Type", "Cookie", "Date", "DNT", "Expect", "Forwarded", "From", "Host", "If-Match",
        "If-Modified-Since", "If-None-Match", "If-Range", "If-Unmodified-Since", "Max-Forwards", "Origin", "Pragma",
        "Prefer", "Proxy-Authorization", "Range", "Referer", "TE", "Trailer", "Transfer-Encoding", "Upgrade",
        "User-Agent", "Via", "Warning", "X-API-Key", "X-Correlation-ID", "X-CSRF-Token", "X-Forwarded-For",
        "X-Forwarded-Host", "X-Forwarded-Proto", "X-HTTP-Method-Override", "X-Request-ID", "X-Requested-With",
    ];

    /// <summary>
    /// Names matching <paramref name="typed"/>: starts-with matches before contains matches, used names before common
    /// ones within each, case-insensitive and without duplicates or the typed text itself. Nothing for blank input.
    /// </summary>
    public static IReadOnlyList<string> Suggest(string typed, IEnumerable<string> used)
    {
        typed = typed.Trim();
        if (typed.Length == 0) return [];
        var all = used.Select(n => n.Trim()).Where(n => n.Length > 0 && !n.Contains("{{")).Concat(Common)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return [.. all.Where(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .Concat(all.Where(n => n.IndexOf(typed, 1, StringComparison.OrdinalIgnoreCase) > 0))
            .Where(n => !n.Equals(typed, StringComparison.OrdinalIgnoreCase))
            .Distinct()];
    }
}
