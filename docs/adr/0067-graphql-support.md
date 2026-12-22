# ADR 0067: GraphQL Request Body Support

Status: accepted (2026-11-27); extended by ADR 0094 (2026-12-22): schema, validation, subscriptions, uploads and an editor of its own. A request with method GET sends the query in the URL instead of a body.

## Context

Ghostman currently supports three request body modes (`BodyType`: `Raw`, `UrlEncoded`, `FormData`). GraphQL APIs are sent over HTTP (`POST` with a JSON payload `{"query": "...", "variables": {...}}` and `Content-Type: application/json`), and Postman v2.0/v2.1 collections represent them with `body.mode = "graphql"` (`{ "query": "...", "variables": "..." }`).

Previously, users had to hand-craft escaped JSON strings in `Raw` mode, and `PostmanImporter` skipped `graphql` bodies with a warning.

## Decision

### 1. Model (`Ghostman.Core.Models`)
- Add `GraphQL` to `BodyType` (`Raw`, `UrlEncoded`, `FormData`, `GraphQL`).
- Add `GraphQLQuery` and `GraphQLVariables` to `RequestDef` (kept separate from `Body`, `UrlEncodedFields`, and `FormDataFields` so switching body types loses nothing).
- Store `GraphQLQuery` and `GraphQLVariables` as null-when-empty (`[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]`) so existing requests without GraphQL serialize and hash identically (preserving shared collection sync hashes).
- Include both fields in `RequestDef.Clone()` and `RequestDef.CopyFrom()`.

### 2. HTTP Execution & Code Generation (`Ghostman.Core.Http`)
- In `RequestBuilder.ApplyBody`, when `BodyType == BodyType.GraphQL`:
  - Resolve `{{variable}}` placeholders in both `GraphQLQuery` and `GraphQLVariables`.
  - If both are empty, send no body (`null`).
  - Serialize a JSON object `{ "query": "<resolved query>" }`, adding `"variables": <parsed JSON>` when `GraphQLVariables` is non-empty valid JSON (or omitting `"variables"` when empty/whitespace; if variables text is non-empty but invalid JSON, throw `InvalidOperationException` with a clear message before sending).
  - Set `Content-Type: application/json` unless the user explicitly specified a `Content-Type` header.
- `CodeGenerator` delegates to `RequestBuilder.Build`, so cURL, PowerShell, C# HttpClient, and JavaScript fetch automatically emit the GraphQL JSON payload.

### 3. Postman Import & Export (`Ghostman.Core.Postman`)
- `PostmanImporter` handles `mode: "graphql"` by setting `BodyType = BodyType.GraphQL` and reading `graphql.query` and `graphql.variables`. Only `file`/`binary` bodies remain skipped.
- `PostmanExporter` writes `mode: "graphql"` with `graphql: { "query": ..., "variables": ... }`.

### 4. Presentation & UI (`Ghostman.Presentation`, `Ghostman.App`, `Ghostman.Desktop`)
- `RequestEditorViewModel` exposes `IsGraphQLBody`, `GraphQLQuery`, `GraphQLVariables`, and `GraphQLVariablesColoured` (JSON syntax highlighting), updates `HasBody` to include non-empty `GraphQLQuery`, and extends `BeautifyCommand` to format `GraphQLVariables` JSON when `IsGraphQLBody` is active.
- Both WPF (`MainWindow.xaml`) and Avalonia (`MainWindow.axaml`) show a two-column GraphQL editor (`GraphQLQueryBox` + `GraphQLVariablesBox`) when `BodyType == GraphQL`, with `{{variable}}` completion and JSON beautify support.

## Invariants
1. **Sync hash stability**: Requests that do not use GraphQL serialize without any new JSON properties.
2. **Lossless mode switching**: Switching between `Raw`, `UrlEncoded`, `FormData`, and `GraphQL` preserves each mode's draft content.
3. **Cross-platform parity**: Core, Presentation, WPF, and Avalonia all support GraphQL editing, sending, code generation, and Postman import/export.
