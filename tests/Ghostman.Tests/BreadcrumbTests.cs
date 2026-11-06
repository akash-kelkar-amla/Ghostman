using System.Windows.Controls;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>The breadcrumb above the URL: collection > folders > editable request name.</summary>
public class BreadcrumbTests
{
    class MemoryStore(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    static (MainViewModel Vm, Collection C, Folder Inner, RequestDef Stored) Setup()
    {
        var outer = new Folder { Name = "Cart" };
        var inner = new Folder { Name = "Custom data", ParentId = outer.Id };
        var stored = new RequestDef { Name = "Bulk Update", Url = "http://x.test", FolderId = inner.Id };
        var c = new Collection { Name = "Knox 10x", Folders = [outer, inner], Requests = [stored] };
        var data = new AppData();
        data.Collections.Add(c);
        return (new MainViewModel(new MemoryStore(data), new RequestExecutor(new HttpClient())), c, inner, stored);
    }

    [Fact]
    public void Chain_lists_folders_outermost_first_and_is_empty_at_the_root()
    {
        var (_, c, inner, _) = Setup();

        Assert.Equal(["Cart", "Custom data"], FolderTree.ChainOf(c, inner.Id).Select(f => f.Name));
        Assert.Empty(FolderTree.ChainOf(c, null));
        Assert.Empty(FolderTree.ChainOf(c, "gone"));
        Assert.Equal("Cart / Custom data", FolderTree.PathOf(c, inner));
    }

    [Fact]
    public void Stored_request_shows_its_collection_and_folders_unsaved_shows_none()
    {
        var (vm, _, _, stored) = Setup();
        Assert.Empty(vm.Breadcrumb);   // the start tab is unsaved

        vm.Collections.OnSelectionChanged(stored);   // opens it in a tab

        Assert.Equal(["Knox 10x", "Cart", "Custom data"], vm.Breadcrumb);
    }

    [Fact]
    public void Breadcrumb_follows_renames_and_moves()
    {
        var (vm, c, inner, stored) = Setup();
        vm.Collections.OnSelectionChanged(stored);
        var raised = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Breadcrumb)) raised++; };

        inner.Name = "Data";
        Assert.Equal(["Knox 10x", "Cart", "Data"], vm.Breadcrumb);
        stored.FolderId = null;   // moved to the collection's root
        Assert.Equal(["Knox 10x"], vm.Breadcrumb);
        Assert.True(raised >= 2);
    }

    [Fact]
    public void Editing_the_name_and_saving_renames_the_stored_request()
    {
        var (vm, _, _, stored) = Setup();
        vm.Collections.OnSelectionChanged(stored);

        vm.Editor.Name = "Bulk Update Cart Custom Data by Partner";
        vm.SaveCommand.Execute(null);

        Assert.Equal("Bulk Update Cart Custom Data by Partner", stored.Name);
        Assert.False(vm.Tabs.Selected.IsDirty);
    }

    [Fact]
    public void Window_shows_the_crumbs_and_the_name_box_in_one_row() => UiHarness.InWindow((w, vm) =>
    {
        var crumbs = (ItemsControl)w.FindName("Breadcrumb");
        var name = (TextBox)w.FindName("RequestNameBox");

        Assert.Same(crumbs.Parent, ((System.Windows.FrameworkElement)name.Parent).Parent);
        Assert.Equal("Request name", System.Windows.Automation.AutomationProperties.GetName(name));
    });
}
