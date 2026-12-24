using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Modal dialog asking for a single line of text (e.g. rename a saved response, collection, or folder, or the name
/// that confirms a delete). An answer that is not accepted, by default a blank one, shows an error and keeps it open.
/// </summary>
public sealed class TextPromptDialog : DialogWindow
{
    string? answer;
    readonly TextBox input;

    /// <param name="message">Shown above the prompt.</param>
    /// <param name="dangerText">Makes OK a red button with this text.</param>
    /// <param name="validate">Returns what is wrong with an answer, or null to accept it; replaces the blank check.</param>
    TextPromptDialog(string title, string prompt, string? initial, string? message, string? dangerText, Func<string?, string?>? validate)
    {
        validate ??= text => string.IsNullOrWhiteSpace(text) ? $"{prompt} is required." : null;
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
        // TextChanged comes late: the change that led to an error may be reported after it is shown.
        string? rejected = null;
        input.TextChanged += (_, _) => { if (input.Text != rejected) error.Text = ""; };

        var okButton = new Button
        {
            Content = dangerText ?? "OK",
            MinWidth = 64,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsDefault = true,
            Name = "OkButton"
        };
        if (dangerText != null)
        {
            okButton[!Button.BackgroundProperty] = this.GetResourceObservable("FailBrush").ToBinding();
            okButton.Foreground = Brushes.White;
        }
        okButton.Click += (_, _) =>
        {
            if (validate(input.Text) is { } problem)
            {
                rejected = input.Text;
                error.Text = problem;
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
                new TextBlock { Text = message, IsVisible = message != null, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) },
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

    /// <summary>Shows the dialog; returns the accepted answer, or null when cancelled.</summary>
    public static async Task<string?> Ask(Window owner, string title, string prompt, string? initial = null,
        string? message = null, string? dangerText = null, Func<string?, string?>? validate = null)
    {
        var dialog = new TextPromptDialog(title, prompt, initial, message, dangerText, validate);
        await dialog.ShowDialog(owner);
        return dialog.answer;
    }
}
