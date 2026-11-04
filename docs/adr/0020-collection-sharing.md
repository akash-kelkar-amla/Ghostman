# ADR 0020: Collection sharing through a sync server

Status: accepted

## Context
Ghostman is single-user: everything lives in `%APPDATA%\Ghostman\data.json`. The owner needs to invite people to one collection and see their saved changes (and they see the owner's) without exchanging files.

## Decision
- **Sync server.** New project `src/Ghostman.Server` (ASP.NET Core minimal API, in-box framework, JSON file store behind an `ISharedStore` interface so a database can replace it). The server is the single source of truth for *shared* collections only; unshared collections stay local in `data.json`.
- **Identity: Microsoft Entra sign-in.** The app signs in with the system browser (auth code + PKCE) and sends the access token as a Bearer token; the server validates it. A user is identified by their Entra object id plus email. Invites are by email: the owner enters an address, the server stores a pending invite, and it becomes a membership the first time that user signs in.
- **Roles.** `Owner` (invite/remove, delete, edit) and `Editor` (edit requests and folders in the collection). No viewer role yet.
- **Dependencies (the only new ones, allowed by this ADR).** `Microsoft.Identity.Client` (MSAL) in `Ghostman.App`; `Microsoft.AspNetCore.Authentication.JwtBearer` in `Ghostman.Server`. Everything else is in-box. `Ghostman.Core` stays dependency-free.
- **Core additions (UI-free).** `Models`: `SharedCollectionRef` (server collection id, last pulled revision), `Member`. `Sharing`: `ISharingClient` (HTTP implementation, plus a fake in tests) with `Share`, `Invite`, `Members`, `Pull(since)`, `Push(requestChanges)`. `Collection` gets an optional `SharedId`; its requests get a stable `Id` and `Revision`.
- **Sync model.** Each shared collection has a monotonically increasing revision on the server; every request carries the revision it was last synced at. Save pushes only the changed requests (optimistic concurrency: the push states the base revision). The app polls `GET /collections/{id}/changes?since=<rev>` every few seconds while open and merges what comes back, so a collaborator's saved change appears without a restart. Only *saved* requests sync; unsaved tab edits stay private (matches "as soon as they save").
- **Conflicts.** Granularity is the request. If the server's copy of a request moved past the pusher's base revision, the push is rejected for that request, the app pulls the server version, and the user chooses **Keep mine** (re-push on top) or **Take theirs**. Deletes win only if the deleter's base is current. No automatic field-level merge.
- **UI.** `SharingViewModel` (one per feature, wired in `MainViewModel`): context menu **Share...** on a collection opens a dialog with members, an invite box and remove buttons; shared collections show a small badge; a status line reports "synced / offline / conflict". Offline is non-fatal: saves queue locally and push when the server is reachable.
- **Secrets.** Environments are not shared by default (they hold tokens); only the collection's requests, bodies, auth *placeholders* and saved responses are. A saved request with a literal secret is shared as typed, so the Share dialog warns about this once.

## Options considered
- Shared folder (OneDrive/SMB): no invites or access control, awkward merging of one big JSON file. Rejected.
- Hosted backend (Firebase/Supabase): vendor lock-in and an account to manage, bigger dependency than one small server. Rejected.
- Real-time push (SignalR/SSE): nicer latency, more moving parts; polling meets "available once saved". Revisit if latency matters.
- Whole-collection last-writer-wins: simplest, but silently loses a teammate's edit to a different request. Rejected in favour of per-request revisions.

## Trade-offs
- Someone must host `Ghostman.Server` and register an Entra app; documented in the README.
- Two NuGet packages break the "no NuGet in src" rule, deliberately and only for auth.
- Polling costs a request every few seconds per open shared collection; fine for small teams.
- Conflict resolution is manual and per request; concurrent edits to the same request need a human choice.

## Delivery plan (separate PRs)
1. Core models, `ISharingClient`, sync/merge logic and conflict rules, with tests (fake server).
2. `Ghostman.Server` with store, invites, auth (token validation behind an interface so tests use a fake).
3. App: Entra sign-in, Share dialog, sync loop, status and conflict UI.

## Amendments (part 2, server)
- No `ISharedStore` interface: `SharedStore` is one class (JSON file, or memory when no path is given). Add the interface when a second store exists.
- Members are keyed by invite email; on first sign-in the caller's Entra object id is pinned to that seat, and only that id matches afterwards, so another account claiming the same email cannot take it.
- A collection the caller cannot see answers 404, a non-owner action 403, bad input 400.
- `ISharingClient` also carries create/list/invite/members/remove/delete; `HttpSharingClient` implements it with a token supplier (MSAL arrives with the app part).


## Amendments (part 3, app)
- **Sign-in** is `ISignIn` (Core) with an MSAL implementation in the app; the token cache is in memory, so users sign in once per launch (a persistent cache needs another package; deferred). Sharing is optional: without `sharing.json` the app is purely local.
- **Sync loop:** a 5 s timer plus an immediate sync after Save / Save response. A sync also discovers collections shared with the user and turns a collection into a local one when access is gone (owner stopped sharing, member removed).
- **Server updates are applied in place** (`RequestDef.CopyFrom`), and Save overwrites the stored request in place, so open tabs, the tree selection and a running sync keep the same object. A tab without unsaved edits reloads when a teammate changes its request; a tab with edits keeps them and its Save then wins (last explicit save wins; no warning yet).
- **Identity of requests:** Save as, Move and Duplicate give a request a new id; deletes and moves go through `Collection.RemoveRequest` so the server hears about them.
- **Leaving / stopping:** owner **Stop sharing** deletes the server copy; a member **Leave**s via `DELETE members/me`; both keep a local copy (`Collection.Unshare`). A shared collection cannot be deleted locally.
- **Conflicts** are listed under the collection list with Keep mine / Take theirs (ADR's "per request" rule, unchanged).

## Amendments (adversarial review fixes)
- **Sync cursor:** a push only moves the collection cursor to the server's new revision when nothing but our own changes were applied in between (`result.Revision == pulled + accepted`); otherwise the next pull re-fetches what a teammate pushed meanwhile. A server whose revision is below our cursor (restored from a backup) is pulled from scratch.
- **Stale saves:** a pull that changes a stored request bumps its in-memory `PullCount`; a tab remembers the value it saw. Saving a tab whose request moved on asks first ("changed by someone else ... Save anyway?"); no handler or "No" keeps the teammate's version and the user's draft. `PullCount` itself is not saved; instead each tab's state in `data.json` records whether it was stale when the app closed (`TabState.Stale`), so a restored tab still asks (#69). A flag rather than a base revision: the revision also moves when our own save is pushed, which would make every saved tab look stale.
- **In-flight syncs (#67):** `CollectionSync` checks after every server call that the collection still has the same `SharedId`. If sharing was stopped, left or disconnected meanwhile, the answer is dropped, so the now-local collection gets no revisions or cursor. A request or folder deleted while its push is on the way (also its first push, when it had no revision yet) gets a pending delete on top of the revision the server just accepted, so it is deleted there too.
- **Deletes:** a pull never resurrects a request with a pending local delete; if the server refuses the delete (a teammate edited it) the conflict persists, with Keep mine (delete it for everyone) or Take theirs (restore it), until resolved. Both sides deleting it is not a conflict.
- **Server writes are transactional per change:** every change is made on a copy, written, then swapped in, so a failed write leaves memory unchanged. The object-id pin of an invited address stays in memory until the next successful write.
- **Identity:** a token without an object id or an email/username claim is refused (403); `Auth:Scope`, if set, must appear in the token's `scp`.
- **Lost access:** a shared collection the signed-in account cannot see keeps its link and data, is skipped by sync, and is flagged in the status line; the Share dialog offers **Disconnect** (keep a local copy). Nothing is unlinked automatically any more.
- **Size caps (#68):** `SharedStore` refuses a push (413, nothing applied or written) that would put one request (saved responses included), one collection or the whole store over `Data:MaxRequestBytes` / `Data:MaxCollectionBytes` / `Data:MaxStoreBytes` (defaults 5 MB / 50 MB / 1 GB of stored JSON). A push that does not grow what is over a cap (e.g. deletes) is always accepted, so a collection over a lowered cap can shrink. In the app the refusal shows in the status line and the other collections keep syncing. Still open from #68, deliberately deferred: the store is still one file rewritten under one lock on every push (split per collection when measured load needs it, with its own ADR), tombstones are never compacted, and data is not encrypted at rest.
