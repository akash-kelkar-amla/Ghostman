using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
        ApplyEditorSettings();
        vm.SettingsRequested += () => vm.Tabs.OpenSettings();
        vm.CodeRequested += code => _ = new CodeDialog(code).ShowDialog(this);
        ApplyPaneLayout();
        vm.PropertyChanged += OnViewModelChanged;
        WatchResponse();
        WireTabs();
        WireSave();
        WireResponse();
        WireCollections();
        WireEnvironments();
        WireSharing();

        ResponseSplitter.DragCompleted += (_, _) => RecordSplitRatio();

        RestorePlacement();
        PositionChanged += (_, _) => RememberNormalBounds();
        Resized += (_, _) => RememberNormalBounds();

        vm.ShowSaveError = message => _ = MessageDialog.Show(this, message);
        vm.AskDataFilePathAsync = async () =>
        {
            if (!StorageProvider.CanOpen) return null;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select iteration data file",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Data files (CSV, JSON)") { Patterns = ["*.csv", "*.json"] },
                    FilePickerFileTypes.All,
                ],
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        };
        vm.AskBinaryFilePathAsync = async () =>
        {
            if (!StorageProvider.CanOpen) return null;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select binary file to upload",
                AllowMultiple = false,
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        };
        vm.Updates.OpenUrl = url => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        Opened += async (_, _) =>
        {
            RememberNormalBounds();
            if (vm.StartupWarning is { } warning) await MessageDialog.Show(this, warning);
            _ = vm.Updates.CheckOnStartupAsync();
        };

        // Autosave (ADR 0022): the store skips the write when nothing changed.
        autoSave.Tick += (_, _) => vm.AutoSave();
        autoSave.Start();
        Closing += OnClosing;
    }

    /// <summary>Code editor font, size and wrap from Settings, for every editor in every window (App.axaml styles read them).</summary>
    void ApplyEditorSettings()
    {
        if (Application.Current is not { } app) return;
        app.Resources["EditorFont"] = new Avalonia.Media.FontFamily($"{vm.EditorFont}, Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace");
        app.Resources["EditorFontSize"] = (double)vm.EditorFontSize;
        app.Resources["EditorWordWrap"] = vm.WordWrap;
    }

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.Theme): ThemeVariants.Use(vm.Theme); break;
            case nameof(MainViewModel.EditorFont) or nameof(MainViewModel.EditorFontSize) or nameof(MainViewModel.WordWrap): ApplyEditorSettings(); break;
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

        // One scrolling line: keep the whole selected tab in view when the selection changes, when the strip's width
        // changes, and when the selected tab itself grows (a new tab's title fills in as its URL is typed, #184).
        void UpdateTabListVisibility()
        {
            if (TabStrip.Scroll is ScrollViewer sv)
                TabListButton.IsVisible = sv.Extent.Width > sv.Viewport.Width + 0.5;
        }
        void ShowSelectedTab() => Dispatcher.UIThread.Post(() =>
        {
            if (TabStrip.SelectedItem is { } tab) TabStrip.ScrollIntoView(tab);
            UpdateTabListVisibility();
        });
        TabStrip.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<ScrollViewer>("PART_ScrollViewer") is { } sv)
                sv.ScrollChanged += (_, _) => UpdateTabListVisibility();
        };
        TabStrip.SelectionChanged += (_, _) => ShowSelectedTab();
        TabStrip.SizeChanged += (_, _) => ShowSelectedTab();
        TabStrip.ContainerPrepared += (_, e) =>
        {
            if (e.Container.ContextMenu != null) return; // a recycled container is wired already
            e.Container.ContextMenu = TabMenu(e.Container);
            e.Container.Bind(AutomationProperties.NameProperty, new Binding(nameof(RequestTabViewModel.FullTitle))); // #46
            e.Container.SizeChanged += (_, _) => { if (e.Container is ListBoxItem { IsSelected: true }) ShowSelectedTab(); };
        };
        var tabList = (MenuFlyout)TabListButton.Flyout!;
        // Fill Items now and again on each opening. A MenuFlyout first shown empty makes a presenter that never shows
        // items added later (Avalonia 11.3), so filling only in Opening left the drop-down blank. There is always a tab.
        void FillTabList()
        {
            tabList.Items.Clear();
            foreach (var item in TabList()) tabList.Items.Add(item);
        }
        FillTabList();
        tabList.Opening += (_, _) => FillTabList();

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

    /// <summary>The open-tabs drop-down: every tab with its coloured HTTP verb; picking one selects it.</summary>
    internal MenuItem[] TabList() => vm.Tabs.Items.Select(tab =>
    {
        var badge = new Avalonia.Controls.Documents.Run(tab.Badge) { FontWeight = Avalonia.Media.FontWeight.Bold, FontSize = 11 };
        if (MethodBrush.Instance.Convert(tab.Badge, typeof(Avalonia.Media.IBrush), null, System.Globalization.CultureInfo.InvariantCulture) is Avalonia.Media.IBrush brush)
            badge.Foreground = brush;
        var header = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        header.Inlines!.Add(badge);
        header.Inlines.Add(new Avalonia.Controls.Documents.Run(" "));
        header.Inlines.Add(new Avalonia.Controls.Documents.Run(tab.Label));
        var item = new MenuItem { Header = header, Command = vm.Tabs.SelectCommand, CommandParameter = tab };
        ToolTip.SetTip(item, tab.FullTitle);
        return item;
    }).ToArray();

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

    // ---- Collections and History (ADR 0062) ----

    Task treeQuestions = Task.CompletedTask;
    internal Task TreeQuestions => treeQuestions;

    Collection? pendingFolderCollection;
    Folder? pendingFolderParent;
    Collection? pendingExportCollection;

    void WireCollections()
    {
        UpdateEmptyStates();
        ExpandFilterMatches();

        vm.Collections.Items.CollectionChanged += (_, _) =>
        {
            UpdateEmptyStates();
            UpdateSidebarNewMenu();
        };
        vm.Collections.VisibleItems.CollectionChanged += (_, _) =>
        {
            UpdateEmptyStates();
            ExpandFilterMatches();
        };
        vm.History.Items.CollectionChanged += (_, _) => UpdateEmptyStates();
        vm.Collections.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CollectionsViewModel.IsFiltering) or nameof(CollectionsViewModel.MatchCount) or nameof(CollectionsViewModel.Filter))
            {
                UpdateEmptyStates();
                ExpandFilterMatches();
            }
        };

        bool rightClickSelecting = false;
        CollectionsTree.SelectionChanged += (_, _) =>
        {
            vm.Collections.OnSelectionChanged(CollectionsTree.SelectedItem, openTab: !rightClickSelecting);
        };

        CollectionsTree.AddHandler(InputElement.PointerPressedEvent, (s, e) =>
        {
            if (e.GetCurrentPoint(CollectionsTree).Properties.IsRightButtonPressed)
            {
                var item = TreeDragDrop.FindItem(e.Source as Visual);
                if (item?.DataContext != null)
                {
                    rightClickSelecting = true;
                    try
                    {
                        if (ReferenceEquals(CollectionsTree.SelectedItem, item.DataContext))
                            vm.Collections.OnSelectionChanged(item.DataContext, openTab: false);
                        else
                            CollectionsTree.SelectedItem = item.DataContext;
                    }
                    finally
                    {
                        rightClickSelecting = false;
                    }
                }
            }
        }, RoutingStrategies.Tunnel);

        CollectionsTree.ContainerPrepared += (_, e) =>
        {
            if (e.Container is TreeViewItem tvi && tvi.DataContext != null)
            {
                tvi.ContextMenu ??= NodeContextMenu(tvi.DataContext);
                if (tvi.DataContext is Collection c)
                    tvi.Bind(TreeViewItem.IsExpandedProperty, new Binding(nameof(Collection.IsExpanded)) { Source = c, Mode = BindingMode.TwoWay });
                else if (tvi.DataContext is Folder f)
                    tvi.Bind(TreeViewItem.IsExpandedProperty, new Binding(nameof(Folder.IsExpanded)) { Source = f, Mode = BindingMode.TwoWay });
            }
        };

        FilterBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                vm.Collections.ClearFilterCommand.Execute(null);
                e.Handled = true;
            }
        };

        var newMenu = (MenuFlyout)SidebarNewButton.Flyout!;
        newMenu.Opening += (_, _) => UpdateSidebarNewMenu();
        UpdateSidebarNewMenu();

        // View model delegates
        string? nextCollectionName = null;
        vm.Collections.AskCollectionName = () =>
        {
            if (nextCollectionName != null)
            {
                var ans = nextCollectionName;
                nextCollectionName = null;
                return ans;
            }
            var prev = treeQuestions;
            var tcs = new TaskCompletionSource();
            treeQuestions = tcs.Task;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await prev;
                    var name = await TextPromptDialog.Ask(this, "New collection", "Name", "New collection");
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        nextCollectionName = name.Trim();
                        vm.Collections.NewCollectionCommand.Execute(null);
                    }
                }
                finally { tcs.SetResult(); }
            });
            return null;
        };

        string? nextFolderName = null;
        vm.Collections.AskFolderName = () =>
        {
            if (nextFolderName != null)
            {
                var ans = nextFolderName;
                nextFolderName = null;
                return ans;
            }
            var target = vm.Collections.Selected;
            var (col, parent) = target switch
            {
                Collection c => (c, (Folder?)null),
                Folder f => (vm.Collections.OwnerOf(f), f),
                _ => (null, null),
            };
            var targetCol = pendingFolderCollection ?? col;
            var targetParent = pendingFolderParent ?? parent;
            pendingFolderCollection = null;
            pendingFolderParent = null;

            if (targetCol == null) return null;

            var prev = treeQuestions;
            var tcs = new TaskCompletionSource();
            treeQuestions = tcs.Task;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await prev;
                    var name = await TextPromptDialog.Ask(this, "New folder", "Name", "New folder");
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        nextFolderName = name.Trim();
                        vm.Collections.NewFolderIn(targetCol, targetParent);
                    }
                }
                finally { tcs.SetResult(); }
            });
            return null;
        };

        string? nextRenameAnswer = null;
        vm.Collections.AskRename = current =>
        {
            if (nextRenameAnswer != null)
            {
                var ans = nextRenameAnswer;
                nextRenameAnswer = null;
                return ans;
            }
            var target = vm.Collections.Selected;
            if (target == null) return null;
            var prev = treeQuestions;
            var tcs = new TaskCompletionSource();
            treeQuestions = tcs.Task;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await prev;
                    var name = await TextPromptDialog.Ask(this, "Rename", "Name", current);
                    if (!string.IsNullOrWhiteSpace(name) && name.Trim() != current)
                    {
                        nextRenameAnswer = name.Trim();
                        vm.Collections.RenameCommand.Execute(null);
                    }
                }
                finally { tcs.SetResult(); }
            });
            return null;
        };

        Collection? nextConfirmedCollection = null;
        vm.Collections.ConfirmDeleteCollection = c =>
        {
            if (nextConfirmedCollection == c)
            {
                nextConfirmedCollection = null;
                return c.Name;
            }
            var prev = treeQuestions;
            var tcs = new TaskCompletionSource();
            treeQuestions = tcs.Task;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await prev;
                    var entered = await DeleteCollectionDialog.Ask(this, c.Name);
                    if (entered == c.Name)
                    {
                        nextConfirmedCollection = c;
                        vm.Collections.DeleteCommand.Execute(null);
                    }
                }
                finally { tcs.SetResult(); }
            });
            return null;
        };

        Folder? nextConfirmedFolder = null;
        vm.Collections.ConfirmDeleteFolder = (folder, count) =>
        {
            if (nextConfirmedFolder == folder)
            {
                nextConfirmedFolder = null;
                return true;
            }
            var prev = treeQuestions;
            var tcs = new TaskCompletionSource();
            treeQuestions = tcs.Task;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await prev;
                    if (await MessageDialog.Show(this, $"Delete the folder \"{folder.Name}\" and the {count} item(s) inside it? This cannot be undone.", yesNo: true))
                    {
                        nextConfirmedFolder = folder;
                        vm.Collections.DeleteCommand.Execute(null);
                    }
                }
                finally { tcs.SetResult(); }
            });
            return false;
        };

        RequestDef? nextConfirmedRequest = null;
        vm.Collections.ConfirmDeleteRequest = request =>
        {
            if (nextConfirmedRequest == request)
            {
                nextConfirmedRequest = null;
                return true;
            }
            var prev = treeQuestions;
            var tcs = new TaskCompletionSource();
            treeQuestions = tcs.Task;
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await prev;
                    if (await MessageDialog.Show(this, $"Delete the request \"{request.Name}\"? This cannot be undone.", yesNo: true))
                    {
                        nextConfirmedRequest = request;
                        vm.Collections.DeleteCommand.Execute(null);
                    }
                }
                finally { tcs.SetResult(); }
            });
            return false;
        };

        string? nextImportPath = null;
        vm.Collections.AskImportPath = () =>
        {
            if (nextImportPath != null)
            {
                var ans = nextImportPath;
                nextImportPath = null;
                return ans;
            }
            Dispatcher.UIThread.Post(async () =>
            {
                if (StorageProvider.CanOpen)
                {
                    var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = "Import a collection",
                        AllowMultiple = false,
                        FileTypeFilter = [new FilePickerFileType("Postman collection (*.json)") { Patterns = ["*.json"] }, FilePickerFileTypes.All],
                    });
                    if (files.Count > 0)
                    {
                        nextImportPath = files[0].Path.LocalPath;
                        vm.Collections.ImportCommand.Execute(null);
                    }
                }
            });
            return null;
        };

        string? nextExportPath = null;
        vm.Collections.AskExportPath = suggested =>
        {
            if (nextExportPath != null)
            {
                var ans = nextExportPath;
                nextExportPath = null;
                return ans;
            }
            var target = pendingExportCollection ?? vm.Collections.Selected as Collection ?? vm.Collections.Items.FirstOrDefault();
            pendingExportCollection = null;
            if (target == null) return null;

            Dispatcher.UIThread.Post(async () =>
            {
                if (StorageProvider.CanSave)
                {
                    var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = "Export collection",
                        SuggestedFileName = suggested,
                        DefaultExtension = "json",
                        FileTypeChoices = [new FilePickerFileType("Postman collection (*.json)") { Patterns = ["*.json"] }, FilePickerFileTypes.All],
                    });
                    if (file != null)
                    {
                        nextExportPath = file.Path.LocalPath;
                        vm.Collections.ExportCommand.Execute(target);
                    }
                }
            });
            return null;
        };
    }

    void UpdateSidebarNewMenu()
    {
        var flyout = SidebarNewButton.Flyout as MenuFlyout;
        var folderItem = flyout?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Name == "NewFolderMenuItem");
        if (folderItem == null) return;

        folderItem.Items.Clear();
        folderItem.IsEnabled = vm.Collections.Items.Count > 0;
        foreach (var c in vm.Collections.Items)
        {
            var sub = new MenuItem { Header = c.Name };
            sub.Click += (_, _) =>
            {
                pendingFolderCollection = c;
                pendingFolderParent = null;
                vm.Collections.NewFolderIn(c, null);
            };
            folderItem.Items.Add(sub);
        }
    }

    void UpdateEmptyStates()
    {
        var count = vm.Collections.Items.Count;
        var filtering = vm.Collections.IsFiltering;
        var matches = vm.Collections.MatchCount;

        CollectionsEmptyState.IsVisible = count == 0;
        CollectionsFilterEmptyState.IsVisible = count > 0 && filtering && matches == 0;
        HistoryEmptyState.IsVisible = vm.History.Items.Count == 0;
    }

    void ExpandFilterMatches()
    {
        if (vm.Collections.IsFiltering)
        {
            foreach (var c in vm.Collections.VisibleItems)
            {
                c.IsExpanded = true;
                foreach (var f in c.Folders) f.IsExpanded = true;
            }
        }
    }

    internal ContextMenu NodeContextMenu(object node)
    {
        MenuItem Item(string header, Action execute, string? gesture = null)
        {
            var item = new MenuItem
            {
                Header = header,
                Command = new CommunityToolkit.Mvvm.Input.RelayCommand(execute),
                InputGesture = gesture != null ? KeyGesture.Parse(gesture) : null,
            };
            return item;
        }

        MenuItem MoveToMenu(object item)
        {
            var menu = new MenuItem { Header = "Move to" };
            void RefreshTargets()
            {
                menu.Items.Clear();
                vm.Collections.Selected = item;
                foreach (var t in vm.Collections.MoveTargets)
                {
                    var sub = new MenuItem { Header = t.Label };
                    sub.Click += (_, _) =>
                    {
                        vm.Collections.Selected = item;
                        vm.Collections.MoveCommand.Execute(t);
                    };
                    menu.Items.Add(sub);
                }
                menu.IsVisible = menu.Items.Count > 0;
            }
            RefreshTargets();
            return menu;
        }

        switch (node)
        {
            case Collection col:
                var sortMenu = new MenuItem { Header = "Sort requests" };
                sortMenu.Items.Add(Item("By name (A to Z)", () => { vm.Collections.Selected = col; vm.Collections.SortCommand.Execute(RequestSort.NameAscending); }));
                sortMenu.Items.Add(Item("By name (Z to A)", () => { vm.Collections.Selected = col; vm.Collections.SortCommand.Execute(RequestSort.NameDescending); }));
                sortMenu.Items.Add(Item("By method", () => { vm.Collections.Selected = col; vm.Collections.SortCommand.Execute(RequestSort.Method); }));

                return new ContextMenu
                {
                    Items =
                    {
                        Item("Run...", () => { vm.Collections.Selected = col; vm.Collections.RunCommand.Execute(null); }),
                        new Separator(),
                        Item("New folder...", () => { vm.Collections.Selected = col; vm.Collections.NewFolderCommand.Execute(null); }),
                        Item("Rename...", () => { vm.Collections.Selected = col; vm.Collections.RenameCommand.Execute(null); }),
                        Item("Duplicate", () => { vm.Collections.Selected = col; vm.Collections.DuplicateCommand.Execute(null); }),
                        sortMenu,
                        Item("Share...", () => { vm.Collections.Selected = col; vm.Collections.ShareCommand.Execute(null); }),
                        Item("Export...", () => { vm.Collections.Selected = col; pendingExportCollection = col; vm.Collections.ExportCommand.Execute(col); }),
                        new Separator(),
                        Item("Delete", () => { vm.Collections.Selected = col; vm.Collections.DeleteCommand.Execute(null); }),
                    },
                };

            case Folder folder:
                return new ContextMenu
                {
                    Items =
                    {
                        Item("Run...", () => { vm.Collections.Selected = folder; vm.Collections.RunCommand.Execute(null); }),
                        new Separator(),
                        Item("New folder...", () => { vm.Collections.Selected = folder; vm.Collections.NewFolderCommand.Execute(null); }),
                        Item("Rename...", () => { vm.Collections.Selected = folder; vm.Collections.RenameCommand.Execute(null); }),
                        Item("Duplicate", () => { vm.Collections.Selected = folder; vm.Collections.DuplicateCommand.Execute(null); }),
                        MoveToMenu(folder),
                        new Separator(),
                        Item("Delete", () => { vm.Collections.Selected = folder; vm.Collections.DeleteCommand.Execute(null); }),
                    },
                };

            case RequestDef req:
                return new ContextMenu
                {
                    Items =
                    {
                        Item("Rename...", () => { vm.Collections.Selected = req; vm.Collections.RenameCommand.Execute(null); }),
                        Item("Duplicate", () => { vm.Collections.Selected = req; vm.Collections.DuplicateCommand.Execute(null); }),
                        MoveToMenu(req),
                        new Separator(),
                        Item("Delete", () => { vm.Collections.Selected = req; vm.Collections.DeleteCommand.Execute(null); }),
                    },
                };

            case SavedResponse resp:
                return new ContextMenu
                {
                    Items =
                    {
                        Item("Rename...", () => { vm.Collections.Selected = resp; vm.Collections.RenameCommand.Execute(null); }),
                        new Separator(),
                        Item("Delete", () => { vm.Collections.Selected = resp; vm.Collections.DeleteCommand.Execute(null); }),
                    },
                };

            default:
                return new ContextMenu();
        }
    }
}
