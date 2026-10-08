using System.ComponentModel;
using System.Windows;
using Ghostman.ViewModels;

namespace Ghostman.Views;

public partial class EnvironmentDialog : Window
{
    public EnvironmentDialog(EnvironmentsViewModel vm)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        DataContext = vm;
    }

    // Commit a half-typed cell so closing the dialog does not drop it.
    protected override void OnClosing(CancelEventArgs e) { VarGrid.CommitEdit(); base.OnClosing(e); }
}
