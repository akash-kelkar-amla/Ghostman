# ADR 0002: Request tabs

Status: accepted

## Context
`MainViewModel` owned one editor and one response, and `CollectionsViewModel` remembered which saved request was open. Several requests must be open at once, each with its own edit state, response, in-flight send and link to its saved request.

## Decision
- New `RequestTabViewModel` bundles `Editor`, `Response`, `Origin` (the saved request it came from, if any), `SendCommand` and `CloseCommand`. Per-tab commands let a slow request in one tab not block sending in another.
- New `TabsViewModel` owns the open tabs, the selection, and the rules: opening a saved request that is already open selects its tab; closing the last tab leaves a blank one.
- `Origin` moves out of `CollectionsViewModel` into the tab; `CollectionsViewModel.Save(copy, origin)` now just stores and returns the saved request.
- `MainViewModel` forwards `Editor`/`Response` to the selected tab so the existing XAML bindings keep working; the view has one shared editor panel below a tab strip.

## Options considered
- One editor panel per tab (TabControl content template): rejected, recreates the visual tree per tab and duplicates XAML state handling.
- Persist open tabs across restarts: deferred; not needed for the feature to be useful.

## Trade-offs
- A tab's unsaved edits live only in memory and are lost on close or exit, with no prompt (same as before for the single editor).
