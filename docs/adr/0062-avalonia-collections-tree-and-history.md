# ADR 0062: Avalonia collections tree and history implementation

Status: accepted (2026-11-24; plan Phase 5, step 5.3; RQ-5.3.3.1 through RQ-5.3.3.8)

## Context
Step 5.3 of the Avalonia port requires feature parity for the sidebar Collections tree and History (charter areas 6 and 7):
- **RQ-5.3.3.1**: Collections tree rendering collections, nested folders (including empty folders), requests with HTTP method colour (`MethodBrush`), and saved responses as children ("e.g." badge).
- **RQ-5.3.3.2**: Context menus on tree items: new request/folder, rename, duplicate (deep copy with saved responses), move to destination, delete with confirmation (#47), export to Postman format, and settings.
- **RQ-5.3.3.3**: Drag and drop of requests and folders within and between collections and folders, preserving reordering.
- **RQ-5.3.3.4**: Filter bar (case-insensitive substring match, expands matching collections/folders, match count summary, Esc to clear) and sort requests (by name A–Z / Z–A, or by HTTP method).
- **RQ-5.3.3.5**: "+ New" drop-down menu (Request, Folder in collection, Collection, Environment) and Postman v2.0/v2.1 import/export with file pickers.
- **RQ-5.3.3.6**: History tab: chronological requests (newest first, capped at 100 items), method badge and URL, clicking opens in a new tab.
- **RQ-5.3.3.7**: Collection and folder settings dialog (`ParentSettingsDialog`) for variables, authorization, and scripts (ADR 0036).
- **RQ-5.3.3.8**: "Changed by" sync indicator slot in the tree node templates for when sharing lands in step 3.8.

## Options Considered

### 1. Tree Templates: Heterogeneous `TreeDataTemplate`s vs Unified Tree Wrapper ViewModel
- **Unified Tree Wrapper ViewModel**: Wrapping `Collection`, `Folder`, `RequestDef`, and `SavedResponse` into a single `TreeNodeViewModel` hierarchy. While this creates a uniform type, it duplicates state already maintained in `Ghostman.Core` (`Children`, `Folders`, `Requests`, `SavedResponses`) and requires two-way synchronization.
- **Heterogeneous `TreeDataTemplate`s (chosen)**: Avalonia `TreeView.DataTemplates` natively matches templates by `DataType`:
  - `TreeDataTemplate DataType="core:Collection" ItemsSource="{Binding Children}"`
  - `TreeDataTemplate DataType="core:Folder" ItemsSource="{Binding Children}"`
  - `TreeDataTemplate DataType="core:RequestDef" ItemsSource="{Binding SavedResponses}"`
  - `DataTemplate DataType="core:SavedResponse"`
  This mirrors the WPF implementation directly with zero overhead and full fidelity to `CollectionsViewModel.VisibleItems`.

### 2. Context Menus: XAML vs Code-Behind Construction
- **XAML ContextMenu**: In Avalonia, context menus are hosted in their own visual tree. References like `$parent[Window]` or `PlacementTarget` do not reliably resolve across platforms and do not execute in headless tests (handover Lesson 10).
- **Code-Behind Construction (chosen)**: Constructing context menus in code when containers are prepared (`ContainerPrepared`) or on pointer right-click binds commands directly to `vm.Collections`. Before executing commands, the item is selected, ensuring headless tests can invoke menu items directly.

### 3. Drag and Drop: Third-Party Package vs Native Avalonia DragDrop
- **Third-Party Package**: Adding libraries like `GongSolutions.Wpf.DragDrop` or Avalonia drag-and-drop extensions would violate RQ-G2 (zero new packages).
- **Native Avalonia DragDrop (chosen)**: Avalonia's built-in `DragDrop` attached properties and events (`DoDragDrop`, `DragOver`, `Drop`) encapsulate payload transfer via `DataObject`. The business logic for checking validity and executing the move is already encapsulated in `CollectionsViewModel.CanDrop` and `CollectionsViewModel.TryDrop`.

### 4. Delete Confirmations (#47)
- Deleting a collection is destructive and permanent. As in WPF, `DeleteCollectionDialog` prompts the user to type the exact collection name before enabling the Delete button.
- Deleting a non-empty folder prompts a warning confirmation via `MessageDialog`.
- In Avalonia, dialogs are asynchronous. Following ADR 0059 amendment 1, synchronous view model delegates return null/false initially, display the modal dialog asynchronously, and re-execute the action upon confirmation.

### 5. Parent Settings Dialog (ADR 0036)
- Implemented as a modal `Window` (`ParentSettingsDialog`) hosting:
  - Authorization: `AuthEditor` control bound to `ParentSettingsViewModel.Auth`.
  - Scripts: `CodeEditor` (AvaloniaEdit) for Pre-request and Post-response scripts.
  - Variables (collection only): `VariablesGrid` editing `ParentSettingsViewModel.Variables`.
- On dialog close, `settings.Apply()` commits changes back to the collection or folder, triggers sync (`Sharing.SyncSoon()`), and refreshes parent auth summaries on all open tabs.

## Decision
1. Replace the `CollectionsRegion` placeholder in `MainWindow.axaml` with a `TabControl` containing "Collections" and "History" tabs.
2. In the Collections tab, provide `FilterBox`, `ClearFilterButton`, `FilterSummary`, `CollectionsTree`, `ImportButton`, `CollectionsNotice`, and empty state overlays (`CollectionsEmptyState`, `CollectionsFilterEmptyState`).
3. In the History tab, provide `ListBox Name="HistoryList"` and empty state overlay (`HistoryEmptyState`).
4. Place `SidebarNewButton` with a menu for New Request, Folder in..., Collection, and Environment.
5. Create `DeleteCollectionDialog` for collection deletion confirmation (#47). (Since 2026-12-24 `TextPromptDialog` asks, with the same exact-name check.)
6. Create `ParentSettingsDialog` and `VariablesGrid` for collection/folder settings (ADR 0036).
7. Implement `TreeDragDrop` using Avalonia's native drag-and-drop APIs delegating to `CollectionsViewModel.CanDrop` and `TryDrop`.
8. Wire all view model delegates in `MainWindow.axaml.cs` supporting both async UI flow and headless test execution.

## Consequences
- Zero new NuGet packages added (`Ghostman.Desktop` remains lightweight and self-contained).
- All charter areas 6 and 7 requirements satisfied.
- Tree items, context menus, drag-and-drop, filtering, and history are fully testable in headless tests.
