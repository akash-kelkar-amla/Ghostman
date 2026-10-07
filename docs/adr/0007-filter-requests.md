# ADR 0007: Filter requests by name

Status: accepted

## Context
With many collections and requests the tree is hard to scan. Users want to type part of a name and see only the matching requests.

## Decision
- A **filter box at the top of the Collections tab** (placeholder text, a clear button while filtering, Esc clears). The text is `CollectionsViewModel.Filter`; a request is shown when its name contains the trimmed text, case-insensitively. Only request names are matched, not collection names or URLs.
- **While filtering**, a collection with no matching request is hidden and the others are expanded so the matches are visible; clearing restores the previous collapse state. A "N matching request(s)" line shows the count (`MatchCount`).
- **Implementation:** the tree already binds to `Items` and each `Requests` list, and WPF binds to the *default view* of a collection. The view model sets `Filter` on those default views (`CollectionViewSource.GetDefaultView`), so the models and every command that works on them (sort, move, duplicate, save) still see all requests. The view model refreshes the views when the filter text, the collection list, a request list or a request name (rename command) changes.
- Expansion uses a `DataTrigger` on the item's `Tag` (the view model, see ADR 0006) so no code-behind is needed.

## Options considered
- A separate filtered copy of the tree (view-model nodes): rejected, it breaks selection by model identity and duplicates every list change.
- Live filtering via `ICollectionViewLiveShaping` on `Name`: dropped; renames only happen through the rename command, which already refreshes, and live shaping adds hidden dispatcher behaviour.
- Matching URLs, methods or collection names too: not asked for; can extend `Matches` later.

## Trade-offs
- The view model now touches WPF's `CollectionView`, which must be changed on the thread that created it. In the app that is the UI thread; tests that drive the view model therefore stay on one thread (their `SendOne` helper waits synchronously instead of awaiting).
- Filter text is not remembered between sessions.
