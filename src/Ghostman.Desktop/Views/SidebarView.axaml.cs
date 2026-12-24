using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Sidebar view: environment picker &amp; Quick Look, sharing invitations/conflicts, collections tree, and history.
/// </summary>
public partial class SidebarView : UserControl
{
    MainViewModel? vm;

    public SidebarView()
    {
        InitializeComponent();
        AddEnvironmentSettingsToPicker();
    }

    /// <summary>Puts "Environment Settings" below the list in the picker's drop-down. It is not an item, so it can never be the active environment.</summary>
    void AddEnvironmentSettingsToPicker()
    {
        var footer = (StackPanel)Resources["EnvironmentPickerFooter"]!;
        var settings = footer.Children.OfType<Button>().Single();
        settings.Click += (_, _) => EnvironmentPicker.IsDropDownOpen = false;

        EnvironmentPicker.TemplateApplied += (_, e) =>
        {
            var border = e.NameScope.Get<Border>("PopupBorder");
            var list = border.Child!;
            border.Child = null;
            (footer.Parent as Panel)?.Children.Remove(footer);
            border.Child = new DockPanel { Children = { footer, list } };
        };

        // The arrow keys walk the environments; these carry them on to the footer and back.
        EnvironmentPicker.KeyDown += (_, e) =>
        {
            if (e.Handled || !EnvironmentPicker.IsDropDownOpen) return;
            if (e.Key == Key.Down && !settings.IsFocused)
                e.Handled = settings.Focus(NavigationMethod.Directional);
            else if (e.Key == Key.Up && settings.IsFocused)
                e.Handled = EnvironmentPicker.ContainerFromIndex(EnvironmentPicker.ItemCount - 1)?.Focus(NavigationMethod.Directional) == true;
        };
    }

    public void Wire(MainViewModel viewModel, Func<Window> ownerWindow)
    {
        vm = viewModel;
        WireEnvironments(viewModel);
        WireSharingLists(viewModel);
        WireCollections(viewModel, ownerWindow);
    }

