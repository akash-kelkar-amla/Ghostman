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
/// Confirms collection deletion by requiring the user to type the exact collection name (#47).
/// </summary>
public sealed class DeleteCollectionDialog : DialogWindow
{
    readonly string expectedName;
    readonly TextBox input;
    readonly Button deleteButton;
    readonly Button cancelButton;

    public TextBox InputBox => input;
    public Button DeleteBtn => deleteButton;
    public Button CancelBtn => cancelButton;
    public string? Value { get; private set; }

    public DeleteCollectionDialog(string collectionName)
    {
        NameScope.SetNameScope(this, new NameScope());
        expectedName = collectionName;
        Title = "Delete collection";
        SizeToContent = SizeToContent.Height;
        Width = 420;
        CanResize = false;
        CanMaximize = false;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();

        var messageText = new TextBlock
        {
            Name = "MessageText",
            Text = $"This will permanently delete the collection \"{collectionName}\" and all requests inside it. This cannot be undone.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        };

        var promptLabel = new TextBlock
        {
            Text = "Type the collection name to confirm:",
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
        };

        input = new TextBox
        {
            Name = "Input",
        };
        AutomationProperties.SetName(input, "Collection name");
        var error = ErrorText("InputError");

        deleteButton = new Button
        {
            Name = "DeleteButton",
            Content = "Delete",
            MinWidth = 64,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsDefault = true,
        };
        deleteButton[!Button.BackgroundProperty] = this.GetResourceObservable("FailBrush").ToBinding();
        deleteButton.Foreground = Brushes.White;

        input.TextChanged += (_, _) => error.Text = "";
        deleteButton.Click += (_, _) =>
        {
            if (string.Equals(input.Text, expectedName, StringComparison.Ordinal))
            {
                Value = input.Text;
                Close();
                return;
            }
            error.Text = string.IsNullOrWhiteSpace(input.Text) ? "Collection name is required." : "The name does not match the collection name.";
            input.Focus();
        };

        cancelButton = new Button
        {
            Name = "CancelButton",
            Content = "Cancel",
            MinWidth = 64,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsCancel = true,
        };
        cancelButton.Click += (_, _) =>
        {
            Value = null;
            Close();
        };

        var scope = NameScope.GetNameScope(this)!;
        scope.Register("Input", input);
        scope.Register("DeleteButton", deleteButton);
        scope.Register("CancelButton", cancelButton);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { deleteButton, cancelButton },
        };

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children = { messageText, promptLabel, input, error, buttons },
        };

        Opened += (_, _) =>
        {
            input.Focus();
        };
    }

    /// <summary>Shows the dialog modally; returns the entered collection name on confirmed match, or null when cancelled.</summary>
    public static async Task<string?> Ask(Window owner, string collectionName)
    {
        var dialog = new DeleteCollectionDialog(collectionName);
        await dialog.ShowDialog(owner);
        return dialog.Value;
    }
}
