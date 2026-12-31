# ADR 0045: CommunityToolkit.Mvvm for view models

Status: accepted

## Context
Ghostman's user interface logic is isolated in `src/Ghostman.Presentation` (ADR 0032), targeting portable .NET (`net8.0` / `net10.0` per ADR 0044) without any WPF references. This separation keeps view models UI-framework agnostic and ensures readiness for the future cross-platform Avalonia client (ADR 0027).

To date, view models have relied on a minimal, hand-written MVVM base located in `src/Ghostman.Presentation/Mvvm`:
- `ObservableObject.cs`: Implements `INotifyPropertyChanged`, exposing `Set<T>(ref field, value)` and `Raise(name)`.
- `RelayCommand.cs`: Hand-rolled implementations of synchronous `RelayCommand`, generic `RelayCommand<T>`, and `AsyncRelayCommand`.

Across 18 view models (>1,500 lines of code), this hand-written foundation produces substantial, repetitive boilerplate:
1. Explicit backing fields, manual `EqualityComparer<T>.Default.Equals` checks, and manual property notification calls.
2. Manual cascading notifications (`Raise(nameof(DependentProperty))`) and manual command state notifications (`Command.RaiseCanExecuteChanged()`).
3. Verbose command instantiations and closures in view model constructors.
4. Repetitive command boilerplate for async state tracking and execution guarding.

We are migrating Ghostman's view models from the hand-written MVVM base in `src/Ghostman.Presentation/Mvvm` to the official `CommunityToolkit.Mvvm` library.

### Relation to ADR Numbering
ADR 0045 is the next sequential ADR number on disk (following ADR 0044; ADR 0039 and ADR 0040 were duplicated during prior parallel work).

## Package Evaluation & Dependency Hygiene
- **Package:** `CommunityToolkit.Mvvm` pinned at latest stable 8.x version (`8.4.0`).
- **License:** MIT, maintained by the .NET Foundation. Permissive, business-friendly, and open-source.
- **Placement:** Referenced in `src/Ghostman.Presentation` ONLY. `Ghostman.Core` remains completely package-free and MVVM-free. `Ghostman.App` (WPF) consumes the view models directly without requiring a separate package reference.
- **Target Framework & Dependency Footprint:** Targets `net8.0` and `net10.0`. On modern .NET runtimes (`net8.0`+), `CommunityToolkit.Mvvm` has **zero external transitive runtime package dependencies**.
- **WPF Independence (ADR 0032 Compliance):** The package references no Windows desktop or WPF assemblies. `src/Ghostman.Presentation` remains 100% portable, ensuring full compatibility with future cross-platform front ends (e.g. Avalonia per ADR 0027).
- **Roslyn Source Generators:** Compile-time Roslyn incremental source generators (`[ObservableProperty]`, `[RelayCommand]`, `[NotifyPropertyChangedFor]`, `[NotifyCanExecuteChangedFor]`) emit high-performance, trim-safe boilerplate at compile time, eliminating runtime reflection.
- **C# 12 and .NET 8 / 10 Compatibility:**
  C# 12 on `net8.0`/`net10.0` uses field-based generators (e.g., `[ObservableProperty] private string _name;`). This avoids C# 13 partial property requirements (`public partial string Name { get; set; }`), ensuring seamless compilation across standard .NET 8 and .NET 10 SDKs.

## Scope & YAGNI Guardrails
To prevent bloat and maintain architectural clarity, the migration adopts only the core primitives of CommunityToolkit.Mvvm:

### Adopted Primitives
- `CommunityToolkit.Mvvm.ComponentModel.ObservableObject`: Base class providing property change notifications.
- `[ObservableProperty]`: Field attribute that automatically generates public properties with backing field mutation, equality checking, and notifications.
- `[RelayCommand]`: Method attribute generating synchronous and asynchronous `IRelayCommand` / `IAsyncRelayCommand` implementations.
- `[NotifyPropertyChangedFor]`: Directs the source generator to emit property change notifications for dependent/computed properties.
- `[NotifyCanExecuteChangedFor]`: Automatically invokes `NotifyCanExecuteChanged()` on specified commands when the decorated property changes.
- Generated partial change handlers (`On<Property>Changed`, `On<Property>Changing`) for side-effect interception.
- Explicit `CommunityToolkit.Mvvm.Input.RelayCommand` and `RelayCommand<T>` where dynamic delegate assignment or explicit parameter typing makes generated methods awkward.

