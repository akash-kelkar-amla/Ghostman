# ADR 0036: Auth and scripts on collections and folders, inherited by the requests inside

Status: accepted

## Context
Auth and scripts could only be set on a request. Postman also has them on a collection and on a folder: a request
set to "Inherit auth from parent" takes the auth of the nearest folder or of the collection, and collection and
folder scripts run around every request inside. ADR 0035 (point 4) left folder and collection scripts out of v1
because they need a change to `Folder.ContentHash` and a run order. Collection variables exist (ADR 0024) but sat
alone behind a **Variables...** menu item.

Constraints:
- `RequestBuilder`, `RequestExecutor` and `CodeGenerator` take one request and one variable set.
- A folder is a synced item: what its `ContentHash` covers decides whether a shared folder looks edited (ADR 0029).
  A collection is not a synced item: only its requests and folders are (ADR 0020, 0021).
- Every change to what is saved adds a migration step (ADR 0028), and every saved password, token or API key is
  listed in `Secrets` (ADR 0031).

## Decision
1. **One Core interface, `IRequestParent`, for what a request inherits**: `Name`, `Auth`, `PreRequestScript`,
   `PostResponseScript`. `Collection` and `Folder` implement it. All three values are null when not set and are
   then not written, so a file or a folder without them serializes, and hashes, exactly as before.
2. **`AuthType.Inherit`.** A request or folder with it uses the nearest folder above it that sets an auth, else the
   collection's, else none. A folder without an auth inherits; a folder set to No Auth stops the inheritance. A new
   request starts as Inherit, as in Postman; a stored request keeps the type it has. A request that is not stored in
   a collection (a new tab, a history entry) has no parent, so Inherit sends no auth.
3. **Resolved at the edge, in Core** (`RequestParents`), as variable scopes are (ADR 0024):
   - `RequestParents.Of(collection, request)` gives the collection and the request's folders, outermost first.
   - `RequestParents.Resolve(collection, request)` gives the request itself, or a copy with the inherited auth
     filled in. The builder, executor and code generator do not change; an Inherit that reaches the builder
     unresolved sends no auth.
4. **Script order: collection, then folders from the outermost in, then the request**, for pre-request and for
   post-response scripts alike, as in Postman. `ScriptedRequest.SendAsync` takes the owning collection and runs
   them in that order on the one copy being sent. Each script sees the variables as the one before left them. The
   reports are joined into one per phase; an error names where the script lives (`Collection "Shop": ...`) and
   stops the scripts after it. A failing pre-request script still stops the send (ADR 0035, point 8).
5. **Sync.** Folder auth and scripts are part of the folder's shared content (`Snapshot`, `CopyFrom`,
   `ContentHash`), like a request's. Collection auth and scripts stay local, like collection variables
   (ADR 0024): the collection itself is not a synced item.
6. **Storage.** Schema version 7: an empty step, an older file has none of this. `Secrets` also covers the auth of
   a collection and of a folder.
7. **Postman.** Import puts collection and folder auth where it was, and a request without its own auth becomes
   Inherit (before, the parent's auth was copied into each request). Export writes collection and folder auth,
   leaves out the auth of an Inherit request and writes `noauth` for No Auth, so Postman reads back the same
   thing. Scripts are still not imported or exported, for requests either (ADR 0035, step 4). *Amended (#120):*
   import and export now carry scripts on the collection, folders and requests (Postman `prerequest` / `test`
   events, `exec` lines); only disabled scripts and other event kinds are skipped, and listed in the notice.
8. **UI: one dialog for a collection or a folder**, opened from its context menu (**Auth, scripts, variables...**
   on a collection, **Auth and scripts...** on a folder). It reuses what the request editor has:
   - the auth fields, moved out of the main window into an `AuthEditor` control used by both;
   - the script boxes (`ScriptTextBox`, colouring, completion);
   - `VariablesGrid` for a collection's variables, which replaces the old **Variables...** item.

   `ParentSettingsViewModel` (Presentation) holds a working copy and writes it back when the dialog closes; a
   folder change is then pushed to teammates. Variables are edited in place, as before.

## Options considered
- **Copy the parent's auth into each request when it is set** (what the importer did): no inheritance to resolve,
  but changing a token means editing every request, and the copy goes stale. Rejected.
- **Pass the parents through the builder and executor**: wider change for the same result. Rejected for point 3.
- **Sync collection auth and scripts**: needs a collection-level item on the server and conflict rules for it, the
  same work ADR 0024 deferred for variables. Deferred with it.
- **A tab in the main window, like Postman's collection tab**: needs a second kind of tab (dirty state, restore,
  close prompts). A dialog does the job with what exists. Rejected for now.
- **Keep `None` as the default of a new request**: nothing new would inherit until switched by hand. Rejected.

## Trade-offs
- In a shared collection each person sets the collection's auth and scripts themselves. Folder ones are shared.
- A teammate on an older build cannot read `Inherit` and drops a folder's auth and scripts when they change that
  folder. Everyone sharing a collection needs this build. The wire format has no version yet (ADR 0029, point 6).
- Folder auth secrets go to the server with the folder, as a request's already do.
- A request resent from history, or not saved yet, inherits nothing.
- A script error is reported with its line but the line counts within that one script; the message names which.

## How it is verified
- Core tests: the nearest folder wins, No Auth on a folder stops inheritance, no collection sends none; the script
  order and the variables passed along; a failing collection pre-request script stops the send; a folder without
  auth or scripts hashes as before and one with them syncs; secrets of collection and folder auth are encrypted;
  a version 6 file loads at 7; Postman import and export round-trip the three levels of auth.
- Presentation tests: the settings view model writes back on close, a folder left at Inherit stores nothing, a
  collection does not offer Inherit; Send and the Code dialog use the inherited auth.
- Real window, through `GHOSTMAN_DATA`: set a Bearer token on a collection, send a request inside a folder and see
  the header; set a folder script and see its console line.
