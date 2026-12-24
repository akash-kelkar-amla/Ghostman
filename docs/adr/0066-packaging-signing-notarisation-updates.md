# ADR 0066: Packaging, Signing, Notarisation, and In-App Updates

Status: accepted (2026-11-25; plan Phase 5, step 5.5; RQ-5.5, resolves OQ5). ADR 0097 adds the Microsoft Store package, which has no in-app update check.

## Context

`Ghostman.Desktop` (Avalonia 11.3 on .NET 10) is at feature parity with the WPF app (5.3 complete) and has a cross-platform UI test driver (5.4, ADR 0065). Plan step 5.5 (`RQ-5.5`) requires per-OS distributable packages—signed Windows installer, signed and notarised macOS app, and Linux package(s)—plus an in-app update check. Open question `OQ5` asks for the Linux package format and the update channel.

ADR 0051 notes that silent, forced client self-updates are unsafe for developer tools (they can interrupt active debugging or test runs); updates should inform the user and let them choose when to install.

## Decision

### 1. Single-source versioning
- Define `<Version>` (default `1.0.0`) and product metadata (`Company`, `Product`, `Copyright`, `RepositoryUrl`) in a root `Directory.Build.props`.
- CI release builds pass `-p:Version=<tag-without-v>` (and `-p:SourceRevisionId=<sha>`) so every binary (`Ghostman.Core`, `Ghostman.Desktop`, `Ghostman.Server`), `User-Agent`, `X-Ghostman-Client-Version`, and OS package carries the exact release version.
- `Ghostman.Core.Updates.AppVersion` reads `AssemblyInformationalVersionAttribute` (stripping any `+commit` metadata) with fallback to `AssemblyName.Version`.

### 2. Per-OS packages (`packaging/` and `.github/workflows/release.yml`)
Every OS package is built from a self-contained `dotnet publish src/Ghostman.Desktop -c Release -r <rid> --self-contained true` (no .NET runtime pre-install required):

- **Windows (`win-x64`, `win-arm64`)**: **Inno Setup** (`packaging/windows/ghostman.iss`) producing `Ghostman-Setup-<version>-<rid>.exe`. Inno Setup (`iscc`) is pre-installed on `windows-latest` runners, creates Start Menu and optional Desktop shortcuts, registers Add/Remove Programs, and supports clean per-user or per-machine uninstall. `Ghostman.Desktop.csproj` sets `ApplicationIcon` to `Ghostman.ico` (shared with `Ghostman.App`). When `WIN_CERT_PFX` and `WIN_CERT_PASSWORD` secrets are configured, `signtool.exe` signs both `Ghostman.Desktop.exe` and the installer `.exe` with an RFC 3161 timestamp.
- **macOS (`osx-arm64`, `osx-x64`)**: **`.app` bundle inside a `.dmg`** (`packaging/macos/build-dmg.sh`, `Info.plist`, `entitlements.plist`), `LSMinimumSystemVersion` `13.0` (per plan Q6). Entitlements include `com.apple.security.cs.allow-jit` and `com.apple.security.cs.allow-unsigned-executable-memory` for .NET 10 / Jint under Hardened Runtime. When `APPLE_SIGNING_CERT`, `APPLE_SIGNING_PASSWORD`, `APPLE_ID`, `APPLE_TEAM_ID`, and `APPLE_APP_PASSWORD` secrets are configured, the script signs all Mach-O binaries inside the `.app` with `codesign --options runtime --timestamp`, creates the `.dmg` with `hdiutil`, signs the `.dmg`, submits it to `xcrun notarytool submit --wait`, and runs `xcrun stapler staple`.
- **Linux (`linux-x64`) — resolves OQ5**: Both **AppImage** (`packaging/linux/build-appimage.sh`) and **`.deb`** (`packaging/linux/build-deb.sh`) with a FreeDesktop `.desktop` entry (`packaging/linux/ghostman.desktop`) and PNG icon:
  - `.deb` integrates natively with `apt`/`dpkg` on Ubuntu LTS (plan Q6) and Debian derivatives.
  - `AppImage` runs as a single executable on any modern Linux distribution without root privileges.
- **Unsigned dry-run mode**: If signing/notarisation secrets are absent (e.g., manual `workflow_dispatch` before certificates are provisioned), `.github/workflows/release.yml` still builds and uploads the unsigned packages and `SHA256SUMS.txt` with a clear log notice rather than failing the workflow.

### 3. Update channel and in-app update check (resolves OQ5)
- **Channel**: **GitHub Releases** (`https://api.github.com/repos/akash-kelkar-amla/Ghostman/releases/latest`, overridable via `GHOSTMAN_UPDATE_URL` for testing or mirrors). No new NuGet packages are added; `Ghostman.Core.Updates.UpdateChecker` uses `HttpClient` and `System.Text.Json`.
- **Version comparison**: `SemVer` parser/comparer in `Ghostman.Core.Updates` handles `major.minor.patch[-prerelease]`, ignoring `+build` metadata. Drafts and prereleases from `/releases/latest` are already excluded by GitHub; `UpdateChecker` also ignores draft/prerelease entries defensively.
- **Settings**: `RequestSettings` gains `CheckForUpdates` (bool, default `true`) and `SkippedUpdateVersion` (string, default `""`).
- **UX (non-intrusive, per ADR 0051)**:
  - On startup (when `CheckForUpdates` is `true`), `MainViewModel` checks in the background; failures (offline, rate limit, timeout) are silently ignored on startup.
  - When a newer version is found and not equal to `SkippedUpdateVersion`, `MainWindow` shows a dismissible banner (`UpdateBanner`) with **Download** (opens the release page in the system browser), **Skip version** (saves `SkippedUpdateVersion`), and **Dismiss** (hides for this session).
  - `SettingsDialog` → **General → Updates** shows the current version, the **Check for updates automatically** toggle, and a **Check for updates** button that reports "Up to date", "Update available", or an error message.
  - **Rate limit** (the anonymous API allows 60 calls an hour per IP): `UpdateChecker` keeps the last ETag and result and sends `If-None-Match`, so a repeat check that gets 304 costs nothing; a 403/429 with `X-RateLimit-Remaining: 0` or `Retry-After` is reported as rate-limited with the reset time, no further call is made until then, and Settings shows "GitHub's update check limit was reached; try again after HH:MM". UI tests pass a stub checker so opened windows never call GitHub.

## Invariants
1. **No new NuGet packages**: `UpdateChecker` uses BCL `HttpClient` and `System.Text.Json`.
2. **Never auto-restart or silent-overwrite**: updates only notify and open the release page when the user clicks Download (ADR 0051).
3. **Offline-safe**: startup update checks never block startup, never throw unhandled exceptions, and show no error dialog when offline.
4. **Cross-platform**: `Ghostman.Core` and `Ghostman.Presentation` update logic has zero OS-specific dependencies and runs on Windows, macOS, and Linux.
