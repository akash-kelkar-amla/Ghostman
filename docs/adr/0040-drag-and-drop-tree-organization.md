# ADR 0040: Native Drag-and-Drop Tree Organization in Sidebar

Status: accepted

## Context
Reorganizing requests and folders within Ghostman's sidebar collections tree previously required opening the context menu and selecting `Move to...`. While functional, this workflow was slower than direct manipulation when organizing large collections or restructuring subfolders.

As noted in ADR 0021 (Folders in Collections):
> *"Folder operations (Core, UI-free, public on the view model so a drop handler can call them later)... No drag and drop yet: it will only need to call the move operations above."*

Ghostman's Core domain already provided the necessary move and validation foundations:
- `Collection.MoveRequest(RequestDef request, Folder? targetFolder)`: Relocates requests within a collection.
- `Collection.CanMoveFolder(Folder folder, Folder? newParent)`: Validates that a folder cannot be dropped into itself or any descendant.
- `Collection.MoveFolder(Folder folder, Folder? newParent)`: Reparents folders within their parent collection.
- `CollectionsViewModel.MoveTo(MoveTarget target)`: Performs cross-collection transfers and breadcrumb updates.

The goal of this decision is to connect these operations to native WPF drag-and-drop interaction without introducing external NuGet packages or compromising tree stability.

## Decision

1. **Presentation Validation & Execution (`CollectionsViewModel.cs`)**:
   - Added `CanDrop(object? source, object? target)` and `TryDrop(object? source, object? target)` directly to `CollectionsViewModel`.
   - **Permission Matrix**:
     - `RequestDef` onto `Folder` (Same collection): Calls `MoveRequest(r, folder)`, expands folder.
     - `RequestDef` onto `Collection` (Same collection): Calls `MoveRequest(r, null)` to move to collection root.
     - `RequestDef` onto `Collection` or `Folder` (Other collection): Removes from source collection, resets ID (`r.ResetIdentity()`), sets target `FolderId`, and adds to target collection.
     - `RequestDef` onto another `RequestDef`: Moves into target request's parent container placed adjacent to it.
     - `Folder` onto `Folder` (Same collection): Allowed only if `CanMoveFolder(f, targetFolder)` is true.
     - `Folder` onto `Collection` (Same collection): Reparents to root (`ParentId = null`).
     - `Folder` across collections: Disallowed (`DragDropEffects.None`, ADR 0021).
     - `Folder` onto itself or descendant: Disallowed (`DragDropEffects.None`).
     - `Collection` or `SavedResponse` as drag source: Disallowed (`DragDropEffects.None`).

2. **WPF Attached Behavior (`TreeDragDrop.cs`)**:
   - Implemented `TreeDragDrop.IsEnabled` attached dependency property on `TreeView`.
   - **Drag Initiation Threshold**: Captures `PreviewMouseLeftButtonDown` and waits until movement exceeds `SystemParameters.MinimumHorizontalDragDistance` or `SystemParameters.MinimumVerticalDragDistance` before initiating `DragDrop.DoDragDrop`. Ignores clicks on toggle expander chevrons or scrollbars so standard navigation and double-clicking remain instantaneous.
   - **DragOver Feedback**: Queries `vm.CanDrop(source, target)` in real time and sets `e.Effects = DragDropEffects.Move` or `DragDropEffects.None`.
   - **Visual Drop Adorner**: Applies a subtle accent highlight (`AccentBrush` with rounded border) over the target item's header row via WPF `AdornerLayer`.
   - **Hover Auto-Expansion (600ms)**: When hovering over a collapsed folder during drag, starts a 600ms `DispatcherTimer`. If the cursor remains on that folder when the timer ticks, expands the folder so nested drops are possible.
   - **Auto-Scrolling (24px)**: When dragging within 24px of the top or bottom edge of the tree viewport, automatically scrolls the tree's inner `ScrollViewer`.
   - **Clean Cancellation**: Pressing `Escape` during drag aborts cleanly via `QueryContinueDrag` (`e.Action = DragAction.Cancel`), resetting all visual highlights and timers.

3. **Active Tab Synchronization & QA-042 Prevention**:
   - When a stored request is moved, its `FolderId` raises property change notifications.
   - `RequestTabViewModel` listens to origin property changes and keeps `Editor.Request.FolderId` in lockstep.
   - `MainViewModel.FollowSelectedTab()` ensures that when `Collections.TreeChanged` fires, open tabs update their `FolderId`, breadcrumbs, and variable scopes immediately.

## Consequences & Trade-offs
- **Zero Third-Party Dependencies**: Pure native WPF `DragDrop`, `DataObject`, `AdornerLayer`, and presentation MVVM logic.
- **Tree Stability**: Preserves `FolderTree.cs` minimal diff synchronization without manual manipulation of `TreeView.Items`.
- **Accidental Drag Protection**: Drag threshold ensures single clicks and double clicks (opening requests and expanders) are never delayed or misclassified.
