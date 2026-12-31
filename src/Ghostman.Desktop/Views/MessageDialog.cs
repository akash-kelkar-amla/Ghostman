using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

/// <summary>
/// A plain message box (Avalonia has none): a message and OK, Yes / No, or Yes / No / Cancel. Esc and closing the window
/// answer No, or Cancel when there is one.
/// </summary>
public sealed class MessageDialog : DialogWindow
{
    public enum NewerVersionChoice { Continue, CheckForUpdates, RestoreBackup }

    object? answer; // null: closed or Cancel
    readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };

    MessageDialog(string message, string? details)
    {
        Title = "Ghostman";
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 560;
        CanResize = false;
        CanMaximize = false;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();
        Content = BuildContent(message, details);
    }

    public MessageDialog(string message, bool yesNo, bool cancel = false, string? details = null) : this(message, details)
    {
        if (yesNo)
        {
            Add("Yes", true, isDefault: true);
            Add("No", false, isCancel: !cancel);
            if (cancel) Add("Cancel", null, isCancel: true);
        }
        else Add("OK", true, isDefault: true, isCancel: true);
    }

    StackPanel BuildContent(string message, string? details)
    {
        var panel = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new SelectableTextBlock { Name = "MessageText", Text = message, TextWrapping = TextWrapping.Wrap },
            },
        };

        if (!string.IsNullOrWhiteSpace(details))
        {
            var copy = new Button { Content = "Copy details", HorizontalAlignment = HorizontalAlignment.Left, Name = "CopyDetailsButton" };
            copy.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(details);
            };
            panel.Children.Add(new Expander
            {
                Name = "DetailsExpander",
                Header = "Details",
                IsExpanded = false,
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new SelectableTextBlock { Name = "DetailsText", Text = details, TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                        copy,
                    },
                },
            });
        }

        panel.Children.Add(buttons);
        return panel;
    }

    void Add(string text, object? result, bool isDefault = false, bool isCancel = false, string? name = null)
    {
        var button = new Button { Content = text, MinWidth = 64, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = isDefault, IsCancel = isCancel, Name = name ?? text + "Button" };
        button.Click += (_, _) => { answer = result; Close(); };
        buttons.Children.Add(button);
    }

    /// <summary>Shows the message over <paramref name="owner"/>; true for OK / Yes.</summary>
    public static async Task<bool> Show(Window owner, string message, bool yesNo = false, string? details = null)
    {
        var dialog = new MessageDialog(message, yesNo, details: details);
        await dialog.ShowDialog(owner);
        return dialog.answer is true;
    }

    /// <summary>Shows the newer-data-version prompt with optional collapsible technical details and recovery actions.</summary>
    public static async Task<NewerVersionChoice> ShowNewerVersion(Window owner, string message, string? details, bool canRestore)
    {
        var dialog = new MessageDialog(message, details);
        dialog.Add("Check for Updates", NewerVersionChoice.CheckForUpdates, isDefault: true, name: "CheckForUpdatesButton");
        if (canRestore) dialog.Add("Restore previous data", NewerVersionChoice.RestoreBackup, name: "RestoreBackupButton");
        dialog.Add("OK", NewerVersionChoice.Continue, isCancel: true);
        await dialog.ShowDialog(owner);
        return dialog.answer as NewerVersionChoice? ?? NewerVersionChoice.Continue;
    }

    /// <summary>Asks Yes / No / Cancel over <paramref name="owner"/>: true, false, or null for Cancel and closing.</summary>
    public static async Task<bool?> Ask(Window owner, string message)
    {
        var dialog = new MessageDialog(message, yesNo: true, cancel: true);
        await dialog.ShowDialog(owner);
        return dialog.answer as bool?;
    }
}
