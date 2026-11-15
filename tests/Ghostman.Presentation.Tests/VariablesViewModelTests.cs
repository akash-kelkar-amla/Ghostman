using System.Collections.ObjectModel;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class VariablesViewModelTests
{
    class MemoryStore(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    [Fact]
    public void ReflectsVariablesAcrossAllScopes_AndRaisesNotifications()
    {
        var envs = new ObservableCollection<EnvironmentSet>();
        var envVm = new EnvironmentsViewModel(envs, null);
        var globals = new ObservableCollection<Variable>();
        var vm = new VariablesViewModel(envVm, globals);

        var changedProps = new HashSet<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) changedProps.Add(e.PropertyName);
        };

        // 1. Initial empty state
        Assert.Equal("No environment", vm.ActiveEnvironmentTitle);
        Assert.Empty(vm.ActiveEnvironmentVars);
        Assert.False(vm.HasActiveEnvironment);
        Assert.True(vm.IsActiveEnvironmentNone);
        Assert.False(vm.IsActiveEnvironmentEmpty);

        Assert.Equal("Collection Variables", vm.CollectionScopeTitle);
        Assert.Empty(vm.CollectionScopeVars);
        Assert.False(vm.HasCollectionScope);
        Assert.True(vm.IsCollectionScopeNone);
        Assert.False(vm.IsCollectionScopeEmpty);

        Assert.Empty(vm.GlobalVars);
        Assert.False(vm.HasGlobals);

        // 2. Select environment with no variables
        changedProps.Clear();
        var devEnv = new EnvironmentSet { Name = "Development" };
        envs.Add(devEnv);
        envVm.Selected = devEnv;

        Assert.Equal("Development", vm.ActiveEnvironmentTitle);
        Assert.Empty(vm.ActiveEnvironmentVars);
        Assert.False(vm.HasActiveEnvironment);
        Assert.False(vm.IsActiveEnvironmentNone);
        Assert.True(vm.IsActiveEnvironmentEmpty);
        Assert.Contains(nameof(vm.ActiveEnvironmentTitle), changedProps);
        Assert.Contains(nameof(vm.ActiveEnvironmentVars), changedProps);
        Assert.Contains(nameof(vm.HasActiveEnvironment), changedProps);

        // 3. Add variable to environment
        changedProps.Clear();
        var envVar = new Variable { Key = "env_key", Value = "env_val", Secret = true };
        devEnv.Vars.Add(envVar);

        Assert.Single(vm.ActiveEnvironmentVars);
        Assert.True(vm.HasActiveEnvironment);
        Assert.False(vm.IsActiveEnvironmentEmpty);
        Assert.Contains(nameof(vm.HasActiveEnvironment), changedProps);

        // 4. Edit environment variable
        changedProps.Clear();
        envVar.Value = "new_env_val";
        Assert.Equal("new_env_val", vm.ActiveEnvironmentVars[0].Value);
        Assert.Contains(nameof(vm.ActiveEnvironmentVars), changedProps);

        // 5. Rename environment
        changedProps.Clear();
        devEnv.Name = "Dev 2";
        Assert.Equal("Dev 2", vm.ActiveEnvironmentTitle);
        Assert.Contains(nameof(vm.ActiveEnvironmentTitle), changedProps);

        // 6. Set Collection scope with variables
        changedProps.Clear();
        var col = new Collection { Name = "Users API" };
        col.Variables.Add(new Variable { Key = "col_key", Value = "col_val" });
        vm.Collection = col;

        Assert.Equal("Users API Variables", vm.CollectionScopeTitle);
        Assert.Single(vm.CollectionScopeVars);
        Assert.True(vm.HasCollectionScope);
        Assert.False(vm.IsCollectionScopeNone);
        Assert.False(vm.IsCollectionScopeEmpty);
        Assert.Contains(nameof(vm.CollectionScopeTitle), changedProps);
        Assert.Contains(nameof(vm.CollectionScopeVars), changedProps);
        Assert.Contains(nameof(vm.HasCollectionScope), changedProps);

        // 7. Rename collection
        changedProps.Clear();
        col.Name = "Accounts API";
        Assert.Equal("Accounts API Variables", vm.CollectionScopeTitle);
        Assert.Contains(nameof(vm.CollectionScopeTitle), changedProps);

        // 8. Add global variable
        changedProps.Clear();
        var globVar = new Variable { Key = "glob_key", Value = "glob_val" };
        globals.Add(globVar);

        Assert.Single(vm.GlobalVars);
        Assert.True(vm.HasGlobals);
        Assert.Contains(nameof(vm.GlobalVars), changedProps);
        Assert.Contains(nameof(vm.HasGlobals), changedProps);

        // 9. Remove environment
        changedProps.Clear();
        envVm.Selected = null;
        Assert.Equal("No environment", vm.ActiveEnvironmentTitle);
        Assert.Empty(vm.ActiveEnvironmentVars);
        Assert.False(vm.HasActiveEnvironment);
        Assert.True(vm.IsActiveEnvironmentNone);
        Assert.Contains(nameof(vm.ActiveEnvironmentTitle), changedProps);
    }

    [Fact]
    public void SwitchingTabs_UpdatesCollectionScopeVars()
    {
        var data = new AppData();
        var reqA = new RequestDef { Name = "Req A", Url = "http://a.test" };
        var colA = new Collection { Name = "Collection A", Requests = [reqA] };
        colA.Variables.Add(new Variable { Key = "a_key", Value = "a_val" });

        var reqB = new RequestDef { Name = "Req B", Url = "http://b.test" };
        var colB = new Collection { Name = "Collection B", Requests = [reqB] };
        colB.Variables.Add(new Variable { Key = "b_key", Value = "b_val" });

        data.Collections.Add(colA);
        data.Collections.Add(colB);

        var mainVm = new MainViewModel(new MemoryStore(data), new RequestExecutor(new HttpClient()));

        // Initially may have a default new tab
        Assert.True(mainVm.Variables.IsCollectionScopeNone);

        // Open Req A in a tab
        var tabA = mainVm.Tabs.Open(reqA, reqA);
        mainVm.Tabs.Selected = tabA;

        Assert.Equal("Collection A Variables", mainVm.Variables.CollectionScopeTitle);
        Assert.Single(mainVm.Variables.CollectionScopeVars);
        Assert.Equal("a_key", mainVm.Variables.CollectionScopeVars[0].Key);
        Assert.True(mainVm.Variables.HasCollectionScope);

        // Open Req B in a tab and select it
        var tabB = mainVm.Tabs.Open(reqB, reqB);
        mainVm.Tabs.Selected = tabB;

        Assert.Equal("Collection B Variables", mainVm.Variables.CollectionScopeTitle);
        Assert.Single(mainVm.Variables.CollectionScopeVars);
        Assert.Equal("b_key", mainVm.Variables.CollectionScopeVars[0].Key);
        Assert.True(mainVm.Variables.HasCollectionScope);

        // Create a new unsaved tab and select it
        mainVm.Tabs.NewCommand.Execute(null);
        Assert.Equal("Collection Variables", mainVm.Variables.CollectionScopeTitle);
        Assert.Empty(mainVm.Variables.CollectionScopeVars);
        Assert.False(mainVm.Variables.HasCollectionScope);
        Assert.True(mainVm.Variables.IsCollectionScopeNone);

        // Switch back to tab A
        mainVm.Tabs.Selected = tabA;
        Assert.Equal("Collection A Variables", mainVm.Variables.CollectionScopeTitle);
        Assert.Single(mainVm.Variables.CollectionScopeVars);
        Assert.Equal("a_key", mainVm.Variables.CollectionScopeVars[0].Key);
    }
}
