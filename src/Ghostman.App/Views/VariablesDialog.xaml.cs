using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using Ghostman.Core.Models;

namespace Ghostman.Views;

/// <summary>Edits the globals or one collection's variables (ADR 0024).</summary>
public partial class VariablesDialog : Window
{
    public VariablesDialog(string title, ObservableCollection<Variable> variables)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        Title = title;
        VariableList.DataContext = variables;
        HintText.Text = "Lookup order: the active environment, then the collection's variables, then the globals. Secrets are masked and left out of exports.";
    }

    protected override void OnClosing(CancelEventArgs e) { VariableList.CommitEdit(); base.OnClosing(e); }
}
