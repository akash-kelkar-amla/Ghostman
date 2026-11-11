using System.Net.Http;
using System.Windows;
using Ghostman.Core.Http;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.Sharing;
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

        var executor = new RequestExecutor();

        // Sharing is optional: without a valid sharing.json the app stays purely local.
        ISharingClient? sharing = null;
        ISignIn? signIn = null;
        if (SharingConfig.Load(SharingConfig.DefaultPath) is { } config)
        {
            signIn = new EntraSignIn(config);
            var http = new HttpClient { BaseAddress = new Uri(config.Server.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
            sharing = new HttpSharingClient(http, signIn.TokenAsync);
        }

        var vm = new MainViewModel(new JsonAppDataStore(dataPath, new DpapiKeyStore(dataPath + ".key")), executor, sharing, signIn);
        new MainWindow(vm).Show();
    }
}
