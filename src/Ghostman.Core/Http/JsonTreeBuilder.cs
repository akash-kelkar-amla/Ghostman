using System.Text.Json;

namespace Ghostman.Core.Http;

/// <summary>Builds the tree shown for a JSON response.</summary>
public static class JsonTreeBuilder
{
    public const int DefaultMaxNodes = 5000;
    const int ExpandedDepth = 2;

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
        if (e.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            return new JsonTreeNode(label, e.ValueKind, e.ValueKind == JsonValueKind.String ? ReadableJson.Serialize(e.GetString()) : e.GetRawText()) { Depth = depth };

        var node = new JsonTreeNode(label, e.ValueKind) { IsExpanded = depth < ExpandedDepth, Depth = depth };
        IEnumerable<(string Label, JsonElement Value)> children = e.ValueKind == JsonValueKind.Object
            ? e.EnumerateObject().Select(p => (p.Name, p.Value))
            : e.EnumerateArray().Select((item, i) => ($"[{i}]", item));
        foreach (var (childLabel, value) in children)
        {
            if (budget <= 0) { budget = -1; break; }
            var child = Convert(childLabel, value, depth + 1, ref budget);
            child.Parent = node;
            node.Children.Add(child);
        }
        return node;
    }
}
