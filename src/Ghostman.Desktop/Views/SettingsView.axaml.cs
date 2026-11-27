using Avalonia.Controls;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>Settings (ADR 0026) hosted in a tab or SettingsDialog.</summary>
public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => WirePaneLayout();
    }

    void WirePaneLayout()
    {
        if (DataContext is not MainViewModel vm) return;
        PaneLayoutPicker.SelectedIndex = vm.IsSideBySide ? 1 : 0;
        PaneLayoutPicker.SelectionChanged += (_, _) =>
        {
            if (PaneLayoutPicker.SelectedItem is string layout) vm.PaneLayout = layout;
        };
    }

    public void FocusDefault() => TimeoutBox.Focus();
}
