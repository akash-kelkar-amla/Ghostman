# ADR 0008: Structured request bodies (x-www-form-urlencoded, multipart form-data, file upload)

Status: accepted

## Context
Only a raw text body could be sent. Forms and file uploads need `application/x-www-form-urlencoded` and `multipart/form-data`, and Postman collections that use them were imported without a body.

## Decision
- **Model:** `RequestDef.BodyType` (`Raw`, `UrlEncoded`, `FormData`) plus two separate lists, `UrlEncodedFields` (`KeyValue`) and `FormDataFields` (`FormField` = `KeyValue` + `IsFile`; a file field keeps its path in `Value`). Separate lists mean switching type never loses what was typed for another type. The raw `Body` string is untouched.
- **Backward compatible:** `Raw` is the first enum value, so data saved before this feature (only a `Body` string, no `BodyType`) loads as `Raw` with its body. The enum is stored as a readable string.
- **Sending:** `RequestBuilder` picks the content from `BodyType`; fields can use `{{variables}}` in keys, values and file paths; disabled and unnamed rows are skipped; GET/HEAD send no body; an empty structured body sends nothing. Content-Type for the structured types is set by the .NET content classes (the multipart boundary must be theirs), so a user "Content-Type" header only applies to raw bodies.
- **Files stream from disk** (`StreamContent` over `File.OpenRead`), with a content type from the extension (`MimeTypes`, unknown = `application/octet-stream`). Ownership: the multipart content owns the streams, the executor now disposes the request message (`using var message = ...`), and the builder disposes the partially built form when a later file fails to open - so no file stays locked after a send or a failed send.
- **Errors:** a missing or unreadable upload file is an `IOException`/`UnauthorizedAccessException`, which the executor already reports as an error result ("Could not find file ..."), without sending anything.
- **UI:** the Body tab gets a type picker; the panel for the chosen type shows a text box (raw) or a grid (on / key / value; form-data adds a File checkbox and a Browse... button per row). The file picker reaches the view model as a delegate (`MainViewModel.AskFilePath`, forwarded to every tab's editor), like the other dialogs.
- **Postman:** `urlencoded` and `formdata` bodies import and export (`type: text|file`, files by `src`, `disabled` kept; several `src` paths keep the first). Only binary-file and GraphQL bodies are still skipped and reported.

## Options considered
- One shared field list for both types: rejected, a file flag means nothing for urlencoded and switching would mangle entries.
- Reading files into memory (`ByteArrayContent`): rejected, large uploads would be held in RAM and the file would be snapshotted at build time.
- A `None` body type: not needed, `Raw` with an empty body sends nothing.

## Trade-offs
- File paths are stored as typed or picked (absolute); a collection exported to another machine keeps paths that may not exist there. Variables in paths (`{{dir}}/a.png`) are the workaround.
- Multiple files per field: see ADR 0015 (one row per file, same key).
- Raw body language: see ADR 0015 (explicit picker; Auto keeps the old guess).
