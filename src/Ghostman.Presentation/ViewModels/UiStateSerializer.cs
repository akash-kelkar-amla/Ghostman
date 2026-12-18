using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>
/// Serializes and restores open tabs, active filter, and pane layout between <see cref="AppData.Ui"/>
/// and the live view models.
/// </summary>
internal static class UiStateSerializer
{
    public static void Restore(AppData data, TabsViewModel tabs, CollectionsViewModel collections, Action<string> setPaneLayout, Action<string?>? setActiveTeamId = null)
    {
        var ui = data.Ui;
        setPaneLayout(ui.PaneLayout);
        setActiveTeamId?.Invoke(ui.ActiveTeamId);
        collections.Filter = ui.Filter;
        var stored = data.Collections.SelectMany(c => c.Requests).ToList();
        var restored = ui.Tabs.Select(t => (t.Request, Origin: t.RequestId == null ? null : stored.FirstOrDefault(r => r.Id == t.RequestId))).ToList();
        tabs.Restore(restored, ui.SelectedTab);
        for (var i = 0; i < tabs.Items.Count && i < ui.Tabs.Count; i++)
        {
            if (Enum.TryParse<ResponseView>(ui.Tabs[i].ViewMode, out var mode)) tabs.Items[i].Response.ViewMode = mode;
            if (ui.Tabs[i].Stale) tabs.Items[i].MarkStale();
            if (ui.Tabs[i].ExampleId is { } exampleId && tabs.Items[i].Origin?.SavedResponses.FirstOrDefault(s => s.Id == exampleId) is { } example)
                tabs.Items[i].ShowExample(example);
        }
    }

    public static void Capture(AppData data, TabsViewModel tabs, CollectionsViewModel collections, string paneLayout, string? activeTeamId = null)
    {
        var requestTabs = tabs.Items.Where(t => t.IsRequest).ToList();
        var selectedIndex = tabs.Selected.IsRequest ? requestTabs.IndexOf(tabs.Selected) : 0;
        data.Ui = new()
        {
            PaneLayout = paneLayout,
            StackedSplitRatio = data.Ui.StackedSplitRatio,
            SideBySideSplitRatio = data.Ui.SideBySideSplitRatio,
            Filter = collections.Filter,
            ActiveTeamId = activeTeamId,
            SelectedTab = Math.Max(0, selectedIndex),
            Window = data.Ui.Window,
            Tabs = requestTabs.Select(t =>
            {
                var stored = t.Origin != null && data.Collections.Any(c => c.Requests.Contains(t.Origin)); // not a request that was deleted under the tab
                return new TabState
                {
                    Request = t.Editor.Request,
                    RequestId = stored ? t.Origin!.Id : null,
                    ViewMode = t.Response.ViewMode.ToString(),
                    Stale = t.IsStale,
                    ExampleId = stored && t.Example is { } e && t.Origin!.SavedResponses.Contains(e) ? e.Id : null,
                };
            }).ToList(),
        };
    }
}
