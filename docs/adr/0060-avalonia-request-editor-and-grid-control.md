# ADR 0060: Avalonia request editor and grid control choice

Status: accepted (2026-11-24; plan Phase 5, step 5.3; RQ-5.3.1.8)

## Context
Step 5.3 begins feature parity ports in `Ghostman.Desktop`. Section 3.1 of `remaining-requirements.md` defines the
request editor requirements (charter areas 1–4, 15):
- Query Params, Headers, and Path Variables grids with On checkboxes, add/remove, `{{variables}}` completion/coloring,
  and HTTP header completion.
- Monospace Bulk Edit for Params and Headers with real-time two-way synchronization.
- Authorization tab supporting No Auth, Inherit (with context-aware inherit messaging), Bearer, Basic (with password
  masking and Show toggle), and API Key (header/query).
- Body tab supporting Raw (Auto/JSON/XML/HTML/JS, Beautify, `CodeEditor`), UrlEncoded, and FormData (text, file rows,
  multi-select file picker).
- Scripts tab with Pre-request and Post-response `CodeEditor` instances, script syntax coloring, and tab indicator dot.
- Save (Ctrl+S, silent overwrite for stored requests, Save As for unsaved) and Save As (Ctrl+Shift+S, collection/folder
  dialog), breadcrumb, and inline request name editing.
- cURL paste in the URL box importing method, headers, params, and body.

Requirement RQ-5.3.1.8 explicitly calls for recording the architectural choice of grid control: Avalonia's `DataGrid`
(`Avalonia.Controls.DataGrid` package) versus an `ItemsControl`-based row layout.

## Options considered

### 1. `Avalonia.Controls.DataGrid` (separate package)
- Pros: Conventional column resizing, sorting headers, familiar WPF-like column templates (`DataGridTemplateColumn`).
- Cons:
  - Requires adding a new package dependency `Avalonia.Controls.DataGrid` (11.3.23) to `Ghostman.Desktop` and
    `Ghostman.Desktop.Tests`, increasing surface area and violating the principle of minimal third-party packages.
  - `CanUserAddRows` in Avalonia's `DataGrid` requires an `IEditableCollectionView` implementation. In standard .NET 10,
    `ObservableCollection<T>` does not implement this interface without WPF-specific infrastructure.
  - In-cell editing lifecycle conflicts: hosting interactive `VariableTextBox` instances with caret-positioned popup
    completion inside DataGrid cells requires complex cell editing templates and causes mouse/focus capture issues.
  - Theming burden: DataGrid has extensive default styles that require custom re-styling across all 7 Ghostman theme
    variants (Dark, Light, Midnight, Mocha, Sakura, Paper).

### 2. `ItemsControl` row-based layout (`KeyValueGrid`) (chosen)
- Pros:
  - **Zero new packages**: Keeps `Ghostman.Desktop` strictly limited to Avalonia core, AvaloniaEdit, and DPAPI.
  - **Direct interactive controls**: Each row hosts `CheckBox` (Enabled), `VariableTextBox` (Key, with header
    suggestions when enabled), `VariableTextBox` (Value), `TextBox` (Description), and a row delete button (`✕`).
  - **Predictable editing & autocomplete**: `VariableTextBox` autocompletion popup and hover tooltips work directly
    without fighting DataGrid cell state machines.
  - **Add/remove ergonomics**: Simple "+ Add" action appends an enabled row; delete buttons remove rows immediately.
  - **Clean theming**: Uses standard buttons, textboxes, and borders that inherit Ghostman's theme brushes seamlessly.

## Decision
1. **Grid implementation**: We use an `ItemsControl` row-based control (`KeyValueGrid`) for Params, Headers, Path
   Variables, URL-encoded fields, and Form-Data fields without adding `Avalonia.Controls.DataGrid`.
2. **Bulk edit**: Monospace multiline `TextBox` alongside the grid for Params and Headers, bound to
   `Editor.ParamsBulkText` / `Editor.HeadersBulkText` and toggled via `Editor.ToggleParamsBulkEditCommand` /
   `Editor.ToggleHeadersBulkEditCommand`.
3. **Authorization**: Dedicated `AuthEditor` control bound to `Editor.Auth` with `ParentAuthSummary` displayed under
   Inherit, password masking with Show toggle in Basic Auth, and all fields supporting `VariableTextBox`.
4. **Body editor**: `CodeEditor` for Raw body with `BodyTypePicker`, `RawLanguagePicker`, `BeautifyButton`, and
   `BeautifyMessage`; `KeyValueGrid` for UrlEncoded and FormData fields (with File checkbox and file browse action).
5. **Scripts**: Pre-request and Post-response `CodeEditor` instances with script syntax tokens.
6. **Save workflow**:
   - `Ctrl+S` and Save button execute `SaveCommand`. If already stored, overwrites silently; if unsaved, opens
     `SaveRequestDialog`.
   - `Ctrl+Shift+S` and Save As button execute `SaveAsCommand`.
   - In accordance with ADR 0059 Amendment 1, synchronous `AskSaveTarget` answers "not now" (`false`), opens
     modal `SaveRequestDialog` asynchronously, and upon user confirmation saves to the selected collection/folder.
7. **cURL paste**: `UrlBox` intercepts paste events (or `Ctrl+V` / clipboard paste): if the text is a valid cURL command,
   `Editor.ImportCurl(text)` imports the request parameters, headers, method, and body.

## Consequences
- No new package dependencies added. Package isolation tests remain green.
- All request editor charter areas (1–4, 15) are fully functional in Avalonia.
- Grids and dialogs work consistently across Windows, macOS, and Linux.
