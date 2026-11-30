# ADR 0005: Postman collection import / export

Status: accepted

## Context
Users have existing Postman collections and want to move them in and out of Ghostman without retyping.

## Decision
- **Format:** Postman Collection v2.1 JSON on export; v2.0 and v2.1 accepted on import (the shapes we read are the same).
- **Where it lives:** `Ghostman.Core/Postman` - `PostmanImporter`, `PostmanExporter`, `PostmanImportResult` (collection + warnings), `PostmanFormatException`. Pure string-in/string-out, no UI, no file access, so it is fully unit-testable and reusable by any front end. File reading/writing and notices are in `CollectionsViewModel`; the view supplies file paths through `AskImportPath` / `AskExportPath` (same delegate pattern as ADR 0003/0004).
- **Mapping:** name, method, URL + query params (disabled flags kept), headers (disabled kept), raw body, bearer/basic/apikey/oauth1/oauth2/digest/awsv4/ntlm/hawk auth, and saved responses <-> Postman "examples" (`response[]`). `{{var}}` syntax is identical.
- **Folders** are flattened into "Folder / Request" names because Ghostman collections are flat.
- **Inherited auth:** collection- and folder-level auth is applied to requests that have none of their own, matching how Postman resolves it.
- **Unsupported features are skipped, never guessed, and always reported** in the sidebar notice: form-data / urlencoded / file / graphql bodies, other auth types (edgegrid ...), scripts, collection variables. A file that is not a collection is rejected with a message and changes nothing.
- **Import never merges:** it adds a new collection and renames it "Name (2)", "(3)" ... on a clash.
- **Export** writes the selected collection (or the parent of the selected request); with no selection it says so.

## Options considered
- Preserve folders: needs a nested collection model; deferred until collections need folders natively.
- Import collection variables into an environment: natural next step, but it changes environments; reported as a warning for now.
- A Postman SDK/NuGet package: rejected, `System.Text.Json` covers the subset we map.

## Trade-offs
- Round trip is lossless only for what Ghostman models: response time/size/saved-at and folder structure are not preserved.
- Exports omit Postman-only metadata (`_postman_id`, scripts, variables).
