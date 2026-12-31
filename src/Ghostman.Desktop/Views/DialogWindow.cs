using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Base of every pop-up: opens in the centre of the screen its owner is on, never larger than that screen's
/// working area, whatever the resolution and scaling.
/// </summary>
public class DialogWindow : Window
{
    public DialogWindow()
    {
        CanMinimize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Screens.ScreenFromWindow(this) is { } screen) FitTo(screen.WorkingArea, screen.Scaling);
    }

    /// <summary>Shrinks and re-centres the window when it does not fit in <paramref name="area"/>; otherwise leaves it alone.</summary>
    internal void FitTo(PixelRect area, double scaling)
    {
        var frame = FrameSize ?? ClientSize;
        var available = area.Size.ToSize(scaling);
        if (frame.Width <= available.Width && frame.Height <= available.Height) return;

        var fitted = new Size(Math.Min(frame.Width, available.Width), Math.Min(frame.Height, available.Height));
        var client = fitted - (frame - ClientSize);
        SizeToContent = SizeToContent.Manual;
        MinWidth = Math.Min(MinWidth, client.Width);
        MinHeight = Math.Min(MinHeight, client.Height);
        Width = client.Width;
        Height = client.Height;
        Position = area.CenterRect(new PixelRect(PixelSize.FromSize(fitted, scaling))).Position;
    }

    /// <summary>The red line under a required input; hidden while its text is empty.</summary>
    protected TextBlock ErrorText(string name)
    {
        var error = new TextBlock
        {
            Name = name,
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };
        error[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MissingVariableBrush").ToBinding();
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        error.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) error.IsVisible = !string.IsNullOrEmpty(error.Text);
        };
        return error;
    }
}
