# Ghostman

A small Postman-style HTTP client for Windows, built with WPF on .NET 8. No NuGet packages in the app (xUnit in tests).

## Requirements
- Windows 10/11
- .NET 8 SDK (`global.json` pins SDK 8 even if SDK 10 is installed)

## Run
```bash
dotnet run --project src/Ghostman.App
```

Build: `dotnet build`. Tests: `dotnet test`.

## QA
A QA agent (`.claude/agents/qa-engineer.md`) tests the whole app against Postman's behaviour and writes a report with steps, expected/actual results and artifacts to `qa/reports/<run>/` (git-ignored), and files each finding as a GitHub issue (`qa/tools/issues.ps1`; say "draft only" to skip that). It uses `qa/CHARTER.md`, `qa/tools/echo-server.ps1` (local test server that logs what the app sent) and `qa/tools/ui.ps1` (drives the real window), against a throw-away data file (`GHOSTMAN_DATA`), never your real data. In Claude Code ask for the `qa-engineer` agent; close any running Ghostman first (it locks the build).

## Layout
- `src/Ghostman.Core` – UI-free logic (models, variables, HTTP, storage).
- `src/Ghostman.Presentation` – view models, usable by any front end.
- `src/Ghostman.App` – WPF views.
- `tests/Ghostman.Core.Tests` – xUnit tests for Core and the server; run on Windows, macOS and Linux.
- `tests/Ghostman.Presentation.Tests` – xUnit tests for view models; run on Windows, macOS and Linux.
- `tests/Ghostman.Tests` – xUnit tests that need WPF; Windows only.
- `docs/adr` – architecture decisions.

