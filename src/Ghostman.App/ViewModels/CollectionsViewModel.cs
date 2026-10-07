using System.Collections.ObjectModel;
using System.IO;
using Ghostman.Mvvm;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.ViewModels;

public class CollectionsViewModel : ObservableObject
{
    Collection? current;         // collection that Save writes into
    string newName = "", notice = "";

    public CollectionsViewModel(ObservableCollection<Collection> items)
    {
        Items = items;
        AddCommand = new(Add);
        DeleteCommand = new(Delete);
        ImportCommand = new(Import);
        ExportCommand = new(Export);
    }

    public ObservableCollection<Collection> Items { get; }
    public string NewName { get => newName; set => Set(ref newName, value); }
    public RelayCommand AddCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ExportCommand { get; }

    /// <summary>Set by the view: lets the user pick a Postman file to import; null when cancelled.</summary>
    public Func<string?>? AskImportPath { get; set; }

    /// <summary>Set by the view: takes a suggested file name, returns where to export; null when cancelled.</summary>
    public Func<string, string?>? AskExportPath { get; set; }

    /// <summary>One-line result of the last import or export, including anything that could not be carried over.</summary>
    public string Notice { get => notice; private set => Set(ref notice, value); }
    public event Action<RequestDef>? RequestOpened;

    /// <summary>The tree's selected node: a collection or a request.</summary>
    public object? Selected { get; set; }

    public void OnSelectionChanged(object? node)
    {
        Selected = node;
        switch (node)
        {
            case Collection c: current = c; break;
            case RequestDef r:
                current = Items.First(c => c.Requests.Contains(r));
                RequestOpened?.Invoke(r);
                break;
        }
    }

    /// <summary>The collection last selected in the tree (or the parent of the selected request), if it still exists.</summary>
    public Collection? Current => current != null && Items.Contains(current) ? current : null;

    public bool IsStored(RequestDef? request) => request != null && Items.Any(c => c.Requests.Contains(request));

    /// <summary>Replaces <paramref name="origin"/> in its collection. Returns the stored copy, or null if origin is not stored anywhere.</summary>
    public RequestDef? Overwrite(RequestDef copy, RequestDef? origin)
    {
        var home = origin == null ? null : Items.FirstOrDefault(c => c.Requests.Contains(origin));
        if (home == null) return null;
        copy.SavedResponses = origin!.SavedResponses; // edits never touch the stored responses
        home.Requests[home.Requests.IndexOf(origin)] = copy;
        return copy;
    }

    public RequestDef AddTo(Collection target, RequestDef copy)
    {
        target.Requests.Add(copy);
        current = target;
        return copy;
    }

    public Collection Create(string name)
    {
        var collection = new Collection { Name = name.Trim() };
        Items.Add(collection);
        return collection;
    }

    void Import()
    {
        var path = AskImportPath?.Invoke();
        if (path == null) return;
        try
        {
            var result = PostmanImporter.Import(File.ReadAllText(path));
            result.Collection.Name = UniqueName(result.Collection.Name);
            Items.Add(result.Collection);
            current = result.Collection;
            var warnings = result.Warnings.Count == 0 ? "" : " Skipped: " + string.Join("; ", result.Warnings) + ".";
            Notice = $"Imported \"{result.Collection.Name}\" ({result.RequestCount} requests).{warnings}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PostmanFormatException)
        {
            Notice = $"Import failed: {e.Message}";
        }
    }

    void Export()
    {
        if (Current is not { } collection) { Notice = "Select a collection to export."; return; }
        var path = AskExportPath?.Invoke(FileNameFor(collection.Name));
        if (path == null) return;
        try
        {
            File.WriteAllText(path, PostmanExporter.Export(collection));
            Notice = $"Exported \"{collection.Name}\" to {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = $"Export failed: {e.Message}";
        }
    }

    // "Name", then "Name (2)", "Name (3)"... so an import never silently merges with or hides an existing collection.
    string UniqueName(string name)
    {
        var candidate = name;
        for (var n = 2; Items.Any(c => c.Name == candidate); n++) candidate = $"{name} ({n})";
        return candidate;
    }

    static string FileNameFor(string collectionName)
    {
        var safe = string.Concat(collectionName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
        return (safe == "" ? "collection" : safe) + ".postman_collection.json";
    }

    void Add()
    {
        if (NewName.Trim() == "") return;
        Create(NewName);
        NewName = "";
    }

    void Delete()
    {
        switch (Selected)
        {
            case Collection c: Items.Remove(c); break;
            case RequestDef r: Items.First(c => c.Requests.Contains(r)).Requests.Remove(r); break;
        }
        current = null;
    }
}
