using System.Windows;
using Ghostman.ViewModels;

namespace Ghostman.Views;

/// <summary>Members and sharing controls for one collection; all logic lives in <see cref="SharingViewModel"/>.</summary>
public partial class ShareDialog : Window
{
    public ShareDialog(SharingViewModel vm)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        DataContext = vm;
    }
}
