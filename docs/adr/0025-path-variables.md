# ADR 0025: Path variables (`/:name`) and the variable hover card

Status: accepted

## Context
Postman treats a `/:name` segment in the URL as a path variable and lists it under Params with a value to fill in.
Ghostman sent `:name` literally. Hovering a `{{variable}}` only explained undefined ones; a defined one gave no hint of
its value or which scope supplied it.

## Decision
- **Model.** `RequestDef.PathVariables` (a list of `KeyValue`). Stored as `PathVariables` only when non-empty, so a
  request without path variables serializes, and hashes, exactly as before: shared collections do not look edited.
- **Core.** `Http.PathVariables` finds the `:name` segments (a colon right after `/`, so `host:8080` is not one; the query
  string is ignored), syncs the list with the URL in URL order keeping typed values, and fills them on send.
  `RequestBuilder` resolves `{{variables}}` in the URL, then replaces each `:name` with its resolved, percent-escaped
  value. A name with no value stays as typed (like Postman). The Code dialog goes through `RequestBuilder`, so it matches.
- **Editor.** Setting the URL, loading a request and pasting curl sync the list. A tab snapshots after loading, so an
  older request that gains rows is not marked as edited.
- **Postman.** Import reads `url.variable`; export writes it.
- **UI.** The Params tab shows "Query Params" (the existing grid) and, when the URL has path variables, "Path Params":
  key read-only, value editable with `{{variable}}` support. Hovering a `{{variable}}` shows its value (secrets masked)
  with the scope it comes from (`Environment "X"`, `Collection "Y"` or `Globals`) beneath it.

## Options considered
- Store path variables in `Params` with a kind flag: changes every request's stored params and hash. Rejected.
- Always serialize the list: every stored request's hash changes and shared ones re-upload. Rejected.
