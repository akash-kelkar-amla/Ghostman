# ADR 0034: A sign-in is remembered per account folder; sign-in, sign-out and switch restart on another folder

Status: accepted (plan steps 2.1 and 2.3, and the code of step 1.5)

## Context
ADR 0033 gives the app a standard sign-in that returns an access token and a refresh token. This ADR decides
where those live, which data the app opens at start, and what Sign in, Sign out and Switch account do.

Already decided:
- ADR 0030: a profile is a folder; the local-only profile is `%APPDATA%\Ghostman\`, an account's is
  `accounts\<key>\` with `<key>` derived from issuer and subject; one process works on one profile from start
  to exit and holds its lock; **switching profile means starting on another folder**; `GHOSTMAN_DATA` names one
  data file and replaces profile selection.
- ADR 0031, point 8: the refresh token is encrypted with the device key and kept in the profile folder; without
  a key store nothing secret is written.
- Plan principles 1 and 2: local-only use makes no network call; a local edit never waits for the network.
- Sync invariant 11: after sign-out or switch, nothing of account A is visible to account B.

The plan also asks for "a device list on the server so a lost device can be revoked".

## Decision
1. **The local-only profile is never signed in.** Sign-in state exists only in an account profile. This is
   what makes principle 1 checkable: a process on the local profile has no token and no server address in use.
2. **The session is one file in the account folder, `session.json`**: issuer, subject, the address and name to
   display, and the refresh token encrypted with that profile's device key (the `v1:` format of ADR 0031).
   The access token is held in memory only and is never written or logged.
3. **Without a device key the refresh token is not written.** The user stays signed in until the app closes
   and signs in again next launch, and is told once. Same rule as every other secret.
4. **`%APPDATA%\Ghostman\accounts.json` lists the account profiles on this device and names the one to open at
   start.** Per account: folder key, issuer, display address, provider. Nothing secret. It is what the account
   menu shows, since folder names are hashes. A missing or unreadable file means "open the local profile".
5. **Start-up opens the profile named in `accounts.json`, else the local profile**, and takes that folder's
   lock as today. With `GHOSTMAN_DATA` set there is no profile selection and no account menu: the named file is
   opened as it is, and a `session.json` beside it is honoured, so tests and QA runs can start signed in or
   signed out by preparing a folder.
6. **Refreshing.**
   - The access token is renewed shortly before it expires, and once more on a 401 before giving up.
   - Refresh tokens rotate: every renewal returns a new one, which is saved before the new access token is
     used. One process per profile (ADR 0030) means two processes never race for the same token.
   - If the issuer refuses the refresh token (revoked, expired, reused), the session becomes "sign in again".
     Data stays, edits keep saving locally and stay queued. Nothing is deleted and nobody is switched to another
     profile.
   - If the issuer cannot be reached, the session is unchanged and sync reports offline.
7. **Sign in** (from the local profile, or "Add account"): browser sign-in runs in the current process; on
   success the account folder is created if new, `session.json` and `accounts.json` are written, and the app
   restarts on that folder. The process that signed in never loads the account's data.
8. **First sign-in of an account on a device asks once what the new folder starts with** (the owner's answer
   to Q10, 2026-11-12):
   - **Copy my local data**: `data.json` and its key file are copied into the account folder. The local
     profile is not changed.
   - **Start empty.**
   Until personal sync exists (phase 4) nothing is uploaded either way; shared collections sync as today.
   When phase 4 arrives, the upload choice of ADR 0036 applies to whatever the account folder then holds.
   The local profile's own copies of shared collections stop syncing, because that profile is never signed
   in; they are shown as local copies, not as shared.
9. **Sign out** asks: keep this account's data on this device, or remove it. Remove names the number of
   changes not yet synced and needs a second confirmation when that number is not zero.
   - The refresh token is revoked at the issuer if the issuer advertises a revocation endpoint (best effort;
     signing out offline still works) and `session.json` is deleted.
   - Keep: the folder stays, listed as signed out; its data cannot be opened without signing in to that
     account again.
   - Remove: the folder is marked in `accounts.json` and deleted by the next process before it opens anything,
     because the current process still holds the folder's lock.
   - The app restarts on the local profile.
10. **Switch account** lists `accounts.json`, plus "Local only"; choosing one restarts on it. Unsaved tab edits
    are saved first, as on any close.
11. **A lost device is handled by "Sign out everywhere", not by a per-device list.**
    - The server asks the broker to revoke every refresh token of the user. Each device keeps working until
      its access token runs out (the lifetime is set short at the broker, 15 minutes proposed) and then needs
      a new sign-in. Local data on those devices stays where it is: the server cannot erase a disk.
    - It is offered only where the server is configured with the broker's management credentials, which a
      self-hosted server normally is not (ADR 0033, point 11).
    - A list of devices with a revoke button per device is **deferred** (plan R6). This narrows the plan's
      wording; the owner agreed on 2026-11-12 (Q9).

## Options considered
- **Sign in on the local profile, as today.** No restart and no second folder until phase 4. But the local
  profile would then make network calls and hold a token, account folders would arrive later with a second
  migration, and invariant 11 could not be tested before sync depends on it. Rejected.
- **Swap the data inside the running window.** No restart, but every view model, timer, undo stack and open tab
  would have to be proven empty of the previous account. A restart proves it by construction (ADR 0030).
  Rejected.
- **Always copy local data, without asking.** Nobody lands in an empty window, but a second person signing in
  on a shared machine would silently receive the first person's local collections. Rejected.
- **Always start empty.** No dialog, but signing in looks like the collections vanished. Rejected.
- **Move local data into the account on first sign-in.** One copy, no question to ask. But it is a move of the
  only copy, and signing out would leave the local profile empty. Rejected for copy.
- **The refresh token in the OS credential store** (Credential Manager, Keychain item). One more mechanism per
  operating system for a value the device key already protects. Rejected (ADR 0031).
- **A device list kept by the server, each device naming itself in a header.** Looks like control but is not:
  whoever holds a stolen refresh token chooses the header. Rejected as a security feature.
- **Per-device revocation through the broker's list of refresh tokens.** Real revocation, but it ties the
  account screen to one broker's management API and needs a way to tell the user which token is which device.
  Deferred until someone asks for it.
- **The server refuses access tokens issued before a "valid after" time.** Broker-independent, but a refresh
  token mints tokens after that time, so it revokes nothing by itself. Rejected.
- **Stay signed in when the refresh token is refused, and retry.** Hides a revocation. Rejected.

## Trade-offs
- Sign in, sign out and switch each restart the app. Tabs come back because they are saved per profile, but
  the window visibly closes and opens.
- After "Copy my local data" there are two copies that drift apart, and before phase 4 neither is uploaded.
  The dialog says so.
- A crash between receiving a rotated refresh token and saving it loses the session; the user signs in again.
  Nothing else is lost.
- "Sign out everywhere" leaves each device working for up to one access-token lifetime, signs out the device
  that asked as well, and does not remove data from the lost device's disk. The screen says all three.
- Without a per-device list a user cannot see where they are signed in.
- A kept, signed-out account folder holds readable non-secret data on disk, like the local profile does.
- The server now holds a management credential for the broker. It can revoke sessions; it is given no other
  permission, lives in server configuration only, and is covered by the operations ADR (0040).

## How it is verified
- Session file: the refresh token never appears in it in plain text (the canary of ADR 0031 gains this field);
  with another key the session reads as signed out, not as an error; without a key store nothing is written.
- Refresh: renewal before expiry; one retry on 401; the rotated token is on disk before the new access token
  is used (fault injected between the two); a refused refresh token leaves data and queue intact and shows
  "sign in again"; an unreachable issuer changes nothing.
- Profiles: the folder key is stable for one issuer and subject and differs when either differs; start-up
  follows `accounts.json`; a damaged `accounts.json` opens the local profile; a folder marked for removal is
  gone before any file in it is read.
- **Invariant 11**: two accounts and the local profile on one machine; after each sign-out and switch, no
  collection, tab, history entry, cookie, variable or session of one is readable in another. This is the test
  ADR 0030 deferred to this step.
- Copy on first sign-in: the account folder opens with the same data and readable secrets; the local folder is
  byte-identical to before.
- Local profile: no request leaves the process (same assertion as ADR 0033).
- Sign out everywhere, against the real tenant: a second device's next refresh is refused.
- Real window, through `GHOSTMAN_DATA` folders: start signed in, restart and still signed in without a
  browser; sign out with keep and with remove; the unsynced-changes warning.

## Amendment (2026-11-18): delivery details for plan step 2.3
Settled while slicing step 2.3; points 1 to 11 are unchanged.

1. **Folder key.** The first 32 lowercase hex characters of SHA-256 over the UTF-8 bytes of
   `issuer + "\n" + subject`, with the issuer exactly as configured (the same string the server compares).
   A test pins the value, so a folder never moves because of a code change.
2. **Restart hand-off.** The process that restarts saves through the normal window close, releases its lock
   and only then starts the new process, so the new one never meets its own predecessor's lock. If the close
   is cancelled (a failed save the user chose not to discard), nothing restarts.
3. **A `session.json` beside the local profile**, written by step 2.1 before profiles existed, is deleted at
   start: the local profile is never signed in (point 1). The user signs in once more and chooses "Copy my
   local data", which brings their shared collections along. Copying never takes a `session.json`.
4. **`GHOSTMAN_HOME`** names the folder that holds the local profile, `accounts.json` and `accounts\`
   (default `%APPDATA%\Ghostman`). It exists so tests and QA can drive profile selection, sign-in and
   switching in the real window without touching the user's folders. `GHOSTMAN_DATA` keeps its meaning and
   wins over it (point 5).
5. **Signing in from an account profile as someone else** is the same as signing in from the local profile:
   the app moves to that account's folder. Signing in again as the same account stays where it is.
6. **Slices.** (a) profiles, start-up selection and sign-in into an account folder; (b) sign out (keep or
   remove, with the deferred delete of point 9) and switch account, with the full invariant 11 test;
   (c) "Sign out everywhere" once the server holds the broker's management credentials.
7. **Slice (b) as built.**
   - The account menu (`AccountButton` in the top bar) shows the open profile's name and sync status. "Sign in" is always
     part of this menu (never a separate top-bar button) and is shown only when sharing is configured, signed out,
     and no accounts are listed under "Switch to". "Switch to" is shown only when at least one account exists on the
     device (listing the other profiles, with signed-out accounts marked so, and "Add account"). In an account profile,
     "Sign out" is shown at the bottom.
   - Switching to a signed-out account, and "Add account", sign in with a sign-in of their own that is remembered
     nowhere until it is moved, so the open profile's session is never overwritten by someone else's.
   - "Changes not yet synced" for the remove warning means items in shared collections that are new, edited or
     deleted here and not yet accepted by the server. Before phase 4 nothing else is uploaded.
   - Sign out posts the refresh token to the issuer's `revocation_endpoint` (RFC 7009) when discovery names one.
     A failure there, or an unreachable issuer, still signs out here.
   - `accounts.json` gains `Remove`, the folders waiting to be deleted. The next start deletes each under that
     folder's own lock, so a folder another process still has open stays listed and is tried again. An account
     signed in again before that happens gets its old folder deleted first, then starts as new.
   - While "copy or start empty" is being asked, the window does not sync: the sign-in it holds then belongs to
     another profile.
   - Sign-in buttons in **Teams** and **Settings → Roles** (`TeamsViewModel.SignInCommand`) route through the same
     `AccountViewModel.SignedIn()` profile-switching flow and `IsMoving` sync guard, so signing in as a new account
     from those views never leaves the current profile's local collections open or syncs them into the new account.
