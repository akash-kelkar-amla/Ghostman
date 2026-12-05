using System.Diagnostics;
using System.IO;
using System.Linq;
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
    bool restarting;

    /// <summary>Composition root: the only place that knows the concrete implementations.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Profiles (ADR 0034): the account accounts.json names, else the local profile. GHOSTMAN_DATA names one
        // data file instead and turns profiles off, so tests and QA runs can prepare a folder.
        var profiles = Environment.GetEnvironmentVariable("GHOSTMAN_DATA") is { Length: > 0 } ? null : new Profiles(Profiles.DefaultRoot);
        profiles?.RemoveMarked(); // accounts signed out with "remove" go before anything is opened (ADR 0034, point 9)
        var profile = profiles?.Open;
        var dataPath = profiles?.DataPath(profile) ?? JsonAppDataStore.DefaultPath;

        // One Ghostman per data file (ADR 0030): a second one would overwrite what this one saves.
        dataLock = DataLock.TryAcquire(dataPath);
        if (dataLock == null)
        {
            MessageBox.Show(
                $"Ghostman is already open with this data, or its folder cannot be written:\n\n{dataPath}\n\nSwitch to the Ghostman window that is already open.",
                "Ghostman", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // The sign-in is remembered next to the data it belongs to; the local profile is never signed in, and a
        // session step 2.1 left there is dropped (ADR 0034, point 1 and amendment point 3).
        string? session = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataPath))!, "session.json");
        if (profiles != null && profile == null)
        {
            try { File.Delete(session); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            session = null;
        }

        // Hosts behind a bot check are sent through Edge's engine (ADR 0043); it keeps its profile next to the data.
        var executor = new RequestExecutor
        {
            Browser = new Ghostman.Http.BrowserEngineHandler(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataPath))!, "WebView2"), Dispatcher),
        };

        // Hosted service config is built in; sharing.json remains an override for self-hosting (ADR 0033 point 5).
        var keys = new DpapiKeyStore(dataPath + ".key");
        var config = SharingConfig.LoadOrDefault();
        var issuerHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        Action<string> browser = url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        var oidc = new OidcSignIn(config, issuerHttp, browser, session, keys);
        ISignIn signIn = oidc;
        var http = new HttpClient { BaseAddress = new Uri(config.Server.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        ISharingClient sharing = new HttpSharingClient(http, oidc.TokenAsync, oidc.Rejected);
        AccountViewModel? account = profiles != null
            ? new AccountViewModel(profiles, profile, oidc, () => new OidcSignIn(config, issuerHttp, browser, null, keys),
                path => new DpapiKeyStore(path), sharing)
            : null;

        var vm = new MainViewModel(new JsonAppDataStore(dataPath, keys), executor, sharing, signIn, account);
        vm.Sharing.TermsUrl = config.TermsUrl;
        vm.Sharing.PrivacyUrl = config.PrivacyUrl;
        vm.Sharing.OpenUrl = browser;
        var window = new MainWindow(vm);
        if (account != null)
        {
            // WPF's message boxes block, so each answer is ready at once (ADR 0059, amendment 2).
            account.AskCopyLocal = () => Task.FromResult<bool?>(MessageBox.Show(window,
                "This account is new on this computer.\n\nYes: start it with a copy of your local collections and environments.\nNo: start it empty.\n\n"
                + "Your local data stays as it is either way, and is what you see again when you are signed out.",
                "Ghostman", MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
            {
                MessageBoxResult.Yes => true,
                MessageBoxResult.No => false,
                _ => null,
            });
            account.AskKeep = () => Task.FromResult<bool?>(MessageBox.Show(window,
                $"Sign out of {account.Current}?\n\nYes: keep this account's data on this computer. You see it again when you sign in to it.\n"
                + "No: remove this account's data from this computer.\n\nEither way Ghostman restarts on your local data.",
                "Ghostman", MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
            {
                MessageBoxResult.Yes => true,
                MessageBoxResult.No => false,
                _ => null,
            });
            account.ConfirmRemove = count => Task.FromResult(MessageBox.Show(window,
                $"{count} change(s) in shared collections have not reached the server yet and will be lost.\n\nRemove this account's data anyway?",
                "Ghostman", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
            account.ShowMessage = text => MessageBox.Show(window, text, "Ghostman", MessageBoxButton.OK, MessageBoxImage.Warning);
            // Saves through the normal close; restarts only if the close went ahead (ADR 0034, amendment point 2).
            account.Restart = () =>
            {
                foreach (var other in Windows.OfType<Window>().Where(w => w != window).ToList()) other.Close();
                restarting = true;
                window.Close();
                restarting = !window.IsVisible;
            };
        }
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // The lock is let go before the new process starts, so it never meets its predecessor's lock.
        dataLock?.Dispose();
        if (restarting) Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false });
        base.OnExit(e);
    }
}
