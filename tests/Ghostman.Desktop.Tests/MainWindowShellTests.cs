using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Controls.Presenters;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Ghostman.Core.Models;
using Ghostman.Desktop.Storage;
using Ghostman.Desktop.Themes;

namespace Ghostman.Desktop.Tests;

/// <summary>The shell (ADR 0059), shown headless: layout regions, pane orientation and split, themes, data safety.</summary>
public class MainWindowShellTests
{
    [AvaloniaFact]
    public void Shell_has_every_region_the_feature_steps_fill()
    {
        var window = TestShell.NewWindow(out _);
        window.Show();

        // AccountRegion shows only with a sharing server, as in WPF (SharingAccountTests).
        foreach (var name in new[] { "Sidebar", "EnvironmentRegion", "CollectionsRegion", "TabsRegion",
                                     "ToggleLayoutButton", "RequestPane", "MethodPicker", "UrlBox", "SendButton",
                                     "RawBodyBox", "ResponsePane", "StatusText", "ResponseBody" })
        {
            var control = window.FindControl<Control>(name);
            Assert.True(control is { IsEffectivelyVisible: true }, $"{name} is missing or hidden");
        }
        window.Close();
    }

    [AvaloniaFact]
    public void Sidebar_new_button_is_vertically_aligned_with_sidebar_tabs()
    {
        var window = TestShell.NewWindow(out _);
        window.Show();

        var region = window.FindControl<Control>("CollectionsRegion")!;
        var collectionsTab = window.FindControl<TabItem>("CollectionsTab")!;
        var historyTab = window.FindControl<TabItem>("HistoryTab")!;
        var newBtn = window.FindControl<Button>("SidebarNewButton")!;

        static double CenterY(Visual v, Visual root)
        {
            var pt = v.TranslatePoint(new Point(0, v.Bounds.Height / 2), root)!.Value;
            return pt.Y;
        }

        var cTop = collectionsTab.TranslatePoint(new Point(0, 0), region)!.Value.Y;
        var cBot = collectionsTab.TranslatePoint(new Point(0, collectionsTab.Bounds.Height), region)!.Value.Y;
        var hCenter = CenterY(historyTab, region);
        var bTop = newBtn.TranslatePoint(new Point(0, 0), region)!.Value.Y;
        var bBot = newBtn.TranslatePoint(new Point(0, newBtn.Bounds.Height), region)!.Value.Y;
        var cText = collectionsTab.GetVisualDescendants().OfType<ContentPresenter>().First();
        var bText = newBtn.GetVisualDescendants().OfType<TextBlock>().First();
        var cTextCenter = CenterY(cText, region);
        var bTextCenter = CenterY(bText, region);

        Assert.True(
            Math.Abs(cTextCenter - bTextCenter) <= 1.0 && Math.Abs(cTextCenter - hCenter) <= 1.0,
            $"Misaligned: collections=[{cTop:F2}..{cBot:F2}] (textCenter={cTextCenter:F2}), historyCenter={hCenter:F2}, newBtn=[{bTop:F2}..{bBot:F2}] (textCenter={bTextCenter:F2})");

        window.Close();
    }

    [AvaloniaFact]
    public void Every_window_has_the_app_icon_in_its_title_bar()
    {
        var window = TestShell.NewWindow(out _);
        var dialog = new Ghostman.Desktop.Views.MessageDialog("Hi", yesNo: false);
        window.Show();
        dialog.Show();

        Assert.NotNull(window.Icon);
        Assert.NotNull(dialog.Icon);
        dialog.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Layout_toggle_moves_the_response_beside_the_request_and_back()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        var response = window.FindControl<Control>("ResponsePane")!;
        var request = window.FindControl<Control>("RequestPane")!;
        Assert.Equal((2, 0), (Grid.GetRow(response), Grid.GetColumn(response)));

        vm.TogglePaneLayoutCommand.Execute(null);
        window.UpdateLayout();
        Assert.Equal((0, 2), (Grid.GetRow(response), Grid.GetColumn(response)));
        Assert.True(response.Bounds.X > request.Bounds.Right - 1, "response should sit right of the request");

        vm.TogglePaneLayoutCommand.Execute(null);
        window.UpdateLayout();
        Assert.Equal((2, 0), (Grid.GetRow(response), Grid.GetColumn(response)));
        Assert.True(response.Bounds.Y > request.Bounds.Bottom - 1, "response should sit under the request");
        window.Close();
    }

    [AvaloniaFact]
    public void Sidebar_enforces_calculated_min_and_max_width_so_neither_pane_distorts()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        window.UpdateLayout();

