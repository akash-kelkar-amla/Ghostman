using CommunityToolkit.Mvvm.ComponentModel;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Http;

namespace Ghostman.ViewModels;

/// <summary>
/// One line of the schema explorer (ADR 0094). Lines of a query, mutation or subscription have a check box that puts
/// the field or argument into the query; the lines under Types only describe. Children are made when first asked for,
/// because types refer to each other without end.
/// </summary>
public sealed class GraphQLExplorerNode : ObservableObject, ITreeLine
{
    readonly Func<GraphQLExplorerNode, IEnumerable<GraphQLExplorerNode>>? make;
    readonly Action<GraphQLExplorerNode>? toggle;
    List<GraphQLExplorerNode>? children;
    bool isExpanded, isChecked;

    internal GraphQLExplorerNode(GraphQLExplorerNode? parent, string name, string? type = null, string? description = null, string? deprecated = null,
        Func<GraphQLExplorerNode, IEnumerable<GraphQLExplorerNode>>? make = null, Action<GraphQLExplorerNode>? toggle = null)
    {
        Parent = parent;
        Depth = parent == null ? 0 : parent.Depth + 1;
        Name = name;
        Type = type;
        Description = description;
        Deprecated = deprecated;
        this.make = make;
        this.toggle = toggle;
    }

    /// <summary>"query", "mutation" or "subscription" for a line with a check box, with the field names from its root and the argument.</summary>
    internal string Operation { get; init; } = "";
    internal IReadOnlyList<string> Path { get; init; } = [];
    internal string? Argument { get; init; }
    /// <summary>The line's name in <see cref="GraphQLQueryEdits.Selected"/>.</summary>
    internal string Key => string.Join('/', Path) + (Argument == null ? "" : $"({Argument})");

    public GraphQLExplorerNode? Parent { get; }
    public int Depth { get; }
    public string Name { get; }
    public string? Type { get; }
    public string? Description { get; }
    public string? Deprecated { get; }
    public bool IsDeprecated => Deprecated != null;
    public bool IsArgument => Argument != null;
    public bool CanCheck => toggle != null;
    public bool HasChildren => make != null;
    public string Display => (IsArgument ? "Argument " : "") + Name + (Type == null ? "" : $": {Type}") + (IsDeprecated ? " (deprecated)" : "");

    public IReadOnlyList<GraphQLExplorerNode> Children => children ??= make == null ? [] : [.. make(this)];
    /// <summary>The children there are so far; asking does not make them.</summary>
    internal IReadOnlyList<GraphQLExplorerNode> Made => children ?? [];

    ITreeLine? ITreeLine.Parent => Parent;
    ITreeLine? ITreeLine.FirstChild => Children.FirstOrDefault();

    public bool IsExpanded { get => isExpanded; set => SetProperty(ref isExpanded, value); }

    /// <summary>Whether the query has the field or argument. Setting it edits the query; when that cannot be done the box goes back.</summary>
    public bool IsChecked
    {
        get => isChecked;
        set
        {
            if (isChecked == value) return;
            toggle?.Invoke(this);
            OnPropertyChanged();
        }
    }

    /// <summary>What the query has now, without editing it.</summary>
    internal void ShowChecked(bool value) => SetProperty(ref isChecked, value, nameof(IsChecked));

    public override string ToString() => Display;
}
