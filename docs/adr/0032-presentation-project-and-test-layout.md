# ADR 0032: View models move to a portable Ghostman.Presentation project, with their tests

Status: accepted (plan steps 1.7 and 1.8)

## Context
ADR 0001 split the code into `Ghostman.Core` (no UI, `net8.0`) and `Ghostman.App` (WPF, `net8.0-windows`). All UI
logic lives in view models inside the WPF project. The plan (`docs/plans/cloud-sync-accounts.md`) replaces the WPF
front end with an Avalonia one for macOS and Linux (phase 5); the view models are the part of the app that should
survive that unchanged, and they cannot while they are compiled into a Windows-only assembly.

A survey of today's code shows the view models are already almost free of WPF:
- Of 17 view-model files, one uses a WPF type: `CollectionsViewModel` filters the collection list through
  `CollectionViewSource.GetDefaultView(Items)` (two lines).
- Commands implement `System.Windows.Input.ICommand`, which despite its name is part of the base library and
  available on every platform.
- Dialogs, file pickers and the clipboard are already reached through delegates the view sets
  (`AskRename`, `AskExportPath`, `SetClipboardText`, ...).
- No view model uses a timer or the dispatcher. The autosave timer lives in `MainWindow`. The plan expected
  `DispatcherTimer` to need replacing by `TimeProvider`; there is nothing to replace.
- The `Mvvm` folder mixes two things: `ObservableObject` and the `RelayCommand` classes (portable), and
  converters, attached behaviours and `ThemeManager` (WPF).

Tests: phase 0.1 already split off `tests/Ghostman.Core.Tests` (portable, three operating systems in CI).
`tests/Ghostman.Tests` (Windows only) holds 49 files; about 20 of them test view models without touching a WPF type and
run on Windows only because the view models are in the WPF assembly.

## Decision
1. **New project `src/Ghostman.Presentation`**, `net8.0`, no packages, references `Ghostman.Core` only. It holds
   every view model and the portable half of `Mvvm` (`ObservableObject`, `RelayCommand`, `RelayCommand<T>`,
   `AsyncRelayCommand`). Because it targets plain `net8.0`, a WPF type in a view model is a compile error, on
   every machine and in CI on Linux and macOS. That is the rule's enforcement; no analyser or convention needed.
2. **Namespaces do not change** (`Ghostman.ViewModels`, `Ghostman.Mvvm`). Only the assembly does, so the XAML
   mappings for `vm` gain `;assembly=Ghostman.Presentation` and no C# `using` changes.
3. **`Ghostman.App` keeps what is WPF**: `Views`, the converters, behaviours and `ThemeManager` (still under
   `Mvvm`), `Sharing/EntraSignIn` (MSAL, until step 2.1 removes it), `Storage/DpapiKeyStore`, and the composition
   root `App.xaml.cs`. It references Presentation and Core.
4. **The collection filter becomes a list the view model owns.** `CollectionsViewModel` exposes the collections
   to show as its own observable list, kept in step with `Items` and the filter text, and the tree binds to that
   list. The `CollectionViewSource` calls go. Other controls that list collections (move targets, the save
   dialog) keep binding to `Items` and so always show every collection; today they share WPF's default view of
   `Items` and are filtered along with the tree, which was never intended.
5. **Step 1.8: view-model tests get their own portable project, `tests/Ghostman.Presentation.Tests`** (`net8.0`),
   referencing Presentation, Core and Server, and added to the three-system CI job next to
   `Ghostman.Core.Tests`. A test file moves there when it compiles without WPF. A file that mixes view-model
   tests with tests on a real WPF control is split only if the split is a plain cut; otherwise it stays.
   `tests/Ghostman.Tests` keeps what needs WPF: XAML, converters, behaviours, theming, `DpapiKeyStore`.
6. **Two pull requests.** 1.7 moves the source and changes nothing else: the same tests pass in the same
   projects. 1.8 moves the tests. A failure then points at one cause.
7. **`CLAUDE.md` and ADR 0001's structure description are updated in the 1.7 pull request**: logic in Core, UI
   logic in Presentation, WPF only in App.

## Options considered
- **Leave the view models in the WPF project until the port.** The port would then start with a large move and
  a new UI at once, and nothing until then stops a WPF type from creeping into a view model. Rejected: the move
  is small today and gets no smaller.
- **Put the view models into `Ghostman.Core`.** One project fewer, but Core is what the server and any command
  line tool reference; UI state, commands and dialog delegates do not belong there, and ADR 0001 keeps Core
  UI-free. Rejected.
- **Keep `CollectionViewSource`, but in the view**: the view model exposes the filter predicate and a "changed"
  event, and the WPF view applies them. Smaller change now, but Avalonia has no equivalent, so the port would
  redo it, and the shared-default-view behaviour of point 4 would stay. Rejected.
- **Add an MVVM package** (CommunityToolkit.Mvvm) while moving. The four small base classes work and CLAUDE.md
  asks for an ADR per package; nothing here needs one. Rejected.
- **Put view-model tests into `Ghostman.Core.Tests`.** One portable test project, as the plan sketched. But the
  project's name would be wrong, or a rename would touch CI, CLAUDE.md, the corpus paths and four ADRs. One test
  project per source project is also the layout a reader expects. Rejected.
- **Rename namespaces to `Ghostman.Presentation.*`.** Tidy, but every view, test and XAML file would change for
  no behaviour. Rejected.
- **One pull request for 1.7 and 1.8.** Rejected, see point 6.

## Trade-offs
- One more project and one more test project to build; the solution grows from five projects to seven.
- `Ghostman.Mvvm` is now a namespace in two assemblies (base classes in Presentation, WPF helpers in App). A
  reader has to know which half is where.
- The collection tree binds to a list the view model maintains instead of a filtered view. Keeping selection
  and expansion steady while that list changes is now our code; the existing real-tree tests
  (`TreeBindingTests`, `CollectionsFilterTests`) are what guard it.
- The save dialog and move targets showing every collection while a filter is active is a visible change. It is
  the intended behaviour, but it is a change.
- Mixed test files that stay in `Ghostman.Tests` keep some view-model tests Windows-only.
- Test helpers shared by three test projects (`TestAuth`, `TestKeys`, the corpus) are linked files, as two
  projects already do.

## How it is verified
- 1.7: `Ghostman.Presentation` builds for `net8.0`; both existing test suites pass with no test changed except
  those that asserted on `CollectionViewSource`; the real window starts, filters the tree, keeps selection
  and expansion while filtering, and the save dialog lists every collection while a filter is active.
- 1.8: the moved tests pass on Windows, macOS and Linux in CI; the number of tests before and after the move is
  the same in total; `Ghostman.Tests` no longer contains a file that compiles without WPF.
- A view model that references a WPF type fails to compile (checked once by hand, not kept as a test).
