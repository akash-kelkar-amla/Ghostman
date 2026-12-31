# Ghostman – working agreement

Postman clone on .NET 10: a cross-platform Avalonia desktop app (`src/Ghostman.Desktop`) and a sharing / sync server (`src/Ghostman.Server`). See README.md for run instructions, handover.md for the current state and what is left, docs/plans/cloud-sync-accounts.md for the roadmap and docs/adr for architecture decisions.

## Git rules
- **Never commit or push to `main`** unless the user explicitly asks for it in that message.
- All new branches must be derived from `dev`, and all implementation happens on a feature branch (`feature/<topic>`) and is merged into `dev` rather than `main`.
- Changes should be pushed/merged to `main` only when the user explicitly asks for it.
- Check `git branch --show-current` before the first commit of a session.

## Workflow for every change
0. **Codebase context**: Utilize graphify (`graphify-out/GRAPH_REPORT.md`, `graphify-out/graph.json`, or `graphify query`) for all future implementations to understand affected modules, dependencies, and relationships before making changes.
1. **Architecture decisions** (new layer, dependency, storage, structure change): invoke `/senior-architect` first and record the decision as an ADR in `docs/adr/`.
2. **Development**: invoke `/ponytail:ponytail` while writing code (smallest working change, reuse before adding) – inside the structure below, not instead of it.
3. **Tests and verification**: invoke `/csharp-xunit` to write the test cases (in the test project that matches the code, see Structure) and verify the outcome before opening the PR. `dotnet test` must pass; UI paths are also verified by driving the real window.
4. **UI/design changes** (layout, styling, XAML): invoke `/wpf-best-practices`.
   - **Every menu item has a relevant icon before its text**, submenu items included: `MenuItem.Icon` with a `*Icon` geometry from `Themes/Styles.axaml` (`Icon.Named("...")` in code). Check each new menu with `MenuIconTests.AllHaveIcons`.

5. **Release / big-batch check**: run the `qa-engineer` agent (`qa/CHARTER.md`); fix or consciously defer what it reports, and keep the charter current when a feature ships.
6. **Post-implementation updates** (after every implementation):
   - **Update the documentation**: keep `docs/plans/remaining-requirements.md`, relevant ADRs in `docs/adr/`, `docs/features.md` (feature detail; `README.md` stays a short overview), `handover.md`, and `qa/CHARTER.md` in sync with the change (whichever apply).
   - **Update graphify**: run `graphify update` so `graphify-out/` reflects the latest code changes (note: git commits may also trigger a background rebuild hook).

A PR is ready only when steps 0, 2–3, and 6 are done, and 1/4 when they apply.

## Structure (see ADR 0001)
- `src/Ghostman.Core` – UI-free logic, reusable by any front end: `Models`, `Variables`, `Http` (request building and execution), `Scripting`, `Storage`, `Sharing` (sign-in, sync engines, and team models), `Security`, `Postman`, `Grpc` (`GrpcSchema`, `DynamicProtoCodec`, `GrpcCaller`, ADR 0080), `GraphQL` (schema, validation, completion, query edits, subscriptions, ADR 0094), `Ai` (`AiClient`, `DocumentationComposer`, `DocumentationGenerator`, `TestSuiteGenerator`). No UI references.
- `src/Ghostman.Presentation` – UI logic for the front end (ADR 0032): `ViewModels` (all UI logic, one per feature) powered by `CommunityToolkit.Mvvm` (ADR 0045). Plain net10.0. Dialogs, file pickers and the clipboard are reached through delegates the view sets.
- `src/Ghostman.Server` – ASP.NET Core sharing / sync server (JSON file or PostgreSQL store, ADR 0046). Runs on any OS.
- `src/Ghostman.Desktop` – Cross-platform Avalonia desktop app (ADR 0058). `Shell.cs` (composition root), `Views`, `Themes`, `Storage` (the key stores: DPAPI, Keychain, Secret Service, ADR 0063), `UiDriver` (cross-platform test driver, ADR 0065); no feature logic.
- `tests/Ghostman.Core.Tests` – xUnit, net10.0. Core and Server tests; CI runs them on Windows and Linux (macOS is paused, BL-01). New Core/Server tests go here.
- `tests/Ghostman.Presentation.Tests` – xUnit, net10.0. View-model tests; CI runs them on Windows and Linux. New view-model tests go here.
- `tests/Ghostman.Desktop.Tests` – xUnit with Avalonia headless, net10.0. Window, control, and UI tests; runs on Windows, Linux and macOS.

Adding a feature: logic goes in Core (or a ViewModel in Presentation if it is purely UI state), a new ViewModel per feature, wired in `MainViewModel`; keep Views thin. Depend on interfaces (`IAppDataStore`) at boundaries that do I/O.

## Stack notes
- Packages in src are strictly controlled by ADR: Jint in Core (ADR 0035) and Google.Protobuf, Grpc.Net.Client and Grpc.Reflection for gRPC requests (ADR 0080), GraphQL-Parser (ADR 0094); CommunityToolkit.Mvvm in Presentation (ADR 0045); JwtBearer and Npgsql in Server (ADRs 0020, 0046), plus a security version pin of Microsoft.Bcl.Cryptography (ADR 0085); Avalonia, AvaloniaEdit, and Microsoft.Extensions.DependencyInjection in Desktop (ADRs 0058, 0092), WebView2 in Desktop for the Edge fallback (ADR 0064). Anything else needs a new ADR.
- Data lives in `%APPDATA%\Ghostman\data.json` (the local profile); each signed-in account has its own folder under `%APPDATA%\Ghostman\accounts\` (ADR 0034).
