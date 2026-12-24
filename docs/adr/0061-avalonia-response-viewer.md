# ADR 0061: Avalonia response viewer implementation

Status: accepted (2026-11-24; plan Phase 5, step 5.3; RQ-5.3.2.1 through RQ-5.3.2.6)

## Context
Step 5.3 of the Avalonia port requires feature parity for the Response viewer (charter area 5, part of 14 and 15):
- **RQ-5.3.2.1**: Status line displaying status code, reason, elapsed time, payload size, coloured by HTTP status class (2xx green, 3xx blue, 4xx amber, 5xx red, error red), and "via Edge" when sent through the browser engine.
- **RQ-5.3.2.2**: Response body viewer supporting Pretty (indented JSON), Raw (verbatim received bytes), and Tree (collapsible JSON hierarchy); coloured JSON syntax tokens; Copy to clipboard; Export to file; Find in body (search box with match count summary, wrapping next/previous navigation).
- **RQ-5.3.2.3**: Response tabs for Headers, Cookies (session cookie jar with count badge, per-cookie deletion, delete all, and empty state), Test Results (script test pass/fail badges, script error notice, and empty state), and Console (script logging with warn/error colouring and empty state).
- **RQ-5.3.2.4**: Saved response lifecycle: save response to stored request (prompting to save request first if unsaved, warning when > 2 MB), rename saved response via modal text prompt, delete saved response, and viewing a saved response with status line context.
- **RQ-5.3.2.5**: Large 5 MB text response performance rendering in under 1 second using virtualization; JSON tree capped at 5,000 nodes.
- **RQ-5.3.2.6**: Screen-reader accessibility ensuring live announcements and proper naming on the active response (#142).

## Options Considered

### 1. Cookies Table: `Avalonia.Controls.DataGrid` vs `ListBox` with Column Grid
- **DataGrid**: As documented in ADR 0060, `Avalonia.Controls.DataGrid` is an external package requiring separate package references and custom theme definitions across all 7 theme variants.
- **ListBox with Column Grid (chosen)**: A standard `ListBox` with a header row and item grid template provides the exact read-only tabular presentation for cookie rows (Domain, Name, Value, Path, Expires, Secure, HttpOnly) with single-selection, delete selected, and delete all. It requires zero additional NuGet dependencies.

### 2. Large Response Rendering: AvaloniaEdit vs Plain TextBox Fallback
- For standard and formatted responses (< 200,000 characters), `CodeEditor` (AvaloniaEdit `TextEditor`) provides line numbers, syntax highlighting tokens via `SpanColorizer`, search match background highlight, and bracket matching.
- For extremely large responses (> 200,000 characters up to 5+ MB), calculating tens of thousands of rich syntax tokens would stall the UI thread. `ResponseViewModel` automatically switches to `UsePlainBox = true` (`Coloured = null`), rendering into a virtualized monospace `TextBox` to guarantee sub-second rendering per RQ-5.3.2.5.

### 3. Tree View Implementation
- JSON tree representation uses Avalonia's native `TreeView` bound to `Response.JsonTree` of `JsonTreeNode` items.
- Item containers bind two-way to `JsonTreeNode.IsExpanded`.
- Search matches are styled via `Classes.treeMatch` and `Classes.treeCurrentMatch`, referencing `MatchBrush`, `SelectionBrush`, and `SelectionTextBrush`.
- The tree builder in `Ghostman.Core` (`JsonTreeBuilder`) enforces `DefaultMaxNodes = 5000` to prevent memory exhaustion on massive JSON payloads.

### 4. Dialogs and File Pickers
- **TextPromptDialog**: Lightweight modal dialog for renaming saved responses (and collections/folders), returning a `Task<string?>`.
- **Exporting**: Uses Avalonia's `StorageProvider.SaveFilePickerAsync` to pick export file destinations asynchronously.
- **Clipboard**: Wires `vm.SetClipboardText` to `TopLevel.Clipboard.SetTextAsync` on the UI thread.

## Decision
1. Implement the Response pane in `MainWindow.axaml` with a status bar, action buttons, and a 5-tab `TabControl` (Body, Headers, Cookies, Test Results, Console).
2. Colour the status line by HTTP status class (style classes `ok`, `redirect`, `clientError`, `serverError`, set by `RequestWorkspaceView`).
3. Use `CodeEditor` for rich syntax viewing and fallback to `TextBox` when `Response.UsePlainBox` is true for 5 MB responses.
4. Render cookies using `ListBox` with row columns and single-item selection wired to `Cookies.DeleteCommand`.
5. Support Find in body with Enter (next match) and Shift+Enter (previous match), updating `HighlightSpan` in text view and `CurrentTreeMatch` with ancestor expansion in tree view.
6. Provide full accessibility attributes (`AutomationProperties.Name`, `AutomationProperties.LiveSetting = "Polite"`) on all controls.

## Consequences
- Zero new NuGet packages added (`PackageIsolationTests` remain green).
- Full feature parity with the WPF Response viewer across all charter areas (5, 14, 15).
- Fast and responsive rendering across all 7 themes.

## Amendment 1 (2026-12-08): large responses, #213 and #214

QA on `04d1742` found two freezes with a 5 MB minified JSON response. AvaloniaEdit lays out a whole line at once, so
the one-line body in Raw view blocked for 6–10 s. Avalonia's `TreeView` makes a container for every visible node and
does not virtualize nested items, so Tree view blocked for 3–6 s on the 5,000-node tree.

- **Raw (#213):** a read-only `CodeEditor` shows lines longer than 10,000 characters as display-only rows. The
  bound text, Copy, Export and the screen-reader value stay exact. Find highlights are mapped onto the rows, and a
  body with such rows is not coloured.
- **Tree (#214):** section 3 is replaced. `ResponseViewModel.TreeRows` holds the visible lines in order (a node, then
  its children while expanded), kept in step with `JsonTreeNode.IsExpanded` by removing and inserting only the changed
  run of lines. `TreeLineList` (a `ListBox`, so virtualized) shows them, indented by `JsonTreeNode.Depth`, with an
  expand toggle per line. It keeps the tree semantics: the list is a Tree and each line a TreeItem with
  ExpandCollapse for screen readers, Left/Right collapse, expand or move to the parent or first child, and Enter/Space
  toggles. Find scrolls the current match into view. Building the nodes and the 5,000-node cap are unchanged.
- Rejected: expanding fewer levels (still 2.7 s for the ~1,250 top-level lines) and `Avalonia.Controls.TreeDataGrid`
  (a new package, and its automation support is thinner than ours).
