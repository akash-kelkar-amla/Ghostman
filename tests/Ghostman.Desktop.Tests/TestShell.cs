using System.Collections.ObjectModel;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>The shell window over a scratch data file (never the user's), with an environment and a request that use variables.</summary>
public static class TestShell
{
    public static string ScratchDataPath() =>
        Path.Combine(Path.GetTempPath(), "ghostman-desktop-tests", Guid.NewGuid().ToString("N"), "data.json");

    public static MainViewModel NewViewModel(string? dataPath = null)
    {
        var vm = new MainViewModel(new JsonAppDataStore(dataPath ?? ScratchDataPath(), DeviceKeys.None), new RequestExecutor());
        var env = new EnvironmentSet
        {
            Name = "Development",
            Vars = new ObservableCollection<Variable>
            {
                new() { Key = "host", Value = "https://api.example.com", Enabled = true },
                new() { Key = "userId", Value = "42", Enabled = true },
                new() { Key = "token", Value = "secret-token", Enabled = true },
            },
        };
        vm.Environments.Items.Add(env);
        vm.Environments.Selected = env;
        vm.Editor.Url = "{{host}}/users/{{userId}}/posts/{{missingId}}";
        vm.Editor.Body = "{\n  \"userId\": {{userId}},\n  \"active\": true\n}";
        return vm;
    }

    public static MainWindow NewWindow(out MainViewModel vm)
    {
        vm = NewViewModel();
        return new MainWindow(vm);
    }
}
