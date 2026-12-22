using System.Collections.Specialized;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Threading;
using Ghostman.Core.Models;
using Ghostman.Desktop.Themes;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>Request tab strip, open-tabs drop-down, and tab context menu (ADR 0002).</summary>
public partial class MainWindow
{
    void WireTabs()
    {
        // One scrolling line: keep the whole selected tab in view when the selection changes, when the strip's width
        // changes, and when the selected tab itself grows (a new tab's title fills in as its URL is typed, #184).
        void UpdateTabListVisibility()
        {
            if (TabStrip.Scroll is ScrollViewer sv)
                TabListButton.IsVisible = sv.Extent.Width > sv.Viewport.Width + 0.5;
        }
        void ShowSelectedTab() => Dispatcher.UIThread.Post(() =>
        {
            if (TabStrip.SelectedItem is { } tab) TabStrip.ScrollIntoView(tab);
            UpdateTabListVisibility();
        });
        TabStrip.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<ScrollViewer>("PART_ScrollViewer") is { } sv)
                sv.ScrollChanged += (_, _) => UpdateTabListVisibility();
        };
        TabStrip.SelectionChanged += (_, _) => ShowSelectedTab();
        TabStrip.SizeChanged += (_, _) => ShowSelectedTab();
        TabStrip.ContainerPrepared += (_, e) =>
        {
            if (e.Container.ContextMenu != null) return; // a recycled container is wired already
            e.Container.ContextMenu = TabMenu(e.Container);
            e.Container.Bind(AutomationProperties.NameProperty, new Binding(nameof(RequestTabViewModel.FullTitle))); // #46
            e.Container.SizeChanged += (_, _) => { if (e.Container is ListBoxItem { IsSelected: true }) ShowSelectedTab(); };
        };
        var tabList = (MenuFlyout)TabListButton.Flyout!;
        // Fill Items now and again on each opening. A MenuFlyout first shown empty makes a presenter that never shows
        // items added later (Avalonia 11.3), so filling only in Opening left the drop-down blank. There is always a tab.
        void FillTabList()
        {
            tabList.Items.Clear();
            foreach (var item in TabList()) tabList.Items.Add(item);
        }
        FillTabList();
        tabList.Opening += (_, _) => FillTabList();

        // A new tab (+, Ctrl+T, Duplicate) is for typing a URL.
        vm.Tabs.Items.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add) Dispatcher.UIThread.Post(() => RequestWorkspace.FocusUrlBox(), DispatcherPriority.Input);
        };
    }

    /// <summary>The open-tabs drop-down: every tab with its coloured HTTP verb; picking one selects it.</summary>
    internal MenuItem[] TabList() => vm.Tabs.Items.Select(tab =>
    {
        var badge = new Avalonia.Controls.Documents.Run(tab.Badge) { FontWeight = Avalonia.Media.FontWeight.Bold, FontSize = 11 };
        if (MethodBrush.Instance.Convert(tab.Badge, typeof(Avalonia.Media.IBrush), null, System.Globalization.CultureInfo.InvariantCulture) is Avalonia.Media.IBrush brush)
            badge.Foreground = brush;
        var header = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        header.Inlines!.Add(badge);
        header.Inlines.Add(new Avalonia.Controls.Documents.Run(" "));
        header.Inlines.Add(new Avalonia.Controls.Documents.Run(tab.Label));
        var item = new MenuItem { Icon = Views.Icon.Named(TabIcon(tab)), Header = header, Command = vm.Tabs.SelectCommand, CommandParameter = tab };
        ToolTip.SetTip(item, tab.FullTitle);
        return item;
    }).ToArray();

    static string TabIcon(RequestTabViewModel tab) => tab.Kind switch
    {
        TabKind.Environments => "EnvironmentIcon",
        TabKind.Settings => "GearIcon",
        TabKind.Teams => "UsersIcon",
        TabKind.ParentSettings => tab.ParentSettings?.Target is Collection ? "CollectionIcon" : "FolderIcon",
        TabKind.Runner => "PlayIcon",
        TabKind.Documentation => "DocumentIcon",
        TabKind.AiTestRunner => "TestIcon",
        TabKind.MockServer => "ServerIcon",
        _ => tab.IsGrpc ? "GrpcIcon" : tab.IsGraphQL ? "GraphQLIcon" : "GlobeIcon",
    };

    // Right-click a tab: the tab context menu, acting on the tab that was clicked (its container's DataContext).
    ContextMenu TabMenu(Control container)
    {
        var tabs = vm.Tabs;
        MenuItem Item(string icon, string header, System.Windows.Input.ICommand? command, string? gesture = null, bool forTab = true)
        {
            var item = new MenuItem { Icon = Views.Icon.Named(icon), Header = header, Command = command, InputGesture = gesture == null ? null : KeyGesture.Parse(gesture) };
            if (forTab) item.Bind(MenuItem.CommandParameterProperty, new Binding(nameof(DataContext)) { Source = container });
            return item;
        }
        var close = Item("CloseIcon", "Close Tab", null, "Ctrl+W", forTab: false); // the tab's own Close: it asks about unsaved edits
        close.Bind(MenuItem.CommandProperty, new Binding($"{nameof(DataContext)}.{nameof(RequestTabViewModel.CloseCommand)}") { Source = container });
        return new ContextMenu
        {
            Items =
            {
                Item("PlusIcon", "New Request", tabs.NewCommand, "Ctrl+T", forTab: false),
                Item("CopyIcon", "Duplicate Tab", tabs.DuplicateCommand),
                new Separator(),
                close,
                Item("ForceCloseIcon", "Force Close Tab", tabs.ForceCloseCommand, "Ctrl+Alt+W"),
                Item("CloseOthersIcon", "Close Other Tabs", tabs.CloseOthersCommand),
                Item("CloseAllIcon", "Close All Tabs", tabs.CloseAllCommand, forTab: false),
                Item("ForceCloseAllIcon", "Force Close All Tabs", tabs.ForceCloseAllCommand, forTab: false),
            },
        };
    }
}
