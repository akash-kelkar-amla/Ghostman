# ADR 0004: Save the response

Status: accepted

## Context
The response under the request is lost on close. Users want to keep it with the request and also write it to a file.

## Decision
- **Stored with the request.** `RequestDef.SavedResponse` (a plain `SavedResponse` model: status, headers, body, size, time, `SavedAt`) lives in `data.json` next to the request. Reopening a saved request shows it under the request, labelled "Saved response" with its timestamp, until a live send replaces it.
- **Save response** attaches the last successful response to the tab's request. If that request is already stored, only the stored entry's `SavedResponse` is updated (other unsaved edits are not saved behind the user's back); if it is not stored yet, the normal Save dialog runs first, and cancelling it discards the attachment.
- **History never carries a saved response** (stripped when a sent request is added), so reopening from history does not show an unrelated old response.
- **Export to a file** writes the response body (pretty JSON when it is JSON) to a path the user picks; the view supplies the path through `MainViewModel.AskExportPath`, same pattern as the save dialog (ADR 0003).
- Conversion `ResponseResult` <-> `SavedResponse` lives on the `Http` side so `Models` stays a leaf; file writing and suggested names live in `Core/Http/ResponseFile`.
- Error results (no HTTP response) cannot be saved or exported; the buttons are disabled.

## Options considered
- Store saved responses in a separate file/collection: rejected, one file keeps request and response consistent and the existing store already round-trips it.
- Several saved responses per request (Postman "examples"): deferred, one is enough until asked.

## Trade-offs
- Large response bodies make `data.json` large; no size cap yet.
- No UI to clear a saved response yet; saving again replaces it.
