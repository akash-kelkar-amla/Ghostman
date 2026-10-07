using System.Net.Http;
using System.Windows;
using Ghostman.Core.Http;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;
using Ghostman.Views;

namespace Ghostman;

public partial class App : Application
{
    /// <summary>Composition root: the only place that knows the concrete implementations.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var executor = new RequestExecutor(new HttpClient { Timeout = TimeSpan.FromSeconds(60) });
        var vm = new MainViewModel(new JsonAppDataStore(JsonAppDataStore.DefaultPath), executor);
        new MainWindow(vm).Show();
    }
}
