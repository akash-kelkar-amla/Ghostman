namespace Ghostman.Core.Models;

/// <summary>What the app restores on the next start: open tabs, the collection filter and the window position.</summary>
public class UiState
{
    public List<TabState> Tabs { get; set; } = new();
    public int SelectedTab { get; set; }
    public string Filter { get; set; } = "";
    public WindowPlacement? Window { get; set; }
}

/// <summary>An open tab: its working copy (with unsaved edits) and where its stored request sits, if it has one.</summary>
public class TabState
{
    public RequestDef Request { get; set; } = new();
    /// <summary>Index of the stored request's collection and of the request in it; -1 when the tab has no stored request.</summary>
    public int Collection { get; set; } = -1;
    public int RequestIndex { get; set; } = -1;
    public string ViewMode { get; set; } = "";
    /// <summary>A teammate's change was pulled into the stored request after the tab took it, so Save must still ask after a restart.</summary>
    public bool Stale { get; set; }
    /// <summary>For an example tab, the example's index in the stored request's saved responses; -1 for a request tab.</summary>
    public int Example { get; set; } = -1;
}

public class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}
