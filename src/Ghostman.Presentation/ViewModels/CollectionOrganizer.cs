using System.Collections.ObjectModel;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>
/// Organizes requests and folders within collections: move-target calculation, drag-and-drop, and sorting.
/// </summary>
internal sealed class CollectionOrganizer
{
    readonly ObservableCollection<Collection> items;
    readonly Func<object, Collection?> ownerOf;
    readonly Action<Collection, Folder?> onMoved;

    public CollectionOrganizer(
        ObservableCollection<Collection> items,
        Func<object, Collection?> ownerOf,
        Action<Collection, Folder?> onMoved)
    {
        this.items = items;
        this.ownerOf = ownerOf;
        this.onMoved = onMoved;
    }

    public IReadOnlyList<MoveTarget> MoveTargets(object? selected) => selected switch
    {
        RequestDef r when ownerOf(r) is { } home =>
            items.SelectMany(Targets).Where(t => !(t.Collection == home && t.Folder?.Id == r.FolderId)).ToList(),
        Folder f when ownerOf(f) is { } home =>
            Targets(home).Where(t => home.CanMoveFolder(f, t.Folder) && t.Folder?.Id != f.ParentId).ToList(),
        _ => [],
    };

    // One layout pass per collection instead of one per folder.
    static IEnumerable<MoveTarget> Targets(Collection c)
    {
        var paths = FolderTree.FolderPathsOf(c);
        return new[] { new MoveTarget(c, null, c.Name) }
            .Concat(c.Folders.Select(f => new MoveTarget(c, f, $"{c.Name} / {paths.GetValueOrDefault(f.Id) ?? FolderTree.PathOf(c, f)}")));
    }

    /// <summary>Checks whether <paramref name="source"/> can be dropped onto <paramref name="target"/>.</summary>
    public bool CanDrop(object? source, object? target)
    {
        if (source == null || target == null) return false;
        if (ReferenceEquals(source, target)) return false;

        switch (source)
        {
            case RequestDef r when ownerOf(r) != null:
                return target switch
                {
                    Collection c => items.Contains(c),
                    Folder f => ownerOf(f) is { } targetC && items.Contains(targetC),
                    RequestDef targetR => !ReferenceEquals(r, targetR) && ownerOf(targetR) is { } targetC && items.Contains(targetC),
                    _ => false,
                };

            case Folder f when ownerOf(f) is { } from:
                return target switch
                {
                    Collection c => c == from,
                    Folder targetF => ownerOf(targetF) == from && from.CanMoveFolder(f, targetF),
                    _ => false,
                };

            default:
                return false;
        }
    }

    /// <summary>
    /// Attempts to drop <paramref name="source"/> onto <paramref name="target"/> according to the drag-and-drop validation rules.
    /// Returns true if moved; false if disallowed or invalid.
    /// </summary>
    public bool TryDrop(object? source, object? target)
    {
        if (!CanDrop(source, target)) return false;

        switch (source)
        {
            case RequestDef r when ownerOf(r) is { } from:
                Collection? targetCollection = null;
                Folder? targetFolder = null;
                RequestDef? targetRequest = null;

                switch (target)
                {
                    case Collection c:
                        targetCollection = c;
                        targetFolder = null;
                        break;
                    case Folder f:
                        targetCollection = ownerOf(f);
                        targetFolder = f;
                        break;
                    case RequestDef tr:
                        targetCollection = ownerOf(tr);
                        targetFolder = tr.FolderId is { } fid ? targetCollection?.Folders.FirstOrDefault(x => x.Id == fid) : null;
                        targetRequest = tr;
                        break;
                    default:
                        return false;
                }

                if (targetCollection == null || !items.Contains(targetCollection)) return false;

                if (from == targetCollection)
                {
                    if (!from.MoveRequest(r, targetFolder)) return false;

                    if (targetRequest != null)
                    {
                        var oldIndex = targetCollection.Requests.IndexOf(r);
                        var newIndex = targetCollection.Requests.IndexOf(targetRequest);
                        if (oldIndex >= 0 && newIndex >= 0 && oldIndex != newIndex)
                            targetCollection.Requests.Move(oldIndex, newIndex);
                    }
                }
                else
                {
                    from.RemoveRequest(r);
                    r.ResetIdentity();
                    r.FolderId = targetFolder?.Id;
                    if (targetRequest != null)
                    {
                        var targetIndex = targetCollection.Requests.IndexOf(targetRequest);
                        if (targetIndex >= 0)
                            targetCollection.Requests.Insert(targetIndex, r);
                        else
                            targetCollection.Requests.Add(r);
                    }
                    else
                    {
                        targetCollection.Requests.Add(r);
                    }
                }

                if (targetFolder != null) targetFolder.IsExpanded = true;
                targetCollection.IsExpanded = true;
                onMoved(targetCollection, targetFolder);
                return true;

            case Folder f when ownerOf(f) is { } from:
                switch (target)
                {
                    case Collection c when c == from:
                        if (!from.MoveFolder(f, null)) return false;
                        break;
                    case Folder targetF when ownerOf(targetF) == from:
                        if (!from.MoveFolder(f, targetF)) return false;
                        targetF.IsExpanded = true;
                        break;
                    default:
                        return false;
                }

                from.IsExpanded = true;
                onMoved(from, target as Folder);
                return true;

            default:
                return false;
        }
    }

    // Reorders the collection's requests in place (so the tree and open tabs keep their items).
    public static void SortRequests(Collection collection, RequestSort mode)
    {
        var names = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<RequestDef> sorted = mode switch
        {
            RequestSort.NameAscending => collection.Requests.OrderBy(r => r.Name, names),
            RequestSort.NameDescending => collection.Requests.OrderByDescending(r => r.Name, names),
            _ => collection.Requests.OrderBy(r => MethodRank(r.Method)).ThenBy(r => r.Name, names),
        };

        Reorder(collection.Requests, sorted.ToList());
        if (mode != RequestSort.Method)   // folders sort by name only
            Reorder(collection.Folders, (mode == RequestSort.NameAscending
                ? collection.Folders.OrderBy(f => f.Name, names) : collection.Folders.OrderByDescending(f => f.Name, names)).ToList());
    }

    static void Reorder<T>(ObservableCollection<T> list, List<T> target)
    {
        for (var i = 0; i < target.Count; i++)
        {
            var at = list.IndexOf(target[i]);
            if (at != i) list.Move(at, i);
        }
    }

    // Unknown methods go after the standard ones.
    static int MethodRank(string method)
    {
        var rank = Array.IndexOf(RequestEditorViewModel.Methods, method.ToUpperInvariant());
        return rank < 0 ? RequestEditorViewModel.Methods.Length : rank;
    }
}