### Explicitly Excluded (YAGNI)
- **`WeakReferenceMessenger` / `IMessenger`:** Excluded. View models communicate via direct hierarchical composition (`MainViewModel` owning child view models) and explicit event delegates (`RequestOpened`, dialog callbacks). Global messaging buses introduce indirect coupling, discoverability problems, and subtle lifecycle bugs.
- **`ObservableValidator`:** Excluded. Request validation and syntax checking are domain responsibilities implemented in `Ghostman.Core` or directly inside view models. Attribute-based data annotation validation is unnecessary overhead.
- **Dependency Injection / IoC Service Locator (`Ioc.Default`):** Excluded. Ghostman relies on explicit constructor injection configured in the composition root (`App.xaml.cs`). Static service locators are prohibited.

## Architecture & Mapping Rules

### 1. Base Class & Class Declarations
- `Ghostman.Mvvm.ObservableObject` maps to `CommunityToolkit.Mvvm.ComponentModel.ObservableObject`.
- `Set(ref field, value)` maps to `SetProperty(ref field, value)`.
- `Raise(name)` maps to `OnPropertyChanged(name)`.
- All view model classes using source generators must be declared as `public partial class`.

### 2. Property Mapping
- **Plain properties:**
  Replace explicit backing fields and boilerplate getters/setters with `[ObservableProperty]` on fields:
  ```csharp
  // Before:
  string filter = "";
  public string Filter
  {
      get => filter;
      set => Set(ref filter, value);
  }

  // After:
  [ObservableProperty]
  string filter = "";
  ```
  Field names using `lowerCamelCase` or `_lowerCamelCase` automatically generate corresponding `UpperCamelCase` properties.
- **Dependent properties:**
  Replace manual `Raise(nameof(DependentProperty))` in setters with `[NotifyPropertyChangedFor(nameof(DependentProperty))]` on the source field:
  ```csharp
  // After:
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasSelection))]
  RequestDef? selected;
  ```
- **Command state dependencies:**
  Replace manual `Command.RaiseCanExecuteChanged()` in setters with `[NotifyCanExecuteChangedFor(nameof(SomeCommand))]`.
- **Setters with side effects:**
  Use generated partial methods `partial void On<Property>Changed(T value)` or `partial void On<Property>Changed(T oldValue, T newValue)` to execute side effects:
  ```csharp
  [ObservableProperty]
  RequestDef? selected;

  partial void OnSelectedChanged(RequestDef? value)
  {
      if (value != null) RequestOpened?.Invoke(value);
  }
  ```
  *Side-effect execution order:* When rewriting setters with side effects, the exact order of operations must be preserved (e.g. detaching events from old values before attaching to new values, updating baseline snapshots, dirty tracking).
- **Complex or irregular setters:**
  If a property has intricate conditional branching, multi-variable synchronization, or early exits that become obscured when split into partial methods, retain the hand-written property and use `SetProperty(ref field, value)`.

### 3. Command Mapping
- Methods expressing user actions are decorated with `[RelayCommand]`, which generates an `[MethodName]Command` property (e.g., `void Add()` generates `public IRelayCommand AddCommand { get; }`).
- Asynchronous methods (e.g., `async Task SendAsync()`) decorated with `[RelayCommand]` generate an `IAsyncRelayCommand` property (`SendCommand`).
- Synchronous commands accepting an `object?` parameter (previously `RelayCommand(Action<object?>)`) map to `RelayCommand<object?>`.
- Typed parameterized commands map to `RelayCommand<T>` from `CommunityToolkit.Mvvm.Input`.
- **Naming invariance:**
  All public property and command names **must remain exactly identical** to their pre-migration names. XAML bindings in `Ghostman.App` and automation identifiers used by UI tests depend strictly on these names.

