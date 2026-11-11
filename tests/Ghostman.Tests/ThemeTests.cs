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
    [InlineData(ThemeChoice.Light, true, false)]
    [InlineData(ThemeChoice.Light, false, false)]
    [InlineData(ThemeChoice.Dark, false, true)]
    [InlineData(ThemeChoice.Dark, true, true)]
    [InlineData(ThemeChoice.System, true, true)]
    [InlineData(ThemeChoice.System, false, false)]
    public void Resolve_follows_the_choice_and_only_asks_Windows_for_System(ThemeChoice choice, bool windowsIsDark, bool expected) =>
        Assert.Equal(expected, ThemeManager.Resolve(choice, windowsIsDark));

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
        var box = (RichTextBox)window.FindName("ResponseBodyColoured");
        Run Key() => box.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<Run>()).First(r => r.Text == "\"users\"");
        vm.Theme = ThemeChoice.Light;
        UiHarness.Pump(window);
        var lightBackground = Colour(window.Background);
        var lightKey = Colour(Key().Foreground);

        vm.Theme = ThemeChoice.Dark;
        UiHarness.Pump(window);

        Assert.NotEqual(lightBackground, Colour(window.Background));
        Assert.NotEqual(lightKey, Colour(Key().Foreground));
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

    class Mem(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }
}
