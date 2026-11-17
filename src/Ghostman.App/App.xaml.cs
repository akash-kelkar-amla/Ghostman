using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using Ghostman.Core.Http;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.Storage;
using Ghostman.ViewModels;
using Ghostman.Views;

namespace Ghostman;

public partial class App : Application
{
    DataLock? dataLock; // held until the process ends

    /// <summary>Composition root: the only place that knows the concrete implementations.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // One Ghostman per data file (ADR 0030): a second one would overwrite what this one saves.
        var dataPath = JsonAppDataStore.DefaultPath;
        dataLock = DataLock.TryAcquire(dataPath);
        if (dataLock == null)
        {
            MessageBox.Show(
                $"Ghostman is already open with this data, or its folder cannot be written:\n\n{dataPath}\n\nSwitch to the Ghostman window that is already open.",
                "Ghostman", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // Hosts behind a bot check are sent through Edge's engine (ADR 0043); it keeps its profile next to the data.
        var executor = new RequestExecutor
        {
            Browser = new Ghostman.Http.BrowserEngineHandler(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataPath))!, "WebView2"), Dispatcher),
        };

        // Sharing is optional: without a valid sharing.json the app stays purely local.
        ISharingClient? sharing = null;
        ISignIn? signIn = null;
        var keys = new DpapiKeyStore(dataPath + ".key");
        if (SharingConfig.Load(SharingConfig.DefaultPath) is { } config)
        {
            // The sign-in is remembered next to the data it belongs to (ADR 0034).
            var session = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataPath))!, "session.json");
            var oidc = new OidcSignIn(config, new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
                url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }), session, keys);
            signIn = oidc;
            var http = new HttpClient { BaseAddress = new Uri(config.Server.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
            sharing = new HttpSharingClient(http, oidc.TokenAsync, oidc.Rejected);
        }

        var vm = new MainViewModel(new JsonAppDataStore(dataPath, keys), executor, sharing, signIn);
        new MainWindow(vm).Show();
    }
}
