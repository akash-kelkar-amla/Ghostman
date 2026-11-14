# ADR 0038: Confirmation popups for collection and environment deletions

Status: accepted

## Context
Deleting an environment or a collection previously executed immediately upon selecting "Delete" from the context menu without prompting the user. For production safety, accidental deletion of environments (which contain sensitive variable configurations) and collections (which contain entire trees of saved requests, folders, and examples) must be prevented.

Postman prompts for confirmation before deleting collections or environments. In particular:
- Deleting an environment should prompt with a standard confirmation dialog.
- Deleting a collection is destructive and should require the user to explicitly type the collection name to confirm deletion before the delete action is permitted.

Constraints:
- Presentation decoupling (ADR 0032): `Ghostman.Presentation` is a portable `net8.0` class library with zero WPF dependencies. Confirmation interactions must be exposed via delegates on the ViewModels (`EnvironmentsViewModel`, `CollectionsViewModel`) and wired by the WPF view layer (`MainWindow.xaml.cs`).
- Dialog styling and UX: The collection deletion modal in `Ghostman.App` must inherit application themes via `ThemeManager.Attach(this)` and strictly enforce matching before enabling the Delete action.
- Shared collections safety: Existing shared collection guards must remain in effect before any deletion prompt.

## Decision
1. **Environment deletion confirmation (R1)**:
   - Expose `public Func<EnvironmentSet, bool>? ConfirmDelete { get; set; }` (with `ConfirmDeleteEnvironment` alias) on `EnvironmentsViewModel`.
   - In `EnvironmentsViewModel.Delete(target)`, check `if (ConfirmDelete?.Invoke(env) == false) return;` before removing the environment.
   - In `MainWindow.xaml.cs`, wire `vm.Environments.ConfirmDelete` to `MessageBox.Show` with `MessageBoxButton.YesNo`, `MessageBoxImage.Warning`, and `MessageBoxResult.No` as default.
   - The message box is parented to the active window (`Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this`) so it correctly modals over the `EnvironmentDialog`.

2. **Collection deletion confirmation (R2)**:
   - Expose `public Func<Collection, string?>? ConfirmDeleteCollection { get; set; }` (with `AskConfirmDeleteCollection` alias) on `CollectionsViewModel`.
   - In `CollectionsViewModel.Delete()`, under `case Collection c:`, verify `if (ConfirmDeleteCollection != null && ConfirmDeleteCollection(c) != c.Name) return;` before removing `c`.
   - Implement `DeleteCollectionDialog` (`src/Ghostman.App/Views/DeleteCollectionDialog.xaml`) in `Ghostman.App`:
     - Calls `ThemeManager.Attach(this)` in constructor.
     - Displays warning that all requests inside the collection will be permanently deleted.
     - Provides an input `TextBox` (`Input`) and instructional text asking the user to type the collection name.
     - The "Delete" button starts disabled (`IsEnabled="False"`).
     - As the user types, strict ordinal equality is validated: `DeleteButton.IsEnabled = string.Equals(Input.Text, expectedName, StringComparison.Ordinal)`.
     - Clicking "Cancel" or pressing `Esc` aborts deletion without modifying the collection.
   - In `MainWindow.xaml.cs`, wire `vm.Collections.ConfirmDeleteCollection` to `c => DeleteCollectionDialog.Ask(this, c.Name)`.

3. **Test-first verification (R3)**:
   - Headless unit tests in `tests/Ghostman.Presentation.Tests/CollectionsDeleteConfirmationTests.cs` and `tests/Ghostman.Presentation.Tests/EnvironmentsViewModelTests.cs` verify prompt invocation, confirmation, cancellation, and mismatch handling without WPF dependencies.
   - UI tests in `tests/Ghostman.Tests/DeleteConfirmationUiTests.cs` verify dialog initialization, dynamic button enabling/disabling on exact string match, cancellation behavior, and warning text.

## Options considered
- Standard Win32 `MessageBox` for collection deletion: Rejected because standard message boxes do not allow text entry.
- Case-insensitive collection name matching: Rejected; strict ordinal equality ensures deliberate intent and prevents accidental deletion when collections differ only in casing.
- Delete button enabled with validation on click: Rejected; keeping the button disabled until exact match provides immediate visual feedback, prevents accidental Enter submissions, and aligns with industry UX standards (Postman, GitHub).

## Trade-offs
- Users must explicitly type the collection name to delete it. This intentional friction protects against irreversible data loss.
