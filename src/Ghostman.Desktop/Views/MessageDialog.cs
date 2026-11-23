using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

/// <summary>
/// A plain message box (Avalonia has none): a message and OK, or Yes / No. Esc and closing the window answer No.
/// </summary>
public sealed class MessageDialog : Window
{
    bool answer;

    public MessageDialog(string message, bool yesNo)
    {
        Title = "Ghostman";
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 560;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (yesNo)
        {
            buttons.Children.Add(Button("Yes", true, isDefault: true));
            buttons.Children.Add(Button("No", false, isCancel: true));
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

    Button Button(string text, bool result, bool isDefault = false, bool isCancel = false)
    {
        var button = new Button { Content = text, MinWidth = 80, IsDefault = isDefault, IsCancel = isCancel, Name = text + "Button" };
        button.Click += (_, _) => { answer = result; Close(); };
        return button;
    }

    /// <summary>Shows the message over <paramref name="owner"/>; true for OK / Yes.</summary>
    public static async Task<bool> Show(Window owner, string message, bool yesNo = false)
    {
        var dialog = new MessageDialog(message, yesNo);
        await dialog.ShowDialog(owner);
        return dialog.answer;
    }
}
