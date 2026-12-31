using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.Core.Updates;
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
        var vm = new MainViewModel(new JsonAppDataStore(dataPath ?? ScratchDataPath(), TestKey.Instance), new RequestExecutor(), updateChecker: NoUpdates.Instance);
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

    /// <summary>The fixed device key the test shell uses.</summary>
    public static IDeviceKeyStore DeviceKey => TestKey.Instance;

    /// <summary>A fixed device key: secrets are kept, so the store raises no start-up warning that would open a dialog.</summary>
    sealed class TestKey : IDeviceKeyStore
    {
        public static readonly TestKey Instance = new();
        static readonly byte[] Key32 = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        public byte[]? Key() => Key32;
    }

    /// <summary>An update checker that never calls GitHub: every opened window runs the startup check, and the live API allows 60 calls an hour.</summary>
    public sealed class NoUpdates : IUpdateChecker
    {
        public static readonly NoUpdates Instance = new();
        public Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default) => Task.FromResult(new UpdateCheckResult(false, "0.0.0"));
    }

    public static MainWindow NewWindow(out MainViewModel vm)
    {
        vm = NewViewModel();
        return new MainWindow(vm);
    }

    public static (MainWindow Window, MainViewModel Vm) Shown()
    {
        var window = NewWindow(out var vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    public static void Click(Button button)
    {
        if (button.Command is { } command) command.Execute(button.CommandParameter);
        else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    public static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);
}
