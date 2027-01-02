# Plan: accounts, cloud sync and cross-platform

Status (2026-12-06): phases 0, 1, 2 (except 2.3 (c), deferred post-launch), 3, and 4 (code complete + QA verified, behind server-side flag for dogfood) are done; phase 5 is done through 5.5 (5.6 WPF retirement remains, pending per-OS QA passes). Open items are listed under each phase. Written 2026-11-10 from a PM / Architect / Developer / QA planning session
and the owner's decisions (ADR 0027). Each phase starts with its ADRs; this file is the map, the ADRs are the law.

## 1. Decisions already made (ADR 0027)

| Topic | Decision |
|---|---|
| Hosting | One hosted public service run by the Ghostman owner. |
| Platforms | macOS and Linux desktop through an Avalonia port that retires WPF. Sync ships first on Windows. |
| Identity | Generic OpenID Connect; users keyed on issuer + subject. |
| Secrets | Not synced in v1. Revisit after personal sync ships (R1, section 12). |
| Sign-in broker (Q1, 2026-11-12) | Auth0, bought, offering Microsoft, Google and GitHub; server and client stay generic OIDC (ADR 0033). |
| Self-hosting (Q2, 2026-11-12) | The server stays runnable by anyone through the `sharing.json` override, unsupported (ADR 0033). |

## 2. Where the app was when this plan was written (2026-11-10)

Kept as the starting point; for today's state see `handover.md`.

- `Ghostman.Core` (net8.0, no packages) and `Ghostman.Server` already run on any OS. Only the WPF app, the test
  project (it references WPF) and the QA tooling (Windows UI Automation, PowerShell) are Windows-bound.
