using System.Net.Http;
using System.Windows;
using Ghostman.Core.Http;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.Sharing;
using Ghostman.ViewModels;
using Ghostman.Views;

namespace Ghostman;

public partial class App : Application
{
    /// <summary>Composition root: the only place that knows the concrete implementations.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var executor = new RequestExecutor(new HttpClient(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(60) });

        // Sharing is optional: without a valid sharing.json the app stays purely local.
        ISharingClient? sharing = null;
        ISignIn? signIn = null;
        if (SharingConfig.Load(SharingConfig.DefaultPath) is { } config)
        {
            signIn = new EntraSignIn(config);
            var http = new HttpClient { BaseAddress = new Uri(config.Server.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
            sharing = new HttpSharingClient(http, signIn.TokenAsync);
        }

        var vm = new MainViewModel(new JsonAppDataStore(JsonAppDataStore.DefaultPath), executor, sharing, signIn);
        new MainWindow(vm).Show();
    }
}
