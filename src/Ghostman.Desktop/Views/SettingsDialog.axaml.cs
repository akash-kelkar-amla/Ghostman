using Avalonia.Controls;
using Avalonia.Input;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>Settings (ADR 0026), as the WPF SettingsDialog. Esc closes it.</summary>
public partial class SettingsDialog : DialogWindow
{
    public SettingsDialog() : this(null!) { } // for the XAML loader and previewer

    public SettingsDialog(MainViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        if (vm == null) return;
        // The picker shows "Stacked" / "Side-by-side"; the view model keeps its own constant (PaneLayout.Normalize maps both).
        PaneLayoutPicker.SelectedIndex = vm.IsSideBySide ? 1 : 0;
        PaneLayoutPicker.SelectionChanged += (_, _) =>
        {
            if (PaneLayoutPicker.SelectedItem is string layout) vm.PaneLayout = layout;
        };
        Opened += (_, _) => TimeoutBox.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }
}
