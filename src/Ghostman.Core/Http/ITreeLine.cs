namespace Ghostman.Core.Http;

/// <summary>A line of a tree shown as a flat, virtualized list (#214): the JSON response tree and the GraphQL schema explorer.</summary>
public interface ITreeLine
{
    ITreeLine? Parent { get; }
    ITreeLine? FirstChild { get; }
    bool HasChildren { get; }
    bool IsExpanded { get; set; }
    int Depth { get; }
    /// <summary>The line's text, which screen readers read.</summary>
    string Display { get; }
}