        var grid = window.FindControl<Grid>("ShellGrid")!;
        var sidebarColumn = grid.ColumnDefinitions[0];
        var rightColumn = grid.ColumnDefinitions[2];
        Assert.True(sidebarColumn.MinWidth > 0, $"Expected calculated sidebar MinWidth > 0, got {sidebarColumn.MinWidth}");
        Assert.True(sidebarColumn.MaxWidth > sidebarColumn.MinWidth,
            $"Expected sidebar MaxWidth ({sidebarColumn.MaxWidth}) > MinWidth ({sidebarColumn.MinWidth})");
        Assert.True(rightColumn.MinWidth > 0, $"Expected calculated right pane MinWidth > 0, got {rightColumn.MinWidth}");

        // Attempt to shrink the sidebar column below its minimum width (simulating a GridSplitter drag).
        sidebarColumn.Width = new GridLength(100);
        window.UpdateLayout();

        var sidebar = window.FindControl<Control>("Sidebar")!;
        Assert.True(sidebar.Bounds.Width >= sidebarColumn.MinWidth,
            $"Sidebar shrank to {sidebar.Bounds.Width} below MinWidth {sidebarColumn.MinWidth}");

        // Verify the "New" button does not overlap the History tab header.
        var historyTab = window.FindControl<TabItem>("HistoryTab")!;
        var newButton = window.FindControl<Button>("SidebarNewButton")!;
        var historyRight = historyTab.TranslatePoint(new Point(historyTab.Bounds.Width, 0), sidebar)!.Value.X;
        var newButtonLeft = newButton.TranslatePoint(new Point(0, 0), sidebar)!.Value.X;
        Assert.True(historyRight <= newButtonLeft,
            $"HistoryTab right ({historyRight}) overlaps SidebarNewButton left ({newButtonLeft})");

        // Verify the empty-state action buttons fit within the sidebar without clipping.
        var importBtn = window.FindControl<Button>("EmptyImportCollectionButton")!;
        var importRight = importBtn.TranslatePoint(new Point(importBtn.Bounds.Width, 0), sidebar)!.Value.X;
        Assert.True(importRight <= sidebar.Bounds.Width,
            $"EmptyImportCollectionButton right ({importRight}) exceeds sidebar width ({sidebar.Bounds.Width})");

        // Verify the environment picker still has room when the clear button is visible.
        vm.Environments.Selected = vm.Environments.Items.First();
        window.UpdateLayout();
        var envPicker = window.FindControl<ComboBox>("EnvironmentPicker")!;
        Assert.True(envPicker.Bounds.Width >= 100,
            $"EnvironmentPicker width ({envPicker.Bounds.Width}) is too narrow");

        // Verify MaxWidth clamps sidebar growth and protects the right pane.
        sidebarColumn.Width = new GridLength(800);
        window.UpdateLayout();
        Assert.True(sidebar.Bounds.Width <= sidebarColumn.MaxWidth,
            $"Sidebar grew to {sidebar.Bounds.Width} above MaxWidth {sidebarColumn.MaxWidth}");
        var requestPane = window.FindControl<Control>("RequestPane")!;
        Assert.True(requestPane.Bounds.Width >= rightColumn.MinWidth - 24 - 1,
            $"RequestPane shrank to {requestPane.Bounds.Width}, affecting right-pane controls");

        // Resizing the window down recalculates MaxWidth so the right pane stays protected.
        var maxAt1200 = sidebarColumn.MaxWidth;
        window.Width = window.MinWidth;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(sidebarColumn.MaxWidth < maxAt1200,
            $"Expected MaxWidth at {window.MinWidth} ({sidebarColumn.MaxWidth}) < MaxWidth at 1200 ({maxAt1200})");

