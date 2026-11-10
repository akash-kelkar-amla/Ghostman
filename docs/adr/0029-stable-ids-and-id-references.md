# ADR 0029: Stable ids on collections, environments and saved responses; tabs and the active environment refer to ids

Status: proposed (plan steps 1.2 and 1.3)

## Context
Requests and folders have an id (`Guid.NewGuid().ToString("N")`). Nothing else does:
- **Collections** are known by their position in `AppData.Collections`. `Collection.SharedId` is the server's id
  and exists only while the collection is shared.
- **Environments** are known by name. `AppData.ActiveEnv` stores the name, so the active environment is found by
  `Name == ActiveEnv`.
- **Saved responses** are known by their position in `RequestDef.SavedResponses`.
- **Open tabs** (`TabState`) store a collection index, a request index and an example index.

Indexes and names only work while one process owns the file and nothing arrives from outside. With sync
(`docs/plans/cloud-sync-accounts.md`, phase 4) a pull can insert, remove or rename any of these between a save and
the next start, and a restored tab would then point at a different request without any error. Collections and
environments also become sync items (steps 4.2, 4.5), and a sync item needs an identity that survives a rename.

ADR 0028 gives the mechanism to change saved data safely: a schema version, migration steps over the JSON, and a
backup of the original file.

## Decision
1. **`Id` on `Collection`, `EnvironmentSet` and `SavedResponse`**, the same format requests and folders use: 32
   lowercase hex characters, set by the property initialiser, never changed afterwards.
2. **Everything that makes a copy gives the copy new ids.** `Collection.Duplicate`, `RequestDef.Duplicate`,
   `Collection.DuplicateFolder` and "save response as example" all go through JSON or `new`, so each is checked:
   a copied collection or saved response never keeps the original's id.
   Import (Postman, cURL) creates new objects and so new ids.
3. **`Collection.Id` and `Collection.SharedId` stay two things.** `Id` is the local identity and is always there;
   `SharedId` is the server's id of a shared collection and is unchanged by this ADR. Whether they become one when
   collections sync is decided with the scope model (ADR 0035).
4. **Variables and globals get no id.** A variable is part of its collection or environment and travels as its
   content; globals are one item per file.
5. **Step 1.2 is schema version 2.** Migration step `1 -> 2` gives a random id to every collection, environment,
   saved response, request and folder that has none. Requests and folders are included because the oldest files
   predate their ids, and step `2 -> 3` needs every request to have one in the JSON. An id that is already there
   is never changed.
6. **`SavedResponse.Id` is saved and sent, but is not part of `RequestDef.ContentHash` yet.** Saved responses are
   part of a shared request's content. If the new id counted, every shared request with a saved response would
   look locally edited right after the upgrade, and two teammates who both upgraded would get a conflict on
   requests neither touched. The id joins the hash when the wire format is versioned (plan step 3.2, ADR 0038).
7. **Step 1.3 is schema version 3: references by id.**
   - `TabState.Collection`, `RequestIndex` and `Example` (indexes) are replaced by `RequestId` and `ExampleId`
     (null = none). No collection id: a request id is unique in the file, and a moved request already gets a new
     identity. A tab is restored by looking the request up across all collections.
   - `AppData.ActiveEnv` (name) is replaced by `ActiveEnvId` (null = no environment).
   - Migration step `2 -> 3` resolves the old indexes and the old name against the same JSON and writes the ids.
     An index or name that resolves to nothing becomes null, which is what loading does with it today.
   - An id that no longer resolves at start-up behaves as an unresolvable index does today: the tab opens with
     its working copy and no stored request; an example tab falls back to its request; no environment is active.
8. **Order keys are not added in phase 1.** The plan lists them under step 1.2, but nothing reads them until
   collections sync (step 4.2): locally the list position is the order and would stay the order. A saved value
   that nothing reads is a second source of truth with no test that can fail. They move to step 4.2, together
   with the code that uses them. The intended shape, to be confirmed in ADR 0035: a string key per synced item
   compared ordinally, the in-memory list position stays the truth, and one function run before a push re-keys
   only the items whose key no longer fits between their neighbours, so a single move changes one item.

## Options considered
- **Keep indexes, repair them after each pull.** Every code path that inserts or removes would have to fix every
  stored index. One missed path silently reopens the wrong request. Rejected.
- **Use names as identity** (as environments do now). Names change and need not be unique after a pull from
  another device. Rejected.
- **Use `SharedId` as the collection id.** It is null for local collections, is assigned by the server, and is
  cleared when sharing stops. A local identity cannot depend on the server. Rejected.
- **Ids derived from content** (hash of name and position), so two copies of one file migrate to the same ids.
  Two collections with the same name would need a tie-break by position, which is the thing being replaced, and
  copies that later diverge would still claim to be the same item. Rejected for random ids; a file copied to a
  second device after the upgrade carries its ids with it anyway.
- **Let the property initialiser assign missing ids at load instead of a migration step.** Works for the model,
  but step `2 -> 3` runs on the JSON before any object exists and needs the ids there. Rejected.
- **One version for 1.2 and 1.3.** They are separate pull requests, and ADR 0028 says each saved-shape change is
  one version with its own corpus file. Rejected.
- **A collection id in `TabState` as well.** Only needed if request ids could repeat across collections; every
  copy and move path already issues a new one. Rejected as unused.
- **Add order keys now, as the plan says.** See point 8. Rejected; the plan table is updated.

## Trade-offs
- Migration ids are random, so migrating the same old file twice (for example after restoring a backup) gives
  different ids. Nothing outside the file refers to them before sync exists, and by then every file is past
  version 2.
- A hand-edited file can contain the same id twice. Nothing repairs that; lookups take the first match, as
  `FolderTree` already does for folders. Sync will need a check at upload (step 4.3).
- Until step 3.2, a teammate on an older build sends shared requests back without saved-response ids, and each
  newer client then gives those responses its own ids. The only use of the id in phase 1 is a restored example
  tab, which falls back to its request.
- Two more schema versions: anyone who goes back to an older build must restore the backup, as ADR 0028 says.
- Moving order keys costs one more version later (step 4.2). That is the price of not saving data nobody reads.

## How it is verified
- Every corpus file migrates to version 3; every collection, environment, saved response, request and folder has
  an id; no id appears twice in a file; ids already present are unchanged.
- For every corpus file, each tab resolves to the same request and example after migration as its indexes did
  before, and the active environment is the one its name pointed at.
- Each copy operation of point 2 yields ids that differ from the original's.
- Adding a collection before the one a tab's request lives in, renaming the active environment, and inserting a
  saved response before an open example each leave the restored tab and environment unchanged after a restart
  (view-model tests, and once in the real window through `GHOSTMAN_DATA`).
- A shared request with saved responses has the same `ContentHash` before and after the upgrade (no push, no
  conflict), checked against the sync simulator's shared collections.
- Two new corpus files (version 2 and version 3 shapes) and the existing shape guard.
