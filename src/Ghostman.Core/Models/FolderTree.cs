using System.Collections.ObjectModel;

namespace Ghostman.Core.Models;

/// <summary>
/// The folder structure of a collection, worked out from its flat lists. Tolerates what teammates can produce at the
/// same time: a folder or request whose parent was deleted is shown at the root, and a folder that is part of a parent
/// cycle is shown at the root too.
/// </summary>
public static class FolderTree
{
    /// <summary>Key of the collection root in a <see cref="Layout"/>.</summary>
    public const string Root = "";

    /// <summary>Subfolders and requests by (effective) parent id; <see cref="Root"/> for the collection itself. List order is kept.</summary>
    public record Layout(IReadOnlyDictionary<string, List<Folder>> Folders, IReadOnlyDictionary<string, List<RequestDef>> Requests)
    {
        public IReadOnlyList<Folder> FoldersIn(string parent) => Folders.TryGetValue(parent, out var l) ? l : [];
        public IReadOnlyList<RequestDef> RequestsIn(string parent) => Requests.TryGetValue(parent, out var l) ? l : [];
    }

    public static Layout LayoutOf(Collection c)
    {
        var byId = new Dictionary<string, Folder>();
        foreach (var f in c.Folders) byId.TryAdd(f.Id, f);

        var folders = new Dictionary<string, List<Folder>>();
        foreach (var f in c.Folders)
            Add(folders, EffectiveParent(f, byId), f);

        var requests = new Dictionary<string, List<RequestDef>>();
        foreach (var r in c.Requests)
            Add(requests, r.FolderId is { } id && byId.ContainsKey(id) ? id : Root, r);

        return new(folders, requests);
    }

    static void Add<T>(Dictionary<string, List<T>> map, string key, T item)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new();
        list.Add(item);
    }

    static string EffectiveParent(Folder f, Dictionary<string, Folder> byId)
    {
        if (f.ParentId is not { } p || p == f.Id || !byId.ContainsKey(p)) return Root;
        // In a cycle when walking up leads back to this folder; a folder merely hanging off a cycle keeps its parent.
        var seen = new HashSet<string> { f.Id };
        for (var cur = byId[p]; ; cur = byId[cur.ParentId!])
        {
            if (cur == f) return Root;
            if (!seen.Add(cur.Id)) return p;
            if (cur.ParentId is not { } up || !byId.ContainsKey(up)) return p;
        }
    }

    /// <summary>The folder and every folder below it.</summary>
    public static List<Folder> SelfAndDescendants(Collection c, Folder folder)
    {
        var layout = LayoutOf(c);
        var result = new List<Folder>();
        void Walk(Folder f) { result.Add(f); foreach (var child in layout.FoldersIn(f.Id)) Walk(child); }
        Walk(folder);
        return result;
    }

    /// <summary>Path of a folder, e.g. "Auth / Tokens", as shown in pickers.</summary>
    public static string PathOf(Collection c, Folder folder) => string.Join(" / ", ChainOf(c, folder.Id).Select(f => f.Name));

    /// <summary>
    /// The folder with <paramref name="folderId"/> and its parents, outermost first, as the tree shows them (a folder
    /// whose parent is gone sits at the root). Empty for null or an unknown id, i.e. directly in the collection.
    /// </summary>
    public static List<Folder> ChainOf(Collection c, string? folderId)
    {
        if (string.IsNullOrEmpty(folderId)) return [];
        var byId = c.Folders.ToDictionary(f => f.Id);
        if (!byId.TryGetValue(folderId, out var cur)) return [];

        var layout = LayoutOf(c);
        var parentOf = new Dictionary<string, Folder>();
        foreach (var (parent, list) in layout.Folders)
            if (parent != Root && byId.TryGetValue(parent, out var p))
                foreach (var f in list) parentOf[f.Id] = p;

        var chain = new List<Folder>();
        for (; cur != null; cur = parentOf.GetValueOrDefault(cur.Id))
            chain.Add(cur);
        chain.Reverse();
        return chain;
    }

    /// <summary>Computes the path of every folder in <paramref name="c"/> in a single layout pass.</summary>
    public static Dictionary<string, string> FolderPathsOf(Collection c)
    {
        var layout = LayoutOf(c);
        var paths = new Dictionary<string, string>();
        void Walk(string parentId, string prefix)
        {
            foreach (var f in layout.FoldersIn(parentId))
            {
                var path = string.IsNullOrEmpty(prefix) ? f.Name : $"{prefix} / {f.Name}";
                paths[f.Id] = path;
                Walk(f.Id, path);
            }
        }
        Walk(Root, "");
        return paths;
    }

    /// <summary>
    /// Fills <see cref="Collection.Children"/> and every <see cref="Folder.Children"/> from the flat lists. With a
    /// <paramref name="filter"/> only matching requests are shown, and only folders that contain one. Lists are updated
    /// with the fewest changes so a tree view keeps its selection and expansion.
    /// </summary>
    public static void Rebuild(Collection c, Func<RequestDef, bool>? filter = null)
    {
        var layout = LayoutOf(c);
        var shows = new Dictionary<string, bool>();
        bool Shows(Folder f) => filter == null || (shows.TryGetValue(f.Id, out var s) ? s : shows[f.Id] =
            layout.RequestsIn(f.Id).Any(filter) || layout.FoldersIn(f.Id).Any(Shows));

        List<object> Desired(string parent) =>
            layout.FoldersIn(parent).Where(Shows).Cast<object>()
                .Concat(layout.RequestsIn(parent).Where(r => filter == null || filter(r))).ToList();

        SyncList(c.Children, Desired(Root));
        foreach (var f in c.Folders) SyncList(f.Children, Desired(f.Id));
    }

    /// <summary>Makes <paramref name="target"/> equal <paramref name="desired"/> with the fewest moves, inserts and removals, so a bound list keeps its selection and expansion.</summary>
    public static void SyncList<T>(ObservableCollection<T> target, IReadOnlyList<T> desired) where T : class
    {
        // What is going away goes first, so what stays is not moved around it.
        var keep = new HashSet<T>(desired, ReferenceEqualityComparer.Instance);
        for (var i = target.Count - 1; i >= 0; i--) if (!keep.Contains(target[i])) target.RemoveAt(i);

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;
            var at = -1;
            for (var j = i + 1; j < target.Count && at < 0; j++) if (ReferenceEquals(target[j], desired[i])) at = j;
            if (at >= 0) target.Move(at, i); else target.Insert(i, desired[i]);
        }
        while (target.Count > desired.Count) target.RemoveAt(target.Count - 1);
    }
}
