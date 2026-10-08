# ADR 0011: Remember UI state, confirm closing unsaved tabs

Status: accepted

## Context
Open tabs, the collection filter, the response view mode and the window position were lost on every restart, and closing a tab with edits discarded them silently (ADR 0002 trade-off).

## Decision
- `AppData.Ui` (`UiState` in Core, same `data.json`) stores the tabs (working copy, plus the stored request as collection index + request index), the selected tab, the filter, each tab's view mode and the window rectangle. Saved on exit with the rest of the data; an older file without `Ui` loads as empty state.
- Stored requests are referenced by position, not name: names are not unique, and positions are captured and restored from the same data in one go.
- `MainViewModel` captures and restores it (`TabsViewModel.Restore`); the window applies/records its own placement, ignoring a rectangle that no longer overlaps a screen.
- A tab is dirty when its editor JSON differs from a baseline taken when it was loaded or last saved (`RequestTabViewModel.IsDirty`). A restored tab uses its stored request as baseline, so unsaved edits stay flagged. `TabsViewModel.ConfirmClose` (set by the view, like other dialogs) can veto a close.

## Options considered
- Separate `ui.json`: rejected, a second file to keep consistent with the data it points into.
- Prompt on app exit instead of restoring: rejected, restoring loses nothing.

## Trade-offs
- Unsaved edits are stored in `data.json` in clear text, like everything else there.
- Deleting or reordering a collection between save and load cannot happen (state is written at exit), so positions stay valid.
