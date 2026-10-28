using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Ghostman.Mvvm;
using Ghostman.ViewModels;

namespace Ghostman.Views;

public partial class MainWindow : Window
{
    readonly MainViewModel vm;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = this.vm = vm;
        // The coloured copy under the body box follows its scrolling.
        RawBodyBox.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            RawBodyColoured.ScrollToHorizontalOffset(e.HorizontalOffset);
            RawBodyColoured.ScrollToVerticalOffset(e.VerticalOffset);
        }));
        ThemeManager.Use(vm.Theme);
        ThemeManager.Attach(this);
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Theme)) ThemeManager.Use(vm.Theme); };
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
        vm.Sharing.DialogRequested += () => new ShareDialog(vm.Sharing) { Owner = this }.ShowDialog();
        if (vm.Sharing.IsConfigured)
        {
            // Pull teammates' changes and push ours; the VM never throws, so the timer just keeps ticking.
            var sync = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            sync.Tick += async (_, _) => await vm.Sharing.SyncAsync();
            sync.Start();
            Loaded += async (_, _) => await vm.Sharing.SyncAsync();
        }
        vm.AskSaveTarget = dialog => new SaveRequestDialog(dialog) { Owner = this }.ShowDialog() == true;
        vm.AskExportPath = suggested =>
        {
            var picker = new SaveFileDialog { FileName = suggested, Filter = "JSON (*.json)|*.json|Text (*.txt)|*.txt|All files (*.*)|*.*" };
            return picker.ShowDialog(this) == true ? picker.FileName : null;
        };
        vm.AskRename = current => TextPromptDialog.Ask(this, "Rename response", "Name", current);
        vm.Collections.AskRename = current => TextPromptDialog.Ask(this, "Rename", "Name", current);
        vm.Collections.AskFolderName = () => TextPromptDialog.Ask(this, "New folder", "Name", "New folder");
        vm.Collections.ConfirmDeleteFolder = (folder, count) => MessageBox.Show(this,
            $"Delete the folder \"{folder.Name}\" and the {count} item(s) inside it? This cannot be undone.", "Ghostman",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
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
        vm.AskFilePaths = () =>
        {
            var picker = new OpenFileDialog { Title = "Choose files to upload", Multiselect = true };
            return picker.ShowDialog(this) == true ? picker.FileNames : null;
        };
        vm.SetClipboardText = text => Clipboard.SetText(text);
        vm.ConfirmOverwriteNewer = tab => MessageBox.Show(this, $"\"{tab.Title}\" was changed by someone else after you opened it. Saving will replace their version with yours. Save anyway?", "Ghostman",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        vm.Tabs.ConfirmClose = tab => MessageBox.Show(this, $"\"{tab.Title}\" has unsaved changes. Close it anyway?", "Ghostman",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        RestorePlacement();
        vm.ShowSaveError = message => MessageBox.Show(this, message, "Ghostman", MessageBoxButton.OK, MessageBoxImage.Warning);
        if (vm.StartupWarning is { } warning)
            Loaded += (_, _) => MessageBox.Show(this, warning, "Ghostman", MessageBoxButton.OK, MessageBoxImage.Warning);
        // Autosave (ADR 0022): the store skips the write when nothing changed.
        var autoSave = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        autoSave.Tick += (_, _) => vm.AutoSave();
        autoSave.Start();
        Closing += (_, e) =>
        {
            autoSave.Stop();
            var b = RestoreBounds; // the normal bounds, even while maximised
            vm.Window = new() { Left = b.Left, Top = b.Top, Width = b.Width, Height = b.Height, Maximized = WindowState == WindowState.Maximized };
            if (vm.Persist() is not { } error) return;
            e.Cancel = MessageBox.Show(this, error + "\n\nClose anyway? Changes since the last successful save will be lost.", "Ghostman",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes;
            if (e.Cancel) autoSave.Start();
        };
    }

    // Ignored when the saved rectangle no longer overlaps any screen (e.g. a monitor was unplugged).
    void RestorePlacement()
    {
        if (vm.Window is not { } w || w.Width < MinWidth + 100 || w.Height < MinHeight + 100) return;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var bounds = new Rect(w.Left, w.Top, w.Width, w.Height);
        if (!screen.IntersectsWith(bounds)) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (w.Left, w.Top, w.Width, w.Height);
        if (w.Maximized) WindowState = WindowState.Maximized;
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
