# ADR 0030: One running Ghostman per data file, and a data folder per profile

Status: accepted (plan steps 1.4 and 1.5)

## Context
Nothing stops two Ghostman processes from opening the same `data.json`. Each holds the whole file in memory and
writes all of it back (autosave every 3 s, and on close), so the one that writes last silently removes what the
other added (#35). Since ADR 0028 a second process could also run a migration and write a backup while the first
is saving.

With accounts (`docs/plans/cloud-sync-accounts.md`, phase 2) one machine holds several sets of data: one for
local-only use and one per signed-in account, and nothing of one account may show up in another (sync
invariant 11). Where those sets live decides what a single-instance guard has to guard, so both are decided here.

Three things constrain the choice:
- `Ghostman.Core` must stay free of packages and run on Windows, macOS and Linux (the Avalonia port, phase 5).
- QA runs and real-window checks start a second Ghostman on a scratch file through `GHOSTMAN_DATA` while the
  owner's own Ghostman is open. That must keep working.
- A crashed process must not leave the data locked.

## Decision
1. **The guard is per data file, not per application.** Two processes may run at once as long as they use
   different data files. A second process on the same file does not open it.
2. **The guard is a lock file held open for the life of the process.** `Ghostman.Core/Storage/DataLock` opens
   `<data file>.lock` next to the data file with exclusive sharing (`FileShare.None`) and keeps the handle until
   the process ends. Standard library only, the same code on all three operating systems, and the operating
   system releases the lock when the process dies, however it dies. The lock file is empty and is left in place.
3. **The lock is taken by the composition root before `Load`**, so a second process neither migrates nor backs up
   nor reads. It is not part of `JsonAppDataStore`: tests and tools open several stores on one file in one
   process, and that stays allowed.
4. **A second process says so and exits.** One message: the data is already open in another Ghostman window (or
   its folder cannot be written), with the path. No window is shown and nothing is read or written. Any failure
   to take the lock is treated this way: when in doubt, there are never two writers.
5. **A profile is a folder that holds everything belonging to one identity**: `data.json`, its `.bak` and
   `.corrupt` files and its lock. The process works on exactly one profile from start to exit.
   - Local-only profile: `%APPDATA%\Ghostman\`, exactly where the data is today. Nothing is moved.
   - Account profile: `%APPDATA%\Ghostman\accounts\<key>\`, where `<key>` is the first 32 hex characters of the
     SHA-256 of issuer and subject (ADR 0027 keys users on those; an issuer URL is not a safe folder name).
   - `sharing.json` stays application-wide, next to the local-only data.
   - `GHOSTMAN_DATA` keeps naming one data file and replaces profile selection altogether.
6. **Switching profile means starting on another folder, not swapping data inside a running window.** Which
   profile opens at start, and how sign-in, sign-out and switch move between them, belongs to the account UI
   (ADR 0034, step 2.3). Because the guard is per data file (point 1), each profile is guarded by its own lock
   without further work.
7. **Step 1.5 has no code in phase 1.** Until an account exists there is one profile and one caller. The folder
   layout of point 5 is decided now so the lock is designed for it; the code that resolves an account's folder
   lands with step 2.3, together with the test for invariant 11. The plan table is updated.

## Options considered
- **Named mutex.** The usual Windows answer. Named mutexes behave differently on macOS and Linux, the name would
  have to be derived from the path text (two spellings of one path would get two mutexes), and an abandoned
  mutex needs extra handling. The lock file sits next to the real file, so every route to that file meets the
  same lock. Rejected.
- **A lock file containing the process id**, checked for a live process. Process ids are reused, and a crash
  leaves a stale file that someone must decide to ignore. Rejected for a held handle.
- **One instance per application**, whatever the data file. Breaks the scratch-file runs and forbids two
  profiles side by side for no gain. Rejected.
- **Lock inside `JsonAppDataStore`.** The store would refuse a second store on the same file in one process,
  which the test suite does on purpose. Rejected.
- **Bring the first window to the front instead of showing a message.** Friendlier, and what Postman does, but
  it needs a channel between the two processes (a named pipe) and platform code to raise a window. Not needed
  to stop the data loss. Deferred; worth doing with the Avalonia port if the message proves annoying.
- **Open the second process read-only** (the path ADR 0028 uses for a newer file). The window would show stale
  data that never refreshes and ask "Close anyway?" on every close. Rejected.
- **Merge the two processes' writes** instead of forbidding the second. That is a sync engine between local
  processes. Rejected.
- **Move today's data into a `profiles\local\` folder** so every profile looks the same. A move of the only copy
  of the data for tidiness, and older builds would no longer find it. Rejected.
- **Account folders named after the email address.** Readable, but an email can change or be reused while
  issuer and subject stay. Rejected.

## Trade-offs
- Starting Ghostman twice shows a message instead of the window that is already open.
- A data folder that cannot be written (read-only share, permissions) now stops the app at start, where before
  it opened and failed on the first save. The message names the path.
- File locks on some network file systems are unreliable; a data folder on such a share is not protected.
  The default location is local.
- An empty `data.json.lock` stays next to the data file.
- The account folder name is a hash, so a person cannot tell folders apart by looking. The account UI must
  show which is which.
- Builds before this ADR do not take the lock: an old and a new build on one file can still overwrite each
  other.

## How it is verified
- `DataLock`: a second lock on the same file is refused while the first is held, in the same process and from
  a second process; it is granted after the first is released and after the holding process is killed; locks
  on different files do not affect each other; two spellings of one path meet the same lock. These run on
  Windows, macOS and Linux in CI, which is the proof that the mechanism holds on all three. If one of them
  fails there, this ADR is revisited before the step merges.
- The real window: a second Ghostman on the same `GHOSTMAN_DATA` file shows the message, exits, and leaves the
  file and its folder byte-identical apart from the lock file; a second Ghostman on another file starts
  normally; after the first is killed, a new one starts normally.
- Issue #35's own steps: the second instance cannot get as far as adding a collection.
