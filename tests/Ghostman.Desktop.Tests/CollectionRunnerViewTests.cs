using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop.Tests;

public class CollectionRunnerViewTests
{
    [AvaloniaFact]
    public void Running_collection_and_folder_opens_runner_tab_and_context_menu_has_run()
    {
        var window = TestShell.NewWindow(out var vm);
        var col = new Collection { Name = "Payments" };
        var folder = col.AddFolder("Refunds");
        col.Requests.Add(new RequestDef { Name = "Create", Method = "POST", Url = "http://x.test/refund", FolderId = folder.Id });
        vm.Collections.Items.Add(col);

        window.Show();

        var colMenu = window.Sidebar.NodeContextMenu(col);
        Assert.Contains(colMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "Run...");

        var folderMenu = window.Sidebar.NodeContextMenu(folder);
        Assert.Contains(folderMenu.Items.OfType<MenuItem>(), m => (string?)m.Header == "Run...");

        vm.Collections.Selected = col;
        vm.Collections.RunCommand.Execute(null);

        Assert.True(vm.Tabs.Selected.IsRunner);
        var runnerView = window.FindControl<CollectionRunnerView>("RunnerTabView")!;
        Assert.True(runnerView.IsVisible);
        Assert.Equal("Payments", runnerView.FindControl<TextBlock>("RunnerTargetName")!.Text);
        Assert.Equal(1, runnerView.FindControl<ListBox>("RunnerRequestList")!.ItemCount);
        Assert.NotNull(runnerView.FindControl<Button>("MoveUpButton"));
        Assert.NotNull(runnerView.FindControl<Button>("MoveDownButton"));

        window.Close();
    }

    [AvaloniaFact]
    public void Right_clicking_folder_selects_it_without_opening_settings_tab()
    {
        var window = TestShell.NewWindow(out var vm);
        var col = new Collection { Name = "Payments", IsExpanded = true };
        var folder = col.AddFolder("Refunds");
        vm.Collections.Items.Add(col);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var tree = window.FindControl<TreeView>("CollectionsTree")!;
        var folderTvi = tree.GetVisualDescendants().OfType<TreeViewItem>().First(t => ReferenceEquals(t.DataContext, folder));

        var ptr = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var args = new PointerPressedEventArgs(
            folderTvi,
            ptr,
            window,
            new Point(4, 4),
            0,
            new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed),
            KeyModifiers.None);
        folderTvi.RaiseEvent(args);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(folder, vm.Collections.Selected);
        Assert.False(vm.Tabs.Selected.IsParentSettings);
        Assert.True(vm.Tabs.Selected.IsRequest);

        window.Close();
    }
}
