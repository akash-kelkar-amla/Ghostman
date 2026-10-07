# ADR 0006: Rename, duplicate and move collections and requests

Status: accepted

## Context
Collections and requests could only be added and deleted. Users need to rename them, copy them, and move a request to another collection.

## Decision
- **Context menu on the collection tree** (Rename..., Duplicate, Move to >, Delete). Right-click selects the item under the mouse first (selecting a request also opens it, as a click does today), so every command acts on `CollectionsViewModel.Selected`. "Move to" only shows for a request and lists every collection except the one it is in.
- **Reaching the view model from a context menu:** a menu is outside the visual tree, so each `TreeViewItem` carries the collections view model in its `Tag` and the menu binds through `PlacementTarget.Tag`. No code-behind besides the right-click selection.
- **Rename:** `Collection.Name` and `RequestDef.Name` raise `PropertyChanged` so the tree updates (same approach as `SavedResponse.Name`); the new name comes from the reusable `TextPromptDialog` via the `AskRename` delegate. Blank, unchanged or cancelled answers do nothing.
- **Open tabs follow a rename:** `RequestRenamed` lets `MainViewModel` rename tabs whose request was renamed, but only when the tab's name still equals the old one; otherwise the tab's next Save would put the old name back, while a name the user typed in the tab is left alone.
- **Duplicate** is a deep copy (`Collection.Duplicate()`, `RequestDef.Duplicate()`) including saved responses, named "X (copy)" with the usual "(2)" suffix on a clash, and placed right after the original.
- **Move** transfers the same request object, so tabs that have it open stay linked to it and Save keeps overwriting in the new collection.

## Options considered
- Buttons next to Delete instead of a menu: simpler to wire but crowds the sidebar and hides which item they act on.
- Drag and drop to move: deferred; the menu covers the need and is keyboard accessible.
- Right-click without selecting (separate context target): rejected, it needs extra state that can go stale when a menu is dismissed.

## Trade-offs
- Right-clicking a request opens it in a tab, same as selecting it.
- `Collection` and `RequestDef` are no longer plain POCOs; they notify on `Name` only.
