using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;
using Ghostman.Core.Updates;

namespace Ghostman.ViewModels;

/// <summary>Checks for newer Ghostman releases and exposes non-intrusive update state (ADR 0066).</summary>
public partial class UpdatesViewModel : ObservableObject
{
    readonly RequestSettings settings;
    readonly IUpdateChecker checker;
    bool dismissed;

    public UpdatesViewModel(RequestSettings settings, IUpdateChecker? checker = null, Action<string>? openUrl = null)
    {
        this.settings = settings;
        this.checker = checker ?? new UpdateChecker();
        OpenUrl = openUrl;
    }

    public Action<string>? OpenUrl { get; set; }

    public string CurrentVersion => AppVersion.Current;

    [ObservableProperty]
    bool isChecking;

    [ObservableProperty]
    string statusMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBannerVisible))]
    [NotifyPropertyChangedFor(nameof(BannerText))]
    ReleaseInfo? availableUpdate;

    public bool IsBannerVisible => AvailableUpdate != null && !dismissed;

    public string BannerText => AvailableUpdate is { } u ? $"Ghostman {u.Version} is available." : "";

    /// <summary>Background check at startup: silent on errors and respects CheckForUpdates / SkippedUpdateVersion.</summary>
    public async Task CheckOnStartupAsync(CancellationToken ct = default)
    {
        if (!settings.CheckForUpdates || IsChecking) return;
        IsChecking = true;
        try
        {
            var result = await checker.CheckAsync(ct);
            if (result.IsUpdateAvailable && result.Latest is { } latest &&
                !string.Equals(latest.Version, settings.SkippedUpdateVersion, StringComparison.OrdinalIgnoreCase))
            {
                dismissed = false;
                AvailableUpdate = latest;
                StatusMessage = $"Ghostman {latest.Version} is available.";
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            // Startup check is best-effort and never surfaces offline/network errors.
        }
        finally
        {
            IsChecking = false;
        }
    }

    [RelayCommand]
    async Task CheckForUpdatesAsync()
    {
        if (IsChecking) return;
        IsChecking = true;
        StatusMessage = "Checking for updates…";
        try
        {
            var result = await checker.CheckAsync();
            if (result.RateLimitedUntil is { } until)
            {
                StatusMessage = until == DateTimeOffset.MaxValue
                    ? "GitHub's update check limit was reached; try again later."
                    : $"GitHub's update check limit was reached; try again after {until.ToLocalTime():HH:mm}.";
                return;
            }
            if (!string.IsNullOrEmpty(result.Error))
            {
                StatusMessage = $"Could not check for updates: {result.Error}";
                return;
            }
            if (result.IsUpdateAvailable && result.Latest is { } latest)
            {
                dismissed = false;
                AvailableUpdate = latest;
                StatusMessage = $"Ghostman {latest.Version} is available.";
                OnPropertyChanged(nameof(IsBannerVisible));
            }
            else
            {
                AvailableUpdate = null;
                StatusMessage = $"You're up to date ({result.CurrentVersion}).";
            }
        }
        finally
        {
            IsChecking = false;
        }
    }

    [RelayCommand]
    void DownloadUpdate()
    {
        if (AvailableUpdate?.ReleaseUrl is { Length: > 0 } url)
            OpenUrl?.Invoke(url);
    }

    [RelayCommand]
    void SkipVersion()
    {
        if (AvailableUpdate is { } u)
            settings.SkippedUpdateVersion = u.Version;
        dismissed = true;
        OnPropertyChanged(nameof(IsBannerVisible));
    }

    [RelayCommand]
    void DismissBanner()
    {
        dismissed = true;
        OnPropertyChanged(nameof(IsBannerVisible));
    }
}
