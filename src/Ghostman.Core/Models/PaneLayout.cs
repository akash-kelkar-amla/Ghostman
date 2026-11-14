namespace Ghostman.Core.Models;

/// <summary>The orientation of the request and response panes: stacked vertically or side-by-side horizontally.</summary>
public static class PaneLayout
{
    public const string Stacked = "Stacked";
    public const string SideBySide = "SideBySide";

    /// <summary>Normalizes any input layout string to a valid PaneLayout constant, defaulting to Stacked.</summary>
    public static string Normalize(string? layout) =>
        string.Equals(layout, SideBySide, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(layout, "Side-by-side", StringComparison.OrdinalIgnoreCase)
            ? SideBySide
            : Stacked;
}
