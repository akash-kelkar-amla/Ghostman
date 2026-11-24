# ADR 0059: Avalonia shell – composition root, themes and main layout

Status: accepted (2026-11-23; plan Phase 5, step 5.2)

## Context
Step 5.1 (ADR 0058) proved the editors in a demo window with hand-made data. Step 5.2 turns `Ghostman.Desktop` into
the shell of the real app, so that step 5.3 can port one feature per PR into fixed places:

- **Composition root**: the same `MainViewModel` the WPF app uses, over the same data.
- **Themes**: the seven `ThemeChoice` values (System, Light, Dark, Midnight, Mocha, Sakura, Paper; ADRs 0013, 0048).
- **Main layout**: sidebar, workspace with request and response panes, stacked or side by side (ADR 0039), split
  ratios and window placement remembered (ADR 0011).

The data question decides most of it. The data file holds secrets encrypted with a device key (ADR 0031). On
Windows that key sits in `<data file>.key`, protected with DPAPI by `DpapiKeyStore` in `Ghostman.App`. A front end
that opens the file **without** the key reads every secret as empty, keeps a backup, and its next save writes the
secrets as empty: the user's saved passwords and tokens are gone from `data.json`.

## Options considered
1. **Sample data in the shell, real data in 5.3.** Never touches `data.json`. But the composition root, autosave,
   close handling and theme persistence would be built twice, and nothing real is exercised until 5.3.
2. **Real data without a key store.** Rejected: drops the user's secrets on the first save (above).
3. **Real data, with the Windows key store ported to Desktop** (chosen by the owner, 2026-11-23).

For the key store itself:
- *Move `DpapiKeyStore` into Core.* Core would need `System.Security.Cryptography.ProtectedData` (a package and a
  Windows-only API in the cross-platform library). Rejected.
- *A shared Windows project for the two front ends.* A project for one 30-line class that lives only until WPF is
  retired (step 5.6). Rejected.
- *A copy in Desktop* (chosen). The two copies must stay byte-compatible (same file, same DPAPI scope, no entropy);
  tests check that the two `Key()` bodies are the same code and that a key file written with plain DPAPI (what the WPF
  app writes) is read back. The WPF copy goes with step 5.6.

For themes:
- *Swap whole resource dictionaries per palette*, as WPF's `ThemeManager` does. Fluent controls would then not know
  whether a palette is light or dark.
- *Avalonia theme variants* (chosen): each palette is a `ThemeVariant` that inherits `Light` or `Dark`, so Fluent
  controls take the right base look and Ghostman's brushes come from the palette's own theme dictionary. System maps
  to `ThemeVariant.Default`, which follows the OS on Windows, macOS and Linux (WPF reads the Windows registry).

## Decision
1. **Composition root in `App.OnFrameworkInitializationCompleted`**, mirroring `Ghostman.App/App.xaml.cs`:
   - Profiles (`Profiles.DefaultRoot`, `RemoveMarked`, the open profile); `GHOSTMAN_DATA` names one data file and turns
     profiles off, as in WPF, so tests and manual checks never touch real data.
   - `DataLock` per data file (ADR 0030): if the WPF app (or another Desktop) has the file open, the shell says so
     and exits. The two front ends never write the same file at the same time.
   - Key store: `DpapiKeyStore` on Windows; `SecretStore.None` elsewhere, which ADR 0031 already defines: secrets
     live for the session only and the app says so at start. Keychain and libsecret stores are separate work (plan
     5.3/5.5), not part of the shell.
   - `RequestExecutor` without the Edge fallback (ADR 0043 is WebView2, Windows only; porting it is its own step).
   - **Sharing, sign-in and the account menu are off** (`MainViewModel` gets no `ISharingClient`, `ISignIn` or
     `AccountViewModel`). The shell never syncs and never touches `session.json`; sharing and account UI are a
     5.3 feature PR. Shared collections still open and edit locally, as in WPF without `sharing.json`.
2. **Package:** `System.Security.Cryptography.ProtectedData` (MIT, Microsoft, the .NET 10 servicing line) in
   `Ghostman.Desktop` only. On Windows WPF gets the same API from the Windows Desktop framework; a plain `net10.0`
   project needs the package. It is used only behind `OperatingSystem.IsWindows()`.
3. **Data safety in the window**, as in WPF (ADR 0022): autosave every 3 s through `MainViewModel.AutoSave`; on
   close, `Persist`; if that fails, ask "close anyway?" and keep the window open on No. Start-up warnings
   (`StartupWarning`) and save errors are shown, never swallowed. Avalonia has no message box, so the shell has one
   small `MessageDialog` (OK, Yes/No).
4. **Themes:** `Themes/<Palette>.axaml` holds the same 24 brush keys as the WPF palettes, with the same colours (a test
   compares the two sets key by key). `ThemeVariants` maps each `ThemeChoice` to a variant (`Midnight` and `Mocha`
   inherit `Dark`; `Sakura` and `Paper` inherit `Light`). `MainViewModel.Theme` drives
   `Application.RequestedThemeVariant`; the picker sits in the shell's top bar. Controls look brushes up with the
   theme variant and re-apply on a theme change (ADR 0058, lesson 3).
