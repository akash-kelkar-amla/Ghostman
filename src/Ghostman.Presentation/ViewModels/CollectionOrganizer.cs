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

        var from = ownerOf(source!)!;
        var to = ownerOf(target!)!;
        var before = target as RequestDef;
        var folder = before == null ? target as Folder : to.Folders.FirstOrDefault(f => f.Id == before.FolderId);

        if (source is Folder moved)
        {
            from.MoveFolder(moved, folder);
        }
        else if (source is RequestDef request)
        {
            if (from == to)
            {
                from.MoveRequest(request, folder);
                if (before != null) to.Requests.Move(to.Requests.IndexOf(request), to.Requests.IndexOf(before));
            }
            else
            {
                from.RemoveRequest(request);
                request.ResetIdentity();
                request.FolderId = folder?.Id;
                to.Requests.Insert(before == null ? to.Requests.Count : to.Requests.IndexOf(before), request);
            }
        }

        if (folder != null) folder.IsExpanded = true;
        to.IsExpanded = true;
        onMoved(to, folder);
        return true;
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
