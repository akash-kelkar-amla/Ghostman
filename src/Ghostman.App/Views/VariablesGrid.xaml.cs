using System.Collections;
using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Views;

public partial class VariablesGrid : UserControl
{
    public VariablesGrid() => InitializeComponent();

    /// <summary>Commits a half-typed cell, so closing a dialog does not drop it.</summary>
    public void CommitEdit() => Grid.CommitEdit(DataGridEditingUnit.Row, true);

    // The row's delete button: takes the variable out of the list being edited (the DataContext).
    void DeleteRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not Variable variable || DataContext is not IList list) return;
        Grid.CancelEdit();   // a row being typed in cannot be removed from under its editor
        list.Remove(variable);
    }
}
