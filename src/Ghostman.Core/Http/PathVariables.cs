using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>
/// Postman-style path variables (ADR 0025): a <c>/:name</c> segment in the URL is filled from the request's
/// Path Params when sent. A port (<c>host:8080</c>) is not one, because it does not follow a slash.
/// </summary>
public static partial class PathVariables
{
    [GeneratedRegex(@"(?<=/):([A-Za-z_][A-Za-z0-9_\-]*)")]
    private static partial Regex Segment();

    static IEnumerable<Match> Matches(string url)
    {
        var q = url.IndexOf('?');
        return Segment().Matches(q < 0 ? url : url[..q]);
    }

    /// <summary>The <c>:name</c> segments of the URL's path, in order, each once. The query string is ignored.</summary>
    public static IReadOnlyList<string> Names(string url) => [.. Matches(url).Select(m => m.Groups[1].Value).Distinct()];

    /// <summary>
    /// Colour tokens for the URL box: each <c>:name</c> segment (colon included) is a <see cref="JsonTokenKind.Variable"/>
    /// when its Path Params row has a value, else a <see cref="JsonTokenKind.MissingVariable"/> - it would be sent as typed.
    /// </summary>
    public static IReadOnlyList<JsonToken> Tokens(string url, IEnumerable<KeyValue> rows)
    {
        var filled = rows.Where(r => r.Value != "").Select(r => r.Key).ToHashSet();
        return [.. Matches(url).Select(m => new JsonToken(m.Index, m.Length,
            filled.Contains(m.Groups[1].Value) ? JsonTokenKind.Variable : JsonTokenKind.MissingVariable))];
    }

    /// <summary>
    /// Makes <paramref name="rows"/> list exactly the URL's path variables, in URL order, keeping the values already typed.
    /// Changes the list in place (only when needed) so a grid bound to it keeps its rows.
    /// </summary>
    public static void Sync(string url, ObservableCollection<KeyValue> rows)
    {
        var names = Names(url);
        if (rows.Select(r => r.Key).SequenceEqual(names)) return;
        var old = rows.ToList();
        rows.Clear();
        foreach (var name in names)
            rows.Add(old.FirstOrDefault(r => r.Key == name) ?? new KeyValue { Key = name });
    }

    /// <summary>Replaces each <c>:name</c> in the path with its (escaped) value; a name without a value stays as typed, like Postman.</summary>
    public static string Apply(string url, IEnumerable<KeyValue> rows, Func<string, string> resolve)
    {
        var values = rows.Where(r => r.Key != "" && r.Value != "").GroupBy(r => r.Key).ToDictionary(g => g.Key, g => resolve(g.First().Value));
        if (values.Count == 0) return url;
        var q = url.IndexOf('?');
        var path = q < 0 ? url : url[..q];
        return Segment().Replace(path, m => values.TryGetValue(m.Groups[1].Value, out var v) ? Uri.EscapeDataString(v) : m.Value) + (q < 0 ? "" : url[q..]);
    }
}
