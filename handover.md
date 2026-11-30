# Ghostman – handover

A baseline for whoever continues development: what exists, how it is built, how to work on it, and what is left.
Rewritten 2026-11-23 against `main` at `1720961` (PostgreSQL soak test merged); last updated 2026-11-25 against `main`
at `0d5cf21` (5.1 to 5.3 done; QA pass of 2026-11-25 and its six fixes merged).

Ghostman is a Postman-style HTTP client: a Windows desktop app in **WPF on .NET 10**, a sharing / sync server in
**ASP.NET Core** (PostgreSQL or a JSON file), and an **Avalonia** front end being started for macOS and Linux.
64 ADRs, ~2,070 tests, ~17,500 lines of C# source and ~26,500 of tests.

The two documents to read next: [`docs/plans/cloud-sync-accounts.md`](docs/plans/cloud-sync-accounts.md) (the
roadmap, phases 0–5, with what is done) and [`docs/adr/`](docs/adr) (one file per decision; the ADRs are the law).

---

## 1. Run, build, test

Requirements: Windows 10/11 for the WPF app, **.NET 10 SDK** (`global.json` pins SDK 10).

```bash
dotnet run --project src/Ghostman.App       # the WPF app (Windows)
dotnet run --project src/Ghostman.Desktop   # the Avalonia shell (any OS): your real data, WPF closed; features land in 5.3
dotnet run --project src/Ghostman.Server    # the sharing / sync server
dotnet build
dotnet test                                 # all four test projects, ~3 min
```

| Test project | Count (2026-11-24) | Runs on |
|---|---|---|
| `tests/Ghostman.Core.Tests` (Core + Server) | 1099 | Windows, Linux, macOS |
| `tests/Ghostman.Presentation.Tests` (view models) | 597 | Windows, Linux, macOS |
| `tests/Ghostman.Tests` (WPF only) | 247 | Windows |
| `tests/Ghostman.Desktop.Tests` (Avalonia headless) | 123 | Windows, Linux, macOS |

- **Close the running app before `dotnet build` / `dotnet test`**: it locks the output DLLs (MSB3021/MSB3027).
- PostgreSQL tests (`PgSharedStoreTests`, `PgSoakTests`) run only when a test database is configured:
  `GHOSTMAN_TEST_PG`, or a connection string in `%LOCALAPPDATA%\Ghostman\test-pg.txt` (rebuild after adding it).
  Each test uses its own schema and drops it.
- **CI** (`.github/workflows/ci.yml`) runs Core, Presentation and Desktop tests on three OSes and the WPF tests on Windows.
  The Actions quota is exhausted until **1 Dec 2026**: merge on local `dotnet test`, cancel runs that start.
- Real-window checks and manual runs: point `GHOSTMAN_DATA` (one data file, profiles off) or `GHOSTMAN_HOME`
  (a scratch profile root) at a scratch folder so autosave never touches your own data. `GHOSTMAN_SHARING` points
  at a `sharing.json`.

## 2. Solution layout

```
src/Ghostman.Core          net10.0  UI-free logic. Package: Jint (ADR 0035), nothing else.
  Models/  Http/  Variables/  Postman/  Scripting/  Storage/  Sharing/  Security/
src/Ghostman.Presentation  net10.0  all UI logic (view models). Package: CommunityToolkit.Mvvm (ADR 0045).
src/Ghostman.App           net10.0-windows  WPF views, assembly "Ghostman". Packages: AvalonEdit, WebView2.
  Views/  Mvvm/ (converters, behaviours, ThemeManager)  Themes/  Http/  Storage/  App.xaml.cs (composition root)
src/Ghostman.Server        net10.0  ASP.NET Core sharing / sync server. Packages: JwtBearer, Npgsql.
src/Ghostman.Desktop       net10.0  Avalonia front end: shell (Shell.cs composition root, Themes/, Views/MainWindow), tab strip, editors,
                                    Storage/ (DPAPI, Keychain, Secret Service key stores). Avalonia 11.3.23, AvaloniaEdit 11.4.1, ProtectedData (ADRs 0058, 0059).
tests/…                    see the table in section 1
docs/adr/                  0001..0062 (0039 and 0040 each have two files: numbers collided, both are valid)
docs/plans/                cloud-sync-accounts.md – the roadmap
docs/legal/                terms of service and privacy policy (ADR 0052)
qa/                        CHARTER.md, tools (ui.ps1, echo-server.ps1, issues.ps1), reports/ (git-ignored runs)
.claude/agents/qa-engineer.md  the QA agent
```

