# Ghostman – handover

A baseline for whoever continues development: what exists, how it is built, how to work on it, and what is left.
Rewritten 2026-11-23 against `main` at `1720961` (PostgreSQL soak test merged); last updated 2026-12-22 against `dev`
at `64ab633` (GraphQL client ADR 0094, gRPC requests ADR 0080, multi-provider AI with HTTP APIs and local CLI agents ADR 0093, dependency injection at the composition roots ADR 0092, script `require` modules ADR 0091, local mock server, Postman docs round-trip, collection-level auth & scripts sync, Teams, RBAC, SMTP invites, live team switcher with tab closing on switch, team ownership transfer, inline account removal, dialog and sidebar UI polish, AI documentation, AI test generator & runner, per-request settings, persistent cookies, proxy/certificates, HTML preview, dynamic variables, URL↔Params sync, Collection Runner, `gm.sendRequest`, Binary body).

Ghostman is a Postman-style HTTP client: a cross-platform desktop app in **Avalonia on .NET 10** (`src/Ghostman.Desktop`, WPF retired in RQ-5.6) and a sharing / sync server in **ASP.NET Core** (`src/Ghostman.Server`, PostgreSQL or a JSON file, hosted on Azure App Service).
96 ADRs (98 files), 2,896 tests. Latest release: **v1.4.0** (2027-01-02).

The two documents to read next: [`docs/plans/cloud-sync-accounts.md`](docs/plans/cloud-sync-accounts.md) (the
roadmap, phases 0–5, with what is done) and [`docs/adr/`](docs/adr) (one file per decision; the ADRs are the law).

---

## 1. Run, build, test

Requirements: Windows 10/11, macOS 13+, or Linux, and **.NET 10 SDK** (`global.json` pins SDK 10).

```bash
dotnet run --project src/Ghostman.Desktop   # the desktop app (Windows, macOS, Linux)
dotnet run --project src/Ghostman.Server    # the sharing / sync server
dotnet build
dotnet test                                 # all three test projects
```

| Test project | Count (2026-12-22) | Runs on |
|---|---|---|
| `tests/Ghostman.Core.Tests` (Core + Server) | 1853 | Windows, Linux |
| `tests/Ghostman.Presentation.Tests` (view models) | 780 | Windows, Linux |
| `tests/Ghostman.Desktop.Tests` (Avalonia headless) | 263 | Windows, Linux |

- `Ghostman.slnx` opens in Visual Studio 2022 17.14 or later, or a current Rider. `nuget.config` restores from nuget.org only, so a private feed on your machine is not used.
- **Close the running app before `dotnet build` / `dotnet test`**: it locks the output DLLs (MSB3021/MSB3027).
- PostgreSQL tests (`PgSharedStoreTests`, `PgSoakTests`) run only when a test database is configured:
  `GHOSTMAN_TEST_PG`, or a connection string in `%LOCALAPPDATA%\Ghostman\test-pg.txt` (rebuild after adding it).
  Each test uses its own schema and drops it.
- **CI** (`.github/workflows/ci.yml`) runs Core, Presentation and Desktop tests in a parallel matrix on Windows and Linux. **macOS CI is paused since 2026-12-31** (BL-01): GitHub's slow macOS runners failed a different timing-sensitive test on most runs, so macOS is untested unless `cross-platform-qa.yml` is started by hand. macOS packaging is switched off in `release.yml` too; when on, it uses `macos-26-intel`, because `macos-latest` (arm64) had no free runners on 2026-12-22; Apple silicon is therefore not tested in CI until that is switched back. `.github/workflows/cross-platform-qa.yml` runs cross-platform QA, and `.github/workflows/release.yml` builds and packages per OS.
- **Release**: merge `dev` into `main` through a pull request (CI runs there), then push an annotated `vX.Y.Z` tag on `main`. The tag sets the version, and `release.yml` publishes the packages, `SHA256SUMS.txt` and the changelog.
- Real-window checks and manual runs: point `GHOSTMAN_DATA` (one data file, profiles off) or `GHOSTMAN_HOME`
  (a scratch profile root) at a scratch folder so autosave never touches your own data. `GHOSTMAN_SHARING` points
  at a `sharing.json`.

