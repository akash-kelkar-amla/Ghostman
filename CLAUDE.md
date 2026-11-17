# Ghostman – working agreement

WPF (.NET 10) Postman clone. See README.md for run instructions and docs/adr for architecture decisions.

## Git rules
- **Never commit or push to `main`** unless the user explicitly asks for it in that message.
- All implementation happens on a feature branch (`feature/<topic>`) and reaches `main` only through a pull request.
- Check `git branch --show-current` before the first commit of a session.

## Workflow for every change
1. **Architecture decisions** (new layer, dependency, storage, structure change): invoke `/senior-architect` first and record the decision as an ADR in `docs/adr/`.
2. **Development**: invoke `/ponytail:ponytail` while writing code (smallest working change, reuse before adding) – inside the structure below, not instead of it.
3. **Tests and verification**: invoke `/csharp-xunit` to write the test cases (in the test project that matches the code, see Structure) and verify the outcome before opening the PR. `dotnet test` must pass; UI paths are also verified by driving the real window.
4. **UI/design changes** (layout, styling, XAML): invoke `/wpf-best-practices`.

5. **Release / big-batch check**: run the `qa-engineer` agent (`qa/CHARTER.md`); fix or consciously defer what it reports, and keep the charter current when a feature ships.

A PR is ready only when steps 2–3 are done, and 1/4 when they apply.

## Structure (see ADR 0001)
- `src/Ghostman.Core` – UI-free logic, reusable by any front end: `Models`, `Variables`, `Http` (request building and execution), `Storage`. No WPF references.
- `src/Ghostman.Presentation` – UI logic for any front end (ADR 0032): `ViewModels` (all UI logic, one per feature) powered by `CommunityToolkit.Mvvm` (ADR 0045). Plain net10.0: a WPF type here does not compile. Dialogs, file pickers and the clipboard are reached through delegates the view sets.
- `src/Ghostman.App` – WPF only: `Views` (XAML, no logic beyond view wiring), `Mvvm` (converters, behaviours, `ThemeManager`), `Sharing` and `Storage` (Windows-specific services), composition root in `App.xaml.cs`.
- `tests/Ghostman.Core.Tests` – xUnit, net10.0. Core and Server tests; no WPF, so CI runs them on Windows, Linux and macOS. New Core/Server tests go here.
- `tests/Ghostman.Presentation.Tests` – xUnit, net10.0. View-model tests; no WPF, so CI runs them on Windows, Linux and macOS. New view-model tests go here.
- `tests/Ghostman.Tests` – xUnit, Windows only. Only what needs WPF: XAML, converters, behaviours, theming, Windows services, and the window-side check of a view-model feature.

Adding a feature: logic goes in Core (or a ViewModel in Presentation if it is purely UI state), a new ViewModel per feature, wired in `MainViewModel`; keep Views thin. Depend on interfaces (`IAppDataStore`) at boundaries that do I/O.

## Stack notes
- Windows-only WPF; packages in src are strictly controlled by ADR (CommunityToolkit.Mvvm in Presentation per ADR 0045; AvalonEdit and WebView2 in App per ADRs). No NuGet packages in Core.
- Data lives in `%APPDATA%\Ghostman\data.json`.
