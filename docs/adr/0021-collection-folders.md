# ADR 0021: Folders in collections

Status: accepted

## Context
A collection is a flat list of requests. Postman collections have nested folders; the importer flattened them into names like "Auth / Login" and the exporter could not write them back. Shared collections (ADR 0020) sync one item per request, so folders must work for teammates too.

## Decision
- **Model (Core).** `Folder { Id, Name, ParentId, IsExpanded }` lives in `Collection.Folders`. `ParentId` null means the collection root. A request points at its folder with `RequestDef.FolderId` (null = root). Requests stay in the one flat `Collection.Requests` list, so everything that works on that list (tab persistence by index, sort, filter, sync) keeps working. Old `data.json` loads unchanged (new fields default to the root).
- **Derived tree.** The tree is built from the two flat lists, never stored: `FolderTree` (Core) fills `Collection.Children` and `Folder.Children` (observable, not saved) with the subfolders and requests to show, and updates them with a minimal diff so the tree view keeps its containers, selection and expansion. It tolerates what concurrent teammates can produce: a folder or request whose parent no longer exists is shown at the root, and a parent cycle is cut by showing the folder at the root.
- **Folders are synced items.** The wire item `RemoteRequest`/`RequestChange` becomes `RemoteItem`/`ItemChange`: exactly one of `Request`, `Folder` or neither (a tombstone, which is kind-agnostic: ids are GUIDs). `CollectionSync` runs the same pull/push/conflict rules over both kinds through a small `ISyncItem` interface (`Id`, `Name`, `Revision`, `SyncedHash`, `ContentHash()`); `PendingDeletes` is shared. The server stores items opaquely and only validates the shape. The wire format changes now because nothing is deployed yet. `Folder.IsExpanded` is local UI state: saved in `data.json`, not part of the synced content.
- **Folder operations (Core, UI-free, public on the view model so a drop handler can call them later).** `Collection.AddFolder`, `RemoveFolderTree` (deleting a folder deletes everything inside it and records every deletion for sync), `MoveFolder` (same collection only, refused into itself or a descendant), `MoveRequest`, `DuplicateFolder` (new ids, structure kept). Moving a request to another collection resets its identity and clears its folder, as before.
- **Postman.** Import builds real `Folder`s from nested items (inherited folder auth still applies); empty folders are kept. Export writes nested items, folders first then the root requests. Files imported before this change keep their "Folder / Request" names.
- **UI (context menus only).** Right-click a collection or folder: New folder..., Rename..., Duplicate, Move to, Sort, Delete (asks first for a folder that has contents); Share... stays on collections. Move to lists the collection root and every folder as targets. Save and Save as can choose a folder; saving while a folder is selected defaults to it. Folders expand and collapse and remember their state. The filter shows folders that contain a matching request. No drag and drop yet: it will only need to call the move operations above.

## Options considered
- A path on each request ("Auth/Login"): no sync change, but no empty folders, and renaming or moving a folder edits every request in it, so teammates' simultaneous edits become conflicts. Rejected.
- Folders local-only: teammates would see different structures. Rejected.
- A real tree (`Folder.Requests`): every consumer of the flat list (tabs, sort, sync, filter) would change. Rejected for the flat list plus derived tree.

## Trade-offs
- Sync handles two kinds of item, and the wire type was renamed (`RemoteRequest` to `RemoteItem`).
- Deleting a folder deletes its contents; a teammate who concurrently adds a request into it keeps that request, shown at the root.
- A folder cannot be moved to another collection yet (requests can). Order within a folder follows list order and is local, as for requests today.
- The tree needs an explicit rebuild whenever the lists or a `FolderId`/`ParentId` change; the view model does that on every change notification.
