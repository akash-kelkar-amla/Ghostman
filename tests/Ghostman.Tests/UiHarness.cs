using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;
using Ghostman.Views;

namespace Ghostman.Tests;

/// <summary>Runs a test against the real main window, shown off-screen, on an STA thread.</summary>
static class UiHarness
{
    class MemoryStore : IAppDataStore
    {
        private AppData _data;
        public MemoryStore(AppData? initial = null) => _data = initial ?? new();
        public AppData Load() => _data;
        public void Save(AppData d) => _data = d;
    }

    public static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>Lets pending layout and bindings (and Loaded-priority work) run.</summary>
    public static void Pump(Window w) => w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });

    /// <summary>A named control of the window, or of the request's auth fields, which sit in their own control (ADR 0036).</summary>
    public static object Find(Window w, string name) => w.FindName(name) ?? ((FrameworkElement)w.FindName("RequestAuth")).FindName(name);

    public static string BigJson(int users) =>
        "{\"users\":[" + string.Join(",", Enumerable.Range(1, users).Select(i => $"{{\"id\":{i},\"name\":\"user number {i}\",\"email\":\"user{i}@example.com\"}}")) + "]}";

    /// <summary>Shows the main window with <paramref name="body"/> (default: 300 users) as the response and runs the test.</summary>
    public static void InWindow(Action<Window, MainViewModel> test, string? body = null) => OnSta(() =>
    {
        var vm = new MainViewModel(new MemoryStore(), new RequestExecutor(new HttpClient()));
        var window = new MainWindow(vm)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0, Width = 1200, Height = 760, ShowInTaskbar = false,
        };
        // Stub dialog delegates so tests run headlessly without blocking on modal dialogs.
        vm.Environments.EditRequested = null;
        vm.Variables.EditRequested = null;
        window.Show();
        try
        {
            body ??= BigJson(300);
            vm.Response.Show(new ResponseResult(200, "OK", 1, body.Length, "", body, null));
            Pump(window);
            test(window, vm);
        }
        finally { window.Close(); }
    });

    /// <summary>Shows the main window at 820 x 520 without a response (fresh launch) and runs the test.</summary>
    public static void InCompactWindow(Action<Window, MainViewModel> test, ThemeChoice theme = ThemeChoice.Light) => OnSta(() =>
    {
        var appData = new AppData { Theme = theme };
        var store = new MemoryStore(appData);
        var vm = new MainViewModel(store, new RequestExecutor(new HttpClient()));
        var window = new MainWindow(vm)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0, Width = 820, Height = 520, ShowInTaskbar = false,
        };
        vm.Environments.EditRequested = null;
        vm.Variables.EditRequested = null;
        window.Show();
        try
        {
            Pump(window);
            test(window, vm);
        }
        finally { window.Close(); }
    });
}
