using System.Windows.Controls;

namespace Ghostman.Views;

public partial class VariablesGrid : UserControl
{
    public VariablesGrid() => InitializeComponent();

    /// <summary>Commits a half-typed cell, so closing a dialog does not drop it.</summary>
    public void CommitEdit() => Grid.CommitEdit(DataGridEditingUnit.Row, true);
}
