using System.Diagnostics;
using Ghostman.Core.Ai;
using Ghostman.Core.Http;
using Ghostman.Core.Security;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.Desktop.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Desktop;

/// <summary>
/// The composition root (ADR 0059), mirroring Ghostman.App's: the same profiles, data lock, data file, sign-in and
/// sharing as the WPF app, so the two front ends read the same data (never at the same time). Sharing stays off
/// without a sharing.json, as in WPF.
/// </summary>
public sealed class Shell : IDisposable
{
    readonly DataLock dataLock; // held while the app runs: one Ghostman per data file (ADR 0030)
    readonly RequestExecutor executor;
    readonly HttpClient issuerHttp;
    readonly HttpClient http;
    readonly HttpClient geminiHttp;
    readonly PreviewFiles previews;

    public MainViewModel ViewModel { get; }
    public string DataPath { get; }

    /// <summary>The profile's temp folder: preview files and the preview engine's profile (ADR 0075).</summary>
    public string TempFolder => TempFolderFor(DataPath);

    Shell(DataLock dataLock, string dataPath, MainViewModel vm, RequestExecutor executor, HttpClient issuerHttp, HttpClient http, HttpClient geminiHttp, PreviewFiles previews) =>
        (this.dataLock, DataPath, ViewModel, this.executor, this.issuerHttp, this.http, this.geminiHttp, this.previews) =
            (dataLock, dataPath, vm, executor, issuerHttp, http, geminiHttp, previews);

    static string TempFolderFor(string dataPath) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataPath))!, "Temp");

    /// <summary>
    /// Opens the data file: <paramref name="dataPath"/> when given, else GHOSTMAN_DATA (one file, profiles off), else
    /// the open profile's (ADR 0034). Null when another Ghostman holds it; <paramref name="lockedPath"/> then names it.
    /// <paramref name="sharingConfig"/> overrides where sharing.json is read (tests); null reads the default place.
    /// </summary>
    public static Shell? Open(string? dataPath, out string lockedPath, string? sharingConfig = null)
    {
        Profiles? profiles = null;
        string? profile = null;
        if (dataPath == null)
        {
            profiles = Environment.GetEnvironmentVariable("GHOSTMAN_DATA") is { Length: > 0 } ? null : new Profiles(Profiles.DefaultRoot);
            profiles?.RemoveMarked(); // accounts signed out with "remove" go before anything is opened (ADR 0034, point 9)
            profile = profiles?.Open;
            dataPath = profiles?.DataPath(profile) ?? JsonAppDataStore.DefaultPath;
        }
        lockedPath = dataPath;

        var restart = Environment.GetEnvironmentVariable("GHOSTMAN_RESTART") == "1";
        if (restart) Environment.SetEnvironmentVariable("GHOSTMAN_RESTART", null);
        if (AcquireLock(dataPath, restart) is not { } held) return null;

        // The device key from the system's secret store (ADR 0031, 0063): DPAPI, the Keychain, or the Secret Service.
        // Without one, secrets live for the session only and the store says so at start-up.
        var keys = KeysFor(dataPath + ".key");

        // The sign-in is remembered next to the data it belongs to; the local profile is never signed in, and a
        // session left there is dropped (ADR 0034, point 1 and amendment point 3).
        string? session = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataPath))!, "session.json");
        if (profiles != null && profile == null)
        {
            try { File.Delete(session); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            session = null;
        }

        // Hosted service config is built in; sharing.json remains an override for self-hosting (ADR 0033 point 5).
        var config = SharingConfig.LoadOrDefault(sharingConfig);
        var issuerHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        Action<string> browser = url => { if (WebLinks.Web(url) is { } web) OpenWithShell(web.AbsoluteUri); };   // http(s) only (#235)
        var oidc = new OidcSignIn(config, issuerHttp, browser, session, keys);
        ISignIn signIn = oidc;
        var http = new HttpClient { BaseAddress = new Uri(config.Server.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        ISharingClient sharing = new HttpSharingClient(http, oidc.TokenAsync, oidc.Rejected);
        AccountViewModel? account = profiles != null
            ? new AccountViewModel(profiles, profile, oidc, () => new OidcSignIn(config, issuerHttp, browser, null, keys), KeysFor, sharing)
            : null;

        var geminiHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var executor = NewExecutor(dataPath);
        var vm = new MainViewModel(new JsonAppDataStore(dataPath, keys), executor, sharing, signIn, account, geminiClient: new GeminiClient(geminiHttp),
            cookieJar: new CookieJarStore(CookieJarStore.PathFor(dataPath), keys));
        vm.Sharing.Membership.TermsUrl = config.TermsUrl;
        vm.Sharing.Membership.PrivacyUrl = config.PrivacyUrl;
        vm.Sharing.Membership.OpenUrl = browser;
        var previews = new PreviewFiles(TempFolderFor(dataPath));
        vm.OpenHtmlInBrowser = html => OpenWithShell(previews.Write(html));   // our own temp file; its CSP blocks scripts (#235)
        return new Shell(held, dataPath, vm, executor, issuerHttp, http, geminiHttp, previews);
    }

    /// <summary>Opens a target with the OS (open / xdg-open elsewhere); callers pass only checked web URLs or our own files.</summary>
    public static void OpenWithShell(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    /// <summary>
    /// The request executor: on Windows, hosts behind a bot check are sent through Edge's engine, which keeps its profile
    /// next to the data (ADR 0043, 0064); elsewhere a blocked request ends with a notice saying why.
    /// </summary>
    public static RequestExecutor NewExecutor(string dataPath) => new()
    {
        Browser = OperatingSystem.IsWindows()
            ? new Http.BrowserEngineHandler(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataPath))!, "WebView2"))
            : null,
    };

    /// <summary>The key store for a key file path on this operating system.</summary>
    public static IDeviceKeyStore KeysFor(string keyPath) =>
        OperatingSystem.IsWindows() ? new DpapiKeyStore(keyPath)
        : OperatingSystem.IsMacOS() ? new MacKeychainKeyStore(keyPath)
        : OperatingSystem.IsLinux() ? new SecretToolKeyStore(keyPath)
        : DeviceKeys.None;

    static DataLock? AcquireLock(string dataPath, bool retry)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (DataLock.TryAcquire(dataPath) is { } held) return held;
            if (!retry || attempt >= 20) return null;
            Thread.Sleep(100);
        }
    }

    public void Dispose()
    {
        try
        {
            (executor.Browser as IDisposable)?.Dispose();
            executor.Dispose();
            geminiHttp.Dispose();
            http.Dispose();
            issuerHttp.Dispose();
            previews.Dispose();
        }
        finally
        {
            dataLock.Dispose();
        }
    }
}
