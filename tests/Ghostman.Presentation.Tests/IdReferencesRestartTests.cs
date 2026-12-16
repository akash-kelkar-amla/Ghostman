using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>
/// Open tabs and the active environment are found again by id after a restart, whatever was added, removed or
/// renamed around them in between, as a sync pull will do (ADR 0029, plan step 1.3).
/// </summary>
public class IdReferencesRestartTests : IDisposable
{
    readonly string path = Path.Combine(Path.GetTempPath(), $"ghostman-refs-{Guid.NewGuid():N}.json");

    public void Dispose() => File.Delete(path);

    MainViewModel Start() => new(new JsonAppDataStore(path, TestKeys.Fixed), new RequestExecutor(new HttpClient()));

    /// <summary>A session with one collection ("c": requests "a" and "b", "b" with examples "x" and "y") and environments "dev" and "prod".</summary>
    MainViewModel Seeded()
    {
        var data = new AppData();
        data.Collections.Add(new Collection
        {
            Name = "c",
            Requests =
            {
                new RequestDef { Name = "a", Url = "http://a" },
                new RequestDef { Name = "b", Url = "http://b", SavedResponses = { new SavedResponse { Name = "x" }, new SavedResponse { Name = "y" } } },
            },
        });
        data.Envs.Add(new EnvironmentSet { Name = "dev" });
        data.Envs.Add(new EnvironmentSet { Name = "prod" });
        new JsonAppDataStore(path, TestKeys.Fixed).Save(data);
        return Start();
    }

    /// <summary>Changes the saved data between two sessions, the way a pull from another device would.</summary>
    void BetweenSessions(Action<AppData> change)
    {
        var store = new JsonAppDataStore(path, TestKeys.Fixed);
        var data = store.Load();
        change(data);
        store.Save(data);
    }

    [Fact]
    public void Restart_AfterCollectionsAndRequestsWereAddedBeforeIt_ReopensTheSameRequest()
    {
        var vm = Seeded();
        var b = vm.Collections.Items[0].Requests[1];
        vm.Tabs.Open(b, b);
        vm.Persist();

        BetweenSessions(data =>
        {
            data.Collections[0].Requests.Insert(0, new RequestDef { Name = "pulled" });
            data.Collections.Insert(0, new Collection { Name = "pulled", Requests = { new RequestDef { Name = "other" }, new RequestDef { Name = "another" } } });
        });
        var again = Start();

        Assert.Equal("b", again.Tabs.Selected.Origin!.Name);
        Assert.Same(again.Collections.Items[1].Requests[2], again.Tabs.Selected.Origin);
    }

    [Fact]
    public void Restart_AfterTheRequestWasDeleted_KeepsTheTabWithoutAStoredRequest()
    {
        var vm = Seeded();
        var b = vm.Collections.Items[0].Requests[1];
        vm.Tabs.Open(b, b);
        vm.Editor.Url = "http://edited";
        vm.Persist();

        BetweenSessions(data => data.Collections[0].Requests.RemoveAt(1));
        var again = Start();

        Assert.Null(again.Tabs.Selected.Origin);
        Assert.Equal("http://edited", again.Editor.Url);
    }

    [Fact]
    public void Restart_AfterASavedResponseWasAddedBeforeIt_ReopensTheSameExample()
    {
        var vm = Seeded();
        var b = vm.Collections.Items[0].Requests[1];
        vm.Tabs.OpenExample(b, b.SavedResponses[1]);
        vm.Persist();

        BetweenSessions(data => data.Collections[0].Requests[1].SavedResponses.Insert(0, new SavedResponse { Name = "pulled" }));
        var again = Start();

        Assert.Equal("y", again.Tabs.Selected.Example!.Name);
    }

    [Fact]
    public void Restart_AfterTheExampleWasDeleted_ShowsItsRequest()
    {
        var vm = Seeded();
        var b = vm.Collections.Items[0].Requests[1];
        vm.Tabs.OpenExample(b, b.SavedResponses[1]);
        vm.Persist();

        BetweenSessions(data => data.Collections[0].Requests[1].SavedResponses.RemoveAt(1));
        var again = Start();

        Assert.Null(again.Tabs.Selected.Example);
        Assert.Equal("b", again.Tabs.Selected.Origin!.Name);
    }

    [Fact]
    public void Restart_AfterTheActiveEnvironmentWasRenamedAndAnotherTookItsName_KeepsTheSameEnvironment()
    {
        var vm = Seeded();
        vm.Environments.Selected = vm.Environments.Items[1];
        var id = vm.Environments.Items[1].Id;
        vm.Persist();

        BetweenSessions(data =>
        {
            data.Envs[1].Name = "production";
            data.Envs.Insert(0, new EnvironmentSet { Name = "prod" });
        });
        var again = Start();

        Assert.Equal("production", again.Environments.Selected!.Name);
        Assert.Equal(id, again.Environments.Selected.Id);
    }

    [Fact]
    public void Restart_AfterTheActiveEnvironmentWasDeleted_HasNoActiveEnvironment()
    {
        var vm = Seeded();
        vm.Environments.Selected = vm.Environments.Items[1];
        vm.Persist();

        BetweenSessions(data => data.Envs.RemoveAt(1));

        Assert.Null(Start().Environments.Selected);
    }

    [Fact]
    public void Restart_WithNoActiveEnvironment_StaysWithout()
    {
        var vm = Seeded();
        vm.Persist();

        Assert.Null(Start().Environments.Selected);
    }

    [Fact]
    public void Restart_WithDefaultEnvironment_PreselectsDefaultOverLastActive()
    {
        var vm = Seeded();
        var dev = vm.Environments.Items[0];
        var prod = vm.Environments.Items[1];
        vm.Environments.SetDefaultCommand.Execute(dev);
        vm.Environments.Selected = prod;
        vm.Persist();

        var again = Start();

        Assert.Equal("dev", again.Environments.Selected!.Name);
        Assert.Equal("dev", again.Environments.DefaultEnvironment!.Name);
    }

    [Fact]
    public void Restart_AfterDefaultEnvironmentCleared_RestoresLastActive()
    {
        var vm = Seeded();
        var dev = vm.Environments.Items[0];
        var prod = vm.Environments.Items[1];
        vm.Environments.SetDefaultCommand.Execute(dev);
        vm.Persist();

        var mid = Start();
        mid.Environments.SetDefaultCommand.Execute(mid.Environments.Items[0]);
        mid.Environments.Selected = mid.Environments.Items[1];
        mid.Persist();

        var again = Start();

        Assert.Null(again.Environments.DefaultEnvironment);
        Assert.Equal(prod.Id, again.Environments.Selected!.Id);
    }
}
