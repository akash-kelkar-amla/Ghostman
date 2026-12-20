namespace Ghostman.Core.Models;

/// <summary>What the app restores on the next start: open tabs, the collection filter, layout orientation and the window position.</summary>
public class UiState
{
    public List<TabState> Tabs { get; set; } = new();
    public int SelectedTab { get; set; }
    public string Filter { get; set; } = "";
    public string? ActiveTeamId { get; set; }
    public WindowPlacement? Window { get; set; }
    public string PaneLayout { get; set; } = Models.PaneLayout.Stacked;
    public double? StackedSplitRatio { get; set; }
    public double? SideBySideSplitRatio { get; set; }
}

/// <summary>An open tab: its working copy (with unsaved edits) and where its stored request sits, if it has one.</summary>
public class TabState
{
    public RequestDef Request { get; set; } = new();
    /// <summary>Id of the stored request this tab edits; null when the tab has none (ADR 0029).</summary>
    public string? RequestId { get; set; }
    public string ViewMode { get; set; } = "";
    /// <summary>A teammate's change was pulled into the stored request after the tab took it, so Save must still ask after a restart.</summary>
    public bool Stale { get; set; }
    /// <summary>For an example tab, the id of the saved response it shows; null for a request tab.</summary>
    public string? ExampleId { get; set; }
}

public class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}
