using System.Windows;
using Ghostman.ViewModels;

namespace Ghostman.Views;

public partial class SaveRequestDialog : Window
{
    public SaveRequestDialog(SaveRequestViewModel vm)
    {
        InitializeComponent();
        Ghostman.Mvvm.ThemeManager.Attach(this);
        DataContext = vm;
    }

    void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
