using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

public static class BulkEdit
{
    public static string ToText(IEnumerable<KeyValue> rows)
    {
        if (rows == null) return "";
        var lines = new List<string>();
        foreach (var row in rows)
        {
            if (row == null) continue;
            if (string.IsNullOrWhiteSpace(row.Key) && string.IsNullOrWhiteSpace(row.Value))
                continue;
            var prefix = row.Enabled ? "" : "//";
            lines.Add($"{prefix}{row.Key}:{row.Value}");
        }
        return string.Join("\n", lines);
    }

    public static List<KeyValue> Parse(string? text, IEnumerable<KeyValue>? existing = null)
    {
        var result = new List<KeyValue>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        var existingList = existing as IReadOnlyList<KeyValue> ?? existing?.ToList();

        using var reader = new StringReader(text);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(rawLine)) continue;

            var line = rawLine.Trim();
            bool enabled;
            if (line.StartsWith("//"))
            {
                enabled = false;
                line = line.Substring(2).TrimStart();
                if (string.IsNullOrWhiteSpace(line)) continue;
            }
            else
            {
                enabled = true;
            }

            int colonIdx = line.IndexOf(':');
            string key;
            string value;
            if (colonIdx >= 0)
            {
                key = line.Substring(0, colonIdx);
                value = line.Substring(colonIdx + 1);
                if (value.StartsWith(" "))
                    value = value.Substring(1);
            }
            else
            {
                key = line.Trim();
                value = "";
            }

            var row = new KeyValue
            {
                Key = key,
                Value = value,
                Enabled = enabled,
                Description = existingList?.FirstOrDefault(e => e != null && e.Key == key)?.Description ?? ""
            };
            result.Add(row);
        }
        return result;
    }
}
