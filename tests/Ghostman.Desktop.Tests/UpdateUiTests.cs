using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Ghostman.Core.Http;
using Ghostman.Core.Storage;
using Ghostman.Core.Updates;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

public class UpdateUiTests
{
    [AvaloniaFact]
    public void Settings_ShowsVersionAndUpdateControls()
    {
        var vm = TestShell.NewViewModel();
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Content = view };
        window.Show();

        var version = view.FindControl<TextBlock>("AppVersionText");
        var toggle = view.FindControl<ToggleSwitch>("CheckForUpdatesCheck");
        var checkBtn = view.FindControl<Button>("CheckForUpdatesButton");

        Assert.NotNull(version);
        Assert.Equal(AppVersion.Current, version!.Text);
        Assert.NotNull(toggle);
        Assert.True(toggle!.IsChecked);
        Assert.NotNull(checkBtn);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Settings_HideUpdateControls_OnlyInTheStorePackage(bool store)
    {
        var vm = new MainViewModel(new JsonAppDataStore(TestShell.ScratchDataPath(), TestShell.DeviceKey), new RequestExecutor(),
            updateChecker: store ? new StoreUpdateChecker() : TestShell.NoUpdates.Instance);
        var view = new SettingsView { DataContext = vm };
        var window = new Window { Content = view };
        window.Show();

        Assert.Equal(!store, view.FindControl<Border>("CheckForUpdatesRow")!.IsVisible);
        Assert.Equal(!store, view.FindControl<Button>("CheckForUpdatesButton")!.IsVisible);
        Assert.Equal(store, view.FindControl<TextBlock>("UpdateStatusText")!.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task MainWindow_ShowsUpdateBanner_AndHidesOnDismiss()
    {
        var checker = new FakeChecker(new UpdateCheckResult(true, "1.0.0", new ReleaseInfo("2.0.0", "https://example.test/v2.0.0")));
        var vm = new MainViewModel(new JsonAppDataStore(TestShell.ScratchDataPath(), TestShell.DeviceKey), new RequestExecutor(), updateChecker: checker);
        var window = new MainWindow(vm);
        window.Show();

        await vm.Updates.CheckOnStartupAsync();

        var banner = window.FindControl<Border>("UpdateBanner");
        var text = window.FindControl<TextBlock>("UpdateBannerText");
        var dismiss = window.FindControl<Button>("UpdateDismissButton");

        Assert.NotNull(banner);
        Assert.True(banner!.IsVisible);
        Assert.Equal("Ghostman 2.0.0 is available.", text!.Text);

        dismiss!.Command!.Execute(null);
        Assert.False(banner.IsVisible);
        window.Close();
    }

    sealed class FakeChecker(UpdateCheckResult result) : IUpdateChecker
    {
        public Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default) => Task.FromResult(result);
    }
}
