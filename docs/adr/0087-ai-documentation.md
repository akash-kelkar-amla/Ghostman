# ADR 0087: AI-Generated Request, Folder, and Collection Documentation

Status: accepted (2026-12-17)

## Context

Users working with APIs in Ghostman need clear documentation for individual requests, logical folder groupings, and entire collections. Manually writing and maintaining Markdown documentation across dozens of endpoints is tedious and quickly drifts out of sync with actual request definitions.

Ghostman already has a zero-dependency Gemini Interactions client (`GeminiClient`, ADR 0069) with secret/token redaction (`TokenScanner.Redact`, ADR 0083), and models hierarchical collections (`Collection`, `Folder`, `RequestDef`, `FolderTree`, ADR 0021).

We need a documentation feature where:
1. A request can store its own Markdown documentation and generate it with AI from its definition (and optional saved/latest response).
2. A folder stores an overview and composes a full document containing its overview plus the documentation of all requests (and subfolders recursively) inside it.
3. A collection stores an overview and composes a full document containing its overview plus all root requests and folders recursively.
4. Users can trigger AI generation at any level: single request, recursive folder, or full collection, with progress and cancellation support.
5. Existing shared collections and personal workspaces without documentation keep identical `ContentHash()` values so they do not appear modified.

## Decision

1. **Stored `Documentation` field (`string?`) on `RequestDef`, `Folder`, `Collection`, and `IRequestParent`**:
   - Empty strings normalize to `null`, annotated with `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]`.
   - `RequestDef.ContentHash()`, `Folder.ContentHash()`, and `Collection.ContentHash()` include `Documentation` only when non-null (or hash identically to prior versions when `Documentation == null`), preserving backward-compatible hashes for untouched items.
   - `RequestDef.Clone()`, `RequestDef.CopyFrom()`, `Folder.Snapshot()`, `Folder.CopyFrom()`, `Collection.Snapshot()` / `CollectionDef`, and `Collection.CopyFrom()` preserve `Documentation`.
   - No schema version bump is required because `Documentation` is an optional nullable field (`null` by default).

2. **Live Hierarchical Composition (`DocumentationComposer`)**:
   - Folders and collections do **not** duplicate child request documentation inside their own `Documentation` string. Instead, `DocumentationComposer` in `Ghostman.Core.Ai` builds the combined Markdown document on demand using `FolderTree.LayoutOf(collection)`:
     - **Request**: `RequestDef.Documentation` (or a structured fallback summary when empty).
     - **Folder**: `Folder.Documentation` (Overview) + direct requests + recursive subfolders.
     - **Collection**: `Collection.Documentation` (Overview) + root requests + top-level folders recursively.
   - Editing a request's documentation immediately reflects in its parent folder and collection views.

3. **AI Generation & Recursive Orchestration (`GeminiClient` + `DocumentationGenerator`)**:
   - `GeminiClient` adds `GenerateRequestDocumentationAsync`, `GenerateFolderOverviewAsync`, and `GenerateCollectionOverviewAsync`, keeping `store: false` (ADR 0069) and redacting all request/response/context payloads via `SensitiveHeaderNames` + `TokenScanner.Redact` (ADR 0083).
   - `DocumentationGenerator` orchestrates recursive generation for a folder or collection bottom-up (requests -> nested folders -> target folder/collection overview) with:
     - `DocumentationGenerationMode`: `MissingOnly` (default, preserves existing docs), `RegenerateAll`, and `OverviewOnly`.
     - `IProgress<DocumentationProgress>` reporting and `CancellationToken` support.
     - Partial-success resilience: already-generated items are retained if a later item fails or is cancelled.

4. **Presentation & Desktop UI (`DocumentationViewModel`, Request Docs tab, Collection/Folder Documentation window)**:
   - `RequestEditorViewModel` exposes `Documentation`, dirty tracking, `HasDocumentation`, and `GenerateDocumentationCommand`, surfaced in a **Docs** tab in `RequestEditor` (`MainWindow.axaml`) with Edit/Preview toggle, **Generate with AI**, and **Copy**.
   - `DocumentationViewModel` manages viewing, editing the overview, recursive AI generation with mode selection/progress/cancel, and exporting/copying composed Markdown for a `Collection` or `Folder`, opened from the Collections tree context menu (**View Documentation** / **Generate Documentation...**).

## Invariants
1. **No new NuGet packages**: Uses `HttpClient` and `System.Text.Json` only (ADR 0069).
2. **Secret protection**: Every prompt sent to Gemini passes through `SensitiveHeaderNames` redaction and `TokenScanner.Redact` (ADR 0083); auth secrets and secret variable values are never sent.
3. **Hash stability**: Items with `Documentation == null` produce the exact same `ContentHash()` as before this change.

## How it is verified
- `Ghostman.Core.Tests`: model serialization/cloning/hash-stability tests, `GeminiClient` redaction & doc-generation tests with mocked `HttpMessageHandler`, `DocumentationComposer` & `DocumentationGenerator` recursive/cancellation/partial-failure tests.
- `Ghostman.Presentation.Tests`: `RequestEditorViewModel` dirty tracking & generation tests, `DocumentationViewModel` and `CollectionsViewModel` tests.
- `Ghostman.Desktop.Tests`: headless Avalonia tests for the Request **Docs** tab and Collection/Folder Documentation window.
