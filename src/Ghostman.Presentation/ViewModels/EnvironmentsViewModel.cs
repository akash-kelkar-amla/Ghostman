using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.ViewModels;

public partial class EnvironmentsViewModel : ObservableObject
{
    [ObservableProperty]
    string newName = "";

    [ObservableProperty]
    string notice = "";

    [ObservableProperty]
    EnvironmentSet? editing;

    [ObservableProperty]
    EnvironmentSet? selected;

    readonly VariableListWatcher watcher;

    public EnvironmentsViewModel(ObservableCollection<EnvironmentSet> items, string? activeId)
    {
        Items = items;
        selected = activeId == null ? null : items.FirstOrDefault(e => e.Id == activeId);
        watcher = new(() => VariablesChanged?.Invoke());
        watcher.Watch(selected?.Vars);
        AddCommand = new(Add);
        DeleteCommand = new(o => Delete(o as EnvironmentSet));
        RemoveCommand = DeleteCommand;
        RenameCommand = new(o => Rename(o as EnvironmentSet));
        NewEnvironmentCommand = new(NewEnvironment);
        EditCommand = new(o => Edit(o as EnvironmentSet));
        GlobalsCommand = new(() => GlobalsRequested?.Invoke());
        ImportCommand = new(Import);
        ExportCommand = new(o => Export(o as EnvironmentSet));
        Items.CollectionChanged += (_, _) =>
        {
            if (Selected != null && !Items.Contains(Selected)) Selected = null;
            if (Editing != null && !Items.Contains(Editing)) Editing = null;
        };
    }

    public ObservableCollection<EnvironmentSet> Items { get; }

    partial void OnSelectedChanged(EnvironmentSet? value)
    {
        watcher.Watch(value?.Vars);
        VariablesChanged?.Invoke();
    }

    /// <summary>Raised when the active environment, or one of its variables, changes - what counts as a known variable has moved.</summary>
    public event Action? VariablesChanged;

    /// <summary>Opens the global variables (ADR 0024) from the Environments dialog.</summary>
    public RelayCommand GlobalsCommand { get; }
    public event Action? GlobalsRequested;

    public RelayCommand AddCommand { get; }
    public RelayCommand<object?> RemoveCommand { get; }
    public RelayCommand<object?> DeleteCommand { get; }
    public RelayCommand<object?> RenameCommand { get; }
    /// <summary>Asks for a name, adds an environment, and opens it in the editor (the sidebar's New menu).</summary>
    public RelayCommand NewEnvironmentCommand { get; }
    public RelayCommand<object?> EditCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand<object?> ExportCommand { get; }

    /// <summary>Set by the view to pick a Postman environment file; null when cancelled.</summary>
    public Func<string?>? AskImportPath { get; set; }

    /// <summary>Set by the view to pick an export file; takes a suggested file name, returns the path or null.</summary>
    public Func<string, string?>? AskExportPath { get; set; }

    /// <summary>Set by the view: asks for a new environment's name; null when cancelled.</summary>
    public Func<string?>? AskEnvironmentName { get; set; }

    /// <summary>Set by the view: takes the current name, returns the new one or null when cancelled.</summary>
    public Func<string, string?>? AskRename { get; set; }

    /// <summary>Set by the view: asked before deleting an environment; false keeps it.</summary>
    public Func<EnvironmentSet, bool>? ConfirmDelete { get; set; }

    /// <summary>Alias for ConfirmDelete.</summary>
    public Func<EnvironmentSet, bool>? ConfirmDeleteEnvironment
    {
        get => ConfirmDelete;
        set => ConfirmDelete = value;
    }

    /// <summary>Set by the view to show the editor dialog; null when tested headlessly.</summary>
    public Action? EditRequested { get; set; }

    /// <summary>Opens the environment editor dialog, preselecting the target or active environment if one exists.</summary>
    public void Edit(EnvironmentSet? target = null)
    {
        var env = target ?? Selected;
        Editing = env != null && Items.Contains(env) ? env : null;
        EditRequested?.Invoke();
    }

    void NewEnvironment()
    {
        var name = AskEnvironmentName?.Invoke()?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var env = new EnvironmentSet { Name = CollectionsViewModel.UniqueName(name, Items.Select(e => e.Name)) };
        Items.Add(env);
        Editing = env;
        EditRequested?.Invoke();
    }

    void Rename(EnvironmentSet? target = null)
    {
        var env = target ?? Editing;
        if (env == null) return;
        var name = Ask(env.Name);
        if (name == null) return;
        env.Name = CollectionsViewModel.UniqueName(name, Items.Where(e => e != env).Select(e => e.Name));
    }

    string? Ask(string current)
    {
        var name = AskRename?.Invoke(current)?.Trim();
        return string.IsNullOrEmpty(name) || name == current ? null : name;
    }

    void Delete(EnvironmentSet? target = null)
    {
        var env = target ?? Editing;
        if (env == null) return;
        if (ConfirmDelete?.Invoke(env) == false) return;
        Items.Remove(env);
    }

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

    void Export(EnvironmentSet? target = null)
    {
        var env = target ?? Editing;
        if (env == null) { Notice = "Select an environment to export."; return; }
        var safeName = CollectionsViewModel.SafeFileName(env.Name);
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
