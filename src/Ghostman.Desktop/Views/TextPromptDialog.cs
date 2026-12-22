using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Modal dialog asking for a single line of text (e.g. rename a saved response, collection, or folder).
/// A blank answer shows an error and keeps the dialog open.
/// </summary>
public sealed class TextPromptDialog : DialogWindow
{
    string? answer;
    readonly TextBox input;

    public TextPromptDialog(string title, string prompt, string initial)
    {
        Title = title;
        SizeToContent = SizeToContent.Height;
        Width = 420;
        CanResize = false;
        CanMaximize = false;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();

        input = new TextBox
        {
            Text = initial,
            Name = "PromptInput",
            Margin = new Thickness(0, 4, 0, 0)
        };
        AutomationProperties.SetName(input, prompt);

        var error = ErrorText("PromptError");
        input.TextChanged += (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text)) error.Text = ""; };

        var okButton = new Button
        {
            Content = "OK",
            MinWidth = 64,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsDefault = true,
            Name = "OkButton"
        };
        okButton.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                error.Text = $"{prompt} is required.";
                input.Focus();
                return;
            }
            answer = input.Text;
            Close();
        };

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
            Margin = new Thickness(0, 16, 0, 0),
            Children = { okButton, cancelButton }
        };

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock { Text = prompt, FontWeight = FontWeight.SemiBold },
                input,
                error,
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
