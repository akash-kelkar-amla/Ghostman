using System.Windows;
using Ghostman.ViewModels;

namespace Ghostman.Views;

public partial class CookiesDialog : Window
{
    public CookiesDialog(CookiesViewModel vm)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        DataContext = vm;
    }
}
