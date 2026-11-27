using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Ghostman.Views;

public partial class EnvironmentsView : UserControl
{
    public EnvironmentsView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true && List.SelectedItem != null)
                List.ScrollIntoView(List.SelectedItem);
        };
    }

    void List_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        for (var node = e.OriginalSource as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is ListBoxItem item) { item.IsSelected = true; return; }
    }
}