## Preservation of 5 Critical Behaviors
To prevent regressions, the migration must strictly preserve five core behavioral contracts. Equivalence tests in `tests/Ghostman.Presentation.Tests/MvvmEquivalenceTests.cs` verify these contracts prior to and following the migration: (Since 2026-12-24 only the tests on Ghostman's own view models remain; those that tested the toolkit itself were removed.)

1. **`RelayCommand<T>.CanExecute` Null and Type Safety:**
   - *Current implementation:* `parameter is T` returns `false` if `parameter` is `null` (for value types and unassigned reference types) or if an incompatible type is provided.
   - *Requirement:* When using `CommunityToolkit.Mvvm.Input.RelayCommand<T>`, calling `CanExecute` or `Execute` with `null`, value types, or unexpected types from XAML bindings must not throw unhandled `InvalidCastException` or `ArgumentException`. Parameter handling must match or safely accommodate nullability.
2. **`AsyncRelayCommand` Execution Guarding and State Notifications:**
   - *Current implementation:* The command disables concurrent runs (`!running`), evaluates `CanExecute(parameter) == false` while executing, and raises `CanExecuteChanged` at execution start and upon completion.
   - *Requirement:* CommunityToolkit `AsyncRelayCommand` (and `[RelayCommand]` on async methods) must maintain `AllowConcurrentExecutions = false` (the toolkit default), blocking reentry while running and firing `CanExecuteChanged` at both invocation and completion.
3. **Async Command Exception Dispatching:**
   - *Current implementation:* Asynchronous execution runs in an `async void Execute` method, allowing unhandled exceptions to surface directly onto the synchronization context / dispatcher where global error handlers can catch and report them.
   - *Requirement:* CommunityToolkit `AsyncRelayCommand` tracks task state in `ExecutionTask`. Exceptions must not be silently swallowed inside unobserved background tasks. Async command errors must reach the UI unhandled exception pipeline.
4. **Send and Cancel Command Cancellation Semantics:**
   - *Current implementation:* `RequestTabViewModel` coordinates a `CancellationTokenSource`, linking `SendCommand` and `CancelCommand` so active requests can be cancelled mid-flight while updating `IsSending` and resetting execution state.
   - *Requirement:* Cancellation semantics during async operations must remain responsive. Triggering `CancelCommand` must signal the active token, terminate the execution cleanly, and restore `IsSending` and command availability.
5. **`PropertyChanged` Equality Semantics & Dirty State Tracking:**
   - *Current implementation:* `Set<T>` evaluates `EqualityComparer<T>.Default.Equals(field, value)` and raises `PropertyChanged` strictly when values change, firing for the specific property name.
   - *Requirement:* CommunityToolkit `SetProperty` and `[ObservableProperty]` adhere strictly to `EqualityComparer<T>.Default.Equals`. False or duplicate `PropertyChanged` events must not fire when assigning equal values. Ghostman's content-state dirty tracking (e.g. dirty tab dots via `IsDirty`) and autosave triggers depend on this behavior.

## Decommissioning of Hand-Written Base
Upon completing the migration:
1. `src/Ghostman.Presentation/Mvvm/ObservableObject.cs` is deleted.
2. `src/Ghostman.Presentation/Mvvm/RelayCommand.cs` is deleted.
3. The empty directory `src/Ghostman.Presentation/Mvvm` is removed.
4. View models replace `using Ghostman.Mvvm;` with `using CommunityToolkit.Mvvm.ComponentModel;` and `using CommunityToolkit.Mvvm.Input;`.
5. WPF-specific types in `src/Ghostman.App/Mvvm` (`ThemeManager`, `ScrollBehavior`, `TextBoxHighlight`, converters) remain in `Ghostman.App` unaffected.

## Consequences
- **Boilerplate reduction:** Eliminates substantial boilerplate code across all 18 view models, improving maintainability and readability.
- **Zero runtime reflection:** Roslyn source generators produce performant, compile-time code compatible with Native AOT and trimming.
- **Portable & Future-Ready:** Retains pure `net8.0` / `net10.0` portability in `Ghostman.Presentation` with zero WPF dependencies, supporting the upcoming Avalonia port (ADR 0027) while remaining compliant with ADR 0032.
- **Low dependency risk:** MIT licensed, backed by the .NET Foundation, with zero transitive dependencies on modern .NET targets.
- **Safety guarantee:** Pre-migration equivalence tests in `Ghostman.Presentation.Tests` ensure zero behavioral regression across commands, properties, cancellations, and dirty tracking.
