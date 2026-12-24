# ADR 0097: Microsoft Store package (MSIX)

Status: accepted (2026-12-23; BL-26, #282). Extends ADR 0066 (packaging and updates).

## Context
The 1.3.0 Windows installer went out unsigned, so SmartScreen warns about it. The Microsoft Store signs MSIX packages for
free and registration costs nothing. It does not sign `.exe` installers, so the Inno Setup file cannot be used there.

Two things behave differently in a package:
- **Data.** Windows redirects files a packaged app creates under `%APPDATA%` to a private folder and deletes that folder on
  uninstall. Ghostman saves by writing a new file and renaming it over `data.json` (`SafeMove`), so its saves would be
  affected: the Store app and the installed app would drift apart, and uninstalling would delete the user's collections.
- **Updates.** The Store updates its apps. The in-app check (ADR 0066) would offer the GitHub installer and leave the user
  with two copies of Ghostman.

## Options considered
- **MSIX next to the Inno Setup installer (chosen).** One more output from the same publish folder.
- MSIX instead of the installer: drops people who cannot use the Store.
- Submitting the `.exe` to the Store: still needs a purchased certificate.

For the data folder:
- **Turn file redirection off (chosen).** `desktop6:FileSystemWriteVirtualization` = `disabled`, with the restricted
  capability `unvirtualizedResources`. Microsoft must approve it when the app is submitted.
- Exclude only `%APPDATA%\Ghostman`: works on Windows 11 only, and the AI command-line tools Ghostman starts (ADR 0093) run
  inside the package too, so their own settings would still be redirected.
- Keep the data outside `%APPDATA%`: no approval needed, but existing data must be copied and two installs drift apart.
  This is the fallback if Microsoft refuses the capability.
- Accept the redirection: uninstalling would delete the user's data.

## Decision
- `packaging/windows/AppxManifest.xml` and `build-msix.ps1` build `Ghostman-<version>-<rid>.msix` with the Windows SDK's
  `makepri` and `makeappx`. No NuGet package and no packaging project is added.
- It needs Windows 10 2004 (build 19041) or later. The installer keeps supporting older versions.
- The version is `<major>.<minor>.<patch>.0`: the Store reserves the fourth part and refuses a leading 0. A prerelease tag
  builds no Store package.
- The identity comes from Partner Center through the repository variables `STORE_IDENTITY_NAME`, `STORE_PUBLISHER` and
  `STORE_PUBLISHER_NAME` (public values, not secrets). Without them the release skips the package, as with signing.
- The `.msix` is a workflow artifact, not a release asset: until the Store signs it, users cannot install it.
- `StoreUpdateChecker` replaces `UpdateChecker` in the package. There is no start-up check or banner, and Settings says that
  the Store keeps Ghostman up to date. The package is recognised by `AppxManifest.xml` next to the exe. The Windows package
  API is not used, because a process started by another packaged app (a terminal, an editor) can inherit that app's identity.

## Consequences
- The Store app and the installed app share `%APPDATA%\Ghostman`. The existing lock keeps them from running at once on the
  same data, and data from a newer version opens as it does today.
- Uninstalling the Store app leaves the data, as the installer does.
- The GitHub `.exe` stays unsigned; this does not close the rest of BL-26.
- Uploading to Partner Center is manual (`docs/deploy/microsoft-store.md`).
