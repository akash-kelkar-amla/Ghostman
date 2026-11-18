using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.Mvvm;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class ThemeTests
{
    [Theory]
    [InlineData(ThemeChoice.Light, true, ThemeChoice.Light)]
    [InlineData(ThemeChoice.Dark, false, ThemeChoice.Dark)]
    [InlineData(ThemeChoice.Midnight, false, ThemeChoice.Midnight)]
    [InlineData(ThemeChoice.Paper, true, ThemeChoice.Paper)]
    [InlineData(ThemeChoice.System, true, ThemeChoice.Dark)]
    [InlineData(ThemeChoice.System, false, ThemeChoice.Light)]
    public void Resolve_follows_the_choice_and_only_asks_Windows_for_System(ThemeChoice choice, bool windowsIsDark, ThemeChoice expected) =>
        Assert.Equal(expected, ThemeManager.Resolve(choice, windowsIsDark));

    public static IEnumerable<object[]> Palettes =>
        Enum.GetValues<ThemeChoice>().Where(c => c != ThemeChoice.System).Select(c => new object[] { c });

    static ResourceDictionary Load(ThemeChoice palette) =>
        new() { Source = new Uri($"/Ghostman;component/Themes/{palette}.xaml", UriKind.Relative) };

    [Theory]
    [MemberData(nameof(Palettes))]
    public void Every_palette_defines_the_same_keys_as_Light(ThemeChoice palette) => UiHarness.OnSta(() =>
    {
        static string[] Keys(ResourceDictionary d) => d.Keys.Cast<object>().Select(k => k.ToString()!).Order().ToArray();
        Assert.Equal(Keys(Load(ThemeChoice.Light)), Keys(Load(palette)));
    });

    [Theory]
    [MemberData(nameof(Palettes))]
    public void Picking_a_palette_restyles_the_open_window(ThemeChoice palette) => UiHarness.InWindow((window, vm) =>
    {
        vm.Theme = palette;
        UiHarness.Pump(window);

        Assert.Equal(Colour(Load(palette)["WindowBackground"]), Colour(window.Background));
    });

    [Fact]
    public void The_choice_is_saved_by_name_and_old_data_defaults_to_System()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ghostman-theme-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonAppDataStore(path, TestKeys.Fixed);
            Assert.Equal(ThemeChoice.System, new AppData().Theme);

            store.Save(new AppData { Theme = ThemeChoice.Dark });

            Assert.Contains("\"Theme\": \"Dark\"", File.ReadAllText(path));
            Assert.Equal(ThemeChoice.Dark, store.Load().Theme);
            File.WriteAllText(path, """{"Collections":[]}""");
            Assert.Equal(ThemeChoice.System, store.Load().Theme);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Picking_a_theme_changes_the_view_model_and_the_data_that_is_saved()
    {
        var data = new AppData();
        var vm = new MainViewModel(new Mem(data), new RequestExecutor(new HttpClient()));
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Theme = ThemeChoice.Dark;

        Assert.Equal(ThemeChoice.Dark, data.Theme);
        Assert.Contains(nameof(MainViewModel.Theme), raised);
    }

    static string Colour(object? brush) => ((SolidColorBrush)brush!).Color.ToString();

    [Fact]
    public void Switching_theme_restyles_the_open_window_including_the_coloured_response() => UiHarness.InWindow((window, vm) =>
    {
        var box = (Ghostman.Views.CodeEditor)window.FindName("ResponseBody");
        vm.Theme = ThemeChoice.Light;
        UiHarness.Pump(window);
        var lightBackground = Colour(window.Background);
        var lightKey = Colour(box.Colorizer.GetBrushForKind(Ghostman.Core.Http.JsonTokenKind.Key));

        vm.Theme = ThemeChoice.Dark;
        UiHarness.Pump(window);

        Assert.NotEqual(lightBackground, Colour(window.Background));
        Assert.NotEqual(lightKey, Colour(box.Colorizer.GetBrushForKind(Ghostman.Core.Http.JsonTokenKind.Key)));
        Assert.Equal("#FF1C1D21", Colour(window.Background));
    });

    [Fact]
    public void Switching_theme_after_a_dialog_was_closed_does_not_throw() => UiHarness.InWindow((window, vm) =>
    {
        var dialog = new Ghostman.Views.SettingsDialog(vm) { Owner = window, Left = -30000, ShowInTaskbar = false };
        dialog.Show();
        dialog.Close();

        vm.Theme = ThemeChoice.Dark;
        vm.Theme = ThemeChoice.Light;
        UiHarness.Pump(window);

        GC.KeepAlive(dialog);
    });

    [Theory]
    [MemberData(nameof(Palettes))]
    public void Send_button_font_color_on_hover_uses_theme_text_brush_in_all_themes(ThemeChoice palette) => UiHarness.InWindow((window, vm) =>
    {
        vm.Theme = palette;
        UiHarness.Pump(window);

        var send = (Button)window.FindName("SendButton");
        Assert.NotNull(send);
        Assert.Equal(Colors.White, ((SolidColorBrush)send.Foreground).Color);

        var key = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        send.SetValue(key, true);
        UiHarness.Pump(window);

        var expected = ((SolidColorBrush)window.FindResource("TextBrush")).Color;
        Assert.Equal(expected, ((SolidColorBrush)send.Foreground).Color);

        send.SetValue(key, false);
        UiHarness.Pump(window);
        Assert.Equal(Colors.White, ((SolidColorBrush)send.Foreground).Color);
    });

    class Mem(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }
}
