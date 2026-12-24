namespace Ghostman.Core.Updates;

/// <summary>The update checker of the Microsoft Store package (ADR 0097): the Store updates Ghostman, so it never calls GitHub.</summary>
public sealed class StoreUpdateChecker : IUpdateChecker
{
    public bool UpdatedByStore => true;

    public Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default) =>
        Task.FromResult(new UpdateCheckResult(false, AppVersion.Current));

    /// <summary>
    /// True when the app in <paramref name="appDir"/> was installed as a package: only then is its manifest next to the exe.
    /// Asking Windows for the package identity instead is wrong when another packaged app, such as a terminal, started Ghostman.
    /// </summary>
    public static bool IsStorePackage(string appDir) => File.Exists(Path.Combine(appDir, "AppxManifest.xml"));
}
