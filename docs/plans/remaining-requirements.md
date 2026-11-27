# Requirements: remaining work

Status: draft, 2026-11-24, against `main` at `b9c7d9a` (5.3 tabs merged). Covers every item still open in
[`cloud-sync-accounts.md`](cloud-sync-accounts.md), [`handover.md`](../../handover.md) section 9, the QA charter's
known gaps and the open GitHub issues. The plan stays the roadmap and the ADRs stay the law; this file says *what*
each remaining item must do and *how we know it is done*.

**Reading the requirements**
- Each requirement has an id (`RQ-…`), a priority and acceptance criteria (AC).
- Priority: **Must** (blocks retiring WPF or taking real users), **Should** (wanted before the named milestone,
  can slip with a note), **Could** (only if cheap).
- Source: the plan step, ADR, charter area or issue it comes from.
- WPF is the reference behaviour for every port: "as in WPF" means the behaviour the charter area describes.

## 1. Milestones

| Milestone | Means | Needs |
|---|---|---|
| M1 Desktop parity on Windows | Avalonia app does everything the WPF app does on Windows | §3 (5.3), RQ-G* |
| M2 Personal sync rollout | Phase 4 usable and on behind a flag for dogfood | §4 |
| M3 Hosted service takes real users | Launch gates passed | §5, §6, M2 |
| M4 macOS / Linux release | Packages per OS, charter pass per OS | M1, §3.10, §7 (5.4, 5.5) |
| M5 WPF retired | One UI codebase | M1, M4, 5.6 |

## 2. Requirements for every item (RQ-G)

