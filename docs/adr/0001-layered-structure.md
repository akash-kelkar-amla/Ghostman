# ADR 0001: Core library + MVVM app + test project

Status: accepted (the view models later moved out of the WPF project into `Ghostman.Presentation`, ADR 0032)

## Context
The first version was four flat files; `MainWindow.xaml.cs` held UI, state, persistence calls and workflow. Many features are planned, so logic must be reusable and testable without a window.

## Decision
Modular monolith in one solution, three projects:
- `Ghostman.Core` (net8.0): models, variable resolution, request building/execution, storage behind `IAppDataStore`. No UI dependency.
- `Ghostman.App` (net8.0-windows, WPF): MVVM with a ~40-line hand-written base (`ObservableObject`, `RelayCommand`). One ViewModel per feature (editor, response, collections, history, environments); `MainViewModel` only wires them. Composition in `App.OnStartup`.
- `Ghostman.Tests` (xUnit): Core and ViewModels.

## Options considered
- Keep code-behind: rejected, untestable and grows linearly with features.
- MVVM framework (CommunityToolkit.Mvvm) + DI container: deferred; the hand-written base is smaller than the dependency. Revisit when ViewModel count or lifetimes justify it.
- Separate Data/Domain/Application projects: rejected as premature for this size; Core's folders keep the seams ready to split.
- Avalonia/MAUI: rejected, cross-platform not required.

## Trade-offs
- `Ghostman.Core` models are plain mutable POCOs (used for JSON and bound by grids) rather than immutable domain types.
- Tests target net8.0-windows because they reference the WPF project for ViewModel tests.
