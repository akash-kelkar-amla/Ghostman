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
    public enum NewerVersionChoice { Continue, CheckForUpdates, RestoreBackup }

    bool? answer; // null: closed or Cancel
    NewerVersionChoice newerVersionChoice = NewerVersionChoice.Continue;

    public MessageDialog(string message, bool yesNo, bool cancel = false, string? details = null)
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

        Content = BuildContent(message, details, buttons);
    }

    MessageDialog(string message, string? details, bool canRestore)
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
        var update = new Button { Content = "Check for Updates", MinWidth = 64, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true, Name = "CheckForUpdatesButton" };
        update.Click += (_, _) => { newerVersionChoice = NewerVersionChoice.CheckForUpdates; Close(); };
        buttons.Children.Add(update);

        if (canRestore)
        {
            var restore = new Button { Content = "Restore previous data", MinWidth = 64, HorizontalContentAlignment = HorizontalAlignment.Center, Name = "RestoreBackupButton" };
            restore.Click += (_, _) => { newerVersionChoice = NewerVersionChoice.RestoreBackup; Close(); };
            buttons.Children.Add(restore);
        }

        var ok = new Button { Content = "OK", MinWidth = 64, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true, Name = "OKButton" };
        ok.Click += (_, _) => { newerVersionChoice = NewerVersionChoice.Continue; Close(); };
        buttons.Children.Add(ok);

        Content = BuildContent(message, details, buttons);
    }

    StackPanel BuildContent(string message, string? details, StackPanel buttons)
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

    Button Button(string text, bool? result, bool isDefault = false, bool isCancel = false)
    {
        var button = new Button { Content = text, MinWidth = 64, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = isDefault, IsCancel = isCancel, Name = text + "Button" };
        button.Click += (_, _) => { answer = result; Close(); };
        return button;
    }

    /// <summary>Shows the message over <paramref name="owner"/>; true for OK / Yes.</summary>
    public static async Task<bool> Show(Window owner, string message, bool yesNo = false, string? details = null)
    {
        var dialog = new MessageDialog(message, yesNo, details: details);
        await dialog.ShowDialog(owner);
        return dialog.answer == true;
    }

    /// <summary>Shows the newer-data-version prompt with optional collapsible technical details and recovery actions.</summary>
    public static async Task<NewerVersionChoice> ShowNewerVersion(Window owner, string message, string? details, bool canRestore)
    {
        var dialog = new MessageDialog(message, details, canRestore);
        await dialog.ShowDialog(owner);
        return dialog.newerVersionChoice;
    }

    /// <summary>Asks Yes / No / Cancel over <paramref name="owner"/>: true, false, or null for Cancel and closing.</summary>
    public static async Task<bool?> Ask(Window owner, string message)
    {
        var dialog = new MessageDialog(message, yesNo: true, cancel: true);
        await dialog.ShowDialog(owner);
        return dialog.answer;
    }
}
