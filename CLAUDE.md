# Ghostman – working agreement

Postman clone on .NET 10: a WPF app, a cross-platform Avalonia app (Windows parity done, plan Phase 5), and a sharing / sync server. See README.md for run instructions, handover.md for the current state and what is left, docs/plans/cloud-sync-accounts.md for the roadmap and docs/adr for architecture decisions.

## Git rules
- **Never commit or push to `main`** unless the user explicitly asks for it in that message.
- All new branches must be derived from `dev`, and all implementation happens on a feature branch (`feature/<topic>`) and is merged into `dev` rather than `main`.
- Changes should be pushed/merged to `main` only when the user explicitly asks for it.
- Check `git branch --show-current` before the first commit of a session.

## Workflow for every change
1. **Architecture decisions** (new layer, dependency, storage, structure change): invoke `/senior-architect` first and record the decision as an ADR in `docs/adr/`.
2. **Development**: invoke `/ponytail:ponytail` while writing code (smallest working change, reuse before adding) – inside the structure below, not instead of it.
3. **Tests and verification**: invoke `/csharp-xunit` to write the test cases (in the test project that matches the code, see Structure) and verify the outcome before opening the PR. `dotnet test` must pass; UI paths are also verified by driving the real window.
4. **UI/design changes** (layout, styling, XAML): invoke `/wpf-best-practices`.

5. **Release / big-batch check**: run the `qa-engineer` agent (`qa/CHARTER.md`); fix or consciously defer what it reports, and keep the charter current when a feature ships.

A PR is ready only when steps 2–3 are done, and 1/4 when they apply.

## Structure (see ADR 0001)
- `src/Ghostman.Core` – UI-free logic, reusable by any front end: `Models`, `Variables`, `Http` (request building and execution), `Scripting`, `Storage`, `Sharing` (sign-in and sync engines), `Security`, `Postman`, `Ai` (`GeminiClient`). No UI references.
- `src/Ghostman.Presentation` – UI logic for any front end (ADR 0032): `ViewModels` (all UI logic, one per feature) powered by `CommunityToolkit.Mvvm` (ADR 0045). Plain net10.0: a WPF type here does not compile. Dialogs, file pickers and the clipboard are reached through delegates the view sets.
- `src/Ghostman.App` – WPF only: `Views` (XAML, no logic beyond view wiring), `Mvvm` (converters, behaviours, `ThemeManager`), `Http` and `Storage` (Windows-specific services), composition root in `App.xaml.cs`.
- `src/Ghostman.Server` – ASP.NET Core sharing / sync server (JSON file or PostgreSQL store, ADR 0046). Runs on any OS.
- `src/Ghostman.Desktop` – Avalonia front end (ADR 0058), the cross-platform replacement for `Ghostman.App`. `Shell.cs` (composition root, same data as WPF), `Views`, `Themes`, `Storage` (the key stores: DPAPI, Keychain, Secret Service, ADR 0063), `UiDriver` (cross-platform test driver, ADR 0065); no feature logic, like the WPF app. It must not change Core or Presentation for its own sake, and must not break `Ghostman.App`.
- `tests/Ghostman.Core.Tests` – xUnit, net10.0. Core and Server tests; no WPF, so CI runs them on Windows, Linux and macOS. New Core/Server tests go here.
- `tests/Ghostman.Presentation.Tests` – xUnit, net10.0. View-model tests; no WPF, so CI runs them on Windows, Linux and macOS. New view-model tests go here.
- `tests/Ghostman.Tests` – xUnit, Windows only. Only what needs WPF: XAML, converters, behaviours, theming, Windows services, and the window-side check of a view-model feature.
- `tests/Ghostman.Desktop.Tests` – xUnit with Avalonia headless, net10.0. What needs Avalonia controls; runs on any OS.

Adding a feature: logic goes in Core (or a ViewModel in Presentation if it is purely UI state), a new ViewModel per feature, wired in `MainViewModel`; keep Views thin. Depend on interfaces (`IAppDataStore`) at boundaries that do I/O.

## Stack notes
- Packages in src are strictly controlled by ADR: Jint in Core (ADR 0035, the only one there); CommunityToolkit.Mvvm in Presentation (ADR 0045); AvalonEdit and WebView2 in App (ADRs 0042, 0043); JwtBearer and Npgsql in Server (ADRs 0020, 0046); Avalonia and AvaloniaEdit in Desktop (ADR 0058), WebView2 in Desktop for the Edge fallback (ADR 0064). Anything else needs a new ADR.
- Data lives in `%APPDATA%\Ghostman\data.json` (the local profile); each signed-in account has its own folder under `%APPDATA%\Ghostman\accounts\` (ADR 0034).
