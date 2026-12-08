using System.Collections.ObjectModel;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class CollectionRunnerViewModelTests
{
    static Collection SampleCollection()
    {
        var col = new Collection { Name = "Orders" };
        var folder = col.AddFolder("Items");
        col.Requests.Add(new RequestDef { Name = "List", Method = "GET", Url = "http://x.test/items", FolderId = folder.Id });
        col.Requests.Add(new RequestDef { Name = "Health", Method = "GET", Url = "http://x.test/health" });
        return col;
    }

    [Fact]
    public void CollectionsViewModel_RunCommand_RaisesRunRequestedForCollectionAndFolder()
    {
        var col = SampleCollection();
        var folder = col.Folders[0];
        var cvm = new CollectionsViewModel(new ObservableCollection<Collection>([col]));

        var events = new List<(Collection Owner, IRequestParent Target)>();
        cvm.RunRequested += (o, t) => events.Add((o, t));

        cvm.Selected = col;
        cvm.RunCommand.Execute(null);
        cvm.Selected = folder;
        cvm.RunCommand.Execute(null);

        Assert.Equal(2, events.Count);
        Assert.Same(col, events[0].Target);
        Assert.Same(folder, events[1].Target);
    }

    [Fact]
    public void TabsViewModel_OpenRunner_OpensAndReusesRunnerTab()
    {
        var col = SampleCollection();
        var tabs = new TabsViewModel((_, _) => Task.CompletedTask);

        var t1 = tabs.OpenRunner(col, () => new CollectionRunnerViewModel(col, null, (_, _, _, _, _) =>
            Task.FromResult(new CollectionRunResult([], 0, 0, 0, 0, false))));
        var t2 = tabs.OpenRunner(col, () => throw new InvalidOperationException("Should reuse existing tab"));

        Assert.Same(t1, t2);
        Assert.True(t1.IsRunner);
        Assert.Equal("Run: Orders", t1.FullTitle);
    }

    [Fact]
    public async Task CollectionRunnerViewModel_LoadsCsvAndRunsSelectedRequests()
    {
        var col = SampleCollection();
        CollectionRunOptions? capturedOptions = null;
        IReadOnlyList<RequestDef>? capturedReqs = null;

        var vm = new CollectionRunnerViewModel(col, null, (_, reqs, opts, progress, _) =>
        {
            capturedReqs = reqs;
            capturedOptions = opts;
            var post = new ScriptReport();
            post.Tests.Add(new ScriptTest("status 200", true, null));
            var step = new RunStepResult(
                1,
                1,
                reqs[0],
                reqs[0].Name,
                reqs[0].Method,
                reqs[0].Url,
                new ScriptedResult(new ResponseResult(200, "OK", 15, 2, "", "{}", null), null, post),
                null,
                null);
            progress.Report(step);
            return Task.FromResult(new CollectionRunResult([step], 1, 1, 0, 15, false));
        });

        Assert.Equal(2, vm.Requests.Count);
        vm.DeselectAllCommand.Execute(null);
        Assert.False(vm.RunCommand.CanExecute(null));
        vm.Requests[0].IsSelected = true;
        Assert.True(vm.RunCommand.CanExecute(null));

        var tempCsv = Path.Combine(Path.GetTempPath(), $"ghostman_runner_{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllText(tempCsv, "id,name\n1,alpha\n2,beta\n");
            vm.LoadDataFile(tempCsv);

            Assert.Null(vm.DataError);
            Assert.Equal("2 row(s) loaded (CSV)", vm.DataSummary);
            Assert.Equal(2, vm.Iterations);

            vm.DelayMs = 25;
            await vm.RunCommand.ExecuteAsync(null);

            Assert.NotNull(capturedReqs);
            Assert.Single(capturedReqs);
            Assert.Equal(2, capturedOptions!.Iterations);
            Assert.Equal(25, capturedOptions.DelayMs);
            Assert.Equal(2, capturedOptions.DataRows!.Count);
            Assert.Equal(1, vm.TotalRequestsRun);
            Assert.Equal(1, vm.PassedTestsCount);
            Assert.Equal(0, vm.FailedTestsCount);
            Assert.Single(vm.Results);
        }
        finally
        {
            if (File.Exists(tempCsv)) File.Delete(tempCsv);
        }
    }

    [Fact]
    public async Task CollectionRunnerViewModel_ReorderingRequestsChangesExecutionOrder()
    {
        var col = SampleCollection(); // tree order: List (in folder), Health (root)
        IReadOnlyList<RequestDef>? capturedReqs = null;

        var vm = new CollectionRunnerViewModel(col, null, (_, reqs, _, _, _) =>
        {
            capturedReqs = reqs;
            return Task.FromResult(new CollectionRunResult([], 0, 0, 0, 0, false));
        });

        Assert.Equal(["List", "Health"], vm.Requests.Select(r => r.Name));
        Assert.Same(vm.Requests[0], vm.SelectedRequest);
        Assert.False(vm.MoveUpCommand.CanExecute(null));
        Assert.True(vm.MoveDownCommand.CanExecute(null));

        vm.MoveDownCommand.Execute(null);
        Assert.Equal(["Health", "List"], vm.Requests.Select(r => r.Name));
        Assert.True(vm.MoveUpCommand.CanExecute(null));
        Assert.False(vm.MoveDownCommand.CanExecute(null));

        await vm.RunCommand.ExecuteAsync(null);
        Assert.Equal(["Health", "List"], capturedReqs!.Select(r => r.Name));

        vm.MoveUpCommand.Execute(null);
        Assert.Equal(["List", "Health"], vm.Requests.Select(r => r.Name));
    }
}