5. **Main layout** in `MainWindow.axaml`: sidebar (270 px) | splitter | workspace. The workspace holds the request pane,
   a splitter and the response pane, stacked or side by side from `MainViewModel.IsSideBySide` (Alt+L toggles,
   as in WPF), with `StackedSplitRatio` / `SideBySideSplitRatio` recorded on drag and on close. Window placement is
   restored from `UiState.Window` (ignored when it no longer overlaps a screen) and saved on close.
6. **What the panes hold in 5.2:** the request line (method, URL as `VariableTextBox` with the real variables, Send
   bound to the selected tab) and the body `CodeEditor` bound to the selected tab, so a real request can be sent
   end to end; the response pane shows status, time and size and the raw body read-only. Every other region is a
   labelled placeholder naming the 5.3 PR that fills it (collections and history, tabs, params/headers/auth/scripts,
   response viewer, environments, settings, cookies, code, sharing and account).

## Invariants
1. The shell never opens a data file another Ghostman holds (DataLock), and never saves secrets as empty on a system
   that has a key store.
2. Core and Presentation are unchanged by the shell (ADR 0058 invariant 1 and 3: no WPF regressions).
3. Desktop and WPF read the same `data.json`, `.key` and `UiState` without converting anything: a file goes back and
   forth between them.

## Consequences
- The Avalonia app can be used on real data on Windows from now on, with WPF closed. Each 5.3 PR replaces one
  placeholder.
- On macOS and Linux the shell runs with session-only secrets until a native key store lands; there is no existing
  data on those systems to lose.
- Two copies of `DpapiKeyStore` until step 5.6.
- No Edge fallback, sharing or account UI in Desktop yet: a challenged host fails as it does in WPF with the fallback
  switched off.
- Both front ends run the same data migrations. A file opened by a newer build of either one is upgraded (with a
  backup) and then refused by older builds of both, as already for WPF (ADR 0028).

## How it is verified (2026-11-23)
- Headless tests that show the window (`MainWindowShellTests`): every region present; the layout toggle moves the
  response beside the request and back; the split ratio is recorded and restored; every palette applies its colours
  with the matching Fluent base; System maps to the OS default; closing saves the data file.
- `ShellCompositionTests`: a second shell on the same data file is refused until the first closes.
- `PaletteParityTests`: the six Desktop palettes have the 24 keys and colours of the WPF ones.
- `DeviceKeyCompatibilityTests`: the Desktop `DpapiKeyStore.Key()` is the same code as WPF's, and a key file written
  with plain DPAPI is read back (Windows).
- Real window on Windows 11 with `GHOSTMAN_DATA` (scratch data): the shell opens, a request to a local server returns
  200 with status, time, size and body, and the split moves from 2:1 to 1:1 once there is a response; Midnight theme
  and side-by-side layout apply; closing saves theme, layout, split ratio, window placement, the open tab and the
  history entry, and reopening restores them; a second instance on the same file shows "already open" and exits.
- Not checked: macOS and Linux by hand; screen-reader names of the shell's controls.

## Amendment 1 (2026-11-23): synchronous questions from view models
The view models ask the view synchronously (`TabsViewModel.ConfirmClose`, `MainViewModel.ConfirmOverwriteNewer`, and
others): a `Func<…, bool>` the WPF view answers with a modal `MessageBox`. Avalonia's dialogs are asynchronous, and a
nested message loop to fake a blocking dialog is fragile across platforms. The Avalonia view therefore answers
**"not now"** at once, shows the question with `MessageDialog`, and on Yes runs the action without asking again (for
tabs: `ForceCloseCommand` on that tab). Questions asked together (Close All with several unsaved tabs) are shown one
after another. Presentation stays unchanged; each 5.3 port that wires such a delegate uses this pattern and tests it
by answering the dialog in a shown window (`TabStripTests`).

## Amendment 2 (2026-11-24): questions in the middle of an async flow are async
Amendment 1 re-runs the command once the user has answered. That does not work when the question comes in the middle
of a longer flow: `AccountViewModel` asks "copy your local data or start empty?" after the browser sign-in has
finished, and "keep or remove this account's data?" / "remove with unsynced changes?" inside sign-out. Re-running
would open the browser and sign in again.

Options weighed:
- **Async delegates in Presentation** (chosen). `AskCopyLocal`, `AskKeep`, `ConfirmRemove`, `AskExportAccountPath`
  and `ConfirmDeleteAccount` become `Func<…, Task<…>>`; `AccountViewModel.SignedIn` and `SharingViewModel.SignedIn`
  return `Task<bool>`. The precedent is already there: `SharingViewModel.AskFirstSyncAction` and
  `AskTokenLeakWarning` are async. WPF wraps its blocking `MessageBox` in `Task.FromResult`, so its behaviour is
  unchanged.
- A nested dispatcher loop in Avalonia to block: rejected. The 5 s sync timer and the autosave keep ticking while
  the question is open and could re-enter sign-in; it is the fragility amendment 1 avoids.
- Asking "copy or start empty" before the sign-in: rejected. It would ask even when the account already has a folder
  on this device, before anyone knows which account it is.

Rule from now on: a question asked in the middle of an async flow is an async delegate in the view model; a question
that guards a single command keeps the re-run pattern of amendment 1. Tests: `AccountViewModelTests` (Presentation)
with the async delegates; the Avalonia dialogs in the sharing and account port's headless tests.
