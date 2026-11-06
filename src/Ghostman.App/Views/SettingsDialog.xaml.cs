using System.Windows;
using Ghostman.ViewModels;

namespace Ghostman.Views;

public partial class SettingsDialog : Window
{
    public SettingsDialog(MainViewModel vm)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        DataContext = vm;
        Loaded += (_, _) => TimeoutBox.Focus();
    }
}
