using Ghostman.Core.Http;
using Ghostman.Core.Storage;
using Ghostman.Desktop.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Desktop;

/// <summary>
/// The composition root (ADR 0059), mirroring Ghostman.App's: the same profiles, data lock and data file as the WPF
/// app, so the two front ends read the same data (never at the same time). Sharing, sign-in and the account menu
/// stay off until their 5.3 feature PR: nothing here syncs or touches session.json.
/// </summary>
public sealed class Shell : IDisposable
{
    readonly DataLock dataLock; // held while the app runs: one Ghostman per data file (ADR 0030)

    public MainViewModel ViewModel { get; }
    public string DataPath { get; }

    Shell(DataLock dataLock, string dataPath, MainViewModel vm) => (this.dataLock, DataPath, ViewModel) = (dataLock, dataPath, vm);

    /// <summary>
    /// Opens the data file: <paramref name="dataPath"/> when given, else GHOSTMAN_DATA (one file, profiles off), else
    /// the open profile's (ADR 0034). Null when another Ghostman holds it; <paramref name="lockedPath"/> then names it.
    /// </summary>
    public static Shell? Open(string? dataPath, out string lockedPath)
    {
        if (dataPath == null)
        {
            var profiles = Environment.GetEnvironmentVariable("GHOSTMAN_DATA") is { Length: > 0 } ? null : new Profiles(Profiles.DefaultRoot);
            profiles?.RemoveMarked(); // accounts signed out with "remove" go before anything is opened (ADR 0034, point 9)
            dataPath = profiles?.DataPath(profiles.Open) ?? JsonAppDataStore.DefaultPath;
        }
        lockedPath = dataPath;

        if (DataLock.TryAcquire(dataPath) is not { } held) return null;

        // Without the key a secret reads as empty and the next save would drop it, so Windows always uses DPAPI.
        // Elsewhere there is no store yet: secrets live for the session only and the store says so (ADR 0031).
        IDeviceKeyStore keys = OperatingSystem.IsWindows() ? new DpapiKeyStore(dataPath + ".key") : DeviceKeys.None;

        // No Edge fallback for bot checks yet: WebView2 is Windows-only and is ported on its own (ADR 0043, 0059).
        var vm = new MainViewModel(new JsonAppDataStore(dataPath, keys), new RequestExecutor());
        return new Shell(held, dataPath, vm);
    }

    public void Dispose() => dataLock.Dispose();
}
