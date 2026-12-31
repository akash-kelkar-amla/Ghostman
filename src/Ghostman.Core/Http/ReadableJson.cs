using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ghostman.Core.Http;

/// <summary>
/// JSON written for people to read (Pretty view, Copy, Beautify, the tree, the code dialog): quotes as \" and every
/// character kept as typed. The relaxed encoder keeps é and 東京 but still writes characters outside the Basic
/// Multilingual Plane (emoji) as a surrogate-pair escape such as 😀, so those are turned back here (#181).
/// The text goes to a text box or code, never into HTML, so the relaxed escaping is safe.
/// </summary>
public static partial class ReadableJson
{
    static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static readonly JsonSerializerOptions[] Indented = [.. Enumerable.Range(0, 11).Select(n => new JsonSerializerOptions(Compact) { WriteIndented = true, IndentSize = n })];

    /// <summary>On one line, or indented by <paramref name="indent"/> (0 to 10) spaces per level.</summary>
    public static string Serialize<T>(T value, int? indent = null) => Unescape(JsonSerializer.Serialize(value, indent is { } n ? Indented[n] : Compact));

    // An escaped high surrogate followed by an escaped low one, not preceded by an odd number of backslashes: a typed
    // "\\uD83D" (backslash, then the letters) stays as it is.
    [GeneratedRegex(@"(?<!\\)((?:\\\\)*)\\u(D[89AB][0-9A-F]{2})\\u(D[C-F][0-9A-F]{2})", RegexOptions.IgnoreCase)]
    private static partial Regex SurrogatePair();

    static string Unescape(string json) => !json.Contains("\\uD", StringComparison.OrdinalIgnoreCase) ? json
        : SurrogatePair().Replace(json, m => m.Groups[1].Value + (char)Convert.ToInt32(m.Groups[2].Value, 16) + (char)Convert.ToInt32(m.Groups[3].Value, 16));
}
