using System.Windows;
using System.Windows.Controls;

namespace Ghostman.Views;

/// <summary>Confirms collection deletion by requiring the user to type the exact collection name.</summary>
public partial class DeleteCollectionDialog : Window
{
    readonly string expectedName;

    public DeleteCollectionDialog(string collectionName)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        expectedName = collectionName;
        MessageText.Text = $"This will permanently delete the collection \"{collectionName}\" and all requests inside it. This cannot be undone.";
    }

    public string? Value { get; private set; }

    void Input_TextChanged(object sender, TextChangedEventArgs e) =>
        DeleteButton.IsEnabled = string.Equals(Input.Text, expectedName, StringComparison.Ordinal);

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (string.Equals(Input.Text, expectedName, StringComparison.Ordinal))
        {
            Value = Input.Text;
            DialogResult = true;
        }
    }

    /// <summary>Shows the dialog modally; returns the entered collection name on confirmed match, or null when cancelled.</summary>
    public static string? Ask(Window owner, string collectionName)
    {
        var dialog = new DeleteCollectionDialog(collectionName) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }
}
