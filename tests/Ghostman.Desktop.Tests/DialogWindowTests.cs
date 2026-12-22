using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>Every pop-up opens in the centre of the screen, fits it, and explains a missing required input.</summary>
public class DialogWindowTests
{
    static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void Every_popup_window_uses_the_shared_centred_base()
    {
        var others = typeof(MainWindow).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Window)) && t != typeof(MainWindow) && t != typeof(DialogWindow) && !t.IsSubclassOf(typeof(DialogWindow)));
        Assert.Empty(others);
    }

    [AvaloniaTheory]
    [InlineData(1366, 768, 1.5)]
    [InlineData(1024, 600, 1.0)]
    [InlineData(1920, 1080, 2.5)]
    public void Popup_larger_than_the_screen_shrinks_to_it_and_is_centred(int width, int height, double scaling)
    {
        var dialog = new DialogWindow { Width = 1100, Height = 700, MinWidth = 800, MinHeight = 650 };
        dialog.Show();
        var area = new PixelRect(1920, 40, width, height);

        dialog.FitTo(area, scaling);

        Assert.True(dialog.Width * scaling <= width && dialog.Height * scaling <= height);
        var size = PixelSize.FromSize(new Size(dialog.Width, dialog.Height), scaling);
        Assert.Equal(area.CenterRect(new PixelRect(size)).Position, dialog.Position);
        dialog.Close();
    }

    [AvaloniaFact]
    public void Popup_that_fits_keeps_its_size()
    {
        var dialog = new DialogWindow { Width = 400, Height = 300 };
        dialog.Show();
        Assert.Equal(WindowStartupLocation.CenterScreen, dialog.WindowStartupLocation);
        dialog.FitTo(new PixelRect(0, 0, 1366, 728), 1);
        Assert.Equal((400, 300), (dialog.Width, dialog.Height));
        dialog.Close();
    }

    [AvaloniaFact]
    public void Save_request_dialog_explains_each_missing_input_and_stays_open()
    {
        var vm = new SaveRequestViewModel([], null, " ");
        var dialog = new SaveRequestDialog(vm);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        var (name, collection) = (Named<TextBlock>(dialog, "NameError"), Named<TextBlock>(dialog, "CollectionError"));
        Assert.False(name.IsVisible || collection.IsVisible);

        Click(Named<Button>(dialog, "SaveButton"));
        Assert.True(dialog.IsVisible);
        Assert.Equal("Request name is required.", name.Text);
        Assert.Equal("Select a collection or enter a new collection name.", collection.Text);
        Assert.True(name.IsVisible && collection.IsVisible);

        Named<TextBox>(dialog, "NameBox").Text = "Get users";
        Named<TextBox>(dialog, "NewCollectionBox").Text = "API";
        Dispatcher.UIThread.RunJobs();
        Assert.False(name.IsVisible || collection.IsVisible);

        Click(Named<Button>(dialog, "SaveButton"));
        Assert.False(dialog.IsVisible);
    }
}
