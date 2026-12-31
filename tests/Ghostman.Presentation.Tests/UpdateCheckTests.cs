using Ghostman.Core.Models;
using Ghostman.Core.Updates;
using Ghostman.ViewModels;

namespace Ghostman.Presentation.Tests;

public class UpdateCheckTests
{
    [Fact]
    public async Task CheckOnStartupAsync_ShowsBanner_WhenNewerVersionAvailable()
    {
        var settings = new RequestSettings { CheckForUpdates = true };
        var checker = new StubChecker(new UpdateCheckResult(true, "1.0.0", new ReleaseInfo("1.2.0", "https://example.test/v1.2.0")));
        var vm = new UpdatesViewModel(settings, checker);

        await vm.CheckOnStartupAsync();

        Assert.True(vm.IsBannerVisible);
        Assert.Equal("Ghostman 1.2.0 is available.", vm.BannerText);
    }

    [Fact]
    public async Task CheckOnStartupAsync_DoesNothing_WhenDisabledOrSkipped()
    {
        var checker = new StubChecker(new UpdateCheckResult(true, "1.0.0", new ReleaseInfo("1.2.0", "https://example.test/v1.2.0")));

        var disabled = new UpdatesViewModel(new RequestSettings { CheckForUpdates = false }, checker);
        await disabled.CheckOnStartupAsync();
        Assert.False(disabled.IsBannerVisible);
        Assert.Equal(0, checker.Calls);

        var skipped = new UpdatesViewModel(new RequestSettings { CheckForUpdates = true, SkippedUpdateVersion = "1.2.0" }, checker);
        await skipped.CheckOnStartupAsync();
        Assert.False(skipped.IsBannerVisible);
        Assert.Equal(1, checker.Calls);
    }

    [Fact]
    public async Task CheckOnStartupAsync_IsSilentOnError()
    {
        var settings = new RequestSettings { CheckForUpdates = true };
        var checker = new StubChecker(new UpdateCheckResult(false, "1.0.0", Error: "offline"));
        var vm = new UpdatesViewModel(settings, checker);

        await vm.CheckOnStartupAsync();

        Assert.False(vm.IsBannerVisible);
        Assert.Equal("", vm.StatusMessage);
    }

    [Fact]
    public async Task ManualCheck_ReportsUpToDate_AndError()
    {
        var settings = new RequestSettings();
        var vm = new UpdatesViewModel(settings, new StubChecker(new UpdateCheckResult(false, "1.0.0")));

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal("You're up to date (1.0.0).", vm.StatusMessage);

        var errVm = new UpdatesViewModel(settings, new StubChecker(new UpdateCheckResult(false, "1.0.0", Error: "timeout")));
        await errVm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Contains("timeout", errVm.StatusMessage);
    }

    [Fact]
    public async Task ManualCheck_RateLimited_ShowsPlainMessageWithLocalResetTime()
    {
        var reset = new DateTimeOffset(2026, 12, 9, 10, 45, 0, TimeSpan.Zero);
        var vm = new UpdatesViewModel(new RequestSettings(),
            new StubChecker(new UpdateCheckResult(false, "1.0.0", Error: "limit", RateLimitedUntil: reset)));

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Equal($"GitHub's update check limit was reached; try again after {reset.ToLocalTime():HH:mm}.", vm.StatusMessage);
    }

    [Fact]
    public async Task ManualCheck_RateLimitedWithUnknownReset_SaysTryAgainLater()
    {
        var vm = new UpdatesViewModel(new RequestSettings(),
            new StubChecker(new UpdateCheckResult(false, "1.0.0", Error: "limit", RateLimitedUntil: DateTimeOffset.MaxValue)));

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Equal("GitHub's update check limit was reached; try again later.", vm.StatusMessage);
    }

    [Fact]
    public async Task SkipAndDismiss_HideBanner_AndDownloadOpensUrl()
    {
        var settings = new RequestSettings();
        string? opened = null;
        var checker = new StubChecker(new UpdateCheckResult(true, "1.0.0", new ReleaseInfo("1.3.0", "https://example.test/v1.3.0")));
        var vm = new UpdatesViewModel(settings, checker) { OpenUrl = url => opened = url };

        await vm.CheckOnStartupAsync();
        Assert.True(vm.IsBannerVisible);

        vm.DownloadUpdateCommand.Execute(null);
        Assert.Equal("https://example.test/v1.3.0", opened);

        vm.DismissBannerCommand.Execute(null);
        Assert.False(vm.IsBannerVisible);
        Assert.Equal("", settings.SkippedUpdateVersion);

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(vm.IsBannerVisible);

        vm.SkipVersionCommand.Execute(null);
        Assert.False(vm.IsBannerVisible);
        Assert.Equal("1.3.0", settings.SkippedUpdateVersion);
    }

    [Fact]
    public async Task StorePackage_NeverChecksOrOffersADownload()
    {
        var checker = new StubChecker(new UpdateCheckResult(true, "1.0.0", new ReleaseInfo("2.0.0", "https://example.test/v2.0.0"))) { UpdatedByStore = true };
        var vm = new UpdatesViewModel(new RequestSettings { CheckForUpdates = true }, checker);

        await vm.CheckOnStartupAsync();
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Equal(0, checker.Calls);
        Assert.False(vm.IsBannerVisible);
        Assert.Equal("The Microsoft Store keeps Ghostman up to date.", vm.StatusMessage);
    }

    sealed class StubChecker(UpdateCheckResult result) : IUpdateChecker
    {
        public bool UpdatedByStore { get; init; }
        public int Calls { get; private set; }
        public Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }
}
