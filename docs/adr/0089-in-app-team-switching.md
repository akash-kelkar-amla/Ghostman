# ADR 0089: In-App Team Switching

Status: accepted (2026-12-18)

## Context

Ghostman supports Teams (ADR 0071), team-based collection sharing (ADR 0072), and in-app team management (`TeamsView` / `TeamsViewModel`, ADR 0073). A signed-in user can belong to multiple teams while also maintaining personal local collections and direct individual shares.

Currently, all collections (personal, direct shares, and every team's shared collections) are displayed together in a single flat `Collections` tree in the sidebar, and there is no provision to switch the active team context while working in the app—unlike account switching (ADR 0034, which switches profile folders and restarts the app).

Users working across multiple teams need a fast, live **in-app team switcher** to focus their workspace on a specific team, their personal collections, or all workspaces without restarting the app.

## Decision

1. **Live In-App Team Context (No Restart)**:
   - Switching teams happens live in-memory within the current signed-in session; no process restart occurs.
   - `ActiveTeamId` (`string?`) on `TeamsViewModel` (and persisted in `UiState`) supports three modes:
     - `null` (default): **All workspaces** — displays all collections (personal, direct individual shares, and all team-shared collections), preserving existing default behavior.
     - `"personal"` (`TeamsViewModel.PersonalScopeId`): **Personal** — displays only collections not shared via any team (local collections and direct individual shares).
     - `<teamId>`: **Specific team** — displays collections shared with that team.

2. **Team Identity Matching (`SharedCollectionInfo`)**:
   - Extend `SharedCollectionInfo` in `Ghostman.Core/Sharing/ISharingClient.cs` with an optional trailing parameter `IReadOnlyList<string>? SharedViaTeamIds = null` (default `null` for backward compatibility).
   - `PgSharedStore.List` and `SharedStore.List` populate `SharedViaTeamIds` alongside `SharedViaTeams` (team names).
   - `SharingMembershipViewModel` tracks `SharedViaTeamIds` per `SharedId` and exposes `SharesWithTeam(Collection, string teamId, string? teamName)` (matching by `SharedViaTeamIds` first, falling back to `SharedViaTeams` by name if talking to an older server).

3. **Tree Scoping & Tab Lifecycle (amended 2026-12-20, `6789712`)**:
   - `CollectionTreeFilter` accepts an optional scope predicate (`Func<Collection, bool>?`) combined with the existing text `Filter`, so `Collections.VisibleItems` reflects both the active team context and the search filter.
   - `AppData.Collections` continues to hold all collections so background sync (`SharingViewModel.SyncAsync`) and `Save` targets remain intact.
   - Switching workspaces closes open request tabs that belong to collections outside the selected workspace; if any of those tabs have unsaved changes, the user is prompted first (cancelling keeps the previous workspace active).
   - **Creating a collection in a team context**: When `ActiveTeamId` is a specific team and the user creates a new collection via `Collections.NewCollectionCommand`, if `Sharing` is configured and signed in, the app automatically shares the new collection with the active team (falling back to switching to `"All workspaces"` with a notice if sharing fails or is offline) so the newly created collection does not disappear from the filtered tree. *(Amended 2026-12-31: this holds for every way the user adds a collection: New, Import, Duplicate, Save as into a new collection, and one generated from a GraphQL schema. All raise `CollectionsViewModel.CollectionCreated`. A plain team member can do this too: they own the new collection, and an owner may share it with a team they are in.)*

4. **Persistence & Graceful Fallback (`UiState`)**:
   - Add `public string? ActiveTeamId { get; set; }` to `Ghostman.Core.Models.UiState` and serialize/restore it in `UiStateSerializer` (per-account `data.json`, ADR 0034).
   - When `TeamsViewModel.RefreshStatusAndTeamsAsync()` runs or the user signs out / `TeamsEnabled` is `false`, if `ActiveTeamId` refers to a team the user no longer belongs to, `ActiveTeamId` resets to `null` ("All workspaces").

5. **UI Placement (`Ghostman.Desktop`)**:
   - **Top-bar Team Switcher (`MainWindow.axaml` / `MainWindow.Sharing.cs`)**: A compact `TeamSwitcherButton` in the top-right toolbar next to `AccountButton` (visible when `Sharing.IsConfigured`, `Sharing.Teams.TeamsEnabled`, and `Sharing.Teams.IsSignedIn`), showing the active context label (`All`, `Personal`, or the active team name) with a `MenuFlyout` containing:
     - `All workspaces`
     - `Personal`
     - Separator + one item per team in `Sharing.Teams.Teams` (showing a checkmark on the active item)
     - Separator + `Manage teams` (opens the Teams tab)
   - **Account Menu (`MainWindow.Sharing.cs`)**: Keep team switching and `Manage teams` in `TeamSwitcherButton` rather than duplicating `Switch team` or `Teams` inside `AccountButton`'s `MenuFlyout`.
   - **Accessibility & Themes**: Set `AutomationProperties.Name` and `ToolTip.Tip`, and use existing dynamic theme resources across all 7 themes.

## Invariants

1. **Zero data loss**: Switching teams never deletes or unloads collections from `AppData.Collections`, and prompts before closing any out-of-scope tab with unsaved changes.
2. **Backward compatibility**: `SharedViaTeamIds` is optional (`null` default); older servers or test fakes without it continue to work via `SharedViaTeams` name fallback.
3. **Graceful recovery**: Leaving a team, being removed from a team, or disabling Teams never strands the user on an empty/invalid team scope; `ActiveTeamId` falls back to `null` ("All workspaces").
4. **Local-only unaffected**: Unsigned-in local profiles and configurations without `sharing.json` never show the team switcher and make no network calls.
