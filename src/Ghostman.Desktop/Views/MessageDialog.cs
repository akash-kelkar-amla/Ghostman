using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

/// <summary>
/// A plain message box (Avalonia has none): a message and OK, Yes / No, or Yes / No / Cancel. Esc and closing the window
/// answer No, or Cancel when there is one.
/// </summary>
public sealed class MessageDialog : Window
{
    bool? answer; // null: closed or Cancel

    public MessageDialog(string message, bool yesNo, bool cancel = false)
    {
        Title = "Ghostman";
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 560;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (yesNo)
        {
            buttons.Children.Add(Button("Yes", true, isDefault: true));
            buttons.Children.Add(Button("No", false, isCancel: !cancel));
            if (cancel) buttons.Children.Add(Button("Cancel", null, isCancel: true));
        }
        else buttons.Children.Add(Button("OK", true, isDefault: true, isCancel: true));

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new SelectableTextBlock { Name = "MessageText", Text = message, TextWrapping = TextWrapping.Wrap },
                buttons,
            },
        };
    }

    Button Button(string text, bool? result, bool isDefault = false, bool isCancel = false)
    {
        var button = new Button { Content = text, MinWidth = 64, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = isDefault, IsCancel = isCancel, Name = text + "Button" };
        button.Click += (_, _) => { answer = result; Close(); };
        return button;
    }

    /// <summary>Shows the message over <paramref name="owner"/>; true for OK / Yes.</summary>
    public static async Task<bool> Show(Window owner, string message, bool yesNo = false)
    {
        var dialog = new MessageDialog(message, yesNo);
        await dialog.ShowDialog(owner);
        return dialog.answer == true;
    }

    /// <summary>Asks Yes / No / Cancel over <paramref name="owner"/>: true, false, or null for Cancel and closing.</summary>
    public static async Task<bool?> Ask(Window owner, string message)
    {
        var dialog = new MessageDialog(message, yesNo: true, cancel: true);
        await dialog.ShowDialog(owner);
        return dialog.answer;
    }
}
