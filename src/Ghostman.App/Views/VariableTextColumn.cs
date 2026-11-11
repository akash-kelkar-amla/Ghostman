using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Ghostman.Views;

/// <summary>A text column whose cells are <see cref="VariableTextBox"/>es: coloured {{variables}} when shown, plus autocomplete while editing.</summary>
public class VariableTextColumn : DataGridTextColumn
{
    /// <summary>True on a header key column: its editing box also offers header names (see <see cref="VariableTextBox.OffersHeaderNames"/>).</summary>
    public bool OffersHeaderNames { get; set; }

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        // A read-only, borderless box that looks like plain cell text; clicks fall through to the cell, which starts the edit.
        var box = new VariableTextBox
        {
            IsReadOnly = true, IsHitTestVisible = false, Focusable = false, IsTabStop = false,
            BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 0, Background = Brushes.Transparent,
        };
        BindingOperations.SetBinding(box, System.Windows.Controls.TextBox.TextProperty, Binding);

        cell.MouseMove -= Cell_MouseMove;
        cell.MouseMove += Cell_MouseMove;
        cell.MouseLeave -= Cell_MouseLeave;
        cell.MouseLeave += Cell_MouseLeave;
        cell.PreviewMouseDown -= Cell_PreviewMouseDown;
        cell.PreviewMouseDown += Cell_PreviewMouseDown;
        cell.Unloaded -= Cell_Unloaded;
        cell.Unloaded += Cell_Unloaded;

        return box;
    }

    static void Cell_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is DataGridCell { Content: VariableTextBox box } cell)
            box.UpdateHover(e.GetPosition(box), cell);
    }

    static void Cell_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is DataGridCell { Content: VariableTextBox box } cell)
            box.ResetHover(cell);
    }

    static void Cell_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGridCell { Content: VariableTextBox box } cell)
            box.ResetHover(cell);
    }

    static void Cell_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is DataGridCell { Content: VariableTextBox box } cell)
            box.ResetHover(cell);
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
    {
        var box = new VariableTextBox { OffersHeaderNames = OffersHeaderNames, BorderThickness = new Thickness(0), MinHeight = 0, Background = Brushes.Transparent, Padding = new Thickness(0) };
        BindingOperations.SetBinding(box, System.Windows.Controls.TextBox.TextProperty, Binding);
        return box;
    }
}
