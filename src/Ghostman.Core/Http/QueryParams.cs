using System.Collections.ObjectModel;
using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>
/// Two-way sync between a request URL's query string and its <see cref="RequestDef.Params"/> rows (BL-08).
/// </summary>
public static class QueryParams
{
    /// <summary>
    /// Splits <paramref name="url"/> into base (before ? or #), query (between ? and #, or null if no ?), and #fragment.
    /// Whitespace around the whole URL is not part of it: "?a=1   " is a = "1", as Send trims the URL (#211).
    /// </summary>
    public static (string Base, string? Query, string Fragment) SplitUrl(string url)
    {
        url = url?.Trim() ?? "";
        if (url.Length == 0) return ("", null, "");
        var hash = url.IndexOf('#');
        var (beforeHash, fragment) = hash < 0 ? (url, "") : (url[..hash], url[hash..]);
        var q = beforeHash.IndexOf('?');
        return q < 0 ? (beforeHash, null, fragment) : (beforeHash[..q], beforeHash[(q + 1)..], fragment);
    }

    /// <summary>Parses a raw query string (without leading ?) into (Key, Value) pairs.</summary>
    public static List<(string Key, string Value)> Parse(string? query)
    {
        var result = new List<(string Key, string Value)>();
        if (string.IsNullOrEmpty(query)) return result;

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            result.Add(eq < 0
                ? (pair, "")
                : (pair[..eq], pair[(eq + 1)..]));
        }
        return result;
    }

    /// <summary>Formats enabled params with non-empty keys as <c>key=value&amp;...</c>.</summary>
    public static string Format(IEnumerable<KeyValue> rows) =>
        string.Join('&', rows
            .Where(p => p.Enabled && p.Key.Length > 0)
            .Select(p => $"{p.Key}={p.Value}"));

    /// <summary>
    /// True when <paramref name="query"/> holds the same enabled params as <paramref name="rows"/>, in order, even when it is
    /// written differently (<c>?flag</c> for <c>flag=</c>, a stray <c>&amp;</c>). Then the rows alone are the query (#210).
    /// </summary>
    public static bool Mirrors(string? query, IEnumerable<KeyValue> rows) =>
        query != null && (query == Format(rows) ||
            Parse(query).Where(p => p.Key.Length > 0)
                .SequenceEqual(rows.Where(r => r.Enabled && r.Key.Length > 0).Select(r => (r.Key, r.Value))));

    /// <summary>Replaces the query string of <paramref name="url"/> with the enabled <paramref name="rows"/>, preserving any #fragment.</summary>
    public static string ApplyToUrl(string url, IEnumerable<KeyValue> rows)
    {
        var (basePart, _, fragment) = SplitUrl(url);
        var query = Format(rows);
        return query.Length == 0 ? basePart + fragment : $"{basePart}?{query}{fragment}";
    }

    /// <summary>
    /// Updates <paramref name="rows"/> to match the query string of <paramref name="url"/>,
    /// preserving disabled rows and existing descriptions where keys match.
    /// </summary>
    public static void SyncFromUrl(string url, ObservableCollection<KeyValue> rows)
    {
        var (_, query, _) = SplitUrl(url);
        var pairs = Parse(query);

        var enabled = rows.Where(r => r.Enabled && (r.Key.Length > 0 || r.Value.Length > 0)).ToList();

        // Same keys in the same order: only values can differ, so update in place without collection churn.
        if (enabled.Select(r => r.Key).SequenceEqual(pairs.Select(p => p.Key)))
        {
            for (var i = 0; i < pairs.Count; i++)
                enabled[i].Value = pairs[i].Value;
            return;
        }

        var next = new List<KeyValue>();
        foreach (var (key, value) in pairs)
        {
            var row = enabled.Find(r => r.Key == key) ?? new KeyValue { Key = key };
            enabled.Remove(row);
            row.Value = value;
            next.Add(row);
        }
        next.AddRange(rows.Where(r => !r.Enabled));

        rows.Clear();
        foreach (var row in next) rows.Add(row);
    }

    /// <summary>
    /// Reconciles <paramref name="url"/> and <paramref name="rows"/> when loading or importing a request:
    /// populates <paramref name="rows"/> from <paramref name="url"/> if <paramref name="rows"/> is empty,
    /// or appends <paramref name="rows"/> to <paramref name="url"/> if <paramref name="url"/> has no query string.
    /// </summary>
    public static string ReconcileOnLoad(string url, ObservableCollection<KeyValue> rows)
    {
        var (_, query, _) = SplitUrl(url);
        var urlPairs = Parse(query);
        var hasEnabledRows = rows.Any(p => p.Enabled && p.Key.Length > 0);

        if (urlPairs.Count == 0) return hasEnabledRows ? ApplyToUrl(url, rows) : url;
        if (rows.Count > 0 && Mirrors(query, rows)) return url;
        if (!hasEnabledRows)
        {
            SyncFromUrl(url, rows);
            return url;
        }

        // Legacy request with separate URL query and Params rows: merge URL query rows first so nothing is lost.
        var insertAt = 0;
        foreach (var (key, value) in urlPairs)
            rows.Insert(insertAt++, new KeyValue { Key = key, Value = value });
        return ApplyToUrl(url, rows);
    }
}