Rules of thumb (ADR 0001, 0032): logic goes in **Core**, UI state in a **view model** in Presentation (one per
feature, wired in `MainViewModel`, which holds no feature logic). Views stay thin. Dialogs, file pickers and the
clipboard reach view models as **delegates the window sets** (`Ask…`, `Confirm…`, `SetClipboardText`); tests set
fakes. Depend on an interface only at an I/O boundary (`IAppDataStore`, `ISharingClient`, `ISharedStore`).
New packages in `src` need an ADR.

## 3. How it fits together

**Send path.** `RequestEditorViewModel` edits a working copy (`RequestDef.Clone()`) → `MainViewModel.SendAsync(tab)`
→ `ScriptedRequest` (collection, folder, then request pre-request scripts in Jint) → `RequestExecutor` →
`RequestBuilder.Build` (variables from environment → collection → globals, params, headers, inherited auth, body)
→ `HttpClient` (or the WebView2 fallback for Cloudflare challenges, ADR 0043) → `ResponseResult` (body kept exactly
as received; failures are a result, never an exception) → post-response scripts and tests → the tab that sent it →
history (the request as sent, cap 100).

**Tabs.** `TabsViewModel` owns `RequestTabViewModel`s (editor, response, origin, own Send/Cancel). Open tabs, unsaved
edits and window state are remembered (ADR 0011). Closing must move the selection before removing the tab.
In Desktop a question ("close with unsaved changes?") cannot block: the view answers "not now", shows an async
`MessageDialog`, and on Yes runs the force action (ADR 0059, amendment 1). Every later port that asks uses this.

**Persistence (ADR 0022, 0028–0031).** `JsonAppDataStore` autosaves `data.json` a few seconds after a change through
`SafeMove` (write, then atomic move with retry). The file carries a schema version; migrations run with a backup
first and a newer file is refused. Every collection, environment, folder, request and saved response has a stable
id; tabs and the active environment reference ids. Secrets (passwords, tokens, keys, secret variables) are
encrypted with a key in `data.json.key` that only this Windows user can read (DPAPI). `DataLock` keeps one
instance per data file.

