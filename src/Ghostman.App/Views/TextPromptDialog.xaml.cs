using System.Windows;

namespace Ghostman.Views;

/// <summary>Asks for one line of text, e.g. a new name. Reusable for any rename.</summary>
public partial class TextPromptDialog : Window
{
    public TextPromptDialog(string title, string prompt, string initial)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        Title = title;
        PromptText.Text = prompt;
        Input.Text = initial;
        Input.SelectAll();
    }

    public string Value => Input.Text;

    void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    /// <summary>Shows the dialog; returns the entered text, or null when cancelled.</summary>
    public static string? Ask(Window owner, string title, string prompt, string initial)
    {
        var dialog = new TextPromptDialog(title, prompt, initial) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }
}