    void WireEnvironments(MainViewModel viewModel)
    {
        var envs = viewModel.Environments;
        NoEnvironmentButton.Click += (_, _) => envs.Selected = null;
        QuickLookEditEnvironmentButton.Click += (_, _) => { QuickLookButton.Flyout!.Hide(); envs.EditCommand.Execute(envs.Selected); };
        QuickLookEditCollectionButton.Click += (_, _) =>
        {
            QuickLookButton.Flyout!.Hide();
            if (viewModel.Variables.Collection is { } c) viewModel.Variables.EditRequested?.Invoke($"{c.Name} variables", c.Variables);
        };
        QuickLookEditGlobalsButton.Click += (_, _) => { QuickLookButton.Flyout!.Hide(); envs.GlobalsCommand.Execute(null); };
        QuickLookPanel.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Name: "CopyVariableButton", DataContext: Variable v } button)
            {
                viewModel.SetClipboardText?.Invoke(v.Value ?? "");
                ToolTip.SetTip(button, "Copied!");
            }
        });
    }

    void WireSharingLists(MainViewModel viewModel)
    {
        var sharing = viewModel.Sharing;
        InvitationList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is not Button { DataContext: Invitation invite } button) return;
            if (button.Name == "AcceptInviteButton") sharing.Membership.AcceptCommand.Execute(invite);
            else if (button.Name == "DeclineInviteButton") sharing.Membership.DeclineCommand.Execute(invite);
        });
        ConflictList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is not Button { DataContext: ConflictItem conflict } button) return;
            if (button.Name == "KeepMineButton") sharing.ConflictResolution.KeepMineCommand.Execute(conflict);
            else if (button.Name == "TakeTheirsButton") sharing.ConflictResolution.TakeTheirsCommand.Execute(conflict);
        });
        RecoverableList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Name: "RestoreVersionButton", DataContext: RecoverableVersion version })
                sharing.ConflictResolution.RestoreVersion(version);
        });
    }

    void WireCollections(MainViewModel viewModel, Func<Window> ownerWindow)
    {
        UpdateEmptyStates();
        ExpandFilterMatches();

        viewModel.Collections.Items.CollectionChanged += (_, _) =>
        {
            UpdateEmptyStates();
            UpdateSidebarNewMenu();
        };
        viewModel.Collections.VisibleItems.CollectionChanged += (_, _) =>
        {
            UpdateEmptyStates();
            ExpandFilterMatches();
        };
        viewModel.History.Items.CollectionChanged += (_, _) => UpdateEmptyStates();
        viewModel.Collections.PropertyChanged += (_, e) =>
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
            viewModel.Collections.OnSelectionChanged(CollectionsTree.SelectedItem, openTab: !rightClickSelecting);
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
                            viewModel.Collections.OnSelectionChanged(item.DataContext, openTab: false);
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

        // The tree raises ContainerPrepared for collections only; each item raises it for its own children, so the
        // handler follows down. Without that, a folder or request had no menu of its own and a right-click opened
        // its collection's (QA-070), and a nested folder's expanded state was not kept.
        void Prepared(object? sender, ContainerPreparedEventArgs e)
        {
            if (e.Container is not TreeViewItem tvi || tvi.DataContext == null) return;
            tvi.ContextMenu ??= NodeContextMenu(tvi.DataContext);
            if (tvi.DataContext is Collection c)
                tvi.Bind(TreeViewItem.IsExpandedProperty, new Binding(nameof(Collection.IsExpanded)) { Source = c, Mode = BindingMode.TwoWay });
            else if (tvi.DataContext is Folder f)
                tvi.Bind(TreeViewItem.IsExpandedProperty, new Binding(nameof(Folder.IsExpanded)) { Source = f, Mode = BindingMode.TwoWay });
            tvi.ContainerPrepared -= Prepared;   // once per item, also when a container is prepared again
            tvi.ContainerPrepared += Prepared;
        }
        CollectionsTree.ContainerPrepared += Prepared;

        FilterBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                viewModel.Collections.ClearFilterCommand.Execute(null);
                e.Handled = true;
            }
        };

        var newMenu = (MenuFlyout)SidebarNewButton.Flyout!;
        newMenu.Opening += (_, _) => UpdateSidebarNewMenu();
        UpdateSidebarNewMenu();

        // View model delegates
        viewModel.Collections.AskCollectionName = () => TextPromptDialog.Ask(ownerWindow(), "New collection", "Name", "New collection");
        viewModel.Collections.AskFolderName = () => TextPromptDialog.Ask(ownerWindow(), "New folder", "Name", "New folder");
        viewModel.Collections.AskRename = current => TextPromptDialog.Ask(ownerWindow(), "Rename", "Name", current);
        // Deleting a collection takes typing its exact name (#47).
        viewModel.Collections.ConfirmDeleteCollection = c => TextPromptDialog.Ask(ownerWindow(), "Delete collection", "Type the collection name to confirm:",
            message: $"This will permanently delete the collection \"{c.Name}\" and all requests inside it. This cannot be undone.",
            dangerText: "Delete",
            validate: text => string.Equals(text, c.Name, StringComparison.Ordinal) ? null
                : string.IsNullOrWhiteSpace(text) ? "Collection name is required."
                : "The name does not match the collection name.");
        viewModel.Collections.ConfirmDeleteFolder = (folder, count) => MessageDialog.Show(ownerWindow(), $"Delete the folder \"{folder.Name}\" and the {count} item(s) inside it? This cannot be undone.", yesNo: true);
        viewModel.Collections.ConfirmDeleteRequest = request => MessageDialog.Show(ownerWindow(), $"Delete the request \"{request.Name}\"? This cannot be undone.", yesNo: true);

        viewModel.Collections.AskImportPath = async () =>
        {
            var storage = ownerWindow().StorageProvider;
            if (!storage.CanOpen) return null;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import a collection",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Postman collection (*.json)") { Patterns = ["*.json"] }, FilePickerFileTypes.All],
            });
            return files.FirstOrDefault()?.Path.LocalPath;
        };

        viewModel.Collections.AskExportPath = async suggested =>
        {
            var storage = ownerWindow().StorageProvider;
            if (!storage.CanSave) return null;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export collection",
                SuggestedFileName = suggested,
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("Postman collection (*.json)") { Patterns = ["*.json"] }, FilePickerFileTypes.All],
            });
            return file?.Path.LocalPath;
        };
    }

    void UpdateSidebarNewMenu()
    {
        if (vm == null) return;
        var flyout = SidebarNewButton.Flyout as MenuFlyout;
        var folderItem = flyout?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Name == "NewFolderMenuItem");
        if (folderItem == null) return;

        folderItem.Items.Clear();
        folderItem.IsEnabled = vm.Collections.Items.Count > 0;
        foreach (var c in vm.Collections.Items)
        {
            folderItem.Items.Add(new MenuItem
            {
                Icon = Icon.Named("CollectionIcon"),
                Header = c.Name,
                Command = vm.Collections.NewFolderInCommand,
                CommandParameter = c,
            });
        }
    }

    void UpdateEmptyStates()
    {
        if (vm == null) return;
        var count = vm.Collections.Items.Count;
        var filtering = vm.Collections.IsFiltering;
        var matches = vm.Collections.MatchCount;

        CollectionsEmptyState.IsVisible = count == 0;
        CollectionsFilterEmptyState.IsVisible = count > 0 && filtering && matches == 0;
        HistoryEmptyState.IsVisible = vm.History.Items.Count == 0;
    }

    void ExpandFilterMatches()
    {
        if (vm == null) return;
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
        if (vm == null) return new ContextMenu();

        MenuItem Item(string icon, string header, Action execute, string? gesture = null)
        {
            return new MenuItem
            {
                Icon = Icon.Named(icon),
                Header = header,
                Command = new CommunityToolkit.Mvvm.Input.RelayCommand(execute),
                InputGesture = gesture != null ? KeyGesture.Parse(gesture) : null,
            };
        }

        MenuItem MoveToMenu(object item)
        {
            var menu = new MenuItem { Icon = Icon.Named("FolderMoveIcon"), Header = "Move to" };
            menu.Items.Clear();
            vm.Collections.Selected = item;
            foreach (var t in vm.Collections.MoveTargets)
            {
                var sub = new MenuItem { Icon = Icon.Named(t.Folder == null ? "CollectionIcon" : "FolderIcon"), Header = t.Label };
                sub.Click += (_, _) =>
                {
                    vm.Collections.Selected = item;
                    vm.Collections.MoveCommand.Execute(t);
                };
                menu.Items.Add(sub);
            }
            menu.IsVisible = menu.Items.Count > 0;
            return menu;
        }

        switch (node)
        {
            case Collection col:
                var sortMenu = new MenuItem { Icon = Icon.Named("SortIcon"), Header = "Sort requests" };
                sortMenu.Items.Add(Item("SortAscendingIcon", "By name (A to Z)", () => { vm.Collections.Selected = col; vm.Collections.SortCommand.Execute(RequestSort.NameAscending); }));
                sortMenu.Items.Add(Item("SortDescendingIcon", "By name (Z to A)", () => { vm.Collections.Selected = col; vm.Collections.SortCommand.Execute(RequestSort.NameDescending); }));
                sortMenu.Items.Add(Item("TagIcon", "By method", () => { vm.Collections.Selected = col; vm.Collections.SortCommand.Execute(RequestSort.Method); }));

                return new ContextMenu
                {
                    Items =
                    {
                        Item("PlayIcon", "Run", () => { vm.Collections.Selected = col; vm.Collections.RunCommand.Execute(null); }),
                        Item("ServerIcon", "Mock collection", () => { vm.Collections.Selected = col; vm.Collections.OpenMockServerCommand.Execute(null); }),
                        Item("TestIcon", "Test generator & runner", () => { vm.Collections.Selected = col; vm.Collections.OpenAiTestRunnerCommand.Execute(null); }),
                        Item("DocumentIcon", "View documentation", () => { vm.Collections.Selected = col; vm.Collections.ViewDocumentationCommand.Execute(null); }),
                        Item("AiIcon", "Generate documentation", () => { vm.Collections.Selected = col; vm.Collections.GenerateDocumentationCommand.Execute(null); }),
                        new Separator(),
                        Item("FolderPlusIcon", "New folder", () => { vm.Collections.Selected = col; vm.Collections.NewFolderCommand.Execute(null); }),
                        Item("RenameIcon", "Rename", () => { vm.Collections.Selected = col; vm.Collections.RenameCommand.Execute(null); }),
                        Item("CopyIcon", "Duplicate", () => { vm.Collections.Selected = col; vm.Collections.DuplicateCommand.Execute(null); }),
                        sortMenu,
                        Item("ShareIcon", "Share", () => { vm.Collections.Selected = col; vm.Collections.ShareCommand.Execute(null); }),
                        Item("ExportIcon", "Export", () => { vm.Collections.Selected = col; vm.Collections.ExportCommand.Execute(col); }),
                        new Separator(),
                        Item("DeleteIcon", "Delete", () => { vm.Collections.Selected = col; vm.Collections.DeleteCommand.Execute(null); }),
                    },
                };

            case Folder folder:
                return new ContextMenu
                {
                    Items =
                    {
                        Item("PlayIcon", "Run", () => { vm.Collections.Selected = folder; vm.Collections.RunCommand.Execute(null); }),
                        Item("TestIcon", "Test generator & runner", () => { vm.Collections.Selected = folder; vm.Collections.OpenAiTestRunnerCommand.Execute(null); }),
                        Item("DocumentIcon", "View documentation", () => { vm.Collections.Selected = folder; vm.Collections.ViewDocumentationCommand.Execute(null); }),
                        Item("AiIcon", "Generate documentation", () => { vm.Collections.Selected = folder; vm.Collections.GenerateDocumentationCommand.Execute(null); }),
                        new Separator(),
                        Item("FolderPlusIcon", "New folder", () => { vm.Collections.Selected = folder; vm.Collections.NewFolderCommand.Execute(null); }),
                        Item("RenameIcon", "Rename", () => { vm.Collections.Selected = folder; vm.Collections.RenameCommand.Execute(null); }),
                        Item("CopyIcon", "Duplicate", () => { vm.Collections.Selected = folder; vm.Collections.DuplicateCommand.Execute(null); }),
                        MoveToMenu(folder),
                        new Separator(),
                        Item("DeleteIcon", "Delete", () => { vm.Collections.Selected = folder; vm.Collections.DeleteCommand.Execute(null); }),
                    },
                };

            case RequestDef req:
                return new ContextMenu
                {
                    Items =
                    {
                        Item("AiIcon", "Generate documentation", () => { vm.Collections.Selected = req; vm.Collections.GenerateDocumentationCommand.Execute(null); }),
                        Item("TestIcon", "Generate tests", () => { vm.Collections.Selected = req; vm.Collections.GenerateAiTestsCommand.Execute(null); }),
                        new Separator(),
                        Item("RenameIcon", "Rename", () => { vm.Collections.Selected = req; vm.Collections.RenameCommand.Execute(null); }),
                        Item("CopyIcon", "Duplicate", () => { vm.Collections.Selected = req; vm.Collections.DuplicateCommand.Execute(null); }),
                        MoveToMenu(req),
                        new Separator(),
                        Item("DeleteIcon", "Delete", () => { vm.Collections.Selected = req; vm.Collections.DeleteCommand.Execute(null); }),
                    },
                };

            case SavedResponse resp:
                return new ContextMenu
                {
                    Items =
                    {
                        Item("RenameIcon", "Rename", () => { vm.Collections.Selected = resp; vm.Collections.RenameCommand.Execute(null); }),
                        new Separator(),
                        Item("DeleteIcon", "Delete", () => { vm.Collections.Selected = resp; vm.Collections.DeleteCommand.Execute(null); }),
                    },
                };

            default:
                return new ContextMenu();
        }
    }
}
