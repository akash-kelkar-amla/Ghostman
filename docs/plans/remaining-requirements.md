# Requirements: remaining work

Status: updated 2026-12-18, against `feature/teams` at `5074b8a`. Covers every item still open in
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

| Milestone | Means | Needs | Status |
|---|---|---|---|
| M1 Desktop parity on Windows | Avalonia app does everything the WPF app does on Windows | §3 (5.3), RQ-G* | **Done** |
| M2 Personal sync rollout | Phase 4 usable and on behind a flag for dogfood | §4 | **Dogfood started 2026-12-09** (RQ-4.6 done; RQ-4.5 open, allow-list = owner only; #228 and #230–#233 fixed on `main`, redeploy before widening) |
| M3 Hosted service takes real users | Launch gates passed | §5, §6, M2 | Launch gates done; `main` deployed 2026-12-09 with `/legal/*` live (RQ-4.5 dogfood open) |
| M4 macOS / Linux release | Packages per OS, charter pass per OS | M1, §3.10, §7 (5.4, 5.5) | **Done** (`RQ-5.7` automated cross-platform QA & packaging passed on Windows, macOS, and Ubuntu in run `47630025063`; `RQ-5.8` done) |
| M5 WPF retired | One UI codebase | M1, M4, 5.6 | **Done** (`Ghostman.App` & `Ghostman.Tests` removed, PR #206) |

## 2. Requirements for every item (RQ-G)

| Id | Requirement | Priority |
|---|---|---|
| RQ-G1 | Work on a `feature/<topic>` branch, one feature per PR, merged by the owner; never commit to `main`. | Must |
| RQ-G2 | A new package, layer or storage format has an ADR first (`/senior-architect`). | Must |
| RQ-G3 | Logic lives in Core or a view model in Presentation; Desktop and App views stay thin. Desktop does not change Core or Presentation for its own sake and never breaks `Ghostman.App`. A shared fix (as in PR #171) is fine when it fixes both front ends. | Must |
| RQ-G4 | Tests in the matching project (`/csharp-xunit`); `dotnet test` passes in full on Windows. Desktop tests show the window and assert on what is drawn (ADR 0058). | Must |
| RQ-G5 | Every UI change is exercised in the real window with `GHOSTMAN_DATA` or `GHOSTMAN_HOME` pointing at scratch data; the user's real `data.json` is never opened. | Must |
| RQ-G6 | Every new control has a screen-reader name, a role and a keyboard path (#46). | Must |
| RQ-G7 | All themes apply to every new control, including a switch while the window is open. | Must |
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

### 3.7 Shortcuts and window chrome – DONE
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
| RQ-4.6 (DONE) | A QA agent pass over areas 13 and 17 (done 2026-11-30 and re-verified on `dev` `86f9884` on 2026-12-04 in `qa/reports/2026-12-04-1930/report.md`). | plan §10 gates | Must |

RQ-4.1 to 4.3 land in WPF first (users are on WPF) and in Desktop with 3.8. AC: a real-window run with two scratch
profiles on one account shows each dialog, and each answer has the effect the ADR describes.

## 5. Phases 2 and 3 leftovers (milestone M3)

| Id | Requirement | Source | Priority |
|---|---|---|---|
| RQ-2.1 (DONE) | The loopback ports (`OidcSignIn.DefaultPorts`) are checked against the real Auth0 tenant; the result is recorded in ADR 0033. | 2.1, ADR 0033 point 4 (done 2026-11-26, `dd0950d`) | Must |
| RQ-2.2 (Deferred) | "Sign out everywhere": revokes every refresh token of the account through the broker's management API; other devices are signed out at their next refresh and keep their local data. | 2.3 (c), ADR 0034 (deferred post-launch 2026-12-05) | Should |
| RQ-2.3 (DONE) | Built-in service address and client id: the app reaches the hosted service with no `sharing.json`; the file stays as an override (self-hosting, Q2). | 2.4, ADR 0033, ADR 0070 | Must |
| RQ-3.1 (DONE) | Server CLI `import <json-store>` copies a JSON-file store into PostgreSQL: idempotent, refuses a non-empty target unless told, reports counts, keeps revisions and tombstones. Built as `Ghostman.Server import <store.json>`: it always refuses a non-empty database; to overwrite one, run `backup` on the JSON store and `restore` into PostgreSQL. | 3.1 step 3, ADR 0046 (amendment 2026-11-30) | Should |

## 6. Launch gates (milestone M3)

| Id | Requirement | Priority |
|---|---|---|
| RQ-L1 (DONE) | Security review of server, sign-in and sync (reviewed 2026-12-04: `ServerApp.cs` routes require auth + `Who(p)` + `SharedStore`/`PgSharedStore` membership/owner checks, zero-body logging, rate limiting; `OidcSignIn.cs` uses S256 PKCE, `state`, loopback listener, encrypted `session.json`; `CanarySecretTests` + QA verify secrets never cross the wire). | Must |
| RQ-L2 (DONE) | Hosting region chosen and stated in the privacy policy (Q3; App Service in `indiasouthcentral`, ADR 0070; database on Neon in Singapore since 2027-01-02, ADR 0099; `docs/legal/privacy.md` §4 & §6). | Must |
| RQ-L3 (DONE) | Issuer host name confirmed or moved to an own domain while the user count is small (Q8; confirmed keeping `dev-odfsvxv3n6n4zi14.us.auth0.com` on 2026-12-05). | Must |
| RQ-L4 (DONE) | Restore drill run on the hosted database and recorded (2026-12-01T14:14:33Z in `docs/deploy/azure.md`); kill switch and HTTP->HTTPS redirect tested against `https://ghostman-api.azurewebsites.net`. | Must |
| RQ-L5 (DONE) | Terms and privacy policy published at a public URL linked from the sign-in flow (`Ghostman.Server` serves `/legal/terms` and `/legal/privacy` from `docs/legal/`; linked from Account menu and Sign-in tooltip in Desktop and WPF). | Must |

## 7. Phase 5 after the ports (milestones M4, M5)

| Id | Requirement | Source | Priority |
|---|---|---|---|
| RQ-5.4 (DONE) | A UI test driver that runs on Windows, macOS and Linux; the QA charter and the `qa-engineer` agent use it instead of Windows UI Automation. | 5.4 (done, PR #198, ADR 0065) | Must |
| RQ-5.5 (DONE) | Per-OS packages: signed Windows installer, signed and notarised macOS app, Linux package (format in ADR); in-app update check. | 5.5 (done, PR #199, ADR 0066; Microsoft Store package ADR 0097) | Must |
| RQ-5.6 (DONE) | Retire WPF once M1 and M4 are met: remove `Ghostman.App` and `tests/Ghostman.Tests`, move remaining window checks to Desktop tests, update README, CLAUDE.md, handover and charter. | 5.6 | Must |
| RQ-5.7 (DONE) | A full charter and accessibility pass on each OS before it ships (Q6: Windows 10/11, macOS 13+, Ubuntu LTS). | plan §10 (`.github/workflows/cross-platform-qa.yml`, PR #202; Windows pass 2026-12-06 + macOS/Linux/Windows CI run `47630025063` on `552e9f6`) | Must |
| RQ-5.8 (DONE) | CI runs again for every PR once the Actions quota returns (1 Dec 2026), including the Desktop job on three OSes. | CI note (`.github/workflows/ci.yml`, `cde3c40`, `1f9734b`, `45fbc90`) | Must |

## 8. Open defects and deviations (GitHub issues)

All issues below from the earlier QA runs have been fixed in `dev` or confirmed fixed by the 2026-11-25 QA run; verify and close on GitHub where still open.

| Issue | Summary | Severity | Status |
|---|---|---|---|
| #45 | Tab strip wraps into many rows | S3 | Confirmed fixed (2026-11-25 QA run); close on GitHub |
| #58 | Secrets shown / stored / exported in clear | S4 | Storage fixed by ADR 0031, confirmed fixed (2026-11-25); verify export, close |
| #68 | Server: no quotas, whole-store lock | – | Fixed by ADRs 0046, 0050; confirmed fixed (2026-11-25); close on GitHub |
| #36, #121 | No default User-Agent / Accept; params percent-encoded twice | S3 | **Fixed** in `c266a6c` (PR #195) |
| #46, #142 | Screen-reader names; response text not updated | S3 | **Fixed** (#142 in Desktop `#185` / WPF; #46 in `df2c2d8`) |
| #47 | No delete confirmation for collection / request | S3 | **Fixed** in `df2c2d8` |
| #48, #53, #54 | Body on GET / HEAD dropped; multipart details; redirects not shown | S3/S4 | **Fixed** in `9a832ac` (sends GET/HEAD bodies, Postman-style multipart, 10-redirect limit + final URL) |
| #118, #119 | Code dialog cURL unencoded spaces; cURL paste ignores `--json`, `--oauth2-bearer`, `-T` | S3/S4 | **Fixed** in `d1f7719` |
| #56, #120 | Export drops collection variables; import drops collection scripts without notice | S4 | **Fixed** in `bf321a6` |
| #52, #57, #122 | Beautify undo & literal numbers; long single-line bodies | S4 | **Fixed** in `ddd2ce9` |
| #59 | Cryptic send and import errors | S4 | **Fixed** in `92f3bdd` |
| #55 | Esc on Environments dialog; no "No environment" | S4 | **Fixed** in `df2c2d8` (WPF) and earlier in Desktop |
| #204 | `QA-056`: SettingsTabView clips right-hand controls at 820x520 | S3 | **Fixed** in `91e50d7` (PR `#205`); close on GitHub |
| #298 | `QA-071`: app crashes on **Get New Access Token** when the token URL is not a valid absolute URL | S1 | **Fixed** in `feature/oauth2-token-fixes`; close on GitHub |
| #299 | `QA-072`: **Get New Access Token** ignores `{{variables}}` | S2 | **Fixed** in `feature/oauth2-token-fixes`; close on GitHub |
| #300 | `QA-073`: with personal sync on, sharing a collection uploads nothing | S2 | **Fixed** in `feature/sync-share-and-lost-reply`; close on GitHub |
| #301 | `QA-074`: deleting an item after its first upload's reply was lost can leave it on the server | S2 | **Fixed** in `feature/sync-share-and-lost-reply`; close on GitHub |
| (not filed) | With personal sync on, deleting a collection, folder, request or environment, clearing the globals or moving a request to another collection never reached the server | S2 | **Fixed** in `feature/personal-sync-deletes`, and for the last collection in `feature/delete-last-collection` (ADR 0054). What was deleted before the fix is still in the cloud |
| (not filed) | With a team workspace selected, an imported or duplicated collection, or one made by Save as, stayed local: it was missing from the team and showed only under Personal / All workspaces | S2 | **Fixed** in `bugfix/import-into-team-workspace` (ADR 0089). Collections imported before the fix stay local; share them with the team from their Share dialog |
| #60 | Known gaps vs Postman | S4 | Tracking only, see §9 and groomed backlog in §12 |

## 9. Not required (deferred or out of scope)

Recorded so they are not mistaken for open requirements. Each needs an owner decision and an ADR before work starts.
- Plan §12: R1 secret sync (end-to-end encrypted), R2 push notifications instead of polling, R3 field-level
  merge, R4 viewer role / version history / theme sync, R5 SQLite local store, R6 per-device sign-out.
- Product gaps vs Postman (charter known gaps): WebSocket / SSE requests outside GraphQL; response Visualizer (`gm.visualizer.set`). *(OAuth 1/2, Digest, AWS SigV4, NTLM, Hawk auth were implemented in `adcd973`; GraphQL bodies in `5a9007a`, ADR 0067, and the full GraphQL client in `64ab633`, ADR 0094; gRPC in `eac0f63`, #249, ADR 0080; HTML Preview in `e01e2c1`, ADR 0075; Proxy & Certificates in `1d98ab6`, ADR 0076; Persistent cookies in `f0223c4` and hand-added cookies in `feature/manual-cookies`, ADR 0077, #244; Dynamic variables in `ba8b86a`; Per-request settings in `d5bf4ff`, ADR 0086; URL↔Params two-way sync in `a8af6b3`; Binary bodies in `a6dc950`; Collection Runner in `4046d19`; `gm.sendRequest` in `c4de0a8`; AI Documentation in `470a2ad` & Postman round-trip in `ca9261c`, ADR 0087; AI Test Generator & Runner in `c2f6731`, ADR 0088; Teams, RBAC, SMTP invites, Live Team Switcher & Ownership Transfer in `08fb7af`..`4794f5f`, ADRs 0071–0074, 0089–0090; Collection-level auth & scripts sync in `b40983c`, #251; Local mock server in `feature/local-mock-server`, #250, ADR 0081; Common script modules via `require` in `feature/script-require-modules`, #246, ADR 0091.)*
- Out of scope: web client, mobile, billing, real-time co-editing.

## 10. Suggested order

1. ~~Finish `RQ-3.1`~~ (**Done:** `import` command) and verify CI (`RQ-5.8`).
2. ~~Deploy the hosted service per ADR 0070 ([`docs/deploy/azure.md`](../deploy/azure.md))~~ (**Done 2026-12-01:** `https://ghostman-api.azurewebsites.net`, `indiasouthcentral`) → unblocks `RQ-2.3` and launch gates `RQ-L2`–`RQ-L5`.
3. Run `RQ-4.6` (QA pass over areas 13 and 17) and `RQ-4.5` (two weeks of dogfood with the personal sync flag on, then opt-in beta).
4. ~~Complete launch gates (`RQ-L1`–`RQ-L5`) and decide `RQ-2.2` ("Sign out everywhere")~~ (**Done 2026-12-05:** `RQ-L1`–`RQ-L5` done; `RQ-2.2` deferred post-launch; redeploy `Ghostman.Server` to publish `/legal/*`).
5. Run per-OS charter and accessibility passes (`RQ-5.7`), then retire WPF (`RQ-5.6`).

## 11. Open questions for the owner

| # | Question | Needed by |
|---|---|---|
| OQ1 | Does the Auth0 tenant exist yet, and what is the hosted service's address? (**Answered:** Auth0 tenant `dev-odfsvxv3n6n4zi14.us.auth0.com` created 2026-11-26; hosted service live at `https://ghostman-api.azurewebsites.net` in `indiasouthcentral` as of 2026-12-01; unblocks RQ-2.3.) | M3 |
| OQ2 | Who flips the personal-sync flag during dogfood: a local setting, a `sharing.json` field, or the server per account? | **Answered 2026-11-27 (ADR 0068):** Server-side per account (`Sync:PersonalSyncUsers` / `Sync:PersonalSyncEnabled`), off by default, reported by `GET /v1/workspace/personal`. |
| OQ3 | Is "Sign out everywhere" still wanted for launch, given it needs management credentials on the server? (**Answered 2026-12-05:** Deferred to post-launch.) | RQ-2.2 |
| OQ4 | Is a JSON → PostgreSQL import needed at all, i.e. is any JSON-store deployment in use that must move? | **Answered:** built anyway as a one-off move, `Ghostman.Server import <store.json>` (ADR 0046, RQ-3.1). |
| OQ5 | Linux package format (AppImage, Flatpak, .deb) and update channel. | **Answered 2026-11-25 (ADR 0066):** `.deb` + `AppImage` on Linux; GitHub Releases for the update channel. |
| OQ6 | Body on GET / HEAD (#48): send it like Postman, or keep dropping it with a visible note? | **Answered (`9a832ac`):** Send GET/HEAD bodies and their `Content-Type` like Postman. |

## 12. Groomed post-M5 backlog (Postman parity & polish)

Groomed 2026-12-06 against Postman desktop baseline (`qa/CHARTER.md`, `README.md`, `handover.md`). Each item in P1–P3 requires an ADR where it introduces a new layer, package, or storage format (`RQ-G2`).

### P0 — Release & Platform Readiness
| Id | Item | Source | Effort | Notes |
|---|---|---|---|---|
| `BL-01` | macOS 13+ & Ubuntu LTS QA and accessibility passes (`RQ-5.7`) | §7, ADR 0063 | M | Verifies Keychain / `secret-tool` key stores and packaging on real OSes. **macOS is deferred: its CI and release packages are paused (2026-12-31); v1.3.0 is the last release with `.dmg` files.** To resume: add `macos-26-intel` back to `ci.yml`, switch `package-macos` back on in `release.yml` (see the note there), restore the Mac row and badge in `README.md`, then settle `MvvmEquivalenceTests.Behavior4_Supports_subsequent_send_after_cancelled_send` (still sending 10 s after a cancel, run `53009438218`; checked 2026-12-31: most likely a stalled runner, not an app bug. About 7,800 cancel-then-send rounds on Windows never got stuck, and freezing the thread that finishes the send gave the same failure; not tried on a Mac) and `CookieJarStoreTests.Save_NeverWritesCookiesInClearText` (run `53005314739`). |
| `BL-02` | Personal sync dogfood & opt-in beta (`RQ-4.5`) | §4, ADR 0068 | S | Started 2026-12-09 for the owner (`Sync__PersonalSyncUsers`); #228 is fixed (PR #258); widen after redeploying current `main`. |
| `BL-03` | GitHub issue housekeeping (`#204`, `#60`) | §8 | XS | **Done 2026-12-09:** `#60` split into #240–#252 and closed. |

### P1 — High-Value Postman Core Parity
| Id | Item | Postman Baseline / Gap | Effort | Notes |
|---|---|---|---|---|
| `BL-04` | `gm.sendRequest` (async HTTP in scripts) | `pm.sendRequest(req, cb)` for token fetching/seeding | M | **Done (`c4de0a8`):** supports string/object forms, callback and top-level `await`. |
| `BL-05` | Proxy settings (global & per-app) | HTTP/HTTPS/SOCKS proxy, auth, and bypass list | M | **Done (`1d98ab6`, ADR 0076):** System / None / Manual proxy with auth, bypass list, client certs & custom CA. |
| `BL-06` | Collection Runner + `setNextRequest` | Sequential/data-driven (CSV/JSON) runs with iterations, delay, and chaining | L | **Done (`4046d19`):** sequential runner with iterations, CSV/JSON data, delay, and `setNextRequest`. |
| `BL-07` | Binary file body (`BodyType.Binary`) | Raw binary file upload without multipart wrapping | S | **Done (`a6dc950`):** raw binary upload, Postman `mode: file` round-trip, file picker. |
| `BL-08` | URL ↔ Query Params two-way sync | Editing `?a=1` in URL updates Params grid and vice versa | S | **Done (`a8af6b3`):** live two-way sync preserving disabled rows and descriptions. |
| `BL-09` | Dynamic variables (`{{$guid}}`, `{{$timestamp}}`, etc.) | Built-in `{{$...}}` generators resolved at send time | S | **Done (#242):** seven core generators in `DynamicVariables`, resolved by `VariableResolver`; Postman's faker names (`$randomFirstName`, …) not included. |

### P2 — Medium-Value Postman Parity (Power-User & Team Ergonomics)
| Id | Item | Postman Baseline / Gap | Effort | Notes |
|---|---|---|---|---|
| `BL-10` | Initial vs. Current variable values | Separate shared/exported `Initial` values from local `Current` values | M | **Done (#243, ADR 0095):** `Variable.Initial` is what exports and sync carry; `Value` is the local current value that requests use and scripts write; data version 29. No reset / persist command yet. |
| `BL-11` | Persistent & manual cookies | Option to persist cookies across restarts + add/edit cookies manually | S–M | **Done (#244, ADR 0077):** encrypted `cookies.json` per profile, Settings > Keep cookies between runs; Cookies tab **Add** / **Edit** (domain + Set-Cookie line, `ManualCookies`). |
| `BL-12` | Response Preview & Visualizer | Rendered HTML/Image/PDF Preview tab + `gm.visualizer.set` | M | **HTML Preview done (`e01e2c1`, ADR 0075).** Visualizer (`gm.visualizer.set`) still open. |
| `BL-13` | Per-request settings tab | Per-request timeout, redirects, SSL verification, HTTP version | S | **Done (#241, ADR 0086):** timeout, redirects and SSL verification per request, Postman `protocolProfileBehavior` round trip; HTTP version not included. |
| `BL-14` | Common script modules (`require`) | Built-in `uuid`, `lodash`, `moment`, `crypto-js`, `cheerio` | M | **Done (#246, ADR 0091):** vendored ESM bundles loaded lazily per run with private `ghostman:rng` CSPRNG; unknown modules fail clearly. |
| `BL-15` | WebSocket / SSE client | Real-time WS and Server-Sent Events request tabs | L | Split from gRPC to keep scope manageable. |
| `BL-16` | Collection-level auth & scripts sync | Share collection auth/scripts with teammates (like folders) | M | **Done (`b40983c`, #251):** `CollectionDef` carries `Auth`, `PreRequestScript`, and `PostResponseScript`; auth secrets are blanked via `SyncSecrets.ForUpload`/`KeepLocal` (ADR 0082). |

### P3 — Nice-to-Have / Strategic / Post-Launch
| Id | Item | Source / Baseline | Effort | Notes |
|---|---|---|---|---|
| `BL-17` | Local mock server | Serve Saved Responses (Examples) on a local HTTP port | L | **Done (`feature/local-mock-server`, #250, ADR 0081):** `MockMatcher` & loopback-only `MockServer` (`HttpListener`), `MockServerViewModel`, `MockServerView` tab, footer chip, and `{{mockUrl}}` env variable helper. |
| `BL-18` | gRPC client | Protobuf reflection / `.proto` import and unary/streaming calls | L | **Done (#249, ADR 0080):** Core engine (PR 1: `RequestKind`, gRPC request fields at schema 27, schema from reflection or a `.protoset`, `DynamicProtoCodec`, `GrpcCaller` for all four call kinds with metadata, trailers and deadlines) and the gRPC tab (PR 2: `GrpcViewModel`, `GrpcView`, **New > Request > gRPC**, per-host schema cache, example message, export notice). Follow-up: the Auth tab for gRPC (Bearer, Basic, API key and OAuth 2.0 as metadata, inherited auth included; `GrpcAuth`). Deferred: `.proto` text files, saved responses for gRPC. |
| `BL-23` | GraphQL client | Schema, completion, validation, explorer, subscriptions | L | **Done (`64ab633`, ADR 0094):** **New > Request > GraphQL**, schema from introspection / file / URL, query editor and explorer, WebSocket and SSE subscriptions, `@defer`, uploads, persisted queries, collection from schema. Not included: every validation rule of the spec, AWS AppSync's protocol. |
| `BL-40` | Performance testing & reports | Postman performance runs: virtual users, load profiles, limits | L | **Proposed (ADR 0096):** load on one or more APIs from one or more collections, latency percentiles, pass/fail limits, HTML / JSON / CSV report, comparison of two runs. Not started. |
| `BL-19` | API docs / Markdown viewer | Render collection, folder, and request Markdown descriptions | S–M | **Done (`470a2ad`, `ca9261c`, ADR 0087):** Request **Docs** tab + Collection/Folder Documentation viewer & recursive AI generator, with Postman v2.1 import/export round-trip. |
| `BL-20` | "Sign out everywhere" (`RQ-2.2`) | Revoke all refresh tokens via Auth0 management API | M | Deferred post-launch (§5). |
| `BL-21` | Desktop cosmetic polish | Title-bar icon, Settings Close button, "No response yet" placeholder, dark fold markers, collapsible sidebar | S | **Done (PRs #222–#226).** |
| `BL-22` | Deferred sync enhancements (`R1`–`R6`) | E2EE secret sync, push notifications, field-level merge, viewer role / version history, SQLite store, per-device sign-out | L | Revisit after personal sync dogfood (`RQ-4.5`). |
