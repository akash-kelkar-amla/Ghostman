using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;

namespace Ghostman.ViewModels;

/// <summary>An item that was changed here and by a teammate or cloud; the user picks which version stays (ADR 0020, ADR 0056).</summary>
public record ConflictItem(Collection? Collection, SyncConflict Conflict)
{
    public string Title => Conflict.Remote.Title(Conflict.Local);

    public bool IsRemoteDelete => Conflict.Remote.IsTombstone();

    public string Detail => Conflict.Local == null ? $"You deleted it; {Who} changed it."
        : IsRemoteDelete ? $"{char.ToUpperInvariant(Who[0])}{Who[1..]} deleted it; you changed it."
        : $"Changed by {Who} and by you.";

    public string Kind =>
        Conflict.Remote.Collection != null || Conflict.Local is Collection ? "Collection"
        : Conflict.Remote.Environment != null || Conflict.Local is EnvironmentSet ? "Environment"
        : Conflict.Remote.Globals != null || Conflict.Remote.Id == "globals" ? "Globals"
        : Conflict.Remote.Folder != null || Conflict.Local is Folder ? "Folder"
        : "Request";

    string Who => string.IsNullOrEmpty(Conflict.Remote.UpdatedBy) ? "a teammate" : Conflict.Remote.UpdatedBy;
}

/// <summary>Manages sync conflict list, user resolution (KeepMine / TakeTheirs), and recoverable backups (ADR 0020, ADR 0056).</summary>
public partial class ConflictResolutionViewModel : ObservableObject
{
    readonly AppData? data;
    readonly IAppDataStore? store;
    readonly Action syncSoon;
    readonly Action<IReadOnlyList<RequestDef>> notifyRequestsUpdated;
    readonly Action? onResolved;

    public ConflictResolutionViewModel(
        AppData? data,
        IAppDataStore? store,
        Action syncSoon,
        Action<IReadOnlyList<RequestDef>> notifyRequestsUpdated,
        Action? onResolved = null)
    {
        this.data = data;
        this.store = store;
        this.syncSoon = syncSoon;
        this.notifyRequestsUpdated = notifyRequestsUpdated;
        this.onResolved = onResolved;
        KeepMineCommand = new(o => { if (o is ConflictItem c) Resolve(c, keepMine: true); }, o => o is ConflictItem);
        TakeTheirsCommand = new(o => { if (o is ConflictItem c) Resolve(c, keepMine: false); }, o => o is ConflictItem);
    }

    public ObservableCollection<ConflictItem> Conflicts { get; } = new();
    public ObservableCollection<RecoverableVersion> RecoverableVersions { get; } = new();

    public RelayCommand<object?> KeepMineCommand { get; }
    public RelayCommand<object?> TakeTheirsCommand { get; }

    public void SetConflicts(Collection c, IReadOnlyList<SyncConflict> found)
    {
        foreach (var old in Conflicts.Where(x => x.Collection == c).ToList()) Conflicts.Remove(old);
        foreach (var x in found) Conflicts.Add(new(c, x));
    }

    public void SetWorkspaceConflicts(IReadOnlyList<SyncConflict> found)
    {
        foreach (var old in Conflicts.Where(x => x.Collection == null || !x.Collection.IsShared).ToList())
            Conflicts.Remove(old);
        foreach (var x in found)
        {
            var col = x.Local is Collection c ? c : data?.Collections.FirstOrDefault(c => c.Id == x.Remote.Id);
            Conflicts.Add(new(col, x));
        }
    }

    public void RemoveForCollection(Collection? collection)
    {
        if (collection == null) return;
        foreach (var c in Conflicts.Where(c => c.Collection == collection).ToList()) Conflicts.Remove(c);
    }

    public void Resolve(ConflictItem? item, bool keepMine)
    {
        if (item == null) return;
        store?.Backup("conflict-resolution");

        RecoverableVersion? recoverable = null;
        if (item.Collection != null && item.Collection.IsShared)
        {
            if (keepMine) CollectionSync.KeepMine(item.Collection, item.Conflict);
            else CollectionSync.TakeTheirs(item.Collection, item.Conflict);

            recoverable = new RecoverableVersion(
                item.Title,
                keepMine ? "Kept local; remote changes preserved as backup" : "Accepted remote; local version preserved as backup",
                DateTime.UtcNow,
                Local: item.Conflict.Local,
                Remote: item.Conflict.Remote,
                LocalWon: keepMine
            );
        }
        else if (data != null)
        {
            recoverable = keepMine
                ? WorkspaceSync.KeepMine(data, item.Conflict)
                : WorkspaceSync.TakeTheirs(data, item.Conflict);
        }

        if (recoverable != null)
            RecoverableVersions.Add(recoverable);

        Conflicts.Remove(item);
        if (keepMine) syncSoon(); // re-push on top of the server's version
        else notifyRequestsUpdated(item.Conflict.Local is RequestDef r ? [r] : []);
        onResolved?.Invoke();
    }

    /// <summary>Restores a losing version saved during conflict resolution back into local state (ADR 0056).</summary>
    public void RestoreVersion(RecoverableVersion version)
    {
        if (data == null) return;
        RecoverableVersions.Remove(version); // restored once: a second click would add a second copy
        // The version that lost: the server's when the local one won, else the local one.
        var collection = version.LocalWon ? version.Remote?.Collection : (version.Local as Collection)?.Snapshot();
        var environment = version.LocalWon ? version.Remote?.Environment : (version.Local as EnvironmentSet)?.Snapshot();
        var request = version.LocalWon ? version.Remote?.Request : version.Local as RequestDef;

        if (collection != null)
        {
            var copy = new Collection();
            copy.CopyFrom(collection);
            copy.Name = $"{collection.Name} (Restored)";
            data.Collections.Add(copy);
        }
        else if (environment != null)
        {
            var copy = new EnvironmentSet();
            copy.CopyFrom(environment);
            copy.Name = $"{environment.Name} (Restored)";
            data.Envs.Add(copy);
        }
        else if (request != null && data.Collections.FirstOrDefault() is { } target)
        {
            var copy = request.Duplicate();
            copy.Name = $"{request.Name} (Restored)";
            target.Requests.Add(copy);
        }
    }
}
