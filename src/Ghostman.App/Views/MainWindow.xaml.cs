using System.Windows;
using Microsoft.Win32;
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
        vm.AskExportPath = suggested =>
        {
            var picker = new SaveFileDialog { FileName = suggested, Filter = "JSON (*.json)|*.json|Text (*.txt)|*.txt|All files (*.*)|*.*" };
            return picker.ShowDialog(this) == true ? picker.FileName : null;
        };
        vm.AskRename = current => TextPromptDialog.Ask(this, "Rename response", "Name", current);
        vm.Collections.AskImportPath = () =>
        {
            var picker = new OpenFileDialog { Filter = "Postman collection (*.json)|*.json|All files (*.*)|*.*" };
            return picker.ShowDialog(this) == true ? picker.FileName : null;
        };
        vm.Collections.AskExportPath = suggested =>
        {
            var picker = new SaveFileDialog { FileName = suggested, Filter = "Postman collection (*.json)|*.json|All files (*.*)|*.*" };
            return picker.ShowDialog(this) == true ? picker.FileName : null;
        };
        Closing += (_, _) => vm.Persist();
    }

    // TreeView.SelectedItem cannot be bound, so the view forwards the selection.
    void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        vm.Collections.OnSelectionChanged(e.NewValue);
}
