using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Ghostman.Core.Models;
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
        ThemeManager.Use(vm.Theme);
        ThemeManager.UseEditor(vm.EditorFont, vm.EditorFontSize, vm.WordWrap);
        ThemeManager.Attach(this);
        ApplyPaneLayout(vm.IsSideBySide);
        OnResponseViewModelChanged();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Theme)) ThemeManager.Use(vm.Theme);
            if (e.PropertyName is nameof(MainViewModel.EditorFont) or nameof(MainViewModel.EditorFontSize) or nameof(MainViewModel.WordWrap))
                ThemeManager.UseEditor(vm.EditorFont, vm.EditorFontSize, vm.WordWrap);
            if (e.PropertyName is nameof(MainViewModel.PaneLayout) or nameof(MainViewModel.IsSideBySide))
                ApplyPaneLayout(vm.IsSideBySide);
            if (e.PropertyName == nameof(MainViewModel.Response))
                OnResponseViewModelChanged();
        };
        ResponseSplitter.DragDelta += (_, _) => RecordSplitRatio();
        ResponseSplitter.DragCompleted += (_, _) => RecordSplitRatio();
        vm.Environments.EditRequested = () => vm.Tabs.OpenEnvironments();
        // Globals open from the Environments dialog, so the owner is whichever window is active.
        vm.Variables.EditRequested = (title, list) =>
            new VariablesDialog(title, list) { Owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this }.ShowDialog();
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
        vm.Environments.AskEnvironmentName = () => TextPromptDialog.Ask(Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this, "New environment", "Name", "New environment");
        vm.Environments.AskRename = current => TextPromptDialog.Ask(Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this, "Rename environment", "Name", current);
        vm.Environments.ConfirmDelete = env => MessageBox.Show(
            Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this,
            $"Delete the environment \"{env.Name}\"? This cannot be undone.", "Ghostman",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        vm.Sharing.DialogRequested += () => new ShareDialog(vm.Sharing) { Owner = this }.ShowDialog();
        vm.SettingsRequested += () => vm.Tabs.OpenSettings();
        vm.CodeRequested += code => new CodeDialog(code) { Owner = this }.ShowDialog();
        // A curl command pasted into the URL box fills the whole request, as in Postman; anything else pastes as usual.
        DataObject.AddPastingHandler(UrlBox, (_, e) =>
        {
            if (e.SourceDataObject.GetData(DataFormats.UnicodeText) is string text && vm.Editor.ImportCurl(text)) e.CancelCommand();
        });
        QuickLookPopup.Closed += (_, _) => quickLookLastClosed = DateTime.UtcNow;
        PreviewKeyDown += OnShortcut;
        KeyDown += (_, e) =>   // bubbling, so the filter box and the {{ list handle their own Esc first
        {
            if (e.Key == Key.Escape && QuickLookPopup.IsOpen)
            {
                QuickLookPopup.IsOpen = false;
                QuickLookButton.Focus();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && vm.Tabs.Selected.IsSending) { vm.Tabs.Selected.CancelCommand.Execute(null); e.Handled = true; }
        };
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
        vm.AskSaveLargeResponse = sizeMb => MessageBox.Show(this,
            $"The response body is {sizeMb:F1} MB. Saving large responses will increase data.json file size and may impact startup performance. Save anyway?",
            "Save Large Response",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        vm.Collections.AskRename = current => TextPromptDialog.Ask(this, "Rename", "Name", current);
        vm.Collections.AskFolderName = () => TextPromptDialog.Ask(this, "New folder", "Name", "New folder");
        vm.Collections.AskCollectionName = () => TextPromptDialog.Ask(this, "New collection", "Name", "New collection");
        vm.Collections.ConfirmDeleteCollection = c => DeleteCollectionDialog.Ask(this, c.Name);
        vm.Collections.ConfirmDeleteFolder = (folder, count) => MessageBox.Show(this,
            $"Delete the folder \"{folder.Name}\" and the {count} item(s) inside it? This cannot be undone.", "Ghostman",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        vm.Collections.ConfirmDeleteRequest = request => MessageBox.Show(this,
            $"Delete the request \"{request.Name}\"? This cannot be undone.", "Ghostman",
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
        // Personal sync questions (ADRs 0056, 0057); the texts and the answer mapping are shared with Desktop.
        vm.Sharing.AskFirstSyncAction = () => Task.FromResult(SharingViewModel.FirstSyncAnswer(
            MessageBox.Show(this, SharingViewModel.FirstSyncQuestion, "Ghostman", MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
            {
                MessageBoxResult.Yes => true,
                MessageBoxResult.No => false,
                _ => (bool?)null,
            }));
        vm.Sharing.AskTokenLeakWarning = leaks => Task.FromResult(MessageBox.Show(this, SharingViewModel.TokenLeakMessage(leaks), "Ghostman",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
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
            RecordSplitRatio();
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

    // Postman's keys: Ctrl+Enter send, Ctrl+S save, Ctrl+Shift+S save as, Ctrl+T new tab, Ctrl+W close tab, Ctrl+L URL box.
    // Preview, so a multi-line body box does not take Ctrl+Enter as a new line.
    void OnShortcut(object sender, KeyEventArgs e)
    {
        // Ctrl+Alt+W force-closes the tab, discarding unsaved edits. (Alt makes WPF report the key as System.)
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt) && (e.Key == Key.W || e.SystemKey == Key.W))
        {
            vm.Tabs.ForceCloseCommand.Execute(vm.Tabs.Selected);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Alt && (e.Key == Key.L || e.SystemKey == Key.L))
        {
            vm.TogglePaneLayoutCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers is not (ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))) return;
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        ICommand? command = (e.Key, shift) switch
        {
            (Key.Enter, false) => vm.Tabs.Selected.SendCommand,
            (Key.S, false) => vm.SaveCommand,
            (Key.S, true) => vm.SaveAsCommand,
            (Key.T, false) => vm.Tabs.NewCommand,
            (Key.W, false) => vm.Tabs.Selected.CloseCommand,
            _ => null,
        };
        if (e.Key == Key.L && !shift) { UrlBox.Focus(); UrlBox.SelectAll(); e.Handled = true; return; }
        if (command == null) return;
        e.Handled = true;
        // A grid cell still being typed in has not reached the request yet; a click on a button commits it by taking focus, a key does not.
        foreach (var grid in new[] { ParamsGrid, HeadersGrid, UrlEncodedGrid, FormDataGrid }) grid.CommitEdit(DataGridEditingUnit.Row, true);
        EnvironmentsTabView.VarGrid.CommitEdit();
        ParentSettingsTabView.ParentVariables.CommitEdit();
        if (Keyboard.FocusedElement is TextBox focusedTextBox)
            focusedTextBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (command.CanExecute(null)) command.Execute(null);
        if (e.Key == Key.T) Dispatcher.BeginInvoke(() => UrlBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    // TreeView.SelectedItem cannot be bound, so the view forwards the selection.
    // A drop-down button (the sidebar's New, the open-tabs list): a click opens its menu under it (a right-click opens it too, as a context menu).
    void DropDownButton_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var menu = button.ContextMenu;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    DateTime quickLookLastClosed = DateTime.MinValue;

    void NoEnvironment_Click(object sender, RoutedEventArgs e) => vm.Environments.Selected = null;

    void QuickLookButton_Click(object sender, RoutedEventArgs e)
    {
        if ((DateTime.UtcNow - quickLookLastClosed).TotalMilliseconds < 200) return;
        QuickLookPopup.IsOpen = !QuickLookPopup.IsOpen;
    }

    void QuickLookPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            QuickLookPopup.IsOpen = false;
            QuickLookButton.Focus();
            e.Handled = true;
        }
    }

    void RestoreVersion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Ghostman.Core.Sharing.RecoverableVersion version }) vm.Sharing.RestoreVersion(version);
    }

    void QuickLookEditEnvironment_Click(object sender, RoutedEventArgs e)
    {
        QuickLookPopup.IsOpen = false;
        vm.Environments.EditCommand.Execute(vm.Environments.Selected);
    }

    void QuickLookEditCollection_Click(object sender, RoutedEventArgs e)
    {
        QuickLookPopup.IsOpen = false;
        if (vm.Variables.Collection is { } col)
            vm.Variables.EditRequested?.Invoke($"{col.Name} variables", col.Variables);
    }

    void QuickLookEditGlobals_Click(object sender, RoutedEventArgs e)
    {
        QuickLookPopup.IsOpen = false;
        vm.Environments.GlobalsCommand.Execute(null);
    }

    void QuickLookCopyVariable_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is Variable v)
        {
            try
            {
                Clipboard.SetText(v.Value ?? "");
            }
            catch
            {
                try { Clipboard.SetDataObject(v.Value ?? ""); } catch { }
            }

            var tip = new ToolTip { Content = "Copied!", IsOpen = true };
            btn.ToolTip = tip;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                tip.IsOpen = false;
                btn.ToolTip = "Copy value";
            };
            timer.Start();
        }
    }

    // The tab strip is one scrolling line: bring the selected tab into view when the selection or the strip's width changes
    // (after layout, so a new tab has its container).
    void TabStrip_ShowSelected(object sender, EventArgs e) => Dispatcher.BeginInvoke(
        () => (TabStrip.ItemContainerGenerator.ContainerFromItem(TabStrip.SelectedItem) as FrameworkElement)?.BringIntoView(),
        System.Windows.Threading.DispatcherPriority.Loaded);

    // The selected tab grew (a new tab's title fills in as its URL is typed): keep all of it in view (#184).
    void TabHeader_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: var tab } && tab == TabStrip.SelectedItem) TabStrip_ShowSelected(sender, e);
    }

    // Show the open-tabs drop-down only when tabs spill past the viewable strip.
    void TabStripScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer sv)
            TabListButton.Visibility = sv.ExtentWidth > sv.ViewportWidth + 0.5 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        vm.Collections.OnSelectionChanged(e.NewValue);

    // Right-click selects the item under the mouse so the context menu acts on it (selecting a request also opens it).
    void Tree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        for (var node = e.OriginalSource as DependencyObject; node != null; node = FindParent(node))
            if (node is TreeViewItem item) { item.IsSelected = true; return; }
    }

    static DependencyObject? FindParent(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    void RecordSplitRatio()
    {
        if (vm.IsSideBySide)
        {
            var w0 = RequestPane.ActualWidth;
            var w2 = ResponsePane.ActualWidth;
            if (w0 > 0 && w2 > 0)
                vm.SideBySideSplitRatio = Math.Clamp(w0 / (w0 + w2), 0.1, 0.9);
        }
        else
        {
            var h0 = RequestPane.ActualHeight;
            var h2 = ResponsePane.ActualHeight;
            if (h0 > 0 && h2 > 0)
                vm.StackedSplitRatio = Math.Clamp(h0 / (h0 + h2), 0.1, 0.9);
        }
    }

    ResponseViewModel? activeResponseVm;

    void OnResponseViewModelChanged()
    {
        if (activeResponseVm != null)
            activeResponseVm.PropertyChanged -= OnResponsePropertyChanged;

        activeResponseVm = vm.Response;
        if (activeResponseVm != null)
            activeResponseVm.PropertyChanged += OnResponsePropertyChanged;

        UpdateSplitAllocation();
    }

    void OnResponsePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ResponseViewModel.HasResponse))
            Dispatcher.Invoke(UpdateSplitAllocation);
    }

    void UpdateSplitAllocation()
    {
        if (vm.IsSideBySide || vm.StackedSplitRatio != null) return;
        var reqRatio = vm.Response.HasResponse ? 1.0 : 2.0;
        WorkspaceRow0.Height = new GridLength(reqRatio, GridUnitType.Star);
        WorkspaceRow2.Height = new GridLength(1.0, GridUnitType.Star);
    }

    void ApplyPaneLayout(bool isSideBySide)
    {
        if (WorkspaceGrid == null || ResponseSplitter == null || RequestPane == null || ResponsePane == null) return;

        if (isSideBySide)
        {
            WorkspaceRow0.Height = new GridLength(1, GridUnitType.Star);
            WorkspaceRow0.MinHeight = 0;
            WorkspaceRow1.Height = new GridLength(0);
            WorkspaceRow1.MinHeight = 0;
            WorkspaceRow2.Height = new GridLength(0);
            WorkspaceRow2.MinHeight = 0;

            var ratio = vm.SideBySideSplitRatio ?? 0.5;
            WorkspaceCol0.Width = new GridLength(ratio, GridUnitType.Star);
            WorkspaceCol0.MinWidth = 360;
            WorkspaceCol1.Width = GridLength.Auto;
            WorkspaceCol1.MinWidth = 0;
            WorkspaceCol2.Width = new GridLength(1 - ratio, GridUnitType.Star);
            WorkspaceCol2.MinWidth = 360;

            Grid.SetRow(RequestPane, 0);
            Grid.SetColumn(RequestPane, 0);

            Grid.SetRow(ResponseSplitter, 0);
            Grid.SetColumn(ResponseSplitter, 1);
            ResponseSplitter.Width = 8;
            ResponseSplitter.Height = double.NaN;
            ResponseSplitter.ResizeDirection = GridResizeDirection.Columns;
            ResponseSplitter.Cursor = Cursors.SizeWE;
            ResponseSplitter.HorizontalAlignment = HorizontalAlignment.Center;
            ResponseSplitter.VerticalAlignment = VerticalAlignment.Stretch;

            Grid.SetRow(ResponsePane, 0);
            Grid.SetColumn(ResponsePane, 2);
        }
        else
        {
            WorkspaceCol0.Width = new GridLength(1, GridUnitType.Star);
            WorkspaceCol0.MinWidth = 0;
            WorkspaceCol1.Width = new GridLength(0);
            WorkspaceCol1.MinWidth = 0;
            WorkspaceCol2.Width = new GridLength(0);
            WorkspaceCol2.MinWidth = 0;

            if (vm.StackedSplitRatio is { } userRatio)
            {
                WorkspaceRow0.Height = new GridLength(userRatio, GridUnitType.Star);
                WorkspaceRow2.Height = new GridLength(1 - userRatio, GridUnitType.Star);
            }
            else
            {
                var reqRatio = vm.Response.HasResponse ? 1.0 : 2.0;
                WorkspaceRow0.Height = new GridLength(reqRatio, GridUnitType.Star);
                WorkspaceRow2.Height = new GridLength(1.0, GridUnitType.Star);
            }
            WorkspaceRow0.MinHeight = 120;
            WorkspaceRow1.Height = GridLength.Auto;
            WorkspaceRow1.MinHeight = 0;
            WorkspaceRow2.MinHeight = 120;

            Grid.SetRow(RequestPane, 0);
            Grid.SetColumn(RequestPane, 0);

            Grid.SetRow(ResponseSplitter, 1);
            Grid.SetColumn(ResponseSplitter, 0);
            ResponseSplitter.Height = 8;
            ResponseSplitter.Width = double.NaN;
            ResponseSplitter.ResizeDirection = GridResizeDirection.Rows;
            ResponseSplitter.Cursor = Cursors.SizeNS;
            ResponseSplitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            ResponseSplitter.VerticalAlignment = VerticalAlignment.Center;

            Grid.SetRow(ResponsePane, 2);
            Grid.SetColumn(ResponsePane, 0);
        }
    }
}
