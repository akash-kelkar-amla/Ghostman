using System.Windows;
using Ghostman.ViewModels;

namespace Ghostman.Views;

public partial class MainWindow : Window
{
    readonly MainViewModel vm;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = this.vm = vm;
        vm.Environments.EditRequested += () => new EnvironmentDialog(vm.Environments) { Owner = this }.ShowDialog();
        vm.AskSaveTarget = dialog => new SaveRequestDialog(dialog) { Owner = this }.ShowDialog() == true;
        Closing += (_, _) => vm.Persist();
    }

    // TreeView.SelectedItem cannot be bound, so the view forwards the selection.
    void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        vm.Collections.OnSelectionChanged(e.NewValue);
}
