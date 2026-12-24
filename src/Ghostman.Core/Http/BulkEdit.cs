using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

public static class BulkEdit
{
    public static string ToText(IEnumerable<KeyValue> rows) =>
        string.Join("\n", rows
            .Where(r => !string.IsNullOrWhiteSpace(r.Key) || !string.IsNullOrWhiteSpace(r.Value))
            .Select(r => $"{(r.Enabled ? "" : "//")}{r.Key}:{r.Value}"));

    /// <summary>One row per "key:value" line; "//" in front switches the row off. Descriptions come from <paramref name="existing"/>, by key.</summary>
    public static List<KeyValue> Parse(string? text, IEnumerable<KeyValue>? existing = null)
    {
        var known = existing?.ToList() ?? [];
        var result = new List<KeyValue>();
        foreach (var raw in (text ?? "").Split(['\r', '\n']))
        {
            var line = raw.Trim();
            var enabled = !line.StartsWith("//");
            if (!enabled) line = line[2..].TrimStart();
            if (line == "") continue;

            var colon = line.IndexOf(':');
            var key = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? "" : line[(colon + 1)..];
            result.Add(new KeyValue
            {
                Key = key,
                Value = value.StartsWith(' ') ? value[1..] : value,
                Enabled = enabled,
                Description = known.FirstOrDefault(e => e.Key == key)?.Description ?? "",
            });
        }
        return result;
    }
}
