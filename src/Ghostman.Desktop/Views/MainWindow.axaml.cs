using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Desktop.Themes;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// The shell window (ADR 0059): theme, pane orientation and split, window placement, autosave and a close that never
/// drops unsaved work silently. Feature regions are filled by step 5.3.
/// </summary>
public partial class MainWindow : Window
{
    public static readonly FuncValueConverter<bool, string> LayoutLabel = new(sideBySide => sideBySide ? "Stacked" : "Side by side");

    readonly MainViewModel vm;
    readonly DispatcherTimer autoSave = new() { Interval = TimeSpan.FromSeconds(3) };
    PixelRect? normalBounds; // the last bounds while not maximised, saved as the placement
    bool closeConfirmed;

    public MainWindow(MainViewModel vm)
    {
        this.vm = vm;
        DataContext = vm;
        InitializeComponent();
        VariableTextBox.SetSource(this, vm.Variables);
        VariableTextBox.SetHeaderNames(this, vm.HeaderNames);
        UrlBox.ImportCurl = text => vm.Editor.ImportCurl(text);
        RequestNameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                vm.SaveCommand.Execute(null);
                e.Handled = true;
            }
        };

        ThemeVariants.Use(vm.Theme);
        ApplyPaneLayout();
        vm.PropertyChanged += OnViewModelChanged;
        WatchResponse();
        WireTabs();
        WireSave();
        WireResponse();

        ResponseSplitter.DragCompleted += (_, _) => RecordSplitRatio();

        RestorePlacement();
        PositionChanged += (_, _) => RememberNormalBounds();
        Resized += (_, _) => RememberNormalBounds();

        vm.ShowSaveError = message => _ = MessageDialog.Show(this, message);
        Opened += async (_, _) =>
        {
            RememberNormalBounds();
            if (vm.StartupWarning is { } warning) await MessageDialog.Show(this, warning);
        };

        // Autosave (ADR 0022): the store skips the write when nothing changed.
        autoSave.Tick += (_, _) => vm.AutoSave();
        autoSave.Start();
        Closing += OnClosing;
    }

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.Theme): ThemeVariants.Use(vm.Theme); break;
            case nameof(MainViewModel.PaneLayout) or nameof(MainViewModel.IsSideBySide): ApplyPaneLayout(); break;
            case nameof(MainViewModel.Response): WatchResponse(); break;
        }
    }

    // ---- Request tabs (ADR 0002) ----

    Task closeQuestions = Task.CompletedTask;

    /// <summary>Resolves once every close question asked so far has been answered (tests wait on it).</summary>
    internal Task CloseQuestions => closeQuestions;

    void WireTabs()
    {
        // The view model asks synchronously; a dialog here is asynchronous. So the answer is "not now", the question
        // is shown, and Yes closes the tab without asking again. Questions for several tabs come one after another.
        vm.Tabs.ConfirmClose = tab => { AskClose(tab); return false; };

        TabStrip.SelectionChanged += (_, _) => { if (TabStrip.SelectedItem is { } tab) TabStrip.ScrollIntoView(tab); };
        TabStrip.ContainerPrepared += (_, e) => e.Container.ContextMenu ??= TabMenu(e.Container);
        var tabList = (MenuFlyout)TabListButton.Flyout!;
        tabList.Opening += (_, _) => tabList.ItemsSource = TabList();

        // A new tab (+, Ctrl+T, Duplicate) is for typing a URL.
        vm.Tabs.Items.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add) Dispatcher.UIThread.Post(() => UrlBox.Focus(), DispatcherPriority.Input);
        };
    }

    async void AskClose(RequestTabViewModel tab)
    {
        var previous = closeQuestions;
        var answered = new TaskCompletionSource();
        closeQuestions = answered.Task;
        try
        {
            await previous;
            if (vm.Tabs.Items.Contains(tab) &&
                await MessageDialog.Show(this, $"\"{tab.FullTitle}\" has unsaved changes. Close it anyway?", yesNo: true))
                vm.Tabs.ForceCloseCommand.Execute(tab);
        }
        finally { answered.SetResult(); }
    }

    /// <summary>The open-tabs drop-down: every tab by its full title; picking one selects it.</summary>
    internal MenuItem[] TabList() =>
        vm.Tabs.Items.Select(tab => new MenuItem { Header = tab.FullTitle, Command = vm.Tabs.SelectCommand, CommandParameter = tab }).ToArray();

    // Right-click a tab: the WPF tab menu, acting on the tab that was clicked (its container's DataContext).
    ContextMenu TabMenu(Control container)
    {
        var tabs = vm.Tabs;
        MenuItem Item(string header, System.Windows.Input.ICommand? command, string? gesture = null, bool forTab = true)
        {
            var item = new MenuItem { Header = header, Command = command, InputGesture = gesture == null ? null : KeyGesture.Parse(gesture) };
            if (forTab) item.Bind(MenuItem.CommandParameterProperty, new Binding(nameof(DataContext)) { Source = container });
            return item;
        }
        var close = Item("Close Tab", null, "Ctrl+W", forTab: false); // the tab's own Close: it asks about unsaved edits
        close.Bind(MenuItem.CommandProperty, new Binding($"{nameof(DataContext)}.{nameof(RequestTabViewModel.CloseCommand)}") { Source = container });
        return new ContextMenu
        {
            Items =
            {
                Item("New Request", tabs.NewCommand, "Ctrl+T", forTab: false),
                Item("Duplicate Tab", tabs.DuplicateCommand),
                new Separator(),
                close,
                Item("Force Close Tab", tabs.ForceCloseCommand, "Ctrl+Alt+W"),
                Item("Close Other Tabs", tabs.CloseOthersCommand),
                Item("Close All Tabs", tabs.CloseAllCommand, forTab: false),
                Item("Force Close All Tabs", tabs.ForceCloseAllCommand, forTab: false),
            },
        };
    }

    // ---- Save and Save As (ADR 0059 amendment 1, ADR 0060) ----

    Task saveQuestions = Task.CompletedTask;

    /// <summary>Resolves once every save question asked so far has been answered (tests wait on it).</summary>
    internal Task SaveQuestions => saveQuestions;

    void WireSave()
    {
        vm.AskSaveTarget = dialog => { AskSave(dialog, vm.Tabs.Selected); return false; };
    }

    async void AskSave(SaveRequestViewModel dialog, RequestTabViewModel tab)
    {
        var previous = saveQuestions;
        var answered = new TaskCompletionSource();
        saveQuestions = answered.Task;
        try
        {
            await previous;
            if (await SaveRequestDialog.Show(this, dialog))
            {
                var target = dialog.NewCollectionName.Trim() != ""
                    ? vm.Collections.Create(dialog.NewCollectionName)
                    : dialog.SelectedCollection;
                if (target != null)
                {
                    tab.Editor.Name = dialog.Name.Trim();
                    tab.Origin = vm.Collections.AddTo(target, tab.Editor.Request.Clone(), dialog.TargetFolder);
                    tab.Editor.Request.FolderId = tab.Origin.FolderId;
                    vm.Sharing.SyncSoon();
                }
            }
        }
        finally { answered.SetResult(); }
    }

    // ---- Response Viewer (ADR 0061) ----

    void WireResponse()
    {
        vm.SetClipboardText = text =>
        {
            if (Clipboard is { } clipboard)
                Dispatcher.UIThread.Post(async () => await clipboard.SetTextAsync(text));
        };

        vm.AskRename = current =>
        {
            if (vm.Tabs.Selected.Response.SelectedSaved is { } saved)
            {
                Dispatcher.UIThread.Post(async () =>
                {
                    var newName = await TextPromptDialog.Ask(this, "Rename response", "Name", saved.Name);
                    if (!string.IsNullOrWhiteSpace(newName) && newName.Trim() != saved.Name)
                    {
                        saved.Name = newName.Trim();
                        vm.Tabs.Selected.Response.Notice = "Renamed.";
                    }
                });
            }
            return null;
        };

        vm.AskExportPath = suggested =>
        {
            Dispatcher.UIThread.Post(async () =>
            {
                if (StorageProvider.CanSave)
                {
                    var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = "Export response body",
                        SuggestedFileName = suggested,
                    });
                    if (file != null)
                    {
                        var path = file.Path.LocalPath;
                        try
                        {
                            ResponseFile.WriteText(path, vm.Response.DisplayText);
                            vm.Response.Notice = $"Exported to {path}";
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            vm.Response.Notice = $"Export failed: {e.Message}";
                        }
                    }
                }
            });
            return null;
        };

        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    vm.Response.PreviousMatchCommand.Execute(null);
                else
                    vm.Response.NextMatchCommand.Execute(null);
                e.Handled = true;
            }
        };
    }

    // ---- Close: save first; if saving fails, ask before anything is lost (ADR 0022). ----

    async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (closeConfirmed) return;
        autoSave.Stop();
        RecordSplitRatio();
        SavePlacement();
        if (vm.Persist() is not { } error) return;

        e.Cancel = true; // the question is asked after this handler returns
        if (await MessageDialog.Show(this, error + "\n\nClose anyway? Changes since the last successful save will be lost.", yesNo: true))
        {
            closeConfirmed = true;
            Close();
        }
        else autoSave.Start();
    }

    // ---- Window placement, shared with the WPF app (UiState.Window holds device-independent units). ----

    void RememberNormalBounds()
    {
        if (WindowState == WindowState.Normal && IsVisible)
            normalBounds = new PixelRect(Position, PixelSize.FromSize(ClientSize, DesktopScaling));
    }

    void SavePlacement()
    {
        if (normalBounds is not { } b) return;
        var scale = DesktopScaling;
        vm.Window = new()
        {
            Left = b.X / scale, Top = b.Y / scale, Width = b.Width / scale, Height = b.Height / scale,
            Maximized = WindowState == WindowState.Maximized,
        };
    }

    // Ignored when the saved rectangle is too small or no longer overlaps any screen (e.g. a monitor was unplugged).
    void RestorePlacement()
    {
        if (vm.Window is not { } w || w.Width < MinWidth + 100 || w.Height < MinHeight + 100 || Screens.Primary is not { } primary) return;
        var scale = primary.Scaling;
        var bounds = new PixelRect((int)(w.Left * scale), (int)(w.Top * scale), (int)(w.Width * scale), (int)(w.Height * scale));
        if (!Screens.All.Any(s => s.Bounds.Intersects(bounds))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = bounds.Position;
        (Width, Height) = (w.Width, w.Height);
        if (w.Maximized) WindowState = WindowState.Maximized;
    }

    // ---- Panes: stacked or side by side, with the split the user dragged (ADR 0039). ----

    internal void RecordSplitRatio()
    {
        if (vm.IsSideBySide)
        {
            double w0 = RequestPane.Bounds.Width, w2 = ResponsePane.Bounds.Width;
            if (w0 > 0 && w2 > 0) vm.SideBySideSplitRatio = Math.Clamp(w0 / (w0 + w2), 0.1, 0.9);
        }
        else
        {
            double h0 = RequestPane.Bounds.Height, h2 = ResponsePane.Bounds.Height;
            if (h0 > 0 && h2 > 0) vm.StackedSplitRatio = Math.Clamp(h0 / (h0 + h2), 0.1, 0.9);
        }
    }

    ResponseViewModel? watchedResponse;

    // Until the user drags the split, the request gets two thirds while there is no response, half once there is one.
    void WatchResponse()
    {
        if (watchedResponse != null) watchedResponse.PropertyChanged -= OnResponseChanged;
        watchedResponse = vm.Response;
        watchedResponse.PropertyChanged += OnResponseChanged;
        ApplyPaneLayout();
    }

    void OnResponseChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ResponseViewModel.HasResponse)) Dispatcher.UIThread.Post(ApplyPaneLayout);
        if (e.PropertyName is nameof(ResponseViewModel.Status) or null or "")
        {
            Dispatcher.UIThread.Post(() => AutomationProperties.SetName(StatusText, vm.Response.Status));
        }
    }

    internal void ApplyPaneLayout()
    {
        var rows = WorkspaceGrid.RowDefinitions;
        var cols = WorkspaceGrid.ColumnDefinitions;
        if (vm.IsSideBySide)
        {
            var ratio = vm.SideBySideSplitRatio ?? 0.5;
            Set(rows[0], new GridLength(1, GridUnitType.Star), 0);
            Set(rows[1], new GridLength(0), 0);
            Set(rows[2], new GridLength(0), 0);
            Set(cols[0], new GridLength(ratio, GridUnitType.Star), 360);
            Set(cols[1], GridLength.Auto, 0);
            Set(cols[2], new GridLength(1 - ratio, GridUnitType.Star), 360);
            Place(ResponseSplitter, 0, 1);
            Place(ResponsePane, 0, 2);
            (ResponseSplitter.Width, ResponseSplitter.Height, ResponseSplitter.ResizeDirection) = (8, double.NaN, GridResizeDirection.Columns);
        }
        else
        {
            var request = vm.StackedSplitRatio ?? (vm.Response.HasResponse ? 0.5 : 2.0 / 3);
            Set(cols[0], new GridLength(1, GridUnitType.Star), 0);
            Set(cols[1], new GridLength(0), 0);
            Set(cols[2], new GridLength(0), 0);
            Set(rows[0], new GridLength(request, GridUnitType.Star), 120);
            Set(rows[1], GridLength.Auto, 0);
            Set(rows[2], new GridLength(1 - request, GridUnitType.Star), 120);
            Place(ResponseSplitter, 1, 0);
            Place(ResponsePane, 2, 0);
            (ResponseSplitter.Width, ResponseSplitter.Height, ResponseSplitter.ResizeDirection) = (double.NaN, 8, GridResizeDirection.Rows);
        }
    }

    static void Set(RowDefinition row, GridLength height, double min) => (row.Height, row.MinHeight) = (height, min);
    static void Set(ColumnDefinition col, GridLength width, double min) => (col.Width, col.MinWidth) = (width, min);
    static void Place(Control control, int row, int column) { Grid.SetRow(control, row); Grid.SetColumn(control, column); }
}
