# ADR 0003: Save a request to a chosen collection

Status: accepted

## Context
Save wrote silently into the selected (or first) collection, so users could not choose the target or name the request, and saving with no collection just failed.

## Decision
- **Save**: a request already stored in a collection is overwritten in place, no questions. Otherwise a dialog asks for a name and a collection.
- **Save as…**: always shows the dialog and stores a new request.
- The dialog has a collection list and an optional "new collection" field; if the field is filled it wins. This also removes the "add a collection first" dead end.
- `SaveRequestViewModel` holds the dialog state and the validity rule. `MainViewModel.AskSaveTarget` is a `Func<SaveRequestViewModel, bool>` the window assigns to show the dialog and return OK/Cancel.
- `CollectionsViewModel` keeps storage mechanics only (`Overwrite`, `AddTo`, `Create`); choosing a target moved out of it.

## Options considered
- Dialog service interface (`IDialogService`) injected into view models: rejected for now, a single delegate does the same job with no new type; promote it when a second dialog needs the same treatment (the environment editor uses an event today).
- Combo box beside the Save button: rejected by the user in favour of the dialog.

## Trade-offs
- Two ways of asking the view for UI exist (event for the environment editor, delegate for save). Both are tiny; unify when a third appears.
