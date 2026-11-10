# ADR 0028: Schema version, migrations and backup for data.json

Status: proposed (plan step 1.1; no code yet)

## Context
`data.json` has no version. Every change so far has been additive, and an older file loads because a missing
property takes its default. That stops being enough with the next steps of the plan
(`docs/plans/cloud-sync-accounts.md`): ids on collections and environments (1.2), tabs that reference ids instead
of indexes (1.3) and secrets moved out of the file (1.6) all rewrite existing data, which a default value cannot do.

Two things are unprotected today:
- **A newer file opened by an older build** is read without complaint, and the next autosave (three seconds later)
  writes it back without the properties the older build does not know. Nothing tells the user.
- **A bad migration** would have no way back: the only copy of the user's data is the file being rewritten.

Phase 0.4 gave this step its test bed: `tests/Ghostman.Core.Tests/Corpus` holds a `data.json` for each of the 15
shapes ever saved, and a test fails when today's saved shape differs from the newest of them.

## Decision
1. **`SchemaVersion` at the root of `data.json`**, an integer. A file without it is version 0, which covers every
   file written before this ADR. The first versioned shape is 1.
2. **Any change to what is saved bumps the version.** No judging whether a change is "compatible": the corpus test
   already fails on every shape change, so the rule is one version per corpus file from here on. The bump, the
   migration step and the new corpus file land in the same pull request.
3. **Migrations run on the JSON, not on the model.** `Ghostman.Core/Storage/DataMigrations` holds an ordered list
   of steps, one per version (`0 -> 1`, `1 -> 2`, ...), each a function over `System.Text.Json.Nodes.JsonNode`
   (standard library; no package). `JsonAppDataStore.Load` reads the file, runs the steps from the file's version
   to the current one, then deserialises. A step therefore never depends on today's classes and keeps working
   after the model moves on. Steps are never edited once released; a mistake is fixed by a new step.
4. **Backup before the first migrated write.** When a load migrates, the original file is first copied,
   byte for byte, to `data.json.v<old>.<yyyyMMdd-HHmmss>.bak` next to it. The migrated data is in memory only
   until the normal save writes it (atomically, as today). The five newest `.bak` files are kept; older ones are
   deleted after a successful save. `.corrupt` files are never deleted.
5. **If the backup cannot be written, nothing is migrated on disk.** The app opens the migrated data read-only
   and says so, using the existing `Warning` and read-only path of `JsonAppDataStore`. The original file stays
   as it is.
6. **A file from a newer version is refused, not read.** If `SchemaVersion` is above what the build knows, the
   store does not deserialise it, does not set it aside as corrupt and never writes to it. The app starts with
   empty data, read-only, and the warning names the file and says it was written by a newer Ghostman.
7. **Going back to an older build** is done by restoring the `.bak` written at upgrade; the warning of point 6
   names it when one exists. Work done since the upgrade is not carried back. This is the "downgrade proven on
   migrated data" gate of the plan.
8. **Step `0 -> 1` only stamps the version.** It does not recover the single `SavedResponse` that commit
   `f9e285a` wrote for a few hours on 2026-10-07 (the one loss the corpus found): that shape was replaced the same
   day, so the loss stays recorded in `DataCorpusTests.KnownLosses` and is accepted. The owner can overrule this
   before the step is written; recovering it is a few lines.

## Options considered
- **No version; keep relying on defaults.** Cannot express the rewrites of 1.2, 1.3 and 1.6, and leaves the
  newer-file-in-older-build loss in place. Rejected.
- **Bump only on breaking changes.** Fewer refusals after a downgrade, but an older build still drops the
  properties it does not know on its next save, so every "compatible" addition is a silent loss. Rejected for
  the simple rule of point 2.
- **Keep unknown properties with `[JsonExtensionData]` on every saved class**, so an older build writes back what
  it did not understand. Needed on the wire between clients of different versions (ADR 0038), where refusing is
  not an option. For a local file it adds a property bag to every model class to support a case, running an old
  build on new data, that a refusal and a backup already make safe. Rejected here.
- **Migrate typed objects** (keep old model classes, convert between them). Each past shape needs its classes
  kept forever. Rejected for JSON steps.
- **Version in the file name** (`data.v2.json`). The old file would double as the backup, but every path, the
  `GHOSTMAN_DATA` override and the per-account roots of ADR 0030 would have to know about it. Rejected.
- **Move local storage to SQLite.** Real migrations and transactions, but a package (needs its own ADR), and the
  whole-file JSON store is not what limits anything today. Rejected.
- **On a newer file, exit instead of starting empty and read-only.** Clearer, but it adds a new start-up path in
  the app for something the existing warning already handles. Rejected; revisit if users find the empty window
  confusing.

## Trade-offs
- An older build cannot open a newer file at all, even when the difference is one harmless property. The way
  back is the backup, and it loses the work done since the upgrade.
- Builds released before this ADR do not know `SchemaVersion`: they will still open a newer file and drop what
  they do not know. Nothing can be done about those; it applies once, to people who go back past this release.
- Up to five full copies of `data.json` sit next to it. With saved responses the file can be large; five is a
  guess to revisit if it turns out to matter.
- Backups hold whatever the file held, including secrets in plain text until step 1.6 moves them out, and after
  that, old backups still hold them. Step 1.6 (ADR 0031) must say what happens to backups made before it.
- Every shape change now costs a version bump, a step (often empty) and a corpus file. That is deliberate: it is
  what makes a forgotten migration fail a test instead of losing data.

## How it is verified
- Every corpus file loads, ends at the current version, and loses nothing (the existing corpus tests, now going
  through the pipeline).
- After a migrating load and save, a `.bak` exists and is byte-identical to the original; a non-migrating load
  writes none; the sixth backup removes the oldest.
- A file with a version above the current one is left byte-identical, is not renamed, and a save is refused.
- With the backup location unwritable, the original file is left byte-identical and a save is refused.
- Restoring the `.bak` and opening it with the previous version's corpus expectations gives the original data.
- The real window is started on a version 0 file through `GHOSTMAN_DATA` and shows the data; started on a newer
  file it shows the warning and leaves the file alone.