## 2. Solution layout

```
src/Ghostman.Core          net10.0  UI-free logic. Packages: Jint (ADR 0035), Google.Protobuf, Grpc.Net.Client, Grpc.Reflection (ADR 0080), GraphQL-Parser (ADR 0094).
  Models/  Http/  Variables/  Postman/  Scripting/  Storage/  Sharing/  Security/  Ai/  Grpc/  GraphQL/  Mock/
src/Ghostman.Presentation  net10.0  all UI logic (view models). Package: CommunityToolkit.Mvvm (ADR 0045).
src/Ghostman.Server        net10.0  ASP.NET Core sharing / sync server (`LegalPages.cs`, `ServerApp.cs`, `TeamRbac.cs`, `InviteEmailSender.cs`, stores, `Migrations/001..008`). Packages: JwtBearer, Npgsql, Microsoft.Bcl.Cryptography (ADR 0085).
src/Ghostman.Desktop       net10.0  Avalonia desktop app: shell (`Shell.cs` composition root, `Themes/`, `Views/MainWindow`), tab strip, editors (`CodeEditor`, `VariableTextBox`, `MarkdownView`),
                                    `Storage/` (DPAPI, Keychain, Secret Service key stores), `UiDriver` (ADR 0065). Avalonia 11.3, AvaloniaEdit 11.4, ProtectedData, WebView2, Microsoft.Extensions.DependencyInjection (ADRs 0058, 0059, 0064, 0092).
packaging/                 Windows (Inno Setup; Microsoft Store MSIX, ADR 0097), macOS (.app/.dmg), Linux (.deb/AppImage) packaging scripts (ADR 0066).
tests/…                    see the table in section 1
docs/adr/                  0001..0095 (0039 and 0040 each have two files: numbers collided, both are valid)
docs/deploy/               azure.md – Azure App Service & Neon PostgreSQL deployment runbook (ADRs 0070, 0099)
docs/plans/                cloud-sync-accounts.md (roadmap) and remaining-requirements.md (requirements & milestones)
docs/legal/                terms of service and privacy policy (ADR 0052, served at `/legal/terms` & `/legal/privacy`)
qa/                        CHARTER.md, tools (ui.ps1, echo-server.ps1, issues.ps1), reports/ (git-ignored runs)
.claude/agents/qa-engineer.md  the QA agent
```

Rules of thumb (ADR 0001, 0032): logic goes in **Core**, UI state in a **view model** in Presentation (one per
feature, wired in `MainViewModel`, which holds no feature logic). Views stay thin. Dialogs, file pickers and the
clipboard reach view models as **delegates the window sets** (`Ask…`, `Confirm…`, `SetClipboardText`); tests set
fakes. Depend on an interface only at an I/O boundary (`IAppDataStore`, `ISharingClient`, `ISharedStore`,
`IAiClient`, `IAiProvider`, `IOAuth2TokenClient`, `IFileSystem`, `IMockServer`).
New packages in `src` need an ADR.

**Wiring (ADR 0092).** Desktop's `Shell.cs` builds one `ServiceCollection` that registers every I/O service
(`IAppDataStore`, `RequestExecutor`, `ISignIn`, `ISharingClient`, the AI client and providers, `IUpdateChecker`,
`IOAuth2TokenClient`, `IFileSystem`, `CookieJarStore`, `Func<Collection, IMockServer>`, `PreviewFiles`, `MainViewModel`);
`Shell.Dispose()` disposes the provider, then releases `DataLock`. Core and Presentation take constructor arguments
only and reference no DI package. View models must not `new` a service that owns an `HttpClient`; take it from the
root. The server registers `ISharedStore` and the issuer list in `builder.Services` and injects them into routes.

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
The account menu in the sidebar switches profile, removes added accounts inline, adds an account and signs out (keep or remove the folder).
The hosted service configuration is built in (`SharingConfig.Hosted`, ADR 0033 / ADR 0070); `%APPDATA%\Ghostman\sharing.json` (or `GHOSTMAN_SHARING`) overrides it for self-hosting.