        window.Close();
    }

    [AvaloniaFact]
    public void Split_ratio_is_recorded_and_restored()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        window.UpdateLayout();

        window.RequestWorkspace.RecordSplitRatio(); // no response yet: the request has two thirds
        Assert.InRange(vm.StackedSplitRatio!.Value, 0.6, 0.72);

        vm.StackedSplitRatio = 0.3;
        window.RequestWorkspace.ApplyPaneLayout();
        window.UpdateLayout();
        window.RequestWorkspace.RecordSplitRatio();
        Assert.InRange(vm.StackedSplitRatio!.Value, 0.25, 0.35);
        window.Close();
    }

    static Color Brush(Window w, string key) =>
        w.TryFindResource(key, w.ActualThemeVariant, out var r) && r is ISolidColorBrush b ? b.Color : default;

    [AvaloniaFact]
    public void Sidebar_button_collapses_the_sidebar_and_restores_its_width()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var sidebar = window.FindControl<Control>("Sidebar")!;
        var button = window.FindControl<Button>("SidebarToggleButton")!;
        var width = sidebar.Bounds.Width;
        Assert.True(width > 0);

        button.Command!.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(sidebar.IsVisible);
        Assert.False(window.FindControl<Control>("SidebarSplitter")!.IsVisible);
        Assert.True(button.IsEffectivelyVisible);   // still there to bring it back
        Assert.Equal("Show sidebar", Avalonia.Automation.AutomationProperties.GetName(button));

        button.Command!.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(sidebar.IsVisible);
        Assert.Equal(width, sidebar.Bounds.Width);
        window.Close();
    }

    [AvaloniaFact]
    public void Every_palette_applies_its_colours_and_the_matching_fluent_base()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        vm.Theme = ThemeChoice.Light;
        var lightBase = Brush(window, "SystemControlForegroundBaseHighBrush");
        vm.Theme = ThemeChoice.Dark;
        var darkBase = Brush(window, "SystemControlForegroundBaseHighBrush");
        Assert.NotEqual(lightBase, darkBase);

        ThemeChoice[] darkOnes = [ThemeChoice.Dark, ThemeChoice.Midnight, ThemeChoice.Mocha, ThemeChoice.Fjord, ThemeChoice.Evergreen,
                                  ThemeChoice.Neon, ThemeChoice.Merlot, ThemeChoice.Obsidian, ThemeChoice.Abyss];
        foreach (var choice in ThemeVariants.Palettes.Keys)
        {
            var dark = darkOnes.Contains(choice);
            vm.Theme = choice;
            Assert.Equal(PaletteParityTests.Read(PaletteParityTests.DesktopPalette(choice))["WindowBackground"], Brush(window, "WindowBackground"));
            Assert.Equal(dark ? darkBase : lightBase, Brush(window, "SystemControlForegroundBaseHighBrush"));
        }

        vm.Theme = ThemeChoice.System;
        Assert.Equal(ThemeVariant.Default, Application.Current!.RequestedThemeVariant);
        vm.Theme = ThemeChoice.Light;
        window.Close();
    }

    [AvaloniaFact]
    public void Fold_markers_follow_the_palette_not_a_white_box()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        var editor = window.FindControl<Ghostman.Desktop.Views.CodeEditor>("ResponseBody")!;
        var margin = editor.TextArea.LeftMargins.OfType<AvaloniaEdit.Folding.FoldingMargin>().Single();

        foreach (var choice in new[] { ThemeChoice.Dark, ThemeChoice.Light })
        {
            vm.Theme = choice;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(Brush(window, "InputBackground"), ((ISolidColorBrush)margin.GetValue(AvaloniaEdit.Folding.FoldingMargin.FoldingMarkerBackgroundBrushProperty)).Color);
            Assert.Equal(Brush(window, "DisabledTextBrush"), ((ISolidColorBrush)margin.GetValue(AvaloniaEdit.Folding.FoldingMargin.FoldingMarkerBrushProperty)).Color);
        }
        window.Close();
    }

    [AvaloniaFact]
    public void Send_is_filled_with_the_palette_accent_not_the_system_one()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        var send = window.FindControl<Button>("SendButton")!;
        foreach (var choice in new[] { ThemeChoice.Light, ThemeChoice.Midnight, ThemeChoice.Sakura })
        {
            vm.Theme = choice;
            window.UpdateLayout();
            // Fluent paints accent buttons on the template part, so that is where the colour must land.
            var face = send.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
            Assert.Equal(Brush(window, "AccentFill"), ((ISolidColorBrush)face.Background!).Color);
        }
        vm.Theme = ThemeChoice.Light;
        window.Close();
    }

    [AvaloniaFact]
    public void Closing_saves_the_data_file()
    {
        var path = TestShell.ScratchDataPath();
        var vm = TestShell.NewViewModel(path);
        vm.Theme = ThemeChoice.Mocha;
        var window = new Views.MainWindow(vm);
        window.Show();

        window.Close();

        var saved = File.ReadAllText(path);
        Assert.Contains("Development", saved);
        Assert.Contains("Mocha", saved);
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
    }
}

