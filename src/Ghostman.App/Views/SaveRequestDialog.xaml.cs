using System.Windows;
using Ghostman.ViewModels;

namespace Ghostman.Views;

public partial class SaveRequestDialog : Window
{
    public SaveRequestDialog(SaveRequestViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
