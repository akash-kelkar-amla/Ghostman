using System.Diagnostics;
using Ghostman.Core.Ai;
using Ghostman.Core.Http;
using Ghostman.Core.Mock;
using Ghostman.Core.Models;
using Ghostman.Core.Security;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.Core.Updates;
using Ghostman.Desktop.Storage;
using Ghostman.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Ghostman.Desktop;

/// <summary>
/// The composition root (ADR 0059, ADR 0092): wires the application graph with
/// <see cref="Microsoft.Extensions.DependencyInjection"/> while keeping Core and Presentation free of container packages.
/// </summary>
public sealed class Shell : IDisposable
{
    readonly DataLock dataLock; // held while the app runs: one Ghostman per data file (ADR 0030)
    readonly ServiceProvider services;

    public MainViewModel ViewModel { get; }
    public IServiceProvider Services => services;
    public string DataPath { get; }

    /// <summary>The profile's temp folder: preview files and the preview engine's profile (ADR 0075).</summary>
    public string TempFolder => TempFolderFor(DataPath);

    Shell(DataLock dataLock, string dataPath, ServiceProvider services)
    {
        this.dataLock = dataLock;
        DataPath = dataPath;
        this.services = services;
        ViewModel = services.GetRequiredService<MainViewModel>();
    }

    static string TempFolderFor(string dataPath) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataPath))!, "Temp");

    internal sealed record HttpClientSet(HttpClient Issuer, HttpClient Sharing, HttpClient Gemini, HttpClient Updates, HttpClient OAuth2) : IDisposable
    {
        public void Dispose()
        {
            OAuth2.Dispose();
            Updates.Dispose();
            Gemini.Dispose();
            Sharing.Dispose();
            Issuer.Dispose();
        }
    }

    sealed class BrowserHandlerLease(RequestExecutor executor) : IDisposable
    {
        public void Dispose() => (executor.Browser as IDisposable)?.Dispose();
    }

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
        Action<string> browser = url => { if (WebLinks.Web(url) is { } web) OpenWithShell(web.AbsoluteUri); };   // http(s) only (#235)

        var collection = new ServiceCollection();
        collection.AddSingleton(config);
        collection.AddSingleton(keys);
        collection.AddSingleton<IFileSystem>(PhysicalFileSystem.Instance);
        collection.AddSingleton(_ => new HttpClientSet(
            Issuer: new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
            Sharing: new HttpClient { BaseAddress = new Uri(config.Server.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) },
            Gemini: new HttpClient { Timeout = TimeSpan.FromSeconds(60) },
            Updates: new HttpClient { Timeout = TimeSpan.FromSeconds(10) },
            OAuth2: new HttpClient { Timeout = TimeSpan.FromSeconds(30) }));
        collection.AddSingleton<OidcSignIn>(sp => new OidcSignIn(
            config,
            sp.GetRequiredService<HttpClientSet>().Issuer,
            browser,
            session,
            keys));
        collection.AddSingleton<ISignIn>(sp => sp.GetRequiredService<OidcSignIn>());
        collection.AddSingleton<ISharingClient>(sp =>
        {
            var oidc = sp.GetRequiredService<OidcSignIn>();
            return new HttpSharingClient(sp.GetRequiredService<HttpClientSet>().Sharing, oidc.TokenAsync, oidc.Rejected);
        });
        collection.AddSingleton<IGeminiClient>(sp => new GeminiClient(sp.GetRequiredService<HttpClientSet>().Gemini));
        collection.AddSingleton<IAiCliRunner>(ProcessAiCliRunner.Instance);
        collection.AddSingleton<IAiProviderFactory>(sp => new AiProviderFactory(
            sp.GetRequiredService<HttpClientSet>().Gemini,
            cliRunner: sp.GetRequiredService<IAiCliRunner>()));
        collection.AddSingleton<IAiClient>(sp => new AiClient(sp.GetRequiredService<IAiProviderFactory>()));
        collection.AddSingleton<IUpdateChecker>(sp => StoreUpdateChecker.IsStorePackage(AppContext.BaseDirectory)
            ? new StoreUpdateChecker()
            : new UpdateChecker(sp.GetRequiredService<HttpClientSet>().Updates));
        collection.AddSingleton<IOAuth2TokenClient>(sp => new OAuth2TokenClientService(sp.GetRequiredService<HttpClientSet>().OAuth2));
        collection.AddSingleton<Func<Collection, IMockServer>>(_ => c => new MockServer(c));
        collection.AddSingleton<IAppDataStore>(_ => new JsonAppDataStore(dataPath, keys));
        collection.AddSingleton(_ => new CookieJarStore(CookieJarStore.PathFor(dataPath), keys));
        collection.AddSingleton(_ => NewExecutor(dataPath));
        collection.AddSingleton(sp => new BrowserHandlerLease(sp.GetRequiredService<RequestExecutor>()));
        collection.AddSingleton(_ => new PreviewFiles(TempFolderFor(dataPath)));
        if (profiles != null)
        {
            collection.AddSingleton(sp => new AccountViewModel(
                profiles,
                profile,
                sp.GetRequiredService<OidcSignIn>(),
                () => new OidcSignIn(config, sp.GetRequiredService<HttpClientSet>().Issuer, browser, null, keys),
                KeysFor,
                sp.GetRequiredService<ISharingClient>(),
                sp.GetRequiredService<IFileSystem>()));
        }
        collection.AddSingleton(sp =>
        {
            var vm = new MainViewModel(
                sp.GetRequiredService<IAppDataStore>(),
                sp.GetRequiredService<RequestExecutor>(),
                sp.GetRequiredService<ISharingClient>(),
                sp.GetRequiredService<ISignIn>(),
                account: profiles != null ? sp.GetRequiredService<AccountViewModel>() : null,
                updateChecker: sp.GetRequiredService<IUpdateChecker>(),
                geminiClient: sp.GetRequiredService<IGeminiClient>(),
                cookieJar: sp.GetRequiredService<CookieJarStore>(),
                fileSystem: sp.GetRequiredService<IFileSystem>(),
                oauth2TokenClient: sp.GetRequiredService<IOAuth2TokenClient>(),
                mockServerFactory: sp.GetRequiredService<Func<Collection, IMockServer>>(),
                aiClient: sp.GetRequiredService<IAiClient>(),
                aiProviderFactory: sp.GetRequiredService<IAiProviderFactory>(),
                aiCliRunner: sp.GetRequiredService<IAiCliRunner>());
            vm.Sharing.Membership.TermsUrl = config.TermsUrl;
            vm.Sharing.Membership.PrivacyUrl = config.PrivacyUrl;
            vm.Sharing.Membership.OpenUrl = browser;
            var previews = sp.GetRequiredService<PreviewFiles>();
            vm.OpenHtmlInBrowser = html => OpenWithShell(previews.Write(html));   // our own temp file; its CSP blocks scripts (#235)
            return vm;
        });

        var provider = collection.BuildServiceProvider();
        // Ensure BrowserHandlerLease is created so WebView2's Browser handler is disposed when the ServiceProvider shuts down.
        _ = provider.GetRequiredService<BrowserHandlerLease>();
        return new Shell(held, dataPath, provider);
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
            services.Dispose();
        }
        finally
        {
            dataLock.Dispose();
        }
    }
}
