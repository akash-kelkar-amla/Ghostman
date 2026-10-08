using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
        vm.Environments.AskImportPath = () =>
        {
            var picker = new OpenFileDialog { Filter = "Postman environment (*.json)|*.json|All files (*.*)|*.*" };
            return picker.ShowDialog(this) == true ? picker.FileName : null;
        };
        vm.Environments.AskExportPath = suggested =>
        {
            var picker = new SaveFileDialog { FileName = suggested, Filter = "Postman environment (*.json)|*.json|All files (*.*)|*.*" };
            return picker.ShowDialog(this) == true ? picker.FileName : null;
        };
        vm.AskSaveTarget = dialog => new SaveRequestDialog(dialog) { Owner = this }.ShowDialog() == true;
        vm.AskExportPath = suggested =>
        {
            var picker = new SaveFileDialog { FileName = suggested, Filter = "JSON (*.json)|*.json|Text (*.txt)|*.txt|All files (*.*)|*.*" };
            return picker.ShowDialog(this) == true ? picker.FileName : null;
        };
        vm.AskRename = current => TextPromptDialog.Ask(this, "Rename response", "Name", current);
        vm.Collections.AskRename = current => TextPromptDialog.Ask(this, "Rename", "Name", current);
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
        vm.AskFilePath = () =>
        {
            var picker = new OpenFileDialog { Title = "Choose a file to upload" };
            return picker.ShowDialog(this) == true ? picker.FileName : null;
        };
        vm.SetClipboardText = text => Clipboard.SetText(text);
        Closing += (_, _) => vm.Persist();
    }

    // TreeView.SelectedItem cannot be bound, so the view forwards the selection.
    void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        vm.Collections.OnSelectionChanged(e.NewValue);

    // Right-click selects the item under the mouse so the context menu acts on it (selecting a request also opens it).
    void Tree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        for (var node = e.OriginalSource as DependencyObject; node != null; node = Parent(node))
            if (node is TreeViewItem item) { item.IsSelected = true; return; }
    }

    static DependencyObject? Parent(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
}
