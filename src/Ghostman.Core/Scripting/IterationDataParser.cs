using System.Text;
using System.Text.Json;

namespace Ghostman.Core.Scripting;

/// <summary>Result of parsing a CSV or JSON data file for the Collection Runner.</summary>
public sealed record IterationDataParseResult(
    IReadOnlyList<IReadOnlyDictionary<string, string>> Rows,
    string Format,
    string? Error);

/// <summary>Parses CSV and JSON iteration data files into per-iteration variable dictionaries.</summary>
public static class IterationDataParser
{
    public static IterationDataParseResult ParseFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new([], "", "No data file path provided.");

        string content;
        try
        {
            content = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new([], "", $"Could not read data file: {ex.Message}");
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        var hint = ext switch
        {
            ".json" => "json",
            ".csv" => "csv",
            _ => null,
        };
        return Parse(content, hint);
    }

    public static IterationDataParseResult Parse(string content, string? formatHint = null)
    {
        if (string.IsNullOrWhiteSpace(content))
            return new([], formatHint?.ToUpperInvariant() ?? "", "Data file is empty.");

        var trimmed = content.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        var isJson = string.Equals(formatHint, "json", StringComparison.OrdinalIgnoreCase)
            || (formatHint == null && (trimmed.StartsWith('[') || trimmed.StartsWith('{')));

        return isJson ? ParseJson(trimmed) : ParseCsv(content);
    }

    static IterationDataParseResult ParseJson(string content)
    {
        try
        {
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return new([], "JSON", "JSON data file must contain an array of objects.");

            var rows = new List<IReadOnlyDictionary<string, string>>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    return new([], "JSON", "Every item in the JSON data array must be an object.");

                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var prop in item.EnumerateObject())
                {
                    dict[prop.Name] = prop.Value.ValueKind switch
                    {
                        JsonValueKind.String => prop.Value.GetString() ?? "",
                        JsonValueKind.Null or JsonValueKind.Undefined => "",
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => prop.Value.GetRawText(),
                    };
                }
                rows.Add(dict);
            }

            if (rows.Count == 0)
                return new([], "JSON", "JSON data array contains no rows.");

            return new(rows, "JSON", null);
        }
        catch (JsonException ex)
        {
            return new([], "JSON", $"Invalid JSON data file: {ex.Message}");
        }
    }

    static IterationDataParseResult ParseCsv(string content)
    {
        // Strip UTF-8 BOM if present
        if (content.Length > 0 && content[0] == '\uFEFF')
            content = content[1..];

        var records = ParseCsvRecords(content);
        if (records.Count == 0)
            return new([], "CSV", "CSV data file is empty.");

        var headers = records[0];
        if (headers.Count == 0 || headers.All(string.IsNullOrWhiteSpace))
            return new([], "CSV", "CSV header row is empty.");

        var rows = new List<IReadOnlyDictionary<string, string>>();
        for (var r = 1; r < records.Count; r++)
        {
            var record = records[r];
            if (record.Count == 1 && record[0] == "") continue; // skip blank line
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var c = 0; c < headers.Count; c++)
            {
                var key = headers[c];
                if (string.IsNullOrEmpty(key)) continue;
                dict[key] = c < record.Count ? record[c] : "";
            }
            rows.Add(dict);
        }

        if (rows.Count == 0)
            return new([], "CSV", "CSV data file has headers but no data rows.");

        return new(rows, "CSV", null);
    }

    static List<List<string>> ParseCsvRecords(string text)
    {
        var records = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                }
                else if (ch == ',')
                {
                    row.Add(field.ToString());
                    field.Clear();
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    row.Add(field.ToString());
                    field.Clear();
                    records.Add(row);
                    row = new List<string>();
                }
                else
                {
                    field.Append(ch);
                }
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            records.Add(row);
        }

        return records;
    }
}