**Profiles and accounts (ADR 0030, 0033, 0034).** `Profiles` + `accounts.json`: the local profile at the root, one
folder per account under `accounts\<key>\`. Sign-in is generic OIDC with PKCE on a loopback port (`OidcSignIn`,
ports `OidcSignIn.DefaultPorts`); the refresh token lives encrypted in `session.json` beside the data file.
The account menu in the sidebar switches profile, adds an account and signs out (keep or remove the folder).
Sharing is configured by `%APPDATA%\Ghostman\sharing.json`; without it the app contacts no server.

**Sync (ADR 0020, 0049, 0053–0057).** Two engines in Core, one protocol (`/v1`, idempotent pushes with receipts,
unknown fields kept):
- `CollectionSync` – shared collections (requests, folders) between members; invites with Accept / Decline,
  "changed by" marks, Keep mine / Take theirs.
- `WorkspaceSync` – the signed-in user's **personal workspace** scope: collections, folders, requests,
  environments and globals across their own devices. Secret values are blanked on the wire and kept per device.
  Anti-wipe guard: an empty or quarantined local store never deletes server data. First sign-in asks merge /
  replace / keep local (backup first). Conflicts cover every item kind and keep the losing version recoverable.
  A pre-upload `TokenScanner` can warn about literal tokens before a push.
- Both handle full resync after tombstone compaction, a restored (older) server, backoff on errors and 429s, the
  server's kill switch (503) and minimum client version (426).
`SharingViewModel` drives both on a 5 s timer and right after Save.

**Server (ADR 0046, 0049–0053).** `ISharedStore` with `SharedStore` (JSON file) and `PgSharedStore` (PostgreSQL 16+,
migrations under `Migrations/`, run at start-up). Issuer allow-list (`Auth:Issuers`), users keyed on issuer +
subject. Quotas and caps, per-user rate limits, append-only audit table, logs without bodies, `GET /health`,
`GET /v1/status`, kill switch, account export (`GET /v1/account/export`) and delete with ownership transfer
(`DELETE /v1/account`). CLI: `backup <file>`, `restore <file>`, `compact-tombstones [--days n]`.

**Editors (ADR 0019, 0042).** Multi-line editors are AvalonEdit; colours come from Core / Presentation tokens
(`JsonHighlighter`, `ScriptSyntax`, `ColouredText`) painted by a view-side `SpanColorizer`. Single-line fields with
`{{variables}}` use the WPF `VariableTextBox`. The Avalonia spike ports both (ADR 0058).

## 4. Feature inventory

The user-facing list is in [`README.md`](README.md); the QA view, with Postman's behaviour as baseline, in
[`qa/CHARTER.md`](qa/CHARTER.md). In short: tabs, request builder (params, headers, bulk edit, path variables,
body types incl. multipart files, beautify), auth (inherit, bearer, basic, API key, OAuth 1.0/2.0, Digest, AWS SigV4, NTLM, Hawk) with collection / folder
inheritance, variable scopes with highlighting / autocomplete / hover, scripts and tests (Jint, `gm` with `pm`
alias, Chai assertions, CryptoJS), response viewer (pretty / raw / tree, find, saved responses), cookies (session),
code generation, cURL paste, Postman collection and environment import / export, folders with drag and drop,
history, settings, themes (system / light / dark plus named themes), pane layout, Cloudflare fallback, sharing,
accounts and personal sync.

## 5. Data model – things that are easy to get wrong

- `RequestDef.Clone()` copies only the editable parts and drops `SavedResponses`; `Duplicate()` is the deep copy.
  `Collections.Overwrite` hands the stored responses to the replacing copy.
- `Raw` must stay the first `BodyType` value: old data without `BodyType` loads as Raw.
- Response bodies are stored as received; views indent on demand. `SavedAt` is UTC.
- A sync item (`ISyncItem`: collection, folder, request, environment, globals) carries `Revision`, `SyncedHash` and
  a content hash; it is dirty when the hash differs from `SyncedHash`. Secret variables never enter the hash or the
  wire. Changing what goes into a content hash makes every item look dirty on every device – avoid.
- Requests and folders keep unknown JSON properties (`[JsonExtensionData]`) and send them back unchanged.
- A schema change needs a migration step in `DataMigrations` and a new corpus file in
  `tests/Ghostman.Core.Tests/Corpus` (the corpus test opens every historical shape).

## 6. Testing – approach and gotchas

- Core logic and view models are tested without a window. `tests/Ghostman.Tests/UiHarness.cs` shows the real WPF
  window off-screen (STA thread) for what needs WPF; `RealWindowChecks.cs` drives full workflows (its 5 MB
  benchmark has relaxed limits for a busy machine).
- Sync is tested by `SyncInvariantsTests` (the invariants in plan section 9) and a seeded multi-client
  `SyncSimulator` with drop / duplicate / reorder / crash faults; `CanarySecretTests` proves a secret never
  leaves the device; `PgSoakTests` runs many clients against PostgreSQL.
- Hit-test with `Window.InputHitTest`, never `VisualTreeHelper.HitTest` (it ignores `Visibility` and
  `IsHitTestVisible`).
- Tests that drive `MainViewModel` stay on one thread: WPF `CollectionView`s throw on cross-thread changes.
- Line endings: indented JSON uses CRLF on Windows; normalise before comparing. Source files must be UTF-8.
- UI Automation finds controls by `AutomationId` = `x:Name`; `qa/tools/ui.ps1` wraps it (`Dump-Ui` lists them).
- Avalonia tests use `Avalonia.Headless.XUnit` (`[AvaloniaFact]`). **Show the window** (`window.Show()`) and assert on
  what is drawn: tests that only constructed controls passed while the real window was blank (ADR 0058, lessons).
  Raising `Button.ClickEvent` does not run a bound command (run the command); give the test shell a fixed key
  (`TestShell.TestKey`) or the startup warning dialog appears; await `MainWindow.CloseQuestions` after answering a dialog.

## 7. Working agreement (from `CLAUDE.md`)

- Never commit or push to `main` unless explicitly asked; work on `feature/<topic>` and merge through a PR.
- Per change: ADR for architecture decisions (`/senior-architect`), smallest working change (`/ponytail:ponytail`),
  xUnit tests in the matching test project (`/csharp-xunit`), WPF / XAML via `/wpf-best-practices`.
  A PR is ready when `dotnet test` passes **and the real window was exercised**.
- Release or big batch: run the `qa-engineer` agent against `qa/CHARTER.md`; keep the charter current.
  The last QA run was 2026-11-25 over both front ends (report: `qa/reports/2026-11-25-1016/report.md`, git-ignored;
  artifacts on branch `qa-artifacts/2026-11-25-1016`). It filed #181-#186 (one S2, four S3, one S4), all fixed the same
  day (PRs #187-#192), and the charter was updated (#193). Not covered: sign-in and sync (no Auth0 tenant), anything
  needing a real keyboard or mouse (context menus, drag and drop, shortcuts, cURL paste), macOS / Linux.

## 8. Lessons from the build (read before touching the same areas)

1. Anything overlaid on a control needs `IsHitTestVisible="False"` – an empty overlay once swallowed every
   wheel notch of the response tree.
2. `TabControl` throws when its selected tab is removed – change the selection first.
3. `ScrollViewer` measures children with infinite height: an editor inside one needs a bound `Height` plus
   `MinHeight` or it loses its own scrollbars (ADR 0040).
4. `await` after a send continues on the UI thread in the app but not in tests.
5. Upload file streams are owned by the request message; dispose it so files are not left locked.
6. A broad `git checkout -- .` once discarded uncommitted work; restore single files explicitly.
7. A single `SavedResponse` written by commit `f9e285a` is lost by every later version – recorded in
   `DataCorpusTests.KnownLosses` (ADR 0028).
8. Saves on Windows can fail transiently (antivirus, indexer): `SafeMove` retries the final move.
9. Avalonia: a subclassed templated control needs `StyleKeyOverride`, a popup made in code needs to be a logical
   child, and theme brushes must be looked up with the theme variant and re-applied on a theme switch (ADR 0058).
10. Avalonia dialogs do not block like WPF's `MessageBox`: synchronous view-model questions are answered "not now"
    and replayed after the async dialog (ADR 0059, amendment 1). Context-menu `Opening` did not fire in headless
    tests and a `ControlTheme` could not resolve a `vm:` type: build such menus in code with bindings.
11. Avalonia accessibility is not automatic: AvaloniaEdit's editor has no automation peer, the tree item peer has no
    ExpandCollapse / SelectionItem, and a `TextBox` with `PasswordChar` gives its text to UI Automation. Desktop's
    `Views/Accessibility.cs` adds them (#185); new controls need a check through UI Automation, not only a headless test.
12. Layout tests must let the window lay out between steps the user does one after another (open a tab, then type
    into it): a test that does everything before the first layout pass hid #184 in both apps.

## 9. What is left

Status against the plan (details and ADR links in `docs/plans/cloud-sync-accounts.md`). Every remaining item, with
acceptance criteria and a suggested order, is written up as requirements in
[`docs/plans/remaining-requirements.md`](docs/plans/remaining-requirements.md).

**Steps 5.1 and 5.2 are done** (ADRs 0058, 0059). The Avalonia app opens the same profiles and data file as WPF
(never both at once: the data lock refuses the second), with the Windows key so secrets survive. Seven themes,
stacked / side-by-side layout, placement and split remembered, and a real request can be sent. **5.3 tabs is done**
(PR #171): tab strip, + and open-tabs drop-down, tab menu, Ctrl+T / Ctrl+W / Ctrl+Alt+W, the close question. **5.3 request editor is done**
(ADR 0060): Params, Headers, Path Variables grids (`KeyValueGrid`), Bulk edit, Authorization tab (Inherit context note, Basic password Show toggle), Body tab (Raw, Beautify, UrlEncoded, FormData with file picker), Scripts tab (Pre-request, Post-response `CodeEditor`s), Save (Ctrl+S, silent overwrite for stored) and Save As (Ctrl+Shift+S, collection/folder dialog), breadcrumb with inline name edit, and cURL paste in the URL box. **5.3 response viewer is done**
(ADR 0061): Status line coloured by HTTP status class and 'via Edge' notice, Body with Pretty/Raw/Tree views, syntax colouring, Copy, Export, Find in body with wrap/count/next/prev, collapsible JSON tree (capped at 5,000 nodes), Headers tab, Cookies tab (session jar with count badge, delete selected, delete all), Test results tab (PASS/FAIL badges, script error notice), Console tab (warn/error log colouring), saved responses (save, rename via modal prompt, delete), virtualized 5 MB rendering in sub-second, and screen-reader live announcements (#142). **5.3 collections tree and history is done**
(ADR 0062): Sidebar Collections tab with real-time case-insensitive filtering, auto-expanding matches, count summary, Esc to clear; Collections TreeView with heterogeneous DataTemplates for collections (shared badge), nested folders, requests with HTTP method colour (MethodBrush), and saved responses (e.g. badge); full context menus for every node type (new folder, rename, duplicate, sort requests, settings, share, export, delete with confirmation #47); DeleteCollectionDialog requiring exact name typing; native drag-and-drop (TreeDragDrop) reordering and moving requests/folders; "+ New" drop-down menu with Request, Folder in... (per collection), Collection, Environment; Postman v2.0/v2.1 import/export; History tab listing newest first (cap 100) and opening requests in tabs; ParentSettingsDialog and VariablesGrid for collection/folder auth, scripts, and variables (ADR 0036); and empty states for collections, filtered collections, and history.
**5.3 environments and variables is done**: the sidebar picker (x goes back to "No environment", #55), Quick Look
(three scopes, secrets masked, copy), the Environments dialog (Rename / Export / Delete, Import, Globals, Esc closes) and a
variables dialog for globals and collection variables (`MainWindow.Environments.cs`, `EnvironmentDialog`, `VariablesDialog`).
**5.3 settings is done**: `SettingsDialog` (General and Appearance, as WPF) from the ⚙ beside the theme picker; editor
font, size and wrap are app resources that every Desktop code editor reads (style in `App.axaml`).
**5.3 cookies and code dialog is done**: the cookie jar is the response's Cookies tab (ADR 0061); `CodeDialog` opens from
</> beside Send.
**5.3 sharing and account is done**: `Shell.cs` turns sharing on from sharing.json as WPF does; account menu (restart in
`App.axaml.cs`), sign-in and status, invites, conflicts, changed-by notice, `ShareDialog`, sync every 5 s
(`MainWindow.Sharing.cs`). The account questions are async in Presentation (ADR 0059, amendment 2). Not checked: a real
sign-in (no Auth0 tenant yet). The three phase-4 dialogs followed in both front ends. The Edge fallback is in Desktop on Windows (ADR 0064);
on macOS the key is in the Keychain and on Linux in the Secret Service through `secret-tool` (ADR 0063; tested with
fakes only, no Secret Service means session-only). Not checked by hand:
macOS / Linux, screen-reader names.

**Phase 5 (cross-platform), now in 5.3:** one feature per PR against the charter, each replacing a shell
placeholder; the checklist is in the plan (tabs, request editor, response viewer, collections tree and history,
environments and variables, settings, cookies and code dialog, sharing and account, the macOS / Linux key stores and the Edge fallback done:
5.3 is complete); 5.4 cross-platform UI test driver (done, ADR 0065); 5.5
packaging, signing, notarisation, updates (done, ADR 0066: `packaging/`, `.github/workflows/release.yml`, and in-app GitHub Releases update check; signing/notarisation activates once CI secrets are configured); 5.6 retire WPF.

**Open from earlier phases:**
- **Phase 4 dialogs are in both windows** (2026-11-24): the first-sync question (Yes merge / No replace / Cancel keep
  local), the token warning before an upload, and the recoverable versions list with Restore. Texts live in
  `SharingViewModel` (`FirstSyncQuestion`, `TokenLeakMessage`). Not yet seen with a real sign-in.
- **Phase 4 rollout:** the plan says behind a flag, two weeks of dogfood, opt-in beta. There is no flag: personal
  sync starts for anyone signed in with a `sharing.json`.
- **2.3 (c) "Sign out everywhere":** not built; needs the broker's management credentials on the server.
- **2.4 built-in service address:** not built; `sharing.json` is still required. Hosting is decided (ADR 0070,
  Azure App Service + PostgreSQL Flexible Server); deploy with `docs/deploy/azure.md` to get the address.
- **2.1 loopback-port check** against the real Auth0 tenant: not run (tenant not confirmed to exist).
- **3.1 step 3, import command for a JSON store into PostgreSQL:** not built (server CLI has backup, restore,
  compact-tombstones only).
- **Before real users:** security review, issuer host name (Q8), hosting region in the privacy policy (Q3),
  a QA agent pass over sync and accounts once a sign-in service exists.
- **Open GitHub issues (21 on 2026-11-25), all from earlier QA runs:**
  - Confirmed fixed by the 2026-11-25 run, to be closed by the owner: #45 (tab strip on one line), #58 (secrets
    encrypted at rest and masked; export not retested), #68 (server size caps and 429), #142 (screen readers in WPF;
    Desktop fixed by #185).
  - Still reproducible: #36 (no default User-Agent / Accept), #46 (screen-reader names, e.g. UrlBox and MethodPicker
    in both apps), #48, #52, #53, #54, #59, #118, #121, #122; #55 is fixed in Desktop but still open in WPF.
  - Not retested (need context menus or a real paste): #47, #56, #57, #119, #120. #60 tracks the known gaps.
- **Desktop differences from WPF the QA run recorded but did not file** (cosmetic): no title-bar icon, Settings has
  no Close button, "No response yet" not drawn before the first send, code-fold markers bright in Dark, no
  collapse-sidebar button. The look itself now follows WPF (`Themes/Styles.axaml`: tonal buttons, palette accent,
  underline tabs, ruled tables; outline icons are `Views/Icon.cs` geometries, since macOS / Linux have no Segoe icon
  font). The theme is picked in Settings only, as in WPF. Fluent reads the system accent statically, so the accent
  of each control is set by a style there, not by a `SystemAccentColor` resource.

**Deliberately not done (plan section 12):** secret sync (R1), push notifications instead of polling (R2),
field-level merge (R3), viewer role / version history (R4), SQLite local store (R5), per-device sign-out (R6).
Product gaps vs Postman: binary bodies, collection runner, mock server,
WebSocket / gRPC, persistent cookies, response preview, proxy settings, `gm.sendRequest`.

## 10. Where to look for…

| I want to change… | Start here |
|---|---|
| how a request is turned into HTTP | `Core/Http/RequestBuilder.cs`, `RequestExecutor.cs` |
| scripts and tests | `Core/Scripting/ScriptRunner.cs`, `ScriptedRequest.cs` |
| `{{variable}}` rules and scopes | `Core/Variables/VariableResolver.cs`, `VariableScope.cs` |
| what is persisted, migrations, secrets | `Core/Models/*`, `Core/Storage/JsonAppDataStore.cs`, `DataMigrations.cs`, `Secrets.cs` |
| profiles, accounts, sign-in | `Core/Storage/Profiles.cs`, `Core/Sharing/OidcSignIn.cs`, `Presentation/ViewModels/AccountViewModel.cs` |
| sync engines | `Core/Sharing/CollectionSync.cs`, `WorkspaceSync.cs`, `HttpSharingClient.cs` |
| sync UI, conflicts, status | `Presentation/ViewModels/SharingViewModel.cs`, sync strip in `App/Views/MainWindow.xaml` |
| the server | `Server/ServerApp.cs` (routes), `PgSharedStore.cs`, `SharedStore.cs`, `Program.cs` (CLI) |
| Postman mapping | `Core/Postman/*` |
| response views | `Presentation/ViewModels/ResponseViewModel.cs` |
| editors and colours | `Core/Http/JsonHighlighter.cs`, `Core/Scripting/ScriptSyntax.cs`, `App/Views/SpanColorizer.cs` |
| the Avalonia port | `src/Ghostman.Desktop` (`Shell.cs`, `Views/MainWindow.axaml`, `Themes/`), ADRs 0058, 0059 |
| the main layout | `App/Views/MainWindow.xaml` |
| why something is the way it is | `docs/adr/` |
