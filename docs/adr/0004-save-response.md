# ADR 0004: Save responses

Status: accepted

## Context
The response under the request is lost on close. Users want to keep responses with the request - several per request, renameable - and also write one to a file.

## Decision
- **Stored with the request.** `RequestDef.SavedResponses` is a list of `SavedResponse` (name, status, headers, body, size, time, `SavedAt`) kept in `data.json` next to the request. A tab shows the list of its stored request (`Origin`); opening a request shows the latest one, labelled "Saved ..." with its name and date, until a live send replaces it.
- **Saved responses belong to the stored request, not to the editable copy.** `RequestDef.Clone()` copies only the editable parts, so history entries, "Save as" copies and tab working copies never carry them; `Overwrite` hands the stored list to the replacing copy so saving edits never loses them.
- **Save response** adds the live response to the stored request. A request that is not stored yet goes through the Save dialog first; cancelling saves nothing. Only a live response can be saved (a viewed saved one is already stored), and error results cannot be saved.
- **Rename** edits `SavedResponse.Name` in place; it is the one model with change notification so the picker updates. **Delete** removes the selected response and falls back to the previous one.
- **Export to a file** writes the shown response body (pretty JSON when it is JSON) to a path picked by the user; the view supplies it through `MainViewModel.AskExportPath`, and rename text through `AskRename` (same delegate pattern as ADR 0003).
- Conversion `ResponseResult` <-> `SavedResponse` lives on the `Http` side so `Models` stays a leaf; file writing and suggested names live in `Core/Http/ResponseFile`.

## Options considered
- Keep one saved response per request (first version of this feature): replaced, the user needs several.
- Attach the response to the editable copy and sync on save: rejected, two copies of the list to keep consistent; owning it on the stored request has one source of truth.
- A separate store for responses: rejected, one file keeps request and responses consistent.

## Trade-offs
- Large response bodies make `data.json` large; no size cap yet.
- Responses attach only to stored requests; the dialog-first rule trades one extra step for that simplicity.
