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
    public void Split_ratio_is_recorded_and_restored()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        window.UpdateLayout();

        window.RecordSplitRatio(); // no response yet: the request has two thirds
        Assert.InRange(vm.StackedSplitRatio!.Value, 0.6, 0.72);

        vm.StackedSplitRatio = 0.3;
        window.ApplyPaneLayout();
        window.UpdateLayout();
        window.RecordSplitRatio();
        Assert.InRange(vm.StackedSplitRatio!.Value, 0.25, 0.35);
        window.Close();
    }

    static Color Brush(Window w, string key) =>
        w.TryFindResource(key, w.ActualThemeVariant, out var r) && r is ISolidColorBrush b ? b.Color : default;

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

        foreach (var (choice, dark) in new[] { (ThemeChoice.Light, false), (ThemeChoice.Dark, true), (ThemeChoice.Midnight, true),
                                               (ThemeChoice.Mocha, true), (ThemeChoice.Sakura, false), (ThemeChoice.Paper, false) })
        {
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
}

public class PaletteParityTests
{
    static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    public static string DesktopPalette(ThemeChoice choice) => Path.Combine(Repo(), "src", "Ghostman.Desktop", "Themes", $"{choice}.axaml");
    static string WpfPalette(ThemeChoice choice) => Path.Combine(Repo(), "src", "Ghostman.App", "Themes", $"{choice}.xaml");

    /// <summary>The plain-named brushes of a palette file (WPF's SystemColors entries are left out).</summary>
    public static Dictionary<string, Color> Read(string path) =>
        Regex.Matches(File.ReadAllText(path), "<SolidColorBrush x:Key=\"(\\w+)\" Color=\"(#[0-9A-Fa-f]+)\"")
            .ToDictionary(m => m.Groups[1].Value, m => Color.Parse(m.Groups[2].Value));

    [Fact]
    public void Desktop_palettes_have_the_wpf_keys_and_colours()
    {
        foreach (var choice in ThemeVariants.Palettes.Keys)
        {
            var desktop = Read(DesktopPalette(choice));
            Assert.Equal(24, desktop.Count);
            Assert.Equal(Read(WpfPalette(choice)), desktop);
        }
    }
}

public class DeviceKeyCompatibilityTests
{
    [Fact]
    public void Desktop_key_store_is_the_same_code_as_the_wpf_one()
    {
        static string Body(string file)
        {
            var text = File.ReadAllText(file);
            return Regex.Replace(text[text.IndexOf("public byte[]? Key()", StringComparison.Ordinal)..], "\\s+", " ");
        }
        var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        Assert.Equal(Body(Path.Combine(repo, "src", "Ghostman.App", "Storage", "DpapiKeyStore.cs")),
                     Body(Path.Combine(repo, "src", "Ghostman.Desktop", "Storage", "DpapiKeyStore.cs")));
    }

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
