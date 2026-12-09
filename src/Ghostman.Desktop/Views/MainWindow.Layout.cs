using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>Window placement and stacked/side-by-side pane layout (ADR 0039, ADR 0059).</summary>
public partial class MainWindow
{
    PixelRect? normalBounds; // the last bounds while not maximised, saved as the placement

    void RememberNormalBounds()
    {
        if (WindowState == WindowState.Normal && IsVisible)
            normalBounds = new PixelRect(Position, PixelSize.FromSize(ClientSize, DesktopScaling));
    }

    void SavePlacement()
    {
        if (normalBounds is not { } b) return;
        var scale = DesktopScaling;
        vm.Window = new()
        {
            Left = b.X / scale, Top = b.Y / scale, Width = b.Width / scale, Height = b.Height / scale,
            Maximized = WindowState == WindowState.Maximized,
        };
    }

    // Ignored when the saved rectangle is too small or no longer overlaps any screen (e.g. a monitor was unplugged).
    void RestorePlacement()
    {
        if (vm.Window is not { } w || w.Width < MinWidth + 100 || w.Height < MinHeight + 100 || Screens.Primary is not { } primary) return;
        var scale = primary.Scaling;
        var bounds = new PixelRect((int)(w.Left * scale), (int)(w.Top * scale), (int)(w.Width * scale), (int)(w.Height * scale));
        if (!Screens.All.Any(s => s.Bounds.Intersects(bounds))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = bounds.Position;
        (Width, Height) = (w.Width, w.Height);
        if (w.Maximized) WindowState = WindowState.Maximized;
    }

    GridLength? expandedSidebarWidth; // the dragged width, restored when the sidebar is shown again

    /// <summary>Hides or shows the sidebar and its splitter; the workspace takes the freed width.</summary>
    internal void ApplySidebar()
    {
        var column = ShellGrid.ColumnDefinitions[0];
        if (vm.IsSidebarCollapsed)
        {
            expandedSidebarWidth = column.Width;
            (column.MinWidth, column.Width) = (0, new GridLength(0));
        }
        else if (expandedSidebarWidth is { } width) column.Width = width;
        Sidebar.IsVisible = SidebarSplitter.IsVisible = !vm.IsSidebarCollapsed;
        UpdateSidebarConstraints();
    }

    /// <summary>
    /// Computes the left sidebar's MinWidth and MaxWidth (and the right pane's MinWidth) from the
    /// measured control sizes and current window width so neither pane distorts at any DPI or font scale.
    /// </summary>
    internal void UpdateSidebarConstraints()
    {
        if (ShellGrid.ColumnDefinitions.Count < 3) return;
        if (vm.IsSidebarCollapsed)
        {
            ShellGrid.ColumnDefinitions[0].MinWidth = 0;
            ShellGrid.ColumnDefinitions[2].MinWidth = 0;
            return;
        }

        var sidebarMin = MeasureSidebarMinWidth();
        var rightMin = MeasureRightPaneMinWidth();
        var availableWidth = Bounds.Width > 0 ? Bounds.Width : Width;
        var splitterWidth = SidebarSplitter.Bounds.Width > 0 ? SidebarSplitter.Bounds.Width : SidebarSplitter.Width;

        var maxByRightPane = availableWidth - splitterWidth - rightMin;
        var maxByProportion = availableWidth * 0.4;
        var sidebarMax = Math.Floor(Math.Max(sidebarMin, Math.Min(maxByProportion, maxByRightPane)));
        var effectiveRightMin = Math.Max(0, Math.Min(rightMin, availableWidth - splitterWidth - sidebarMin));

        ShellGrid.ColumnDefinitions[0].MinWidth = sidebarMin;
        ShellGrid.ColumnDefinitions[0].MaxWidth = sidebarMax;
        ShellGrid.ColumnDefinitions[2].MinWidth = effectiveRightMin;
    }

    double MeasureSidebarMinWidth()
    {
        var border = Sidebar.FindControl<Border>("SidebarBorder");
        var padding = border is not null ? border.Padding.Left + border.Padding.Right : 24;

        var collectionsTab = Sidebar.FindControl<TabItem>("CollectionsTab");
        var historyTab = Sidebar.FindControl<TabItem>("HistoryTab");
        var newBtn = Sidebar.FindControl<Button>("SidebarNewButton");
        double tabsRow = (collectionsTab?.DesiredSize.Width ?? 0)
            + (historyTab?.DesiredSize.Width ?? 0)
            + (newBtn?.DesiredSize.Width ?? 0)
            + 8;

        var createBtn = Sidebar.FindControl<Button>("EmptyCreateCollectionButton");
        var importBtn = Sidebar.FindControl<Button>("EmptyImportCollectionButton");
        double emptyRow = createBtn is { IsEffectivelyVisible: true } && importBtn is { IsEffectivelyVisible: true }
            ? createBtn.DesiredSize.Width + importBtn.DesiredSize.Width + 8
            : 0;

        var manageBtn = Sidebar.FindControl<Button>("ManageEnvironmentsButton");
        var quickLookBtn = Sidebar.FindControl<Button>("QuickLookButton");
        var noEnvBtn = Sidebar.FindControl<Button>("NoEnvironmentButton");
        double clearWidth = noEnvBtn is { IsEffectivelyVisible: true }
            ? noEnvBtn.DesiredSize.Width
            : quickLookBtn?.DesiredSize.Width ?? 0;
        double envRow = (manageBtn?.DesiredSize.Width ?? 0)
            + (quickLookBtn?.DesiredSize.Width ?? 0)
            + clearWidth
            + 120; // minimum readable width for EnvironmentPicker + margins

        return Math.Ceiling(padding + Math.Max(tabsRow, Math.Max(emptyRow, envRow)));
    }

    double MeasureRightPaneMinWidth()
    {
        const double workspaceMargin = 24; // DockPanel Margin="12"
        var requestPane = RequestWorkspace.FindControl<Border>("RequestPane");
        var paneChrome = requestPane is not null
            ? requestPane.Padding.Left + requestPane.Padding.Right + requestPane.BorderThickness.Left + requestPane.BorderThickness.Right
            : 18;

        var requestTabs = RequestWorkspace.FindControl<TabControl>("RequestTabs");
        double requestTabsWidth = requestTabs is not null
            ? requestTabs.Items.OfType<TabItem>().Sum(t => t.DesiredSize.Width)
            : 0;

        var methodPicker = RequestWorkspace.FindControl<ComboBox>("MethodPicker");
        var sendBtn = RequestWorkspace.FindControl<Button>("SendButton");
        var codeBtn = RequestWorkspace.FindControl<Button>("CodeButton");
        double urlRowWidth = (methodPicker?.DesiredSize.Width ?? 100)
            + (sendBtn?.Parent is Control p ? p.DesiredSize.Width : 84)
            + (codeBtn?.DesiredSize.Width ?? 40)
            + 160; // minimum usable width for UrlBox + margins

        return Math.Ceiling(workspaceMargin + paneChrome + Math.Max(requestTabsWidth, urlRowWidth));
    }
}
