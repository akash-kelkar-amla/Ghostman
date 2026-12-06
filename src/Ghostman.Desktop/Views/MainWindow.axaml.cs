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
            try
            {
                RememberNormalBounds();
                if (vm.StartupWarning is { } warning) await MessageDialog.Show(this, warning);
                _ = vm.Updates.CheckOnStartupAsync();
            }
            catch (Exception) { }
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

    // ---- Save and Save As (ADR 0059 amendment 1, ADR 0060) ----

    void WireSave()
    {
        vm.AskSaveTarget = dialog => SaveRequestDialog.Show(this, dialog);
    }

    // ---- Response Viewer (ADR 0061) ----

    void WireResponse()
    {
        vm.SetClipboardText = text =>
        {
            if (Clipboard is { } clipboard)
                Dispatcher.UIThread.Post(() => _ = clipboard.SetTextAsync(text));
        };

        vm.AskRename = current => TextPromptDialog.Ask(this, "Rename response", "Name", current);

        vm.AskExportPath = async suggested =>
        {
            if (!StorageProvider.CanSave) return null;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export response body",
                SuggestedFileName = suggested,
            });
            return file?.Path.LocalPath;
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
        try
        {
            if (await MessageDialog.Show(this, error + "\n\nClose anyway? Changes since the last successful save will be lost.", yesNo: true))
            {
                closeConfirmed = true;
                Close();
            }
            else autoSave.Start();
        }
        catch (Exception)
        {
            autoSave.Start();
        }
    }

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
