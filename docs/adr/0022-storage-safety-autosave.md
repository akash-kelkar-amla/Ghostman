# ADR 0022: Safe saving and autosave

Status: accepted

## Context
`data.json` was written only when the window closed, straight over the old file (QA #32, #33, #34):
- a crash or kill lost everything done since start-up;
- a file that failed to parse loaded as empty data and was then overwritten on close, destroying data that could still be recovered;
- a read-only file made the app crash on exit;
- a crash in the middle of a write could leave a truncated file.

## Decision
- **Atomic save (Core).** `JsonAppDataStore.Save` writes `data.json.tmp`, flushes it to disk and moves it over `data.json` (`File.Move(..., overwrite: true)`), the same pattern as the sharing server's store. A failed write leaves the old file untouched and removes the temp file.
- **Unreadable file is kept (Core).** When `data.json` exists but cannot be read or parsed, `Load` moves it to `data.json.<yyyyMMdd-HHmmss>.corrupt` and starts with empty data; `IAppDataStore.Warning` says what happened and where the copy is. If the file cannot be moved aside, the store refuses every save, so the file is never overwritten. A missing file is still a silent fresh start.
- **Autosave (App).** The window runs a 3-second `DispatcherTimer` that calls `MainViewModel.AutoSave()`, which captures UI state and saves. The store skips the write when the JSON is identical to the last successful write, so an idle app does no disk I/O. One timer covers every kind of change (collections, environments, history, tab edits) without wiring change events through every view model. At most ~3 seconds of work is at risk.
- **Save failures never crash (App).** `MainViewModel.Persist()` returns an error message instead of throwing for I/O and access errors. Autosave shows it once per run of failures (not every tick) and keeps retrying; the in-memory data is untouched. On close a failed save asks "Close anyway?"; No keeps the window open so the user can fix the file and close again.
- The start-up warning from `Load` is shown in a message box when the window opens.

## Options considered
- Debounced save on change events: needs a "changed" signal from every view model and model (tab edits, folders, sync), easy to miss one. Rejected for the timer + unchanged-content check.
- `File.Replace` with a `.bak`: keeps one backup of every save, but fails when the target does not exist yet and doubles writes. Rejected; the corrupt-file backup covers the recovery case.
- Copy (not move) the corrupt file: the original would then be overwritten by the next save anyway. Moving is the same protection with one file fewer.

## Trade-offs
- The app serialises the whole data every 3 seconds (a few ms even for large files); writes happen only when something changed.
- Unsaved tab edits reach disk within seconds (they already did on exit, ADR 0011).
- Two instances on one file (#35) still overwrite each other, now more often; that gets its own ADR.
