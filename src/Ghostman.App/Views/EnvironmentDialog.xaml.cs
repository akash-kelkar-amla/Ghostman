using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ghostman.ViewModels;

namespace Ghostman.Views;

public partial class EnvironmentDialog : Window
{
    public EnvironmentDialog(EnvironmentsViewModel vm)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        DataContext = vm;
        Loaded += (_, _) =>
        {
            if (List.SelectedItem != null)
                List.ScrollIntoView(List.SelectedItem);
        };
    }

    void List_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        for (var node = e.OriginalSource as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is ListBoxItem item) { item.IsSelected = true; return; }
    }

    // Esc closes the dialog (#55); bubbling, so a cell being edited cancels its own edit first.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }

    // Commit a half-typed cell so closing the dialog does not drop it.
    protected override void OnClosing(CancelEventArgs e) { VarGrid.CommitEdit(); base.OnClosing(e); }
}
