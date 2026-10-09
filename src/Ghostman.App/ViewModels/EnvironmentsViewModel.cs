using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using Ghostman.Core.Postman;
using Ghostman.Mvvm;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

public class EnvironmentsViewModel : ObservableObject
{
    string newName = "", notice = "";
    EnvironmentSet? selected, editing;

    public EnvironmentsViewModel(ObservableCollection<EnvironmentSet> items, string activeName)
    {
        Items = items;
        selected = items.FirstOrDefault(e => e.Name == activeName);
        Watch(selected);
        AddCommand = new(Add);
        RemoveCommand = new(() => { if (Editing != null) Items.Remove(Editing); });
        EditCommand = new(() => EditRequested?.Invoke());
        ImportCommand = new(Import);
        ExportCommand = new(Export);
        Items.CollectionChanged += (_, _) =>
        {
            if (Selected != null && !Items.Contains(Selected)) Selected = null;
            if (Editing != null && !Items.Contains(Editing)) Editing = null;
        };
    }

    public ObservableCollection<EnvironmentSet> Items { get; }
    /// <summary>The active environment used when sending.</summary>
    public EnvironmentSet? Selected
    {
        get => selected;
        set
        {
            var old = selected;
            if (!Set(ref selected, value)) return;
            Unwatch(old);
            Watch(value);
            VariablesChanged?.Invoke();
        }
    }

    /// <summary>True when the active environment has an enabled variable called <paramref name="name"/>.</summary>
    public bool IsKnown(string name) => Selected?.Vars.Any(v => v.Enabled && v.Key == name) == true;

    /// <summary>Names of the active environment's enabled variables that start with <paramref name="prefix"/> (any case), sorted.</summary>
    public IReadOnlyList<string> Names(string prefix) =>
        [.. (Selected?.Vars ?? []).Where(v => v.Enabled && v.Key != "" && v.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(v => v.Key).Distinct().Order()];

    /// <summary>Raised when the active environment, or one of its variables, changes - what counts as a known variable has moved.</summary>
    public event Action? VariablesChanged;

    void Watch(EnvironmentSet? env)
    {
        if (env == null) return;
        env.Vars.CollectionChanged += OnVars;
        foreach (var v in env.Vars) v.PropertyChanged += OnVar;
    }

    void Unwatch(EnvironmentSet? env)
    {
        if (env == null) return;
        env.Vars.CollectionChanged -= OnVars;
        foreach (var v in env.Vars) v.PropertyChanged -= OnVar;
    }

    void OnVars(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (KeyValue v in e.OldItems ?? Array.Empty<KeyValue>()) v.PropertyChanged -= OnVar;
        foreach (KeyValue v in e.NewItems ?? Array.Empty<KeyValue>()) v.PropertyChanged += OnVar;
        VariablesChanged?.Invoke();
    }

    void OnVar(object? sender, PropertyChangedEventArgs e) => VariablesChanged?.Invoke();
    /// <summary>The environment being edited in the dialog; independent of the active one.</summary>
    public EnvironmentSet? Editing { get => editing; set => Set(ref editing, value); }
    public string NewName { get => newName; set => Set(ref newName, value); }
    public RelayCommand AddCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ExportCommand { get; }
    public string Notice { get => notice; private set => Set(ref notice, value); }

    /// <summary>Set by the view to pick a Postman environment file; null when cancelled.</summary>
    public Func<string?>? AskImportPath { get; set; }

    /// <summary>Set by the view to pick an export file; takes a suggested file name, returns the path or null.</summary>
    public Func<string, string?>? AskExportPath { get; set; }

    /// <summary>The view subscribes and shows the editor dialog.</summary>
    public event Action? EditRequested;

    void Add()
    {
        if (NewName.Trim() == "") return;
        var env = new EnvironmentSet { Name = NewName.Trim() };
        Items.Add(env);
        Editing = env;
        NewName = "";
    }

    /// <summary>Adds an environment under a name not already taken, and opens it in the editor.</summary>
    public void AddImported(EnvironmentSet env)
    {
        env.Name = CollectionsViewModel.UniqueName(env.Name, Items.Select(e => e.Name));
        Items.Add(env);
        Editing = env;
    }

    void Import()
    {
        var path = AskImportPath?.Invoke();
        if (path == null) return;
        try
        {
            var env = PostmanEnvironment.Import(File.ReadAllText(path));
            AddImported(env);
            Notice = $"Imported \"{env.Name}\" ({env.Vars.Count} variables).";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PostmanFormatException)
        {
            Notice = $"Import failed: {e.Message}";
        }
    }

    void Export()
    {
        if (Editing is not { } env) { Notice = "Select an environment to export."; return; }
        var safeName = string.Concat(env.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var path = AskExportPath?.Invoke(safeName + ".postman_environment.json");
        if (path == null) return;
        try
        {
            File.WriteAllText(path, PostmanEnvironment.Export(env));
            Notice = $"Exported \"{env.Name}\" to {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = $"Export failed: {e.Message}";
        }
    }
}