**Sync & Teams (ADR 0020, 0049, 0053–0057, 0071–0074, 0089–0090).** Two engines in Core, one protocol (`/v1`, idempotent pushes with receipts,
unknown fields kept):
- `CollectionSync` – shared collections (requests, folders) between members and teams; invites with Accept / Decline,
  "changed by" marks, Keep mine / Take theirs.
- `WorkspaceSync` – the signed-in user's **personal workspace** scope: collections, folders, requests,
  environments and globals across their own devices. Secret values are blanked on the wire and kept per device.
  Anti-wipe guard: a quarantined local store, or an empty one that has never synced, never deletes server data. First sign-in asks merge /
  replace / keep local (backup first). Conflicts cover every item kind and keep the losing version recoverable.
  A pre-upload `TokenScanner` can warn about literal tokens before a push.
- Both handle full resync after tombstone compaction, a restored (older) server, backoff on errors and 429s, the
  server's kill switch (503) and minimum client version (426).
- **Teams & RBAC (`TeamsViewModel`, `TeamRbac`, `InviteEmailSender`):** create teams, invite members by email with role assignment (optional SMTP delivery), manage custom roles in Settings > Team Roles, share collections with teams, and switch live in-app between **All workspaces**, **Personal**, or a specific **Team** (`ActiveTeamId` in `UiState`, ADR 0089).
`SharingViewModel` drives sync on a 5 s timer and right after Save.

**Server (ADR 0046, 0049–0053, 0071–0074).** `ISharedStore` with `SharedStore` (JSON file) and `PgSharedStore` (PostgreSQL 16+,
migrations under `Migrations/`, run at start-up). Issuer allow-list (`Auth:Issuers`), users keyed on issuer +
subject. Role tables for team roles (`TeamRbac`, ADR 0098), optional SMTP invites (`InviteEmailSender`). Quotas and caps, per-user rate limits, append-only audit table, logs without bodies, `GET /health`,
`GET /v1/status`, kill switch, account export (`GET /v1/account/export`) and delete with ownership transfer
(`DELETE /v1/account`). CLI: `backup <file>`, `restore <file>`, `import <store.json>` (JSON store into an empty PostgreSQL database, ADR 0046), `compact-tombstones [--days n]`.

**AI (ADRs 0087, 0088, 0093).** Two layers in `Core/Ai`. `AiClient` (`IAiClient`) owns the seven tasks (explain
response, generate tests, request tests, request docs, folder and collection overviews, request from a prompt), the
prompts (`AiPrompts`), header masking and `TokenScanner.Redact`, so nothing secret reaches any provider. An
`IAiProvider` only sends a prompt and returns text: `GeminiProvider` (falls back to another model on 429/503),
`OpenAiCompatibleProvider` (`/v1/chat/completions` with a base URL: OpenAI, Ollama, OpenRouter, Groq, DeepSeek,
LM Studio, vLLM) and `AnthropicProvider` share the root `HttpClient`; `CliAgentProvider` runs `claude`, `gemini`,
`codex` or a custom command through `IAiCliRunner` (`ProcessStartInfo.ArgumentList`, never a shell; prompt on stdin; `claude` runs with `--safe-mode`;
timeout and cancellation). `AiProviderFactory` picks the provider from `AiSettings.ActiveProvider`. `AiSettings`
replaces `GeminiApiKey` / `GeminiModel` (migrated on load); every key is encrypted at rest, and `GEMINI_API_KEY`,
`OPENAI_API_KEY` and `ANTHROPIC_API_KEY` are used when no key is saved. Every AI feature goes through `IAiClient`, batch
documentation and tests included, so all of them use the selected provider. Settings > AI Provider has the picker and "Test connection" (`GeminiViewModel`).

**Script modules (ADR 0091).** `require` accepts only `lodash`, `moment`, `crypto-js`, `uuid` and `cheerio` (slim),
bundled as ESM under `Core/Scripting/Vendor/` and embedded. Each is parsed once per process and imported only when a
script asks for it, with a per-run cache. `uuid` and `crypto-js` get random bytes from a private `ghostman:rng` module
(`RandomNumberGenerator`, 1 MB per run); there is no global `crypto`. Anything else throws a clear "not supported"
error with the line number.

