# Ghostman – Agent Rules

Follow the working agreement in `CLAUDE.md` (git rules, workflow, architecture structure, and stack notes).

## Graphify & Documentation Workflow
- **Utilize graphify for all future implementations**: consult `graphify-out/GRAPH_REPORT.md`, `graphify-out/graph.json`, or the `graphify` CLI (`C:\Users\akash.kelkar\.local\bin\graphify.exe`) before planning or editing code to understand dependencies and impacted modules.
- **After every implementation**:
  1. **Update the documentation**: update whichever docs apply (`docs/plans/remaining-requirements.md`, relevant ADRs in `docs/adr/`, `docs/features.md` (feature detail; `README.md` stays a short overview), `handover.md`, `qa/CHARTER.md`).
  2. **Update graphify**: run `graphify update` so `graphify-out/` stays current with your changes.

## UI Alignment
- Keep every new or modified UI element aligned **both vertically and horizontally** with its adjacent elements wherever applicable:
  - Match vertical alignment (center/baseline), height, and vertical padding with sibling controls on the same row (e.g. buttons beside tab headers, labels beside inputs, toolbar icons).
  - Match horizontal edges (left/right margins, grid column alignment, and consistent spacing) with neighboring rows and containers.
  - Prefer shared layout containers (`Grid`, `DockPanel`, `StackPanel` with shared `Spacing` and `VerticalAlignment="Center"`) over ad-hoc pixel offsets.

## Theme Consistency
- Every new or modified UI control, dialog, menu, tooltip, and pop-up (`FlyoutPresenter`, `ContextMenu`, `MenuFlyoutPresenter`, `Border`, etc.) must use Ghostman's theme resources (`DynamicResource`) instead of hardcoded colors or unstyled default Fluent surfaces.
- Always verify resource keys exist in **all** supported theme palettes (`src/Ghostman.Desktop/Themes/`: `Light`, `Dark`, `Midnight`, `Mocha`, `Paper`, `Sakura`) or `App.axaml` — never reference undefined brush keys.
- Reuse shared styles and control classes from `src/Ghostman.Desktop/Themes/Styles.axaml` (`quiet`, `accent`, `danger`, etc.) so new UI feels native across every theme.

## Dependency Injection & Loose Coupling
- **Keep DI container usage at composition roots only** (`src/Ghostman.Desktop/Shell.cs` via `Microsoft.Extensions.DependencyInjection`, and `src/Ghostman.Server/ServerApp.cs` via ASP.NET Core `IServiceCollection`). Do **not** add DI-container references to `Ghostman.Core` or `Ghostman.Presentation` (ADR 0092).
- **Depend on interfaces at I/O boundaries**: inject abstractions (`IAppDataStore`, `ISharingClient`, `ISignIn`, `IDeviceKeyStore`, `IUpdateChecker`, `IAiClient`, `IOAuth2TokenClient`, `IMockServer`, `IFileSystem`, `ISharedStore`, `IInviteEmailSender`) through constructors rather than concrete classes.
- **Never hide hard dependencies inside ViewModels or Views**:
  - Do not call `File.*`, `Directory.*`, or static HTTP helpers directly from Views or ViewModels — route them through injected services.
  - Do not create `new HttpClient()` or `new DisposableService()` fallbacks inside child ViewModels; resolve shared instances from the composition root so their lifetime and disposal are managed in one place.
- **Register every server dependency in `builder.Services`** inside `ServerApp.Build` rather than capturing services in route closures.
- **Use `TimeProvider`** instead of `DateTime.UtcNow` / `DateTime.Now` in new or refactored testable logic where clock control matters.
