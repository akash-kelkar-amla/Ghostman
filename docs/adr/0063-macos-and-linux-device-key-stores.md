# ADR 0063: macOS and Linux device key stores

Status: accepted (2026-11-24; plan Phase 5, step 5.3; RQ-5.3.10.1 to 10.4; extends ADR 0031)

## Context
ADR 0031 encrypts secret values in `data.json` with a 32-byte device key that only the OS secret store can release,
behind `IDeviceKeyStore`. Windows has `DpapiKeyStore` (a key file protected with DPAPI). On macOS and Linux the
Avalonia app used `DeviceKeys.None`: secrets live for the session only and the store warns at start-up. Step 5.3 needs
the Keychain on macOS and the Secret Service (libsecret: GNOME Keyring, KWallet) on Linux. Packages in `src` need an ADR.

## Options considered
| Option | macOS | Linux | Cost |
|---|---|---|---|
| A. P/Invoke the system API | Security.framework | libsecret + GLib (hash tables for the non-variadic calls) | macOS small; Linux large interop surface |
| B. The system's command-line tool | `security` (the secret is an argument: visible in the process list) | `secret-tool` (the secret is read from stdin) | small, but macOS leaks the key to `ps` |
| C. A NuGet package wrapping both | - | - | a new dependency for ~100 lines, none of the candidates is widely used |

## Decision
- **macOS: P/Invoke** `SecKeychainFindGenericPassword` / `SecKeychainAddGenericPassword` /
  `SecKeychainItemFreeContent` in `/System/Library/Frameworks/Security.framework/Security`. Plain pointer and length
  arguments, no CoreFoundation dictionaries. These calls are marked deprecated since macOS 10.10 in favour of
  `SecItem*`, but are still shipped and work on the supported versions (Q6: macOS 13+); moving to `SecItem*` is a local
  change inside one class if Apple removes them.
- **Linux: `secret-tool`** (package `libsecret-tools`) with the secret on **stdin**, never in the arguments. It talks
  to whatever Secret Service the desktop runs. P/Invoke into libsecret was weighed and rejected for now: the
  non-variadic calls need GLib hash tables built through interop, a lot of unsafe code to protect one key.
- **No package**: nothing is added to `src`.
- Both stores share `OsKeyStore`: look the key up; if there is none, create 32 random bytes, store them (base64), and
  read them back before using them. A lookup that fails (no tool, no D-Bus session, locked or refusing keyring, a value
  that is not a 32-byte key) answers **no key**, never a new key: like `DpapiKeyStore`, an existing key is never
  replaced, so secrets it encrypted stay recoverable when the cause goes away. No key means today's behaviour:
  session-only secrets and the start-up warning (RQ-5.3.10.3).
- The item is named by service `Ghostman` and account = the full path of the key file the Windows store would use
  (`<data file>.key`), so each profile's data file has its own key, as on Windows.

## Consequences
- macOS and Linux keep secrets across restarts when the system store works; headless Linux without a Secret Service
  stays session-only and says so.
- A `secret-tool` lookup can wait on a keyring unlock prompt; it is given 30 s, then treated as no key.
- Verified on Windows only: the shared logic and the `secret-tool` arguments and stdin are tested with fakes
  (`OsKeyStoreTests`); the real Keychain and Secret Service calls need a run on macOS and Linux (the three-OS CI job,
  or by hand) before the macOS / Linux release (5.5, RQ-5.7).
