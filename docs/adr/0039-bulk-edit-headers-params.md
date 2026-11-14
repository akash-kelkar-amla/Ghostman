# ADR 0039: Bulk edit for request headers and query parameters

Status: accepted

## Context
Postman provides a "Bulk Edit" option for request headers and query parameters that allows developers to edit key-value pairs as plain multi-line text (`key:value`) or paste raw headers and parameters directly (e.g. from documentation, browser developer tools, or cURL commands), rather than entering them row-by-row into a DataGrid.

Key functional expectations:
- Developers can toggle between Key-Value Edit (DataGrid) and Bulk Edit (multi-line plain text) for both Query Params and Headers independently.
- Pairs are formatted as `key:value` per line.
- Commenting a line with `//` (e.g. `//X-Custom-Header: value` or `//key:value`) disables that row, matching Postman's commenting convention.
- Switching back and forth between Key-Value Edit and Bulk Edit must preserve entries, values, and disabled states seamlessly.
- Descriptions entered on rows (ADR 0037) should not be permanently lost when toggling into Bulk Edit and back.

Constraints:
- Presentation decoupling (ADR 0032): `Ghostman.Presentation` is a portable `net8.0` class library without WPF dependencies. Helper logic for formatting and parsing belongs in `Ghostman.Core.Http`, ViewModel state and commands in `Ghostman.Presentation`, and UI controls in `Ghostman.App`.
- No explicit "Apply" friction: Editing in Bulk Edit mode must sync with the underlying request definition in real time so sending, saving, or inspecting tab content indicators (`HasParams`, `HasHeaders`) works immediately without requiring the user to switch back or press an apply button.

## Decision
1. **Core formatting and parsing (`BulkEdit` in `Ghostman.Core.Http`)**:
   - `BulkEdit.ToText(IEnumerable<KeyValue> rows)`:
     - Formats each row as `key:value`.
     - Prefixes disabled rows (`Enabled == false`) with `//`.
     - Skips empty placeholder rows (`string.IsNullOrWhiteSpace(row.Key) && string.IsNullOrWhiteSpace(row.Value)`).
     - Joins lines with newlines (`\n`).
   - `BulkEdit.Parse(string? text, IEnumerable<KeyValue>? existing = null)`:
     - Parses line-by-line, trimming leading whitespace to detect comments.
     - Lines starting with `//` are marked `Enabled = false`, stripping the leading `//` before splitting key and value.
     - Splits at the first colon (`:`) into key and value; strips leading space from the value if present. Lines without a colon treat the trimmed text as the key with an empty value.
     - Empty lines are ignored.
     - Description preservation: when `existing` is supplied, re-uses any matching row's `Description` metadata so descriptions created in Key-Value mode are preserved across bulk edits.

2. **Presentation (`RequestEditorViewModel` in `Ghostman.Presentation`)**:
   - Query Params:
     - `bool IsParamsBulkEdit`: indicates whether Bulk Edit mode is active for params.
     - `string ParamsBulkButtonText`: returns `"Key-Value Edit"` when in bulk mode, `"Bulk Edit"` otherwise.
     - `string ParamsBulkText`: two-way bindable multi-line text; changes update the underlying `Params` collection via `BulkEdit.Parse` in real time, raising `HasParams` and content notifications.
     - `RelayCommand ToggleParamsBulkEditCommand`: toggles `IsParamsBulkEdit`. When entering bulk mode, regenerates `ParamsBulkText` via `BulkEdit.ToText(Params)`. When exiting, synchronizes `Params` via `BulkEdit.Parse(ParamsBulkText, Params)`.
   - Headers:
     - Exposes matching properties and command: `IsHeadersBulkEdit`, `HeadersBulkButtonText`, `HeadersBulkText`, and `ToggleHeadersBulkEditCommand`, synchronizing with `Headers` and updating `HasHeaders`.
   - cURL Import and Request Loading:
     - `ImportCurl` and `Load` refresh `ParamsBulkText` and `HeadersBulkText` when bulk edit mode is active, ensuring the displayed text reflects imported or loaded state.

3. **App UI (`MainWindow.xaml` in `Ghostman.App`)**:
   - Adds toggle buttons displaying `ParamsBulkButtonText` and `HeadersBulkButtonText` next to the "Query Params" and "Headers" section headings.
   - Hosts a monospace multiline `TextBox` (`Style="{StaticResource MonoTextBox}"`, `AcceptsReturn="True"`, `AcceptsTab="True"`, `VerticalScrollBarVisibility="Auto"`) alongside the respective `DataGrid` (`ParamsGrid`, `HeadersGrid`).
   - Toggles visibility between the `DataGrid` and bulk `TextBox` based on `IsParamsBulkEdit` / `IsHeadersBulkEdit`.
   - Binds text with `UpdateSourceTrigger=PropertyChanged` for instant synchronization.

## Options considered
- **Explicit "Apply" button**: Rejected; requiring users to remember to click "Apply" before clicking "Send" or switching tabs leads to lost edits or sending stale headers/parameters.
- **JSON or YAML format**: Rejected; standard `key:value` multi-line text matches Postman's syntax and allows direct copy-pasting of raw HTTP headers from browser devtools and documentation.
- **Discarding descriptions in Bulk Edit**: Rejected; while plain text does not display description annotations, matching existing rows by key on parse ensures documentation added in Key-Value mode is not destroyed.

## Trade-offs
- Monospace plain text does not provide in-line description editing; descriptions can only be edited in Key-Value mode.
- Synchronizing on text change re-parses the multi-line string on keystrokes, which is negligible for standard HTTP header and param set sizes (< 100 lines).
