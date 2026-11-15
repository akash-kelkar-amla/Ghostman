# Ghostman – handover

A baseline for whoever continues development: what exists, how it is built, how to work on it, and what is
deliberately not done yet. Written 2026-10-08 against `main` at `a9e0102` (PR #10 merged).

Ghostman is a Postman-style HTTP client: a Windows desktop app in **WPF on .NET 8** with **no NuGet packages in
the app** (xUnit only in tests). 10 pull requests, 10 ADRs, 264 tests, ~2,600 lines of C# source and ~3,800 of tests.

---

## 1. Run, build, test

Requirements: Windows 10/11, **.NET 8 SDK** (`global.json` pins SDK 8 even though SDK 10 is installed).

```bash
dotnet run --project src/Ghostman.App     # run the app
dotnet build                              # build everything
dotnet test                               # 264 tests, ~15 s
```

- **Close the running app before `dotnet build` / `dotnet test`**: the app locks `Ghostman.Core.dll` and the build
  fails with MSB3021/MSB3027 ("locked by Ghostman").
- User data: `%APPDATA%\Ghostman\data.json` (collections, environments, history, active environment). Delete it to
  reset. It is saved when the main window closes.

## 2. Solution layout

```
Ghostman.sln
src/Ghostman.Core   net8.0          UI-free logic, reusable by any front end (no WPF reference)
  Models/           POCOs + the few that notify (see 4)      Http/        building, sending, formatting, JSON tree/colour tokens
  Variables/        {{var}} resolution                       Postman/     collection import/export (v2.0/v2.1)
  Storage/          IAppDataStore, JsonAppDataStore
src/Ghostman.App    net8.0-windows WPF app, assembly "Ghostman"
  Views/            XAML + view-only wiring                  ViewModels/  all UI logic, one per feature
  Mvvm/             ObservableObject, RelayCommand(<T>), AsyncRelayCommand, attached behaviours, converter
  App.xaml.cs       composition root (the only place that knows concrete types)
tests/Ghostman.Tests  net8.0-windows xUnit (references both projects)
docs/adr/           0001..0010 architecture decision records
CLAUDE.md           working agreement (git rules, workflow)     README.md   user-facing feature list
```

Rules of thumb (ADR 0001): logic goes in **Core** (or a ViewModel when it is purely UI state); one ViewModel per
feature wired together in `MainViewModel`, which holds no feature logic itself; Views stay thin; depend on an
interface (`IAppDataStore`) only at a boundary that does I/O.

## 3. How it fits together

**Send path.** `RequestEditorViewModel` edits a *working copy* of a request (`RequestDef.Clone()`) →
`MainViewModel.SendAsync(tab)` → `RequestExecutor.ExecuteAsync(request, selectedEnvironment)` →
`RequestBuilder.Build` (variables, params, headers, auth, body) → `HttpClient` → `ResponseResult` (body kept **exactly
as received**; failures are an error result, never an exception) → `tab.Response.Show(...)` → request cloned into
history (cap 100). The response goes to the tab that sent it even if the user switched tabs meanwhile.

**Tabs.** `TabsViewModel` owns `RequestTabViewModel`s. Each tab bundles `Editor`, `Response`, `Origin` (the stored
`RequestDef` it came from, or null), and its own `SendCommand`/`CloseCommand` (a slow send does not block other
tabs). `MainViewModel.Editor`/`Response` forward to the selected tab so the XAML binds to one shared panel.
Opening a stored request that is already open selects its tab; history opens always make a new tab; closing the last
tab leaves a blank one. Closing must **move the selection before removing** the tab (TabControl throws otherwise).

**Save.** `Save` overwrites a stored request silently (`Collections.Overwrite`, which keeps its saved responses);
otherwise the Save dialog asks for name + collection (or a new collection). `Save as…` always asks. After saving,
`tab.Origin` points at the stored copy.

**Dialogs and OS services reach view models as delegates** set by the window (`MainWindow.xaml.cs`), never as WPF
calls inside a view model: `MainViewModel.AskSaveTarget / AskFilePath / AskExportPath / AskRename / SetClipboardText`,
`CollectionsViewModel.AskImportPath / AskExportPath / AskRename / ConfirmDeleteFolder / ConfirmDeleteCollection`,
`EnvironmentsViewModel.EditRequested / ConfirmDelete`.
Tests assign fakes. Per-tab objects get them through `MainViewModel.Wire(tab)`.

**Context menus** are outside the visual tree, so each `TreeViewItem` carries the collections view model in its `Tag`
and the menu binds through `PlacementTarget.Tag` (nested submenu items go via their parent `MenuItem.Tag`).

**Empty states and onboarding hints.** Reusable zero-dependency empty state styles in `Themes/Styles.xaml` (`EmptyStatePanel`, `EmptyStateIcon`, `EmptyStateTitle`, `EmptyStateSubtitle`, `EmptyStateActions`) provide consistent onboarding placeholders:
- Sidebar Collections (`CollectionsEmptyState` when count is 0 with "Create collection" and "Import..." buttons; `CollectionsFilterEmptyState` when filtering with 0 matches with "Clear filter" button).
- Sidebar History (`HistoryEmptyState` with clock glyph and request history explanation).
- Response Cookies (`CookiesEmptyState` with cookie/shield glyph and session lifecycle explanation).
- Environments Dialog (`EnvironmentListEmptyHint` at the top of the environment list when empty; centered `EnvironmentEmptyState` when no environment is selected).
- Variables Grid (`VariablesEmptyHint` watermark banner above the DataGrid explaining `{{variable_name}}` reference syntax when 0 variables exist).
All placeholders layer over controls with `Visibility="Collapsed"` triggers (zero layout cost when populated), hit-test transparency for background passthrough, and native Windows glyph fonts (`Segoe Fluent Icons, Segoe MDL2 Assets`).

## 4. Feature inventory (what is built)

| Area | What it does | PR / ADR |
|---|---|---|
| Structure | Core library + MVVM app + xUnit; ADR habit | #1 / 0001 |
| Build fix | `.gitignore` had a macOS `*.app` rule that matched the `Ghostman.App` folder (git is case-insensitive on Windows) and silently ignored new files; rule removed | #2 |
| Request builder | method, URL, query params, headers (each row on/off; bulk edit toggle ADR 0039), auth: None / Bearer / Basic / API key (header or query), `{{variables}}` everywhere | initial, ADR 0039 |
| Environments | edit dialog, active environment, unknown vars left as `{{name}}`; New > Environment in New dropdown; right-click context menu (Rename, Export, Delete with confirmation popup); import beside Globals button in a single line | initial, ADR 0006/0012/0038 |
| Request tabs | many open requests, per-tab state, per-tab send, `+` / `×` | #3 / 0002 |
| Save to collection | dialog (name, collection list, inline new collection), silent overwrite, `Save as…` | #4 / 0003 |
| Saved responses | many per stored request, picker, rename, delete, opened request shows its latest; export body to a file | #5 / 0004 |
| Postman import/export | v2.0/v2.1 in, v2.1 out; folders flattened to `Folder / Request`; inherited auth; examples ↔ saved responses; warnings for what is skipped; import never merges (`Name (2)`) | #6 / 0005 |
| Manage collections | right-click: Rename, Duplicate (deep, with saved responses), Export (collection only), Move to, Delete (asks to type collection name to confirm); open tabs follow a rename | #7 / 0006, ADR 0038 |
| Sort + filter | collection menu: sort requests by name A–Z/Z–A or method (persisted order); filter box above the tree (name contains, case-insensitive, hides empty collections, expands matches, count) | #7 / 0006, 0007 |
| Body types | Raw, x-www-form-urlencoded, multipart form-data with file rows (Browse…, streamed from disk, MIME by extension); old data loads as Raw | #8 / 0008 |
| Response viewer | Pretty / Raw / Tree (expand/collapse all, 5000-node cap), Copy, find in body (next/prev, wrap, count), export what is shown; fixes for wheel scrolling | #9 / 0009 |
| Coloured JSON | Pretty is colour-coded in a RichTextBox; search match is a yellow background that scrolls into view; readable escapes; bodies > 200k chars fall back to a plain box | #10 / 0010 |
| Bulk edit | Multi-line plain text editing (`key:value`) for Query Params and Headers; `//` comments disable rows; two-way sync with key-value grid; preserves descriptions | ADR 0039 |
| Vertical layout optimization | Eliminates editor cramping at 820x520; replaces script banners with info tooltips; conditional Query Params header; adaptive 2:1 empty response split; MinHeight="80" on script/body editors; ScrollViewer fallback | QA-045, ADR 0040 |

Everything above is also described for users in `README.md`.

## 5. Data model and persistence

`AppData` → `Collections` (each `Requests`), `Envs`, `History`, `ActiveEnv`; serialized with `System.Text.Json`
(indented) by `JsonAppDataStore`. A missing or corrupt file loads as empty data.

`RequestDef`: `Name, Method, Url, Params, Headers, Body, BodyType (Raw|UrlEncoded|FormData), UrlEncodedFields,
FormDataFields (FormField = KeyValue + IsFile), Auth (AuthDef), SavedResponses`.

Things that are easy to get wrong:
- **`RequestDef.Clone()` copies only the editable parts and drops `SavedResponses`.** Saved responses belong to the
  *stored* request; `Collections.Overwrite` hands the stored list to the replacing copy; history entries, "Save as"
  copies and tab working copies never carry them. `RequestDef.Duplicate()` / `Collection.Duplicate()` are the full deep
  copies.
- `Raw` is the first `BodyType` value on purpose: data saved before body types existed has no `BodyType` and must load
  as Raw with its `Body`. Keep enum order stable (stored as strings, but defaults rely on the first value).
- The response body is stored **as received** (saved responses and Postman examples too); views indent on demand.
  Older saved data was already indented, and indenting indented JSON is a no-op.
- `SavedAt` is UTC; shown with `.ToLocalTime()`.
- Models that raise `PropertyChanged` (only these): `KeyValue` (all props), `FormField.IsFile`, `Collection.Name`,
  `RequestDef.Name`, `SavedResponse.Name`, `JsonTreeNode.IsExpanded`. Everything else is a plain POCO.

## 6. Testing – approach and gotchas

- Core logic and view models are tested without a window. `tests/…/UiHarness.cs` shows the **real main window
  off-screen** (`Left = -30000`, STA thread) for behaviour that needs WPF (colours, marks, scrolling, hit testing).
- **Hit-test with `Window.InputHitTest`, never `VisualTreeHelper.HitTest`.** The latter ignores `Visibility` and
  `IsHitTestVisible` and gave a false picture. Raise wheel events on what `InputHitTest` returns (tunnelling
  `PreviewMouseWheel`, then bubbling `MouseWheel`), at a grid of points. This caught the real bug (below); hand-picked
  targets hid it.
- Tests that drive `MainViewModel` must **stay on one thread**: the tree binds to WPF default `CollectionView`s,
  which throw if the source changes on another thread. `MainViewModelTests.SendOne` waits synchronously instead of
  awaiting for that reason. In the app everything is on the UI thread.
- Line endings: indented JSON uses the platform newline (CRLF on Windows); UI tests normalise before comparing.
- Source files must be **UTF-8** (an en dash saved as cp1252 once made `README.md` invalid UTF-8).
- UI Automation (used for manual smoke checks) finds controls by `AutomationId` = `x:Name`: `SendButton`, `StatusText`,
  `NoticeText`, `FilterBox`, `FilterSummary`, `ClearFilterButton`, `ImportButton`,
  `CollectionsNotice`, `TabStrip`, `NewTabButton`, `SaveAsButton`, `BodyTypePicker`, `FormDataGrid`, `UrlEncodedGrid`,
  `RawBodyBox`, `ViewModePicker`, `CopyButton`, `SearchBox`, `SearchSummary`, `NextMatchButton`, `PreviousMatchButton`,
  `ExpandAllButton`, `CollapseAllButton`, `ResponseBodyColoured`, `ResponseBody`, `ResponseTree`, `SavedResponsePicker`,
  `RenameResponseButton`, `DeleteResponseButton`, `SaveResponseButton`, `ExportResponseButton`. The request URL box has
  no id (it is the 3rd `Edit` after the filter and request-name boxes) – add one before relying on it.
- The Windows file dialogs are not practical to automate; their callers are tested through the delegates.

## 7. Working agreement (from `CLAUDE.md`)

- **Never commit or push to `main`** unless explicitly asked. Work on `feature/<topic>`, reach `main` through a PR;
  the owner merges (an automatic merge was blocked by the permission classifier, so Claude does not merge).
- Per change: architecture decision → ADR in `docs/adr/` (`/senior-architect`), implement small (`/ponytail:ponytail`),
  tests with xUnit (`/csharp-xunit`), WPF/XAML changes via `/wpf-best-practices`. `/senior-qa` and `/senior-frontend`
  were replaced because they target React; `csharp-xunit` and `wpf-best-practices` were installed from GitHub into
  `~/.claude/skills`.
- A PR is ready when `dotnet test` passes **and the real window was exercised**.
- After a merge: pull `main`, delete the feature branch (local and remote). One stale local branch,
  `feature/response-viewer`, is merged and can be deleted.

## 8. Lessons from the build (read before touching the same areas)

1. **The response tree "ignored the wheel" because an empty `TextBlock` ("not JSON" message) was stacked over the
   whole tree** and swallowed every click and notch (PR #9 follow-up). Anything overlaid on a control needs
   `IsHitTestVisible="False"`. `ScrollBehavior.WheelScrolls` also covers the tree's border/blank space.
2. **A `TextBox` cannot colour or mark text**, and its inactive selection is a faint, unstyleable system colour that
   only shows when the box is unfocused – exactly when the find box has focus. The rich view marks matches with a
   background on runs instead (`ColouredTextBehavior`), re-splitting only touched segments.
3. Minified JSON is one long line: text views **wrap**, otherwise the wheel has nothing to scroll.
4. `TabControl` throws when its selected tab is removed – change selection first (`TabsViewModel.Close`).
5. `await` after a send continues on the UI thread in the app but not in tests – see §6.
6. `System.Text.Json`'s default encoder writes `"` and `é`; pretty output and the JSON tree use
   `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` (safe: the text goes to WPF controls, never HTML).
7. The upload file streams are owned by the request message: `RequestExecutor` disposes it (`using var message`) and
   `RequestBuilder` disposes a half-built form when a later file fails to open, so no file stays locked.
8. A broad `git checkout -- .` once discarded uncommitted work; restore single files explicitly.
9. **`ScrollViewer` measures children with infinite vertical height.** If an inner multi-line text editor or nested
   tab control relies on default auto-sizing inside a `ScrollViewer`, it measures to all lines of text and removes its
   internal scrollbars. Binding `Height="{Binding ViewportHeight, RelativeSource={RelativeSource AncestorType=ScrollViewer}}"`
   combined with `MinHeight="80"` (or `120`) ensures the control fits the available viewport and exercises its internal
   scrolling at standard sizes, while enabling outer scrolling when the viewport drops below usable limits (ADR 0040).

## 9. Known limitations and deliberate omissions

- **Postman:** environments and collection variables are not imported/exported (collection variables are only
  reported as a warning); binary-file and GraphQL bodies, OAuth/other auth types and scripts are skipped (reported);
  folders are flattened; response time/size and file paths are not portable across machines.
- **Bodies:** one file per form-data field; raw body language is guessed from content (JSON / text).
- **Responses:** no cap on saved-response size (large bodies bloat `data.json`); no image/HTML preview; rich/colour
  view only up to 200,000 characters; pretty-printing re-runs on each view/response change; tree capped at 5000 nodes;
  no search inside the tree; colours are a fixed light palette (no dark mode).
- **UI state is not remembered** between sessions: open tabs, filter text, view mode, window size/position
  (the active environment *is* saved). Closing a tab with unsaved edits does not prompt.
- **Collections:** no drag-and-drop (move/reorder via the menu), no permanent per-collection sort mode, no
  duplicate-name checks on rename, no folders, right-clicking a request also opens it in a tab.
- **Not started:** pre-request scripts / response tests / chained variables, cookies UI, OAuth2, GraphQL, WebSocket,
  cloud sync, multipart streaming progress, request history search.
- Windows only. `HttpClient` timeout is 60 s (set in `App.xaml.cs`).

## 10. Suggested next steps (not committed to)

1. **Remember UI state** (open tabs, filter, view mode, window geometry) + unsaved-edit prompt on tab close – small,
   removes the most visible rough edge.
2. **Environments import/export + collection variables → environment** (finishes Postman parity).
3. **Dark theme** (needs a second palette for `ColouredTextBehavior`, and styles).
4. **Scripts / tests / chained variables** (largest; needs an ADR on the scripting engine first).
5. Response extras: image/HTML preview, search in tree, size cap for saved responses.

## 11. Where to look for…

| I want to change… | Start here |
|---|---|
| how a request is turned into HTTP | `Core/Http/RequestBuilder.cs`, `RequestExecutor.cs` |
| `{{variable}}` rules | `Core/Variables/VariableResolver.cs` |
| what is persisted | `Core/Models/*`, `Core/Storage/JsonAppDataStore.cs` |
| Postman mapping | `Core/Postman/PostmanImporter.cs`, `PostmanExporter.cs` |
| response views / search / copy | `App/ViewModels/ResponseViewModel.cs` |
| colours and match marking | `Core/Http/JsonHighlighter.cs`, `App/Mvvm/ColouredTextBehavior.cs` |
| JSON tree | `Core/Http/JsonTreeBuilder.cs`, `JsonTreeNode.cs` |
| tabs and which request a tab saves to | `TabsViewModel.cs`, `RequestTabViewModel.cs`, `MainViewModel.Save*` |
| collections tree (rename/move/sort/filter/import) | `CollectionsViewModel.cs` + the tree in `MainWindow.xaml` |
| body type editors | `RequestEditorViewModel.cs`, Body tab in `MainWindow.xaml` |
| bulk edit for params and headers | `Core/Http/BulkEdit.cs`, `Presentation/ViewModels/RequestEditorViewModel.cs` |
| the one big layout | `Views/MainWindow.xaml` (sidebar left; request + response right) |
| why something is the way it is | `docs/adr/` (one file per decision) |
