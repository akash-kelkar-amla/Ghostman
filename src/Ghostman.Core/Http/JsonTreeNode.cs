using System.ComponentModel;
using System.Text.Json;

namespace Ghostman.Core.Http;

/// <summary>One line of the JSON tree view: an object, an array, or a primitive value.</summary>
public class JsonTreeNode(string label, JsonValueKind kind, string? value = null) : INotifyPropertyChanged
{
    bool isExpanded;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The property name, "[index]" for array items, or "root".</summary>
    public string Label { get; } = label;
    public JsonValueKind Kind { get; } = kind;

    /// <summary>The primitive's text (strings quoted); null for objects and arrays.</summary>
    public string? Value { get; } = value;

    public List<JsonTreeNode> Children { get; } = new();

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