| Id | Requirement | Priority |
|---|---|---|
| RQ-G1 | Work on a `feature/<topic>` branch, one feature per PR, merged by the owner; never commit to `main`. | Must |
| RQ-G2 | A new package, layer or storage format has an ADR first (`/senior-architect`). | Must |
| RQ-G3 | Logic lives in Core or a view model in Presentation; Desktop and App views stay thin. Desktop does not change Core or Presentation for its own sake and never breaks `Ghostman.App`. A shared fix (as in PR #171) is fine when it fixes both front ends. | Must |
| RQ-G4 | Tests in the matching project (`/csharp-xunit`); `dotnet test` passes in full on Windows. Desktop tests show the window and assert on what is drawn (ADR 0058). | Must |
| RQ-G5 | Every UI change is exercised in the real window with `GHOSTMAN_DATA` or `GHOSTMAN_HOME` pointing at scratch data; the user's real `data.json` is never opened. | Must |
| RQ-G6 | Every new control has a screen-reader name, a role and a keyboard path (#46). | Must |
| RQ-G7 | All seven themes apply to every new control, including a switch while the window is open. | Must |
| RQ-G8 | The QA charter row is added or updated when a feature ships; handover and plan checklists stay current. | Must |
| RQ-G9 | A synchronous view-model question in Desktop follows ADR 0059 amendment 1 ("not now", async dialog, force action on Yes). | Must |

## 3. Phase 5.3: Avalonia feature ports (milestone M1)

One PR per subsection, each replacing a shell placeholder. Order follows dependency: the request editor first
(it is where most data is entered), the sidebar before environments (the environment picker sits beside it),
sharing last (it needs the sidebar and dialogs).

### 3.1 Request editor (charter areas 1–4, 15) – DONE (ADR 0060)
Source: plan 5.3; ADRs 0019, 0024, 0035, 0042, 0060; WPF `AuthEditor`, `VariablesGrid`, `VariableTextColumn`, `ScriptTextBox`.

| Id | Requirement | Priority |
|---|---|---|
| RQ-5.3.1.1 | Params, Headers and path-variable grids: rows with an On checkbox, add / remove, `{{variables}}` coloured and completed in keys and values. | Must |
| RQ-5.3.1.2 | Bulk edit for Params and Headers (`key:value` per line, `//` disables a row), round-trips with the grid. | Must |
| RQ-5.3.1.3 | Authorization tab: No Auth, Inherit, Bearer, Basic (password masked with Show), API Key (header / query); only the chosen type's fields show; hidden types keep their values; inherited auth shows its source. | Must |
| RQ-5.3.1.4 | Body tab: none, raw with language (Auto / Text / JSON / XML / HTML / JavaScript), Beautify, x-www-form-urlencoded, form-data with text and file rows and a file picker; switching type loses nothing. | Must |
| RQ-5.3.1.5 | Scripts tab with Pre-request and Post-response editors (script colouring) and a dot when a script is present. | Must |
| RQ-5.3.1.6 | Save (Ctrl+S, silent overwrite) and Save as (Ctrl+Shift+S, dialog picking collection / folder and name). | Must |
| RQ-5.3.1.7 | A curl command pasted into the URL box fills the request. | Must |
| RQ-5.3.1.8 | Grid control choice recorded in an ADR: Avalonia's `DataGrid` is a separate package (`Avalonia.Controls.DataGrid`); an `ItemsControl` of rows needs no package. | Must |

AC: every charter area 1–4 and 15 check that passes in WPF passes in Desktop; a request built in Desktop sends the
same bytes as the same request built in WPF (echo-server comparison); data saved by Desktop opens unchanged in WPF.

### 3.2 Response viewer (charter area 5, part of 14 and 15) — DONE (ADR 0061)
| Id | Requirement | Priority |
|---|---|---|
| RQ-5.3.2.1 | Status line: code, reason, time, size, coloured by class; "via Edge" when it applies. | Must |
| RQ-5.3.2.2 | Body in Pretty / Raw / Tree; coloured JSON; Copy; Export; Find (next / previous, wrap, count). | Must |
| RQ-5.3.2.3 | Headers, Cookies (count, delete, delete all, refreshed after each send), Test results and Console tabs. | Must |
| RQ-5.3.2.4 | Saved responses: save, rename, delete; opening one shows it with only the status in the status line. | Must |
| RQ-5.3.2.5 | A 5 MB text response renders in under 1 s (virtualised editor); the tree caps at 5 000 nodes. | Must |
| RQ-5.3.2.6 | Screen readers read the current response, not the first of the session (#142). | Should |

### 3.3 Collections tree and history (charter areas 6–7) – DONE (ADR 0062)
| Id | Requirement | Priority |
|---|---|---|
| RQ-5.3.3.1 | Collections tree: collections, nested folders (empty too), requests with method colour, saved responses as children. | Must |
| RQ-5.3.3.2 | Context menus: new request / folder, rename, duplicate (deep, with saved responses), move, delete with confirmation (#47), export, settings. | Must |
| RQ-5.3.3.3 | Drag and drop of requests and folders within and between collections. | Must |
| RQ-5.3.3.4 | Filter (case-insensitive, expands matches, count) and sort (name A–Z / Z–A, method). | Must |
| RQ-5.3.3.5 | + New drop-down (Request, Folder in…, Collection, Environment) and Postman v2.0 / v2.1 import / export with file pickers. | Must |
| RQ-5.3.3.6 | History: newest first, cap 100, opens a new tab. | Must |
| RQ-5.3.3.7 | Collection / folder settings dialog (variables, auth, scripts; ADR 0036). | Must |
| RQ-5.3.3.8 | "Changed by" marks from sync (shown when sharing lands in 3.8; the tree must have the slot). | Should |

### 3.4 Environments and variables (charter area 8) – DONE (no new ADR: no new package or structure)
| Id | Requirement | Priority |
|---|---|---|
| RQ-5.3.4.1 | Active environment picker, including a "No environment" choice (#55). | Must |
| RQ-5.3.4.2 | Environments dialog: list, rename, export, delete with confirmation, import; Esc closes (#55). | Must |
| RQ-5.3.4.3 | Variables dialog for an environment and for globals: key, value, enabled, secret (masked). | Must |
| RQ-5.3.4.4 | Hover over `{{name}}` shows value and scope; an unknown one says where it was looked for. | Must |

### 3.5 Settings (charter areas 10, 14, 16) – DONE (no new ADR)
| Id | Requirement | Priority |
|---|---|---|
| RQ-5.3.5.1 | Settings dialog with categories: General (timeout, follow redirects, certificate check, Edge-engine hosts), Appearance (theme). Saved in `data.json`, shared with WPF. | Must |
| RQ-5.3.5.2 | The shell's theme picker either moves into Settings or stays and stays in sync with it. | Should |

### 3.6 Cookies and code dialog (charter area 14) – DONE (cookie jar in the response viewer, ADR 0061; no new ADR)
| Id | Requirement | Priority |
|---|---|---|
| RQ-5.3.6.1 | `</>` Code dialog: cURL, PowerShell, C# HttpClient, JavaScript fetch; variables filled in; Copy. | Must |
| RQ-5.3.6.2 | The cookie jar view (if not fully covered by RQ-5.3.2.3). | Must |

### 3.7 Shortcuts and window chrome
| Id | Requirement | Priority |
|---|---|---|
| RQ-5.3.7.1 | Ctrl+Enter, Esc (cancel), Ctrl+S, Ctrl+Shift+S, Ctrl+T, Ctrl+W, Ctrl+Alt+W, Ctrl+L work as in WPF; on macOS Cmd replaces Ctrl. | Must |

### 3.8 Sharing and account (charter areas 13, 17) – DONE (ADR 0059 amendment 2; RQ-5.3.8.3 with RQ-4.1 to 4.3)
| Id | Requirement | Priority |
|---|---|---|
| RQ-5.3.8.1 | Account menu: switch profile, add account (OIDC sign-in in the system browser), sign out (keep / remove). | Must |
| RQ-5.3.8.2 | Share dialog, invites with Accept / Decline, sync status strip, conflict list with Keep mine / Take theirs. | Must |
| RQ-5.3.8.3 | The three phase-4 dialogs of RQ-4.1 to RQ-4.3, in Desktop too. | Must |
| RQ-5.3.8.4 | Sharing switched on in `Shell.cs` the same way as in WPF (`sharing.json` / `GHOSTMAN_SHARING`). | Must |

### 3.9 Edge fallback (charter area 16; ADR 0043) – DONE (ADR 0064)
| Id | Requirement | Priority |
|---|---|---|
| RQ-5.3.9.1 | On Windows, Desktop sends a Cloudflare-challenged request through WebView2 as WPF does, including the "Bot check" window. Needs an ADR, since WebView2 is not yet a Desktop package. | Must |
| RQ-5.3.9.2 | On macOS / Linux, a challenged request ends with a readable message saying the bot check cannot be passed on this OS (or a platform web view, decided in that ADR). | Must |

### 3.10 macOS and Linux key stores (ADR 0031) – DONE (ADR 0063; not yet run on macOS / Linux)
| Id | Requirement | Priority |
|---|---|---|
| RQ-5.3.10.1 | macOS: the device key is held in the Keychain; secrets survive a restart. | Must |
| RQ-5.3.10.2 | Linux: the device key is held through libsecret (Secret Service); secrets survive a restart. | Must |
| RQ-5.3.10.3 | With no secret store (headless Linux) the app says once that secrets are kept for this session only, and still never writes them in clear. | Must |
| RQ-5.3.10.4 | The approach (P/Invoke vs a CLI such as `security` / `secret-tool` vs a package) is decided in an ADR. | Must |

AC for 3.10: `CanarySecretTests`-style check per OS that no secret appears in clear in `data.json`, backups or logs.

## 4. Phase 4 completion: personal sync (milestone M2)

| Id | Requirement | Source | Priority |
|---|---|---|---|
| RQ-4.1 (DONE) | First sign-in with data on both sides asks merge / replace / keep local (backup first) instead of merging silently: the window sets `SharingViewModel.AskFirstSyncAction`. | ADR 0056, 4.3 | Must |
| RQ-4.2 (DONE) | Before a push that contains literal tokens, a warning lists them and lets the user cancel: the window sets `AskTokenLeakWarning`. | ADR 0057, 4.7 | Must |
| RQ-4.3 (DONE) | The losing versions of resolved conflicts are listed and can be restored (`RecoverableVersions`, `RestoreVersion`). | ADR 0056, 4.6 | Must |
| RQ-4.4 (DONE) | Personal sync sits behind a flag, off by default; shared collections keep working with it off. Who can turn it on (setting, `sharing.json` field, server-side) is decided in a short ADR. | plan 4, rollout, ADR 0068 | Must |
| RQ-4.5 | Two weeks of team dogfood on real data with the flag on, then an opt-in beta; findings filed as issues. | plan 4, rollout | Must |
| RQ-4.6 | A QA agent pass over areas 13 and 17 (last run 2026-11-13, before phases 3 and 4). | plan §10 gates | Must |

RQ-4.1 to 4.3 land in WPF first (users are on WPF) and in Desktop with 3.8. AC: a real-window run with two scratch
profiles on one account shows each dialog, and each answer has the effect the ADR describes.

## 5. Phases 2 and 3 leftovers (milestone M3)

| Id | Requirement | Source | Priority |
|---|---|---|---|
| RQ-2.1 | The loopback ports (`OidcSignIn.DefaultPorts`) are checked against the real Auth0 tenant; the result is recorded in ADR 0033. | 2.1, ADR 0033 point 4 (done 2026-11-26) | Must |
| RQ-2.2 | "Sign out everywhere": revokes every refresh token of the account through the broker's management API; other devices are signed out at their next refresh and keep their local data. | 2.3 (c), ADR 0034 | Should |
| RQ-2.3 | Built-in service address and client id: the app reaches the hosted service with no `sharing.json`; the file stays as an override (self-hosting, Q2). | 2.4, ADR 0033 | Must |
| RQ-3.1 | Server CLI `import <json-store>` copies a JSON-file store into PostgreSQL: idempotent, refuses a non-empty target unless told, reports counts, keeps revisions and tombstones. | 3.1 step 3, ADR 0046 | Should |

## 6. Launch gates (milestone M3)

| Id | Requirement | Priority |
|---|---|---|
| RQ-L1 | Security review of server, sign-in and sync (threat model, auth on every route for other users' ids, secrets never on the wire). | Must |
| RQ-L2 | Hosting region chosen and stated in the privacy policy (Q3). | Must |
| RQ-L3 | Issuer host name confirmed or moved to an own domain while the user count is small (Q8). | Must |
| RQ-L4 | Restore drill run on the hosted database and recorded; kill switch tested against the hosted service. | Must |
| RQ-L5 | Terms and privacy policy published at a public URL linked from the sign-in flow. | Must |

## 7. Phase 5 after the ports (milestones M4, M5)

| Id | Requirement | Source | Priority |
|---|---|---|---|
| RQ-5.4 | A UI test driver that runs on Windows, macOS and Linux; the QA charter and the `qa-engineer` agent use it instead of Windows UI Automation. | 5.4 (done, ADR 0065) | Must |
| RQ-5.5 | Per-OS packages: signed Windows installer, signed and notarised macOS app, Linux package (format in ADR); in-app update check. | 5.5 (done, ADR 0066) | Must |
| RQ-5.6 | Retire WPF once M1 and M4 are met: remove `Ghostman.App` and `tests/Ghostman.Tests`, move remaining window checks to Desktop tests, update README, CLAUDE.md, handover and charter. | 5.6 | Must |
| RQ-5.7 | A full charter and accessibility pass on each OS before it ships (Q6: Windows 10/11, macOS 13+, Ubuntu LTS). | plan §10 | Must |
| RQ-5.8 | CI runs again for every PR once the Actions quota returns (1 Dec 2026), including the Desktop job on three OSes. | CI note | Must |

## 8. Open defects and deviations (GitHub issues)

Fix in the area's port PR where it touches the same code, otherwise in small PRs. Re-check first: some predate
later work.

| Issue | Summary | Severity | Action |
|---|---|---|---|
| #45 | Tab strip wraps into many rows | S3 | Looks fixed by the single-line strip; verify, close |
| #58 | Secrets shown / stored / exported in clear | S4 | Storage fixed by ADR 0031; verify display and export, close or narrow |
| #68 | Server: no quotas, whole-store lock | – | Fixed by ADRs 0046, 0050; verify, close |
| #36 | No default User-Agent / Accept / Accept-Encoding | S3 | Fix in Core (both UIs) |
| #46, #142 | Screen-reader names; response text not updated | S3 | RQ-G6, RQ-5.3.2.6 |
| #47 | No delete confirmation for collection / request | S3 | RQ-5.3.3.2 (and WPF) |
| #48 | Body on GET / HEAD silently dropped | S3 | Decide: send it, or say it is not sent |
| #121 | Params values percent-encoded twice | S3 | Fix in Core `RequestBuilder` |
| #118 | Code dialog cURL keeps unencoded spaces | S3 | Fix in Core |
| #119 | cURL paste ignores `--json`, `--oauth2-bearer`, `-T` | S3 | Fix in Core |
| #120 | Import drops collection scripts without saying so | S3 | Fix in Core import notice |
| #52, #122 | Beautify: no undo; literal number turned into a variable | S4 | Editor / Core |
| #53, #54, #56, #57, #59 | Multipart details, redirects not shown, export drops collection variables, long single-line bodies, cryptic errors | S4 | Backlog |
| #55 | Esc on Environments dialog; no "No environment" | S4 | RQ-5.3.4.1–2 |
| #60 | Known gaps vs Postman | S4 | Tracking only, see §9 |

## 9. Not required (deferred or out of scope)

Recorded so they are not mistaken for open requirements. Each needs an owner decision and an ADR before work starts.
- Plan §12: R1 secret sync (end-to-end encrypted), R2 push notifications instead of polling, R3 field-level
  merge, R4 viewer role / version history / theme sync, R5 SQLite local store, R6 per-device sign-out.
- Product gaps vs Postman (charter known gaps): OAuth 1/2, Digest, AWS, NTLM, Hawk auth; GraphQL and binary
  bodies; collection runner, `setNextRequest`, `gm.sendRequest`; mock server; WebSocket / gRPC / SSE; persistent
  and hand-added cookies; initial-vs-current variable values; response Preview / Visualize; proxy and per-request
  settings; import of Postman folder / collection scripts.
- Out of scope: web client, mobile, billing, real-time co-editing.

## 10. Suggested order

1. 5.3 ports in §3 order (3.1 → 3.10), with the WPF halves of RQ-4.1–4.3 slotted in early because they unblock M2.
2. RQ-4.4 flag, then RQ-4.6 QA pass, then dogfood (RQ-4.5).
3. In parallel when the tenant and host exist: RQ-2.1, RQ-2.3, then §6 gates.
4. RQ-5.4 driver, RQ-5.5 packaging, per-OS passes, RQ-5.6 retire WPF.
5. Issues in §8 alongside the port that touches them.

## 11. Open questions for the owner

| # | Question | Needed by |
|---|---|---|
| OQ1 | Does the Auth0 tenant exist yet, and what is the hosted service's address? (Auth0 tenant `dev-odfsvxv3n6n4zi14.us.auth0.com` created 2026-11-26; hosted service address still pending and blocks RQ-2.3, RQ-L3.) | M3 |
| OQ2 | Who flips the personal-sync flag during dogfood: a local setting, a `sharing.json` field, or the server per account? | **Answered 2026-11-27 (ADR 0068):** Server-side per account (`Sync:PersonalSyncUsers` / `Sync:PersonalSyncEnabled`), off by default, reported by `GET /v1/workspace/personal`. |
| OQ3 | Is "Sign out everywhere" still wanted for launch, given it needs management credentials on the server? | RQ-2.2 |
| OQ4 | Is a JSON → PostgreSQL import needed at all, i.e. is any JSON-store deployment in use that must move? | RQ-3.1 |
| OQ5 | Linux package format (AppImage, Flatpak, .deb) and update channel. | **Answered 2026-11-25 (ADR 0066):** `.deb` + `AppImage` on Linux; GitHub Releases for the update channel. |
| OQ6 | Body on GET / HEAD (#48): send it like Postman, or keep dropping it with a visible note? | §8 |
