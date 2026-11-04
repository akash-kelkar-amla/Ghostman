using System.Windows;
using Ghostman.Core.Models;

namespace Ghostman.Views;

public partial class SettingsDialog : Window
{
    public SettingsDialog(RequestSettings settings)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        DataContext = settings;
    }
}
