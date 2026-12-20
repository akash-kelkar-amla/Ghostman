using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Modal dialog asking for a single line of text (e.g. rename a saved response, collection, or folder).
/// </summary>
public sealed class TextPromptDialog : Window
{
    string? answer;
    readonly TextBox input;

    public TextPromptDialog(string title, string prompt, string initial)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        Width = 420;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();

        input = new TextBox
        {
            Text = initial,
            Name = "PromptInput",
            Margin = new Thickness(0, 4, 0, 16)
        };

        var okButton = new Button
        {
            Content = "OK",
            MinWidth = 64,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsDefault = true,
            Name = "OkButton"
        };
        okButton.Click += (_, _) => { answer = input.Text; Close(); };

        var cancelButton = new Button
        {
            Content = "Cancel",
            MinWidth = 64,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsCancel = true,
            Name = "CancelButton"
        };
        cancelButton.Click += (_, _) => { answer = null; Close(); };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { okButton, cancelButton }
        };

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock { Text = prompt, FontWeight = FontWeight.SemiBold },
                input,
                buttons
            }
        };

        Opened += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
    }

    public static async Task<string?> Ask(Window owner, string title, string prompt, string initial)
    {
        var dialog = new TextPromptDialog(title, prompt, initial);
        await dialog.ShowDialog(owner);
        return dialog.answer;
    }
}