**Editors (ADR 0019, 0042, 0058).** Multi-line editors are AvaloniaEdit (`CodeEditor`); colours come from Core / Presentation tokens
(`JsonHighlighter`, `ScriptSyntax`, `ColouredText`) painted by `SpanColorizer`. Single-line fields with
`{{variables}}` use `VariableTextBox` in `Ghostman.Desktop`, and Markdown documentation renders in `MarkdownView`.

## 4. Feature inventory

The user-facing list is in [`docs/features.md`](docs/features.md); the QA view, with Postman's behaviour as baseline, in
[`qa/CHARTER.md`](qa/CHARTER.md). In short: tabs, request builder (URL ↔ params two-way sync, headers, bulk edit, path variables,
body types incl. multipart files and binary, GraphQL client ADR 0094, beautify, per-request settings ADR 0086, Markdown Docs tab ADR 0087), auth (inherit, bearer, basic, API key, OAuth 1.0/2.0, Digest, AWS SigV4, NTLM, Hawk) with collection / folder
inheritance, variable scopes + dynamic `{{$...}}` variables with highlighting / autocomplete / hover, scripts and tests (Jint, `gm` with `pm`
alias, `gm.sendRequest`, `setNextRequest`, Chai assertions, CryptoJS, `require` of `lodash` / `moment` / `crypto-js` / `uuid` / `cheerio` ADR 0091, script autocomplete), Collection Runner & AI Test Generator/Runner (ADR 0088), multi-provider AI assistant (HTTP APIs & local CLI agents, ADR 0093; explain response, generate tests, draft request, recursive collection/folder docs), response viewer (pretty / raw / tree / HTML preview ADR 0075, find, saved responses), cookies (session or encrypted persistent `cookies.json`, added or edited by hand, ADR 0077),
code generation, cURL paste, Postman collection and environment import / export, a default environment picked at every start, folders with drag and drop,
history, settings (General, Appearance, Proxy & Certificates/Custom CA ADR 0076, AI Provider ADR 0093, Team Roles; persisted on Ctrl+S / Cmd+S alongside Environments), themes (system / light / dark plus fourteen named themes, ADR 0048), pane layout, Cloudflare fallback, sharing, Teams & RBAC with live in-app team switcher (ADRs 0071–0074, 0089),
accounts and personal sync (server-side feature flag, ADR 0068).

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

- Core logic and view models are tested without a window. `tests/Ghostman.Desktop.Tests/TestShell.cs` exercises the Avalonia window off-screen with `Avalonia.Headless.XUnit`; real-window smoke checks run via `UiDriver` (ADR 0065) and `qa/tools/ui.ps1`.
- Sync is tested by `SyncInvariantsTests` (the invariants in plan section 9) and a seeded multi-client
  `SyncSimulator` with drop / duplicate / reorder / crash faults; `CanarySecretTests` proves a secret never
  leaves the device; `PgSoakTests` runs many clients against PostgreSQL.
