using System.Windows.Controls;

namespace Ghostman.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) TimeoutBox.Focus(); };
    }
}
