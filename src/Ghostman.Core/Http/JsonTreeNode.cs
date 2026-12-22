using System.ComponentModel;
using System.Text.Json;

namespace Ghostman.Core.Http;

/// <summary>One line of the JSON tree view: an object, an array, or a primitive value.</summary>
public class JsonTreeNode(string label, JsonValueKind kind, string? value = null) : ITreeLine, INotifyPropertyChanged
{
    bool isExpanded, isMatch, isCurrentMatch;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The enclosing parent node in the tree; null for the root.</summary>
    public JsonTreeNode? Parent { get; internal set; }

    /// <summary>True when this node matches the active search query.</summary>
    public bool IsMatch
    {
        get => isMatch;
        set
        {
            if (isMatch == value) return;
            isMatch = value;
            PropertyChanged?.Invoke(this, new(nameof(IsMatch)));
        }
    }

    /// <summary>True when this node is the active/focused search match.</summary>
    public bool IsCurrentMatch
    {
        get => isCurrentMatch;
        set
        {
            if (isCurrentMatch == value) return;
            isCurrentMatch = value;
            PropertyChanged?.Invoke(this, new(nameof(IsCurrentMatch)));
        }
    }

    /// <summary>True when either the key/label or primitive value contains the search term.</summary>
    public bool Matches(string term) =>
        Label.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        (Value != null && Value.Contains(term, StringComparison.OrdinalIgnoreCase));

    /// <summary>The property name, "[index]" for array items, or "root".</summary>
    public string Label { get; } = label;
    public JsonValueKind Kind { get; } = kind;

    /// <summary>The primitive's text (strings quoted); null for objects and arrays.</summary>
    public string? Value { get; } = value;

    public List<JsonTreeNode> Children { get; } = new();

    /// <summary>How deep the node sits: 0 for the root. A flat list indents its line by this (#214).</summary>
    public int Depth { get; internal set; }

    public bool HasChildren => Children.Count > 0;
    ITreeLine? ITreeLine.Parent => Parent;
    ITreeLine? ITreeLine.FirstChild => Children.FirstOrDefault();

    /// <summary>Notifies so expand/collapse-all from code shows in the tree.</summary>
    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (isExpanded == value) return;
            isExpanded = value;
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
        }
    }

    /// <summary>Text shown on the line: "users [3]", "user {2}", or "name: \"ann\"".</summary>
    public string Display => Kind switch
    {
        JsonValueKind.Object => $"{Label} {{{Children.Count}}}",
        JsonValueKind.Array => $"{Label} [{Children.Count}]",
        _ => $"{Label}: {Value}",
    };

    public override string ToString() => Display;
}
