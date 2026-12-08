using System.Text.Json;

namespace Ghostman.Core.Http;

/// <summary>Builds the tree shown for a JSON response.</summary>
public static class JsonTreeBuilder
{
    public const int DefaultMaxNodes = 5000;
    const int ExpandedDepth = 2;

    // Readable strings: quotes as \" and non-ASCII kept (the default encoder writes " and é). Shown in a
    // TextBlock, never as HTML, so the relaxed escaping is safe.

    /// <summary>
    /// The tree for <paramref name="json"/>, or null when it is not JSON. Very large documents are cut off
    /// at <paramref name="maxNodes"/> with a final "truncated" line so the tree stays responsive.
    /// </summary>
    public static JsonTreeNode? Build(string json, int maxNodes = DefaultMaxNodes)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var budget = maxNodes;
            var root = Convert("root", doc.RootElement, 0, ref budget);
            if (budget < 0)
            {
                var trunc = new JsonTreeNode("…", JsonValueKind.String, $"truncated after {maxNodes} nodes") { Parent = root, Depth = 1 };
                root.Children.Add(trunc);
            }
            return root;
        }
        catch (JsonException) { return null; }
    }

    static JsonTreeNode Convert(string label, JsonElement e, int depth, ref int budget)
    {
        budget--;
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var obj = new JsonTreeNode(label, e.ValueKind) { IsExpanded = depth < ExpandedDepth, Depth = depth };
                foreach (var p in e.EnumerateObject())
                {
                    if (budget <= 0) { budget = -1; break; }
                    var child = Convert(p.Name, p.Value, depth + 1, ref budget);
                    child.Parent = obj;
                    obj.Children.Add(child);
                }
                return obj;
            case JsonValueKind.Array:
                var arr = new JsonTreeNode(label, e.ValueKind) { IsExpanded = depth < ExpandedDepth, Depth = depth };
                var i = 0;
                foreach (var item in e.EnumerateArray())
                {
                    if (budget <= 0) { budget = -1; break; }
                    var child = Convert($"[{i++}]", item, depth + 1, ref budget);
                    child.Parent = arr;
                    arr.Children.Add(child);
                }
                return arr;
            case JsonValueKind.String:
                return new JsonTreeNode(label, e.ValueKind, ReadableJson.Serialize(e.GetString())) { Depth = depth };
            default:   // number, true, false, null
                return new JsonTreeNode(label, e.ValueKind, e.GetRawText()) { Depth = depth };
        }
    }
}
