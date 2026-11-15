using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class CollectionsViewModelTests
{
    static CollectionsViewModel Vm(out Collection col)
    {
        col = new Collection { Name = "c" };
        return new CollectionsViewModel(new ObservableCollection<Collection> { col });
    }

    [Fact]
    public void Overwrite_replaces_a_stored_request()
    {
        var vm = Vm(out var col);
        var origin = new RequestDef { Name = "a", Url = "1" };
        col.Requests.Add(origin);

        var saved = vm.Overwrite(new RequestDef { Name = "a", Url = "2" }, origin);

        Assert.Same(saved, col.Requests.Single());
        Assert.Equal("2", saved!.Url);
    }

    [Fact]
    public void Overwrite_returns_null_when_origin_is_missing_or_not_stored()
    {
        var vm = Vm(out var col);

        Assert.Null(vm.Overwrite(new RequestDef(), null));
        Assert.Null(vm.Overwrite(new RequestDef(), new RequestDef { Name = "gone" }));
        Assert.Empty(col.Requests);
    }

    [Fact]
    public void AddTo_stores_in_the_given_collection_and_makes_it_current()
    {
        var vm = Vm(out _);
        var other = vm.Create("other");

        var saved = vm.AddTo(other, new RequestDef { Name = "x" });

        Assert.Same(saved, other.Requests.Single());
        Assert.Same(other, vm.Current);
    }

    [Fact]
    public void Create_trims_the_name_and_appends()
    {
        var vm = Vm(out _);

        var created = vm.Create("  Demo ");

        Assert.Equal("Demo", created.Name);
        Assert.Same(created, vm.Items.Last());
    }

    [Fact]
    public void Current_follows_selection_and_is_null_after_that_collection_is_deleted()
    {
        var vm = Vm(out var col);
        vm.OnSelectionChanged(col);
        Assert.Same(col, vm.Current);

        vm.DeleteCommand.Execute(null);

        Assert.Null(vm.Current);
    }

    [Fact]
    public void Selecting_a_request_makes_its_collection_current_and_raises_RequestOpened()
    {
        var vm = Vm(out var col);
        var saved = new RequestDef { Name = "a" };
        col.Requests.Add(saved);
        RequestDef? opened = null;
        vm.RequestOpened += r => opened = r;

        vm.OnSelectionChanged(saved);

        Assert.Same(saved, opened);
        Assert.Same(col, vm.Current);
    }

    [Fact]
    public void Add_creates_collection_from_trimmed_name_and_clears_input()
    {
        var vm = Vm(out _);
        vm.NewName = "  Demo ";

        vm.AddCommand.Execute(null);

        Assert.Equal("Demo", vm.Items.Last().Name);
        Assert.Equal("", vm.NewName);
    }

    [Fact]
    public void Delete_removes_selected_request()
    {
        var vm = Vm(out var col);
        var saved = new RequestDef { Name = "a" };
        col.Requests.Add(saved);
        vm.OnSelectionChanged(saved);

        vm.DeleteCommand.Execute(null);

        Assert.Empty(col.Requests);
    }

    [Fact]
    public void TryDrop_RequestToFolder_SameCollection_MovesRequestAndExpandsFolder()
    {
        var vm = Vm(out var col);
        var folder = col.AddFolder("TargetFolder");
        folder.IsExpanded = false;
        var req = new RequestDef { Name = "r1", FolderId = null };
        col.Requests.Add(req);

        Assert.True(vm.CanDrop(req, folder));
        var success = vm.TryDrop(req, folder);

        Assert.True(success);
        Assert.Equal(folder.Id, req.FolderId);
        Assert.True(folder.IsExpanded);
    }

    [Fact]
    public void TryDrop_RequestToCollection_SameCollection_MovesToRoot()
    {
        var vm = Vm(out var col);
        var folder = col.AddFolder("Folder1");
        var req = new RequestDef { Name = "r1", FolderId = folder.Id };
        col.Requests.Add(req);

        Assert.True(vm.CanDrop(req, col));
        var success = vm.TryDrop(req, col);

        Assert.True(success);
        Assert.Null(req.FolderId);
    }

    [Fact]
    public void TryDrop_RequestToRequest_SameCollection_MovesAdjacentAndUpdatesFolder()
    {
        var vm = Vm(out var col);
        var folder = col.AddFolder("Folder1");
        var r1 = new RequestDef { Name = "r1", FolderId = null };
        var r2 = new RequestDef { Name = "r2", FolderId = folder.Id };
        var r3 = new RequestDef { Name = "r3", FolderId = folder.Id };
        col.Requests.Add(r1);
        col.Requests.Add(r2);
        col.Requests.Add(r3);

        Assert.True(vm.CanDrop(r1, r3));
        var success = vm.TryDrop(r1, r3);

        Assert.True(success);
        Assert.Equal(folder.Id, r1.FolderId);
        var r1Index = col.Requests.IndexOf(r1);
        var r3Index = col.Requests.IndexOf(r3);
        Assert.True(Math.Abs(r1Index - r3Index) <= 1);
    }

    [Fact]
    public void TryDrop_RequestCrossCollection_MovesToTargetFolderAndResetsIdentity()
    {
        var vm = Vm(out var col1);
        var col2 = vm.Create("col2");
        var folderInCol2 = col2.AddFolder("FolderIn2");
        var req = new RequestDef { Id = "old-id", Name = "r1", FolderId = null };
        col1.Requests.Add(req);

        Assert.True(vm.CanDrop(req, folderInCol2));
        var success = vm.TryDrop(req, folderInCol2);

        Assert.True(success);
        Assert.DoesNotContain(req, col1.Requests);
        Assert.Contains(req, col2.Requests);
        Assert.Equal(folderInCol2.Id, req.FolderId);
        Assert.NotEqual("old-id", req.Id);
        Assert.True(folderInCol2.IsExpanded);
    }

    [Fact]
    public void TryDrop_RequestToRequest_CrossCollection_TransfersAdjacentAndResetsIdentity()
    {
        var vm = Vm(out var col1);
        var col2 = vm.Create("col2");
        var targetR = new RequestDef { Name = "targetR", FolderId = null };
        col2.Requests.Add(targetR);
        var req = new RequestDef { Id = "old-id", Name = "r1" };
        col1.Requests.Add(req);

        Assert.True(vm.CanDrop(req, targetR));
        var success = vm.TryDrop(req, targetR);

        Assert.True(success);
        Assert.DoesNotContain(req, col1.Requests);
        Assert.Contains(req, col2.Requests);
        Assert.NotEqual("old-id", req.Id);
        var reqIdx = col2.Requests.IndexOf(req);
        var targetIdx = col2.Requests.IndexOf(targetR);
        Assert.True(Math.Abs(reqIdx - targetIdx) <= 1);
    }

    [Fact]
    public void TryDrop_FolderToFolder_SameCollection_NestsFolderAndExpandsTarget()
    {
        var vm = Vm(out var col);
        var parent = col.AddFolder("Parent");
        var child = col.AddFolder("Child");
        parent.IsExpanded = false;

        Assert.True(vm.CanDrop(child, parent));
        var success = vm.TryDrop(child, parent);

        Assert.True(success);
        Assert.Equal(parent.Id, child.ParentId);
        Assert.True(parent.IsExpanded);
    }

    [Fact]
    public void TryDrop_FolderToCollection_SameCollection_MovesToRoot()
    {
        var vm = Vm(out var col);
        var parent = col.AddFolder("Parent");
        var child = col.AddFolder("Child", parent);
        Assert.Equal(parent.Id, child.ParentId);

        Assert.True(vm.CanDrop(child, col));
        var success = vm.TryDrop(child, col);

        Assert.True(success);
        Assert.Null(child.ParentId);
    }

    [Fact]
    public void TryDrop_FolderToItselfOrDescendant_IsForbidden()
    {
        var vm = Vm(out var col);
        var f1 = col.AddFolder("F1");
        var f2 = col.AddFolder("F2", f1);
        var f3 = col.AddFolder("F3", f2);

        // Cannot drop into itself
        Assert.False(vm.CanDrop(f1, f1));
        Assert.False(vm.TryDrop(f1, f1));

        // Cannot drop into child
        Assert.False(vm.CanDrop(f1, f2));
        Assert.False(vm.TryDrop(f1, f2));

        // Cannot drop into grandchild
        Assert.False(vm.CanDrop(f1, f3));
        Assert.False(vm.TryDrop(f1, f3));
    }

    [Fact]
    public void TryDrop_FolderCrossCollection_IsForbidden()
    {
        var vm = Vm(out var col1);
        var col2 = vm.Create("col2");
        var f1 = col1.AddFolder("F1");
        var f2InCol2 = col2.AddFolder("F2");

        // Cannot drop folder onto different collection
        Assert.False(vm.CanDrop(f1, col2));
        Assert.False(vm.TryDrop(f1, col2));

        // Cannot drop folder onto folder in different collection
        Assert.False(vm.CanDrop(f1, f2InCol2));
        Assert.False(vm.TryDrop(f1, f2InCol2));
    }

    [Fact]
    public void TryDrop_CollectionOrSavedResponse_AsSource_IsForbidden()
    {
        var vm = Vm(out var col1);
        var col2 = vm.Create("col2");
        var savedResponse = new SavedResponse { Name = "200 OK" };

        Assert.False(vm.CanDrop(col1, col2));
        Assert.False(vm.TryDrop(col1, col2));

        Assert.False(vm.CanDrop(savedResponse, col1));
        Assert.False(vm.TryDrop(savedResponse, col1));
    }

    [Fact]
    public void TryDrop_DropOntoInvalidTarget_IsForbidden()
    {
        var vm = Vm(out var col);
        var req = new RequestDef { Name = "r1" };
        col.Requests.Add(req);

        Assert.False(vm.CanDrop(req, null));
        Assert.False(vm.TryDrop(req, null));

        Assert.False(vm.CanDrop(req, "non-target string"));
        Assert.False(vm.TryDrop(req, "non-target string"));

        // Request onto itself
        Assert.False(vm.CanDrop(req, req));
        Assert.False(vm.TryDrop(req, req));
    }

    class TestStore(AppData data) : Ghostman.Core.Storage.IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    [Fact]
    public void TryDrop_OpenRequestMovedToFolder_UpdatesTabFolderIdAndBreadcrumb_QA042()
    {
        var col = new Collection { Name = "Col" };
        var folder = col.AddFolder("TargetFolder");
        var req = new RequestDef { Name = "req1", FolderId = null };
        col.Requests.Add(req);

        var data = new AppData();
        data.Collections.Add(col);

        var store = new TestStore(data);
        var mainVm = new MainViewModel(store, new Ghostman.Core.Http.RequestExecutor(new System.Net.Http.HttpClient()));
        mainVm.Tabs.Open(req, req);
        var tab = mainVm.Tabs.Selected;

        Assert.Null(tab.Editor.Request.FolderId);
        Assert.Equal(["Col"], mainVm.Breadcrumb);

        // Drag and drop req into folder
        var dropped = mainVm.Collections.TryDrop(req, folder);
        Assert.True(dropped);

        Assert.Equal(folder.Id, req.FolderId);
        Assert.Equal(folder.Id, tab.Editor.Request.FolderId);
        Assert.Equal(folder.Id, tab.Origin!.FolderId);
        Assert.Equal(["Col", "TargetFolder"], mainVm.Breadcrumb);
    }
}
