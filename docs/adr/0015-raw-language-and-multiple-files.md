# ADR 0015: Raw body language and several files per form-data field

Status: accepted

## Context
ADR 0008 left two gaps: the raw body's Content-Type was guessed from its first character (JSON or text only), and a Postman form-data field with several files was cut down to the first.

## Decision
- **Raw language:** `RequestDef.RawLanguage` (`Auto, Text, Json, Xml, Html, JavaScript`, stored by name) sets the Content-Type (`text/plain`, `application/json`, `application/xml`, `text/html`, `application/javascript`). A Content-Type header the user added still wins. A picker next to the body-type picker shows for raw bodies only.
- **`Auto` is the default and first value**, so requests saved before the picker (no `RawLanguage`) keep today's behaviour: JSON when the body starts with `{` or `[`, text otherwise. Picking a language is explicit; `Auto` stays as the compatibility choice rather than being removed.
- **Several files per field = several rows with the same key.** The builder already sends each row as its own part, which is how a multi-file field goes on the wire, so no model change. **Browse...** now allows selecting several files: the first goes in the row, each other file gets a new row below with the same key (and the row's on/off state). The view model delegate became `AskFilePaths`.
- **Postman:** `options.raw.language` is read and written (`Auto` exports the guessed `json`/`text`); a `src` list on one form-data field imports as one row per file. Export stays one entry per row, which Postman reads back as separate fields with the same key.

## Options considered
- Making `Text` the default for new requests: rejected for now, it would silently change what existing JSON requests send; `Auto` keeps them working. Can be revisited with a one-off migration.
- A list-of-paths field on `FormField`: rejected, editing a list inside a grid cell is awkward and rows already express it.

## Trade-offs
- A multi-file field is several visible rows; deleting or toggling them is per row.
- Languages without a MIME in the list (GraphQL, YAML, ...) are not offered; a Content-Type header covers them.