- All user data is one `data.json`, rewritten whole every 3 s when changed. Secrets are plain text in it (#58).
  Two instances on one file overwrite each other (#35). There is no schema version.
- Sharing (ADR 0020) is a working sync engine: per-collection server revision, per-item base revision and content
  hash, optimistic push, tombstones, manual "Keep mine / Take theirs". It covers requests and folders of shared
  collections only.
- Only requests and folders have ids. Collections, environments, saved responses and variables have none; the
  active environment is referenced by name and open tabs by collection index + request index.
- Sign-in is Entra single-tenant through MSAL with an in-memory token cache (sign in on every launch), switched
  on by a hand-written `sharing.json`.
- The server keeps every shared collection in one JSON file under one lock (#68), unencrypted, with no rate
  limits or audit trail. A push whose response is lost is not idempotent.
- There is no CI.

## 3. What syncs and what does not

| Data | Syncs | Notes |
|---|---|---|
| Collections, folders, requests | Yes | Personal workspace; shared collections keep working as today. |
| Saved responses (examples) | Yes, inside their request | Existing size caps apply; may contain captured tokens, so the first upload warns. |
| Collection name, order, variables | Yes | Non-secret variable values only. |
| Environments, globals | Yes, personal only | Never visible to collaborators. Non-secret values only. |
| Secret variable values, auth secrets | No | Stay on the device (section 6). |
| History | No | Holds live tokens in URLs and bodies; per device. |
| Settings (timeout, redirects, certificate check) | No | Network-specific; syncing "certificate check off" is unsafe. |
| Theme, open tabs, unsaved edits, window placement | No | Device state. |
| Cookies | No | Session-only, unchanged. |
| File paths in form-data file rows | Value syncs, file does not | A path from another machine is flagged as missing, never uploaded as file content. |

## 4. Principles that every phase must keep

1. Local-only use stays complete and makes no network call. Signing in is optional, forever.
2. Local edits always succeed; the network is never in the save path.
3. No acknowledged change is lost without the user seeing a conflict or a delete.
4. No secret value reaches the server, its logs or its backups.
5. Ordering comes from server revisions only, never from device clocks.
6. Every migration backs up the file first and can be rolled back.
7. One UI codebase at the end; WPF and Avalonia coexist only during the port.

## 5. Target architecture

**Projects**
- `Ghostman.Core`: unchanged role. Gains ids, schema migrations, the sync engine generalised to scopes, the OIDC
  client flow and interfaces for platform services (secret store, single-instance lock).
- `Ghostman.Presentation` (new, net8.0): all view models and the `Mvvm` base, moved out of the WPF project.
  No view model uses a timer; the one `CollectionView` use becomes a list the view model owns (ADR 0032).
- `Ghostman.App` (WPF) until the port reaches parity, then `Ghostman.Desktop` (Avalonia) replaces it.
- `Ghostman.Server`: the hosted service.
- Tests split into a portable project (Core, Presentation, server) and a UI project per front end.

**Sync model**
- A *scope* is a unit with its own revision stream and member list. Each account has one personal workspace scope;
  each shared collection stays a scope with members. One engine (`CollectionSync`, generalised) serves both.
- Sync items: request, folder, collection (name, order key, non-secret variables), environment, globals.
- Every item has a GUID and a fractional order key, so a reorder changes one item.
- Local: `data.json` stays, one per account plus one for local-only use, with sync bookkeeping (cursor, base
  hashes, pending deletes) stored with it as today. SQLite only if measurement shows the whole-file write stalls.
- Conflicts in v1: per item, manual "Keep mine / Take theirs", with the losing version kept recoverable and a
  "changed by" marker (#65). Field-level merge is deferred until conflicts are measured (R3).
- Protocol: `/v1` routes, a schema version per item, a client-version header and a server-declared minimum client.
  A client refuses data newer than it understands instead of saving it back stripped. Pushes carry an idempotency
  key. Tombstones are compacted after a retention period; a client behind it does a full resync.
- Notifications: polling stays for v1. A lightweight "scope X is at revision N" stream is a later ADR (0041).

**Identity**
- OIDC authorization code + PKCE, system browser, loopback redirect, written against in-box HTTP and crypto so
  MSAL can go. The server validates tokens from an allow-list of issuers.
- Server user record keyed on `(issuer, subject)`; email is a display and invite attribute and must be a verified
  claim. Invites bind to the user key when accepted (adds the accept step from #65).
- Refresh token encrypted with the device key in the account folder; silent refresh; a lost device is handled
  by "Sign out everywhere" (ADR 0034). A per-device list is deferred (R6).

**Server (hosted)**
- One row per item in a relational database (PostgreSQL, ADR 0046), every query scoped by scope id and
  membership. The copy-on-write rules and size caps in `SharedStore` carry over; the single file does not.
- Per-user and per-scope quotas, rate limiting (in-box ASP.NET Core limiter), structured logs without request
  bodies, metrics, health endpoint, append-only audit of sign-ins, membership changes and deletes.
- Encrypted at rest, continuous backup, a restore drill that is actually run, and a kill switch that turns sync
  off for all clients without breaking local use.
- Account export (reuses the Postman exporter) and hard delete. Shared collections a deleted account owns are
  transferred or deleted with notice.

## 6. Secrets in v1

- A value is secret when it is a `Secret` variable, a Basic password, a Bearer token or an API key value.
- Secret values are encrypted inside `data.json` with a device key that only the OS secret store (DPAPI, Keychain,
  libsecret) can release, behind a Core interface (ADR 0031). If no store is available (headless Linux) the app
  says so and keeps secrets for the session only.
- Sync sends the variable or field with its secret value blanked. On another device it shows as "not set on this
  device".
- What is *not* protected: a literal token typed into a URL, header or body is part of the request and is
  uploaded. The first upload and the Share dialog say so, and a pre-upload scan flags values that look like tokens.
- An automated canary test puts a marker secret in every secret field and asserts it never appears in a push
  payload, server store, log or export.

## 7. Phases

Each phase ends in something shippable. Sizes: S about a day, M a few days, L a week or more.

### Phase 0: safety net (no user-visible change)
| # | Work | Size | Needs |
|---|---|---|---|
| 0.1 | CI on Windows, Linux, macOS for Core, server and portable tests | M | - |
| 0.2 | Written sync invariants (section 9) agreed and turned into tests against the current engine | M | - |
| 0.3 | Deterministic multi-client simulator: N real engines, real in-process server, injectable clock and transport, drop / duplicate / reorder / crash faults, seeded and replayable | L | 0.2 |
| 0.4 | Corpus of historical `data.json` shapes for migration tests; characterisation tests for autosave, corrupt-file quarantine and tab restore | M | - |

Phase 0 is done (PRs #95 to #98). 0.4 result: `tests/Ghostman.Core.Tests/Corpus` holds a `data.json` for each of
the 15 shapes ever saved, and today's code opens all of them. One historical loss was found and is recorded in
`DataCorpusTests.KnownLosses`: the single `SavedResponse` that commit `f9e285a` wrote is dropped by every later
version (see ADR 0028, point 8).

### Phase 1: foundations (behaviour-neutral, Windows)
| # | Work | Size | Needs | ADR |
|---|---|---|---|---|
| 1.1 | Schema version in `data.json`, migration pipeline, backup before migrating, refuse a newer file | S | 0.4 | 0028 |
| 1.2 | Ids on collections, environments, saved responses (order keys move to 4.2, see ADR 0029) | M | 1.1 | 0029 |
| 1.3 | Tabs and active environment reference ids, not indexes or names | M | 1.2 | 0029 |
| 1.4 | Single-instance guard (fixes #35) | S | - | 0030 |
| 1.5 | Data root per profile (local-only, and one per account): layout decided in ADR 0030, code lands with 2.3 | S | 1.1 | 0030 |
| 1.6 | Secrets encrypted in `data.json` with a key held by the OS secret store (fixes the storage half of #58) | M | 1.1 | 0031 |
| 1.7 | View models and the portable `Mvvm` base classes into `Ghostman.Presentation` | M | - | 0032 |
| 1.8 | View-model tests into a portable `Ghostman.Presentation.Tests`, run on three OSes | M | 1.7, 0.1 | 0032 |

Phase 1 is done (ADRs 0028 to 0032, last PR #124). The code of 1.5 lands with 2.3, as planned.

### Phase 2: accounts
| # | Work | Size | Needs | ADR |
|---|---|---|---|---|
| 2.1 | OIDC sign-in in Core; refresh token in the secret store; MSAL removed | M | 1.6 | 0033, 0034 |
| 2.2 | Server: issuer allow-list, user record on issuer + subject, existing Entra members mapped | M | - | 0033 |
| 2.3 | Account UI: sign in (copy local data or start empty), sign out (keep or remove local copy, warns about unsynced changes), switch account, sign out everywhere | M | 1.5, 2.1 | 0034 |
| 2.4 | Built-in service address replaces hand-written `sharing.json` (file stays as an override) | S | 2.1 | 0033 |
| 2.5 | Invite accept step and "changed by" marker (#65) | M | 2.2 | 0033 |

Order: 2.1 opens with a check of the broker's loopback-port rule against the real tenant (ADR 0033, point 4);
2.2 can run beside 2.1; then 2.4, 2.3, 2.5. The Auth0 tenant and its three connections (created by the owner)
must exist before 2.1 can be verified in the real window.

2.1 is done: `OidcSignIn` in Core, `session.json` next to the data file, MSAL and the last package in
`src/Ghostman.App` removed. The loopback-port check against the Auth0 tenant (ADR 0033, point 4) was verified on 2026-11-26 (`dd0950d`).
- Note: until 2.3 landed, the session belonged to whatever data file was open; ADR 0034 point 1 took effect with 2.3.

2.2 is done: the server trusts a list of issuers (`Auth:Issuers`, one JWT scheme each), a user is
`(issuer, subject)`, only a verified address can claim an open invite, and a bound seat keeps its user when the
address changes. Seats a store holds from before are stamped with the first listed issuer as it loads; the old
`Auth:Authority` setting still works as a one-issuer list. Never-used seats still bind on first sign-in until 2.5
adds the accept step.

2.5 is done: invites wait for Accept or Decline in the sidebar, and a teammate's change to a request or folder is
marked in the tree (and on an open tab until dismissed) with who made it (ADR 0033, amendment of 2026-11-18).

2.3 is done for slices (a) and (b) (ADR 0034, amendment of 2026-11-18). Slice (a): profiles (`Profiles` in
Core, `accounts.json`, `accounts\<key>\`), start-up opens the listed account, the local profile is never signed in,
and signing in asks "copy or start empty" once, then restarts on the account's folder. Slice (b): an account
menu in the sidebar switches profile, adds an account and signs out (keep, or remove with a warning about unsynced
shared changes; the refresh token is revoked where the issuer offers it; a removed folder is deleted by the next
start). Invariant 11 is tested end to end. Slice (c) "Sign out everywhere" is deferred post-launch (2026-12-05).

2.4 is done (`3cf6f7d`): `SharingConfig.Hosted` builds in the Azure App Service URL (`https://ghostman-api.azurewebsites.net`) and Auth0 tenant (`dev-odfsvxv3n6n4zi14.us.auth0.com`, ADR 0070); `sharing.json` (or `GHOSTMAN_SHARING`) stays as an override for self-hosting.

Outcome: existing sharing works with a remembered sign-in and no config file.

### Phase 3: hosted server
| # | Work | Size | Needs | ADR |
|---|---|---|---|---|
| 3.1 | Database-backed store, one row per item, behind the current store rules; migration of the JSON store | L | - | 0046 |
| 3.2 | `/v1` routes, idempotent push, protocol and schema version negotiation | M | 3.1 | 0038 |
| 3.3 | Quotas, rate limits, audit, logs without bodies, metrics, health | M | 3.1 | 0040 |
| 3.4 | Encryption at rest, backups, restore drill, kill switch, deployment | L | 3.1 | 0040 |
| 3.5 | Account export and delete; terms of service and privacy policy published | M | 2.2, 3.1 | 0040 |
| 3.6 | Tombstone compaction and full-resync path | M | 3.2 | 0038 |

Phase 3 is done (ADRs 0046, 0049–0053, 0070). `ISharedStore` is extracted and `PgSharedStore` runs the store
contract and the sync invariants on PostgreSQL (ADR 0046, delivery steps 1 and 2); a multi-client soak test runs
against it (`PgSoakTests`). The import command for an existing JSON store (ADR 0046, delivery step 3) is done:
`Ghostman.Server import <store.json>`. 3.2 to 3.6 are done (ADRs 0049 to 0053; the ADR
numbers in the table above were reserved before the numbering moved on), the hosted service is deployed on Azure App Service + PostgreSQL Flexible Server (`docs/deploy/azure.md`, ADR 0070), and `/legal/terms` + `/legal/privacy` are served by `Ghostman.Server` (`cc206f8`).

### Phase 4: personal sync
| # | Work | Size | Needs | ADR |
|---|---|---|---|---|
| 4.1 | Scopes in the engine and server; personal workspace created at first sign-in | M | 2.2, 3.2 | 0035 |
| 4.2 | Collections as sync items (name, order key, non-secret variables); requests and folders reuse today's path | M | 1.2, 4.1 | 0035 |
| 4.3 | First-sign-in flow: upload, keep local, or choose per collection; preview when the account already has data; resumable; backup first | L | 4.2 | 0036 |
| 4.4 | Guard: an empty or quarantined local store never deletes server data | S | 4.1 | 0036 |
| 4.5 | Environments and globals as sync items, secrets blanked | M | 4.2, 1.6 | 0035 |
| 4.6 | Sync status, offline queue with backoff, conflict list covering the new item kinds, recoverable losing versions | M | 4.2 | 0037 |
| 4.7 | Pre-upload scan and warning for literal tokens | S | 4.2 | 0031 |

Rollout: behind a flag, team dogfood on real data for two weeks, opt-in beta, then on by default after sign-in.

Phase 4 is built and QA-verified in Core, Presentation, the server, and both front ends (ADRs 0054–0057, 0068):
- First-sync question, token-leak warning, and recoverable versions (RQ-4.1–4.3) are in both WPF and Desktop.
- Server-side personal sync feature flag (ADR 0068, RQ-4.4) is implemented, off by default (`Sync:PersonalSyncEnabled` / `Sync:PersonalSyncUsers`).
- QA pass over areas 13 and 17 (RQ-4.6) passed on 2026-12-04 (`qa/reports/2026-12-04-1930/report.md`).
- Left: two weeks of team dogfood on real data (`RQ-4.5`), then opt-in beta.

### Phase 5: cross-platform (can start once 1.7 and 1.8 are in)
| # | Work | Size | Needs | ADR |
|---|---|---|---|---|
| 5.1 | Spike: `VariableTextBox` and one coloured editor in Avalonia; decides whether an editor package is needed | M | 1.7 | 0042 |
| 5.2 | Avalonia shell, themes, main layout | L | 5.1 | 0042 |
| 5.3 | One feature per PR against the QA charter: collections tree, request editor, response viewer, tabs, environments and variables, settings, cookies, code dialog, sharing and account UI | L in total | 5.2 | 0042 |
| 5.4 | Cross-platform UI test driver; QA charter and agent tooling off Windows UI Automation | L | 5.2 | 0065 |
| 5.5 | Packaging, signing, notarisation, updates per OS | M | 5.3 | 0066 |
| 5.6 | Retire WPF; update README, CLAUDE.md, handover and charter | S | 5.3, 5.4 | 0042 |

5.1 is done (ADR 0058): `src/Ghostman.Desktop` on Avalonia 11.3 with an AvaloniaEdit `CodeEditor` (shared colouring,
brace matching, folding, search, variable completion) and an Avalonia `VariableTextBox` (coloured variables,
suggestions under the caret), checked in the real window on Windows and by 43 headless tests that run in the
three-OS CI job. Answer to the spike's question: AvaloniaEdit is the editor package; no other is needed. ADR 0058
lists four Avalonia pitfalls the spike hit, to apply in 5.2 and 5.3. Not checked: macOS and Linux by hand.

5.2 is done (ADR 0059): the Avalonia shell opens the real profiles and data file (data lock shared with WPF, DPAPI
key on Windows, session-only secrets elsewhere), with all seven themes as Avalonia theme variants, the sidebar /
request / response layout stacked or side by side, placement and split remembered, autosave and a safe close.
The request line and body editor work against the selected tab; every other region is a placeholder naming its
5.3 PR. Sharing, sign-in, the account menu and the Edge fallback are off in Desktop until their own PRs. 5.3 also
owns the macOS (Keychain) and Linux (libsecret) key stores (ADR 0031).

5.3 progress (one PR per feature, each replacing a shell placeholder); requirements and acceptance criteria for each, and
for every other open item, are in [`remaining-requirements.md`](remaining-requirements.md)):
- [x] Tabs: the strip (method colour, unsaved dot, x, scrolls to the selected tab), + and the open-tabs drop-down,
  the tab menu, Ctrl+T / Ctrl+W / Ctrl+Alt+W, the close question (ADR 0059, amendment 1). Also fixed in the shared
  view model: a blank never-saved tab no longer shows as unsaved after a restart (WPF too).
- [x] Request editor (params, headers, path variables, bulk edit, auth, body types, scripts, Save / Save as, cURL paste;
  ADR 0060: rows in an `ItemsControl`, no DataGrid package)
- [x] Response viewer (status line, Pretty / Raw / Tree, find, headers, cookies, test results, console, saved
  responses; ADR 0061)
- [x] Collections tree and history (filter, sort, menus, drag and drop, + New, Postman import / export, history,
  collection / folder settings; ADR 0062)
- [x] Environments and variables (picker with x for "No environment" (#55), Quick Look with copy and masked secrets,
  Environments dialog with Rename / Export / Delete, Import, Globals, Esc closes (#55); variables dialog for globals and
  collection variables)
- [x] Settings (General: timeout, redirects, indent, certificate check, Edge-engine hosts; Appearance: theme, editor
  font / size / wrap, which now reach every Desktop code editor, pane layout; the shell's theme picker stays in step)
- [x] Cookies and code dialog (the cookie jar came with the response viewer; the </> dialog beside Send: cURL,
  PowerShell, C# HttpClient, fetch, variables filled in, Copy, Esc closes)
- [x] Sharing and account (sharing on in `Shell.cs` from sharing.json as in WPF, account menu with restart, sign-in
  and status, invites, conflicts, changed-by notice, Share dialog, sync every 5 s; account questions made async in
  Presentation, ADR 0059 amendment 2). The three phase-4 dialogs (first-sync question, token warning, recoverable
  versions) came in the next PR, for both front ends
- [x] macOS / Linux key stores (ADR 0063: Keychain through Security.framework, Secret Service through `secret-tool`
  with the key on stdin; no key means session-only, as before). Tested on Windows with fakes only: needs a macOS and
  a Linux run before release
- [x] Edge fallback (ADR 0064: WebView2 on Windows, a copy of the WPF engine with an Avalonia Bot check window; macOS /
  Linux and the setting off show a notice that the response is a bot-check page)

5.4 is done (ADR 0065): `Ghostman.Desktop` includes the opt-in loopback `UiDriver` (`GHOSTMAN_UI_PORT`) and `qa/tools/ui.ps1` drives it cross-platform on Windows, macOS, and Linux.

5.5 is done (ADR 0066): `Directory.Build.props` single-source versioning, `packaging/` scripts and `.github/workflows/release.yml` (Inno Setup + Authenticode on Windows, `.app`/`.dmg` + `codesign`/`notarytool` on macOS, `.deb` + `AppImage` on Linux; signing/notarisation runs when CI secrets are configured), and non-intrusive in-app update check via GitHub Releases (`UpdateChecker` in Core, `UpdatesViewModel` in Presentation, banner + Settings → General → Updates in Desktop).

Rough effort: phases 0 to 4 about 10 to 12 weeks (phase 3 is larger than the self-hosted estimate because of the
hosted service); phase 5 about 6 to 12 weeks (spike 5.1 found no blocker).

## 8. Edge cases the design must answer

**Identity and session**: token expires mid-push; sign-in cancelled or the browser never returns; email changes at
the provider while the subject stays; same email from two issuers; account disabled or deleted while a device has
unsynced edits; refresh token revoked; system clock wrong at token validation.

**First sync**: local data and empty account; local data and a populated account; the same Postman file imported
on two devices before sign-in (duplicates, not a merge); migration interrupted; user declines upload.

**Concurrent edits**: same request on two devices; a pull arriving while the tab has an unsaved draft; an
environment edited on both sides; collection renamed on one device and edited on another; reorder on both.

**Deletes and moves**: delete here, edit there; folder deleted while a child is added elsewhere; folder moved into
a folder deleted elsewhere; delete of a request open in a tab; both sides delete; duplicate creating new ids.

**Network**: push applied but response lost; captive portal answering 200 with HTML; weeks of offline edits in one
batch over a cap; server unreachable for days; kill switch on.

**Revisions**: server restored from backup behind a client's cursor; client behind tombstone retention.

**Size**: saved response over the cap; workspace over quota; thousands of items on first upload.

**Devices and accounts**: two accounts on one machine (no bleed of collections, tabs, history or cookies); one
account on three devices; a shared collection that also exists as a personal copy; data folder on a
cloud-synced drive; two OS users.

**Sign-out**: with unsynced changes; choosing remove while tabs point at that data; sign-out offline.

**Versions**: old client against a newer server; newer client writing fields an older client then loads; mixed
client versions in one shared collection; downgrade after a local migration.

**Platform**: absolute Windows file paths opened on macOS; case-sensitive file systems; path length; CRLF vs LF
in bodies and imports; no secret store available.

**Crash safety**: crash between applying a pull and saving; crash mid-migration; corrupt file quarantined and
then synced (must never push "empty").

## 9. Sync invariants (each one is a test)

1. After quiescence, every device of an account holds identical synced state.
2. No acknowledged write disappears without a visible conflict or delete.
3. A deleted item never reappears, including from a device offline past tombstone retention.
4. Sending any request any number of times equals sending it once.
5. Delivery order and duplication do not change the final state.
6. A user never receives data they are not a member of.
7. Revisions increase strictly and are never reused.
8. A crash at any point leaves local and server stores loadable and consistent.
9. Conflicts are always surfaced; content is never silently overwritten.
10. A remote change never overwrites unsaved tab edits.
11. After sign-out or account switch, nothing of account A is visible to account B.
12. Offline, everything works and nothing is lost on reconnect.
13. A refused push (quota, size, auth) leaves local data intact and queued.
14. An older client never destroys fields written by a newer one.
15. Device-local state and secret values never leave the device.

Status against today's engine (phase 0.2). Tests are in `tests/Ghostman.Core.Tests/SyncInvariantsTests.cs`, one
per invariant, named `I01` to `I14`, run against the real engine and the real server store.

| # | Today | Note |
|---|---|---|
| 1, 2, 3, 5, 6, 7, 8, 9, 12, 13 | Holds, tested | 3 is tested without tombstone retention, which does not exist until 3.6. 8 covers the server store; the local store is covered by `StorageSafetyTests` in `tests/Ghostman.Tests`. |
| 4 | **Fails**, test skipped | A push whose answer is lost comes back as a conflict with itself. Closed by 3.2. |
| 14 | **Fails**, test skipped | Fields this version does not know are dropped on a round trip. Closed by 3.2. |
| 10 | Holds in the view models | Covered by the stale-tab tests in `SharingViewModelTests`; moves to the portable tests with 1.8. |
| 11 | Holds, tested | `AccountViewModelTests.I11_...`: local profile and two accounts through sign-in, sign-out (keep) and switch, each "start" a new view model on the profile `accounts.json` names. In Presentation.Tests because it needs the view models. |
| 15 | Partly | Folder expansion is tested as never sent. Secret values are not separated yet; test arrives with 1.6 and 4.5. |

A skipped test is un-skipped by the step that closes it; that step is not done while the test is skipped.

Simulator (phase 0.3), `tests/Ghostman.Core.Tests/SyncSimulator.cs`: three or five devices run the real engine
against the real server store under a seeded random script of edits, syncs and faults (offline, answer lost, push
sent twice, another device syncing between a pull and its push, device crash back to its last save, server
restart). It checks invariants 1, 2, 3, 7 and 9 on every run and prints the seed and the last steps on failure.
There is no injectable clock yet because the engine does not use time; it is added with the first code that does
(tombstone retention in 3.6, backoff in 4.6).

Found by the simulator, a consequence of the invariant 4 gap: when a device's first push of an item reaches the
server but the device never learns of it (answer lost, sent twice, or a crash before the next save), the item
still looks never-synced locally. Deleting it then tells the server nothing, so it stays on the server for
everyone else and never returns to that device. Closed by step 3.2 and, for an item whose server version differs from
the local one, by #301 (ADR 0049, point 4); the script now deletes such items like any other.

## 10. Test strategy and release gates

| Layer | Proves | To build |
|---|---|---|
| Unit | Merge, revision and tombstone rules for every item kind | Coverage for the new item kinds |
| Contract | Client N-1 / N / N+1 against server N-1 / N / N+1; unknown fields survive | Golden payloads, compatibility job |
| Server integration | Authorisation on every route for every other user's ids; quotas; atomicity under concurrent writers | Tests against the real database |
| Simulator | Invariants 1 to 15 under faults, with fixed seeds | Phase 0.3 |
| Migration | Every historical `data.json` upgrades, and the backup restores | Phase 0.4 corpus |
| Security | Canary secret never leaves the device; token storage; no bodies in logs | Canary scan, threat-model review |
| Performance and soak | 10,000 items per scope, 100 concurrent clients, 24 h run, tombstone growth | Load generator, baselines |
| UI | Account, status and conflict view models; real window per OS | Cross-platform driver (5.4) |
| Accessibility | Names, roles and keyboard path on every new control (#46 is already open) | Automated check |

Gates:
- Before any sync code: CI green on three OSes, invariants agreed, simulator green.
- Every phase: `dotnet test` green, real window exercised, no open data-loss or leak issue, backup and restore
  tested, downgrade to the previous version proven on migrated data, QA agent pass with the charter updated.
- Before the hosted service takes real users: restore drill done, security review done, terms and privacy
  policy published, kill switch tested, account export and delete working, and the issuer host name (Q8)
  confirmed or moved to a domain of our own while the user count is still small.
- Before each new OS ships: full charter and accessibility pass on that OS.

## 11. Open questions for the owner (answers needed before the named phase)

| # | Question | Needed by | Proposed answer |
|---|---|---|---|
| Q1 | Which sign-in providers does the hosted service offer, and is the issuer a broker you run (Keycloak) or buy (Auth0, Entra External ID)? | Phase 2 | **Answered 2026-11-12:** Auth0, offering Microsoft, Google and GitHub; the server stays generic OIDC (ADR 0033). |
| Q2 | What happens to existing self-hosted Entra sharing deployments? | Phase 2 | **Answered 2026-11-12:** the server stays runnable by anyone but is unsupported; document moving to the hosted service (ADR 0033). |
| Q3 | Where is the service hosted and in which region; any data-residency requirement? | Phase 3 | **Changed 2027-01-02 (ADR 0099):** App Service Free and Neon in Singapore. **Answered 2026-11-30 (ADR 0070):** Azure App Service (Linux, B1) and Azure Database for PostgreSQL Flexible Server, one region chosen when the resources are created and named in the privacy policy. Runbook: `docs/deploy/azure.md`. |
| Q4 | Free quota per account, and is paid capacity in scope? | Phase 3 | A fixed free quota; no billing in v1. |
| Q5 | Tombstone retention and how long an offline device is supported | Phase 3 | 90 days, then full resync. |
| Q6 | Supported OS versions | Phase 5 | Windows 10/11, macOS 13+, Ubuntu LTS. |
| Q7 | When an account is deleted, are the shared collections it owns transferred or deleted? | Phase 3 | Offer transfer to a member; otherwise delete after notice. |
| Q8 | Which domain does the service use? The sign-in issuer (`login.<domain>`) is part of every user key and cannot change later without a migration. | Step 2.1 | **Answered 2026-11-12:** the tenant's own Auth0 host name for now; revisited before public launch (section 10), because a later change migrates every user key (ADR 0033). |
| Q9 | Is "Sign out everywhere" enough for a lost device in v1, with the per-device list deferred (ADR 0034, point 11)? | Step 2.3 | **Answered 2026-11-12:** yes; the device list is deferred (R6). |
| Q10 | On an account's first sign-in on a device, offer "Copy my local data" or "Start empty" (ADR 0034, point 8)? | Step 2.3 | **Answered 2026-11-12:** yes, ask once: copy or start empty; the local profile is never changed. |

## 12. Deferred, to revisit

- **R1 Secret sync.** Not in v1 by the owner's decision. Revisit once phase 4 is on by default: end-to-end
  encryption with a passphrase-derived key and a recovery key, for the personal workspace first. Shared-collection
  secrets need per-member key distribution and stay out until then.
- R2 Change notifications instead of polling (ADR 0041).
- R3 Field-level three-way merge, once conflict frequency is measured.
- R4 Viewer role, version history and restore, theme sync.
- R5 SQLite for the local store, only if whole-file writes stall.
- R6 A device list with per-device revoke, through the broker's management API (ADR 0034).
- Out of scope: web client, mobile, billing, real-time co-editing.

## 13. Risks

| Risk | Mitigation |
|---|---|
| A sync data-loss incident | Phase 0 before any sync code; flag, dogfood, kill switch, backups on both sides |
| Secret leaks to a server the operator can read | Secrets never synced, canary test, token scan, logs without bodies |
| The port stalls or regresses Windows | Spike 5.1 first; port against the charter one feature per PR; WPF retired only at parity |
| Operating a public service | Phase 3 gates; quotas and rate limits from day one |
| Scope creep from "perfect" | Each phase shippable; the deferred list is the answer to "also add" |
| Id migration corrupts user data | Corpus tests, backup before migrate, refuse newer files |