public class ShellCompositionTests
{
    [Fact]
    public void A_second_shell_on_the_same_data_file_is_refused_until_the_first_closes()
    {
        var path = TestShell.ScratchDataPath();
        using (var first = Shell.Open(path, out _))
        {
            Assert.NotNull(first);
            Assert.Null(Shell.Open(path, out var locked));
            Assert.Equal(path, locked);
        }
        using var again = Shell.Open(path, out _);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task Disposing_shell_disposes_its_http_clients()
    {
        var path = TestShell.ScratchDataPath();
        var shell = Shell.Open(path, out _);
        Assert.NotNull(shell);

        var set = (Shell.HttpClientSet)shell.Services.GetService(typeof(Shell.HttpClientSet))!;
        HttpClient[] clients = [set.Issuer, set.Sharing, set.Gemini, set.Updates, set.OAuth2];
        Assert.Equal(5, clients.Length);

        shell.Dispose();

        foreach (var client in clients)
            await Assert.ThrowsAsync<ObjectDisposedException>(() => client.GetAsync("http://localhost/"));
    }

    [Fact]
    public void Shell_registers_expected_di_services()
    {
        var path = TestShell.ScratchDataPath();
        using var shell = Shell.Open(path, out _);
        Assert.NotNull(shell);

        Assert.NotNull(shell.Services.GetService(typeof(Ghostman.Core.Storage.IAppDataStore)));
        Assert.NotNull(shell.Services.GetService(typeof(Ghostman.Core.Storage.IFileSystem)));
        Assert.NotNull(shell.Services.GetService(typeof(Ghostman.Core.Sharing.ISignIn)));
        Assert.NotNull(shell.Services.GetService(typeof(Ghostman.Core.Sharing.ISharingClient)));
        Assert.NotNull(shell.Services.GetService(typeof(Ghostman.Core.Ai.IAiClient)));
        Assert.NotNull(shell.Services.GetService(typeof(Ghostman.Core.Updates.IUpdateChecker)));
        Assert.NotNull(shell.Services.GetService(typeof(Ghostman.Core.Http.IOAuth2TokenClient)));
        Assert.NotNull(shell.Services.GetService(typeof(Func<Ghostman.Core.Models.Collection, Ghostman.Core.Mock.IMockServer>)));
        Assert.NotNull(shell.Services.GetService(typeof(Ghostman.ViewModels.MainViewModel)));
    }

    [Fact]
    public async Task Restarting_shell_waits_for_predecessor_lock_release_and_clears_restart_flag()
    {
        var path = TestShell.ScratchDataPath();
        var first = Shell.Open(path, out _);
        Assert.NotNull(first);
        var releaser = Task.Run(() => { Thread.Sleep(250); first.Dispose(); });
        Environment.SetEnvironmentVariable("GHOSTMAN_RESTART", "1");
        try
        {
            using var restarted = Shell.Open(path, out _);
            Assert.NotNull(restarted);
            Assert.Null(Environment.GetEnvironmentVariable("GHOSTMAN_RESTART"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GHOSTMAN_RESTART", null);
            await releaser;
        }
    }
}

public class PaletteParityTests
{
    static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    public static string DesktopPalette(ThemeChoice choice) => Path.Combine(Repo(), "src", "Ghostman.Desktop", "Themes", $"{choice}.axaml");

    /// <summary>The plain-named brushes of a palette file.</summary>
    public static Dictionary<string, Color> Read(string path) =>
        Regex.Matches(File.ReadAllText(path), "<SolidColorBrush x:Key=\"(\\w+)\" Color=\"(#[0-9A-Fa-f]+)\"")
            .ToDictionary(m => m.Groups[1].Value, m => Color.Parse(m.Groups[2].Value));

    [Fact]
    public void Every_theme_but_System_has_a_palette() =>
        Assert.Equal(Enum.GetValues<ThemeChoice>().Where(c => c != ThemeChoice.System), ThemeVariants.Palettes.Keys.Order());

    [Fact]
    public void White_text_on_the_accent_fill_is_readable_in_every_palette()
    {
        static double Linear(byte channel) => channel / 255.0 is var c && c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        foreach (var choice in ThemeVariants.Palettes.Keys)
        {
            var fill = Read(DesktopPalette(choice))["AccentFill"];
            var contrast = 1.05 / (0.2126 * Linear(fill.R) + 0.7152 * Linear(fill.G) + 0.0722 * Linear(fill.B) + 0.05);
            Assert.True(contrast >= 4.5, $"{choice}: {contrast:0.00}:1 is under 4.5:1 (ADR 0048)");
        }
    }

    [Fact]
    public void Desktop_palettes_have_all_required_keys()
    {
        var expectedKeys = Read(DesktopPalette(ThemeChoice.Light)).Keys.OrderBy(k => k).ToArray();
        Assert.Equal(23, expectedKeys.Length);
        foreach (var choice in ThemeVariants.Palettes.Keys)
        {
            var desktop = Read(DesktopPalette(choice));
            Assert.Equal(expectedKeys, desktop.Keys.OrderBy(k => k).ToArray());
        }
    }
}

public class DeviceKeyCompatibilityTests
{
    [Fact]
    public void A_key_file_written_with_plain_dpapi_is_read_back_and_never_replaced()
    {
        if (!OperatingSystem.IsWindows()) return; // DPAPI exists on Windows only
        var path = Path.Combine(Path.GetTempPath(), "ghostman-desktop-tests", Guid.NewGuid().ToString("N"), "data.json.key");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var key = RandomNumberGenerator.GetBytes(32);
        // What the WPF app writes: DPAPI, current user, no entropy.
        File.WriteAllBytes(path, ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser));

        Assert.Equal(key, new DpapiKeyStore(path).Key());
        Assert.Equal(key, ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));
    }
}