- Line endings: indented JSON uses CRLF on Windows; normalise before comparing. Source files must be UTF-8.
- UI Automation / `UiDriver` finds controls by `AutomationId` = `x:Name` (`qa/tools/ui.ps1`).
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
  Recent QA runs:
  - 2026-11-25 over both front ends (report: `qa/reports/2026-11-25-1016/report.md`, git-ignored; artifacts on `qa-artifacts/2026-11-25-1016`). Filed #181–#186 (fixed in PRs #187–#192).
  - 2026-12-04 over areas 13 & 17 (RQ-4.6, `qa/reports/2026-12-04-1930/report.md`).
  - 2026-12-06 RQ-5.7 Windows charter & accessibility pass on `Ghostman.Desktop` (`qa/reports/2026-12-06-1141/report.md`; 1 minor S3 layout defect `QA-056` / #204). macOS and Linux passes remain open.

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
13. `ScriptRunner.DepthLimit` is 64, not 256: `cheerio`'s selector parser recurses deeply and overflowed the thread
    stack before Jint's limit was reached (ADR 0091). Do not raise it without a cheerio stress test.
14. `client ?? new GeminiClient()` (since removed) in a view model leaked an `HttpClient` per instance; the fallback is now the shared `AiClient.Default`. Services that own sockets come
    from `Shell.cs` and are disposed with the `ServiceProvider` (ADR 0092).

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
(ADR 0062): Sidebar Collections tab with real-time case-insensitive filtering, auto-expanding matches, count summary, Esc to clear; Collections TreeView with heterogeneous DataTemplates for collections (shared badge), nested folders, requests with HTTP method colour (MethodBrush), and saved responses (e.g. badge); full context menus for every node type (new folder, rename, duplicate, sort requests, settings, share, export, delete with confirmation #47); `TextPromptDialog` requiring exact name typing; native drag-and-drop (TreeDragDrop) reordering and moving requests/folders; "+ New" drop-down menu with Request, Folder in... (per collection), Collection, Environment; Postman v2.0/v2.1 import/export; History tab listing newest first (cap 100) and opening requests in tabs; `ParentSettingsView` (a tab) and VariablesGrid for collection/folder auth, scripts, and variables (ADR 0036); and empty states for collections, filtered collections, and history.
**5.3 environments and variables is done**: the sidebar picker (x goes back to "No environment", #55; its drop-down ends with Environment Settings, whose tab has a New Environment button above the list), Quick Look
(three scopes, secrets masked, copy), the Environments tab (Set as default, Rename / Export / Delete, Import, Globals; the default environment, `AppData.DefaultEnvId` from data version 22, wins over the last active one at start) and a
variables dialog for globals and collection variables (`MainWindow.Environments.cs`, `EnvironmentsView`, `VariablesDialog`).
**5.3 settings is done**: `SettingsView`, a tab (General and Appearance, as WPF) from the ⚙ beside the theme picker; editor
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
packaging, signing, notarisation, updates (done, ADR 0066: `packaging/`, `.github/workflows/release.yml`, and in-app GitHub Releases update check; signing/notarisation activates once CI secrets are configured; the Microsoft Store package, ADR 0097, activates once the `STORE_*` repository variables are set, see `docs/deploy/microsoft-store.md`); 5.6 retire WPF (done: `Ghostman.App` and `tests/Ghostman.Tests` removed).

**Open from earlier phases:**
- **Phase 4 rollout:** personal sync is gated **server-side per account** (`Sync:PersonalSyncEnabled` / `Sync:PersonalSyncUsers`, off by default, ADR 0068). QA pass `RQ-4.6` is done (2026-12-04). **Dogfood started 2026-12-09:** `main` (`5966dab`, PR #238) deployed to `ghostman-api` and `Sync__PersonalSyncUsers=akash.kelkar@amla.io` set in the App Service (it replaced the placeholder `alice@example.com,bob@example.com`). Still open: a real sign-in that shows `enabled: true` on `/v1/workspace/personal`, the rest of two weeks of dogfood (`RQ-4.5`), and the opt-in beta. The blockers to widening the allow-list are fixed and on `main` since PR #262 (2026-12-11): #228 (sync secrets, PR #258) and the server issues #230–#233 (PRs #255, #254, #260, #257). `main` at `aad60b7` (release v1.3.0) was deployed to `ghostman-api` on 2026-12-22, so those fixes are live (`/health` healthy, `/v1/status` ok, signed-out `/v1/workspace/personal` 401). Before widening the allow-list (or setting `*`), do one signed-in sync against it. Rollback: empty the setting, or `Sync__KillSwitch=true`.
- **Deploying the server:** `docs/deploy/azure.md` §5 from a clean `main` worktree. Since #232 `data/shared.json` is no longer tracked, and the published server trusts no issuer: it refuses to start in Production until `Auth__Issuers__0__Issuer` and `Auth__Issuers__0__Audience` are set in the App Service (`docs/deploy/azure.md`). The Linux App Service is `ghostman-api` in `rg-ghostman`, on the Free F1 plan with a Neon Free database in Singapore since 2027-01-02 (ADR 0099: 60 CPU minutes a day, cold starts, backups by hand); `az login` needs `--tenant 36ada831-cfb0-4e5f-96e3-5d961dc524c2` (the tenant requires MFA).
- **2.3 (c) "Sign out everywhere":** deferred post-launch (2026-12-05); needs the broker's management credentials on the server.
- **2.4 built-in service address:** **done** (`3cf6f7d`, `SharingConfig.Hosted` points to `https://ghostman-api.azurewebsites.net` and Auth0 tenant `dev-odfsvxv3n6n4zi14.us.auth0.com`, ADR 0070); `sharing.json` stays as an override for self-hosting.
- **2.1 loopback-port check:** **done** against the Auth0 tenant (`dd0950d`, 2026-11-26).
- **Launch gates (RQ-L1–L5):** **done** (security review 2026-12-04, region `indiasouthcentral` in `docs/legal/privacy.md`, issuer host confirmed 2026-12-05, PITR restore drill and kill switch verified 2026-12-01, `/legal/terms` and `/legal/privacy` served by `Ghostman.Server` and linked from sign-in).
- **Cross-platform QA & retiring WPF (`RQ-5.6`, `RQ-5.7`, `RQ-5.8`):** **done** (Windows charter & accessibility pass on `179c91e`, `QA-056` / #204 fixed; WPF retired in PR #206; `.github/workflows/cross-platform-qa.yml` run `47630025063` on `552e9f6` passed `Desktop.Tests`, `verify-real-window.ps1`, and unsigned packaging on `ubuntu-latest`, `macos-latest`, and `windows-latest`).
- **Earlier QA issues (2026-11-25):** all defects listed from earlier QA runs (#36, #45, #46, #47, #48, #52–#59, #68, #118–#122, #142) are fixed or confirmed fixed in `dev` (see `docs/plans/remaining-requirements.md` §8).
- **Desktop differences from WPF** (cosmetic): title-bar icon, Settings Close button, "No response yet", Dark fold
  markers and the collapse-sidebar button are **done** (PRs #222–#226). The look itself now follows WPF (`Themes/Styles.axaml`: tonal buttons, palette accent,
  underline tabs, ruled tables; outline icons are `Views/Icon.cs` geometries, since macOS / Linux have no Segoe icon
  font). Every menu and submenu item has an icon (`Icon.Named` in code; `MenuIconTests.AllHaveIcons` checks it), also Cut / Copy / Paste
  on text boxes. The theme is picked in Settings only, as in WPF. Fluent reads the system accent statically, so the accent
  of each control is set by a style there, not by a `SystemAccentColor` resource.

**Deliberately not done (plan section 12):** secret sync (R1), push notifications instead of polling (R2),
field-level merge (R3), viewer role / version history (R4), SQLite local store (R5), per-device sign-out (R6).
Product gaps vs Postman: #60 is closed and split into issues #240–#252. Shipped from that list: proxy & certificates (#240 / PR #239, ADR 0076), per-request settings (#241, ADR 0086: timeout, redirects, SSL), dynamic variables (#242: core `{{$guid}}`/`{{$timestamp}}` set shipped, `DynamicVariables.cs`; faker names not), persistent and hand-added cookies (#244, ADR 0077 `CookieJarStore`, `ManualCookies`), HTML Preview (#237 / #245, ADR 0075; Visualizer not), common script modules via `require` (#246, ADR 0091: `lodash`, `moment`, `crypto-js`, `uuid`, `cheerio`), local mock server (#250, ADR 0081), collection-level auth & scripts sync (#251, `b40983c`), Markdown / AI documentation (#252, ADR 0087, Postman round-trip in `ca9261c`), binary bodies, URL ↔ Query Params two-way sync, the collection runner, `gm.sendRequest`, and initial vs current variable values (#243, ADR 0095, schema version 29: `Variable.Initial` is what exports and sync carry). Still open: SSE (#247, ADR 0078), and WebSocket (#248, ADR 0079). Performance testing and reports (`BL-40`) are designed in ADR 0096 (proposed), not built. Shipped since: gRPC (#249, ADR 0080): the Core engine `Ghostman.Core.Grpc` (schema version 27) and the gRPC tab (`GrpcViewModel`, `GrpcView`, **New > Request > gRPC**; the Auth tab sends Bearer, Basic, API key and OAuth 2.0 as metadata; `.proto` text files and saved responses deferred), and the GraphQL client (ADR 0094): `Ghostman.Core.GraphQL` (schema version 28, `GraphQL-Parser`), `GraphQLViewModel` and `GraphQLView`; its WebSocket and SSE code serves GraphQL subscriptions only, so #247 and #248 stay open.
Also shipped: multi-provider AI with local CLI agents (ADR 0093), dependency injection at the composition roots (ADR 0092), AI Test Generator & Runner (ADR 0088) and Teams + RBAC + SMTP invites + live in-app team switcher (ADRs 0071–0074, 0089).
Security findings from 2026-12-09 (#228–#236) are all fixed and closed (PRs #253–#261).

## 10. Where to look for…

| I want to change… | Start here |
|---|---|
| how a request is turned into HTTP | `Core/Http/RequestBuilder.cs`, `RequestExecutor.cs` |
| scripts and tests | `Core/Scripting/ScriptRunner.cs`, `ScriptedRequest.cs`; `require` modules: `ScriptContextBridge.cs`, `ScriptCompletion.cs`, `Vendor/` (ADR 0091) |
| service wiring and disposal | `Desktop/Shell.cs` (`ServiceCollection`), `Server/ServerApp.cs` (`builder.Services`), ADR 0092 |
| `{{variable}}` rules and scopes | `Core/Variables/VariableResolver.cs`, `VariableScope.cs` |
| what is persisted, migrations, secrets | `Core/Models/*`, `Core/Storage/JsonAppDataStore.cs`, `DataMigrations.cs`, `Secrets.cs` |
| profiles, accounts, sign-in | `Core/Storage/Profiles.cs`, `Core/Sharing/OidcSignIn.cs`, `Presentation/ViewModels/AccountViewModel.cs` |
| sync engines | `Core/Sharing/CollectionSync.cs`, `WorkspaceSync.cs`, `HttpSharingClient.cs` |
| sync UI, conflicts, status, teams | `Presentation/ViewModels/SharingViewModel.cs`, `TeamsViewModel.cs`, `Desktop/Views/MainWindow.Sharing.cs`, `TeamsView.axaml` |
| Multi-provider AI, docs, test runner | `Core/Ai/` (`IAiProvider.cs`, `IAiClient.cs`, `AiPrompts.cs`, `AiProviderFactory.cs`, `GeminiProvider.cs`, `OpenAiCompatibleProvider.cs`, `AnthropicProvider.cs`, `IAiCliRunner.cs`, `CliAgentProvider.cs`, `GeminiClient.cs`, `DocumentationComposer.cs`, `DocumentationGenerator.cs`, `TestSuiteGenerator.cs`), `Core/Models/AiSettings.cs`, `Presentation/ViewModels/GeminiViewModel.cs`, `DocumentationViewModel.cs`, `AiTestRunnerViewModel.cs` |
| the server | `Server/ServerApp.cs` (routes), `LegalPages.cs`, `TeamRbac.cs`, `InviteEmailSender.cs`, `PgSharedStore.cs`, `SharedStore.cs`, `Program.cs` (CLI) |
| Postman mapping | `Core/Postman/*` |
| response views | `Presentation/ViewModels/ResponseViewModel.cs` |
| editors and colours | `Core/Http/JsonHighlighter.cs`, `Core/Scripting/ScriptSyntax.cs`, `Desktop/Views/CodeEditor.cs`, `Desktop/Views/MarkdownView.cs` |
| the Avalonia shell & layout | `src/Ghostman.Desktop` (`Shell.cs`, `Views/MainWindow.axaml`, `Views/RequestWorkspaceView.axaml`, `Themes/`), ADRs 0058, 0059 |
| why something is the way it is | `docs/adr/` |
