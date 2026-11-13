using System.ComponentModel;
using System.Windows;
using Ghostman.Mvvm;
using Ghostman.ViewModels;

namespace Ghostman.Views;

/// <summary>Edits the auth and scripts of a collection or folder, and a collection's variables (ADR 0036). The caller applies the view model when it closes.</summary>
public partial class ParentSettingsDialog : Window
{
    public ParentSettingsDialog(ParentSettingsViewModel vm)
    {
        InitializeComponent();
        ThemeManager.Attach(this);
        DataContext = vm;
        ColouredTextBehavior.Follow(ParentPreRequestBox, ParentPreRequestColoured);
        ColouredTextBehavior.Follow(ParentPostResponseBox, ParentPostResponseColoured);
    }

    protected override void OnClosing(CancelEventArgs e) { ParentVariables.CommitEdit(); base.OnClosing(e); }
}