## Features
- Request tabs: open several requests at once (**+** to add, **×** to close); each tab keeps its own edits, response and in-flight send. Opening a saved request that is already open selects its tab.
- Remembered between sessions: open tabs (including unsaved edits), selected tab, collection filter, response view mode and window size/position. Closing a tab with unsaved changes asks first.
- Environments: right-click an environment name in the Environments dialog for **Rename...**, **Export...** and **Delete** (asks for confirmation first); **Import...** sits beside **Globals...** at the bottom of the environment list; create environments via **New > Environment** on the sidebar header row. Click the **Quick Look** (eye icon) button next to the environment picker to open a lightweight variable peek flyout showing active environment, collection, and global variables in one view with secret masking, one-click copy, and quick edit shortcuts (ADR 0041). Postman environment files are read and written (a secret is exported without its value).
- Variable scopes (ADR 0024): besides the active environment there are **global variables** (Environments dialog > **Globals...**) and **collection variables** (right-click a collection > **Auth, scripts, variables...**). A name is looked up in the environment, then the variables of the collection the request is saved in, then the globals; the first match wins. Unsaved and history tabs use the environment and globals only. Tick **Secret** to show a value as dots; exports leave secret values out. Importing a Postman collection keeps its variables on the collection; export writes them back. Collection variables are not shared with teammates.
- Collection and folder auth and scripts (ADR 0036): right-click a collection (**Auth, scripts, variables...**) or a folder (**Auth and scripts...**). A request whose Auth Type is **Inherit auth from parent** (the default for a new request) is sent with the auth of the nearest folder above it that sets one, else the collection's. Their scripts run around every request inside: the collection's, then each folder's from the outside in, then the request's own. Folder auth and scripts are shared with the folder; a collection's stay on your machine, like its variables.
- Look: flat rounded controls, underline tabs, a separate sidebar, a blue **Send** button, method names (GET/POST/...) and the response status coloured.
- Pane layout (ADR 0039): toggle between **Stacked** (vertical split: request on top, response on bottom) and **Side-by-side** (horizontal split: request on the left, response on the right, ideal for widescreen and ultra-wide displays). Switch via the quick-toggle button on the top-right toolbar, keyboard shortcut **Alt+L**, or in Settings > Appearance > Pane layout. Proportional splitter positions and layout orientation persist across app restarts without interrupting in-flight requests or resetting editor focus.
- Theme: **System** (follows Windows), **Light** or **Dark**, picked next to the **+** tab button and remembered; the coloured JSON has a palette for each.
- Bodies: raw bodies have a language picker (Auto, Text, JSON, XML, HTML, JavaScript) that sets the Content-Type; **Browse...** on a form-data row accepts several files (one row each, same key).
- **Beautify** (Body tab, raw): indents a JSON or XML request body in place, keeping `{{variables}}`; says why when the body is not valid. The indent size (2, 4, 6, 8 or 10 spaces) is chosen in Settings > General > Editor; the response's Pretty view uses the same size.
- Coloured request body: JSON and XML bodies are coloured while you type (like the response); other languages stay plain apart from their `{{variables}}`.
- Variables everywhere: typing `{{` in the URL, params, headers, auth fields or body offers the variable names the request can use: environment, collection and globals (Up/Down, Enter/Tab to insert, Esc to close). `{{variables}}` are coloured in all of those fields in a theme-appropriate colour, and ones that are not defined in any of those are red. Hovering a `{{variable}}` anywhere (URL, params, headers, auth, body) shows its value (secrets masked) and scope, or why it is undefined.
- Header name suggestions: typing in a header **Key** cell offers matching names - those already used in your open tabs and saved requests first, then common HTTP headers (same keys as variable suggestions).
- Request builder: method, URL, query params, headers, and a body of type **Raw** (JSON content type is auto-set when it starts with `{` or `[`), **UrlEncoded** (key/value rows) or **FormData** (text rows and file rows with a **Browse...** picker; files stream from disk). Fields accept `{{variables}}`, including in file paths.
- Bulk edit (ADR 0039): toggle between **Key-Value Edit** and **Bulk Edit** for Query Params and Headers to edit pairs as plain multi-line text (`key:value` per line) with fast multi-line copy/paste compatibility for Postman and raw HTTP headers. Comment out and disable rows by prefixing lines with `//` (e.g. `//X-Custom-Header: value`). Switching modes seamlessly preserves entries, values, disabled states, and existing descriptions.
- Response viewer: status, time, size, headers, and the body in three views - **Pretty** (indented JSON, colour-coded: keys, strings, numbers, true/false/null), **Raw** (exactly as received) and **Tree** (collapsible JSON with Expand all / Collapse all). **Copy** copies the body as shown; the find box marks the current match (yellow) with a count and next/previous (Enter / Shift+Enter).
- Saved responses: **Save response** adds the shown response to the stored request (asks to save the request first if needed). A request can keep many; pick one from the dropdown above the response, **Rename...** or **Delete** it. Opening a request shows its latest saved response. **Export...** writes the shown response body to a file.
- Auth: Inherit from parent (default for new requests), Bearer Token, Basic Auth, API Key (header or query string).
- Scripts & Tests (ADR 0035): Pre-request and Post-response JavaScript powered by Jint. Supports gm.environment, gm.collectionVariables, gm.globals, gm.test('name', fn), gm.expect(...), console.log(...), and CryptoJS. Tests display under the response Test Results tab and console logs under Console.
- Polished empty states & onboarding hints: Fresh or empty views (Collections tree, History list, Response Cookies, Environments dialog, and Variables grid) display elegant, non-intrusive empty states with contextual guidance and actions (e.g. "Create collection", "Import...", "Clear filter", and `{{variable_name}}` tips). Placeholders adapt across Light and Dark themes, maintain hit-test transparency, and disappear immediately once data is added.
- Collections and environments: create a new collection via **New > Collection** or a new environment via **New > Environment** on the sidebar header row; **Save** asks for a name and a collection (or a new one) the first time, then overwrites silently; **Save as...** always asks and stores a new copy. Click a saved request to open it in a tab; right-click to delete (with confirmation), rename, or manage.
- Filter: type in the box above the collections to list only requests whose name contains the text (case-insensitive). Collections without matches are hidden, the rest expand, and a count is shown; **x** or Esc clears it.
- Manage collections: right-click a collection or request for **Rename...**, **Duplicate** (a deep copy, saved responses included) and **Delete** (deleting a collection asks to confirm by typing its name; requests and folders inside are deleted with it); a request also has **Move to** another collection, and a collection has **Sort requests** (by name A-Z / Z-A, or by method). Sorting reorders the saved list. Renaming a request updates its open tab.
- History: last 100 sent requests, click to reload.
- Cancel (ADR 0023): while a request is in flight, **Send** turns into **Cancel** (or press Esc); only that tab's request stops.
- Settings (ADR 0023): **Settings** next to the theme picker sets the request timeout (default 60 s, 0 = none), whether redirects are followed, and whether server certificates are checked (turn off only for trusted development servers). Saved with your data.
- Bot checks (ADR 0043): when a host behind Cloudflare answers with a "Just a moment..." challenge, Ghostman sends the request again through Microsoft Edge's engine (WebView2, part of Windows) and remembers the host in Settings > General > Bot checks, so later requests to it go through Edge directly. The status line then ends with **via Edge**. A check that needs a person opens in a window for you to complete.
- Cookies (ADR 0023): cookies from responses are kept and sent with later requests to the same site, as in a browser. **Cookies** lists them and deletes one or all. They are kept for the session only, never written to disk.
- Code: **</>** shows the request as cURL, PowerShell, C# HttpClient or JavaScript fetch, with the selected environment's values filled in; **Copy** puts it on the clipboard.
- Paste a curl command (bash quoting, e.g. a browser's "Copy as cURL (bash)") into the URL box to fill in method, URL, headers, auth and body.
- Keys: Ctrl+Enter send, Ctrl+S save, Ctrl+Shift+S save as, Ctrl+T new tab, Ctrl+W close tab, Ctrl+L URL box, Esc cancel.
- The Basic password is masked; **Show** reveals it (and the `{{variable}}` help).
- Postman import/export: **Import...** reads a Postman collection (v2.0/v2.1 JSON) as a new collection; right-click a collection > **Export...** writes it as v2.1 (saved responses become examples). Folders import as real folders (empty ones too) and export as nested items; unsupported parts (binary-file and GraphQL bodies, OAuth and other auth types, scripts) are skipped and listed in a notice under the collections.
- Folders (ADR 0021): right-click a collection or folder > **New folder...** (folders nest). **Rename...**, **Duplicate** (a folder is copied with everything in it), **Export...** (collections only), **Move to** (a request goes to any folder or collection; a folder to another folder or the collection root of its own collection) and **Delete** (a folder with contents asks first and deletes everything inside). **Save** / **Save as...** can pick a folder, and default to the one selected. Folders sort by name with the collection's **Sort requests**, open and close (remembered), and the filter shows only folders that contain a match. Shared collections share their folders too. Drag and drop requests and folders to organize them directly in the tree (ADR 0040). Collections imported before folders existed keep their "Folder / Request" names.
- Environments: create environments via **New > Environment** on the sidebar header row; right-click an environment name in the Environments dialog for **Rename...**, **Export...** and **Delete** (shows a yes/no confirmation popup); click **Edit** (gear icon) next to the environment selector to open the dialog (with **Import...** beside **Globals...**) and edit `{{variable}}` values; click **Quick Look** (eye icon) next to the picker to instantly inspect active environment, collection and global variables without blocking the request editor (ADR 0041). Variables work in URL, params, headers, body and auth fields. Unknown variables are left as `{{name}}`.

## Sharing collections (ADR 0020)
Right-click a collection > **Share...**, invite people by work email, and everyone you invite sees the collection and can edit it. Saved changes reach the others within a few seconds (a sync runs every 5 s and right after **Save**). Only saved requests sync; environments are never shared, and requests are shared exactly as saved, so keep secrets in your own `{{variables}}`. A request changed by two people at once shows under the collection list with **Keep mine** / **Take theirs**; saving a tab whose request a teammate changed since you opened it asks before replacing their version. If your account can no longer see a shared collection (removed, sharing stopped, or the wrong account is signed in) it stays linked and is skipped; open **Share...** and choose **Disconnect** to keep a local copy. The owner can **Stop sharing**; an invited person can **Leave**; both keep a local copy. A shared collection cannot be deleted locally (stop sharing or leave first).

Setup needs an OpenID Connect sign-in service and a server. With a Microsoft Entra tenant:
1. **API app registration** (single tenant): expose an API with a scope such as `access_as_user`, set `accessTokenAcceptedVersion` to `2` in its manifest, and make sure tokens carry `preferred_username` (default) or an `email` claim.
2. **Desktop app registration**: add the "Mobile and desktop" platform with redirect URI `http://localhost`, and permission to the API's scope.
3. **Run the server** (`src/Ghostman.Server`, behind HTTPS): `Auth__Authority=https://login.microsoftonline.com/<tenant-id>/v2.0`, `Auth__Audience=<API application id URI or client id>`, optionally `Auth__Scope` (e.g. `access_as_user`: tokens without it are refused), `Data__Path` (default `data/shared.json`) and the size caps `Data__MaxRequestBytes`, `Data__MaxCollectionBytes`, `Data__MaxStoreBytes` (default 5 MB per request with its saved responses, 50 MB per collection, 1 GB in all; a push over a cap is refused with a message saying which, deletes always go through), then `dotnet run --project src/Ghostman.Server`. Invites match the token's email; the first sign-in pins that person's object id to the invite.
4. **Each user** creates `%APPDATA%\Ghostman\sharing.json` (or points `GHOSTMAN_SHARING` at a file); `server` must be `https://` (plain `http://` only for `localhost`), otherwise sharing stays off:
   ```json
   { "server": "https://ghostman.example.com", "tenantId": "<tenant-id>", "clientId": "<desktop app client id>", "scope": "api://<api-client-id>/access_as_user" }
   ```
   Any other OpenID Connect issuer works with `"issuer"` in place of `"tenantId"` (and `"audience"` if the issuer needs one); register `http://127.0.0.1:17823/callback`, `:27823/callback` and `:37823/callback` there as callback addresses for a public client with PKCE:
   ```json
   { "server": "https://ghostman.example.com", "issuer": "https://login.example.com/", "clientId": "<desktop app client id>", "scope": "<api scope>", "audience": "<api identifier>" }
   ```
   Without this file Ghostman works exactly as before and contacts no server. Click **Sign in** in the sidebar once: the sign-in is remembered in `session.json` next to `data.json`, encrypted for this Windows user (ADR 0034), and renewed silently until the sign-in service ends it. Until the account screen arrives, delete `session.json` while Ghostman is closed to sign out.

If `dotnet restore` fails on an unreachable private NuGet feed, restore with `--source https://api.nuget.org/v3/index.json`.

## Data
Saved to `%APPDATA%\Ghostman\data.json` every few seconds while something changes, and when the window closes (ADR 0022). A file that cannot be read is kept next to it as `data.json.<time>.corrupt`, and a save that fails (e.g. read-only file) shows a message instead of losing your changes. The file carries a data version: when a newer Ghostman upgrades it, the original is first kept as `data.json.v<old>.<time>.bak` (the five newest are kept), and a file written by a newer Ghostman is refused and left untouched rather than read (ADR 0028). Passwords, tokens, API keys and secret variable values are saved encrypted with a key kept in `data.json.key`, which only your Windows account on this machine can read; a data file copied elsewhere opens without them (ADR 0031). Only one Ghostman works on a data file at a time: a second one started on the same file says so and exits (ADR 0030). Delete the file to reset.

## Not included
Collection runner, OAuth2, binary/GraphQL bodies, persistent cookies, WebSocket.
