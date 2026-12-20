using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Ghostman.Core.Storage;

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

    [ObservableProperty]
    EnvironmentSet? defaultEnvironment;

    const string PickerHelpText = "Active environment: its variables fill {{name}} placeholders in the requests you send";

    readonly VariableListWatcher watcher;
    readonly IFileSystem fileSystem;

    public EnvironmentsViewModel(ObservableCollection<EnvironmentSet> items, string? activeId, string? defaultId = null, IFileSystem? fileSystem = null)
    {
        Items = items;
        this.fileSystem = fileSystem ?? PhysicalFileSystem.Instance;
        defaultEnvironment = defaultId == null ? null : items.FirstOrDefault(e => e.Id == defaultId);
        selected = defaultEnvironment ?? (activeId == null ? null : items.FirstOrDefault(e => e.Id == activeId));
        if (selected != null) selected.PropertyChanged += OnSelectedPropertyChanged;
        watcher = new(() => VariablesChanged?.Invoke());
        watcher.Watch(selected?.Vars);
        AddCommand = new(Add);
        DeleteCommand = new(o => DeleteAsync(o as EnvironmentSet));
        RemoveCommand = DeleteCommand;
        RenameCommand = new(o => RenameAsync(o as EnvironmentSet));
        NewEnvironmentCommand = new(NewEnvironmentAsync);
        EditCommand = new(o => Edit(o as EnvironmentSet));
        GlobalsCommand = new(() => GlobalsRequested?.Invoke());
        ImportCommand = new(ImportAsync);
        ExportCommand = new(o => ExportAsync(o as EnvironmentSet));
        SetDefaultCommand = new(o => ToggleDefault(o as EnvironmentSet));
        Items.CollectionChanged += (_, _) =>
        {
            if (Selected != null && !Items.Contains(Selected)) Selected = null;
            if (Editing != null && !Items.Contains(Editing)) Editing = null;
            if (DefaultEnvironment != null && !Items.Contains(DefaultEnvironment)) DefaultEnvironment = null;
        };
    }

    public ObservableCollection<EnvironmentSet> Items { get; }

    public string PickerToolTip => Selected is { Name: { Length: > 0 } name }
        ? $"{name}\n{PickerHelpText}"
        : PickerHelpText;

    public bool IsEditingDefault => Editing != null && ReferenceEquals(Editing, DefaultEnvironment);

    partial void OnEditingChanged(EnvironmentSet? value) => OnPropertyChanged(nameof(IsEditingDefault));

    partial void OnDefaultEnvironmentChanged(EnvironmentSet? value) => OnPropertyChanged(nameof(IsEditingDefault));

    partial void OnSelectedChanged(EnvironmentSet? oldValue, EnvironmentSet? newValue)
    {
        if (oldValue != null) oldValue.PropertyChanged -= OnSelectedPropertyChanged;
        if (newValue != null) newValue.PropertyChanged += OnSelectedPropertyChanged;
        watcher.Watch(newValue?.Vars);
        OnPropertyChanged(nameof(PickerToolTip));
        VariablesChanged?.Invoke();
    }

    void OnSelectedPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EnvironmentSet.Name))
            OnPropertyChanged(nameof(PickerToolTip));
    }

    /// <summary>Raised when the active environment, or one of its variables, changes - what counts as a known variable has moved.</summary>
    public event Action? VariablesChanged;

    /// <summary>Opens the global variables (ADR 0024) from the Environments dialog.</summary>
    public RelayCommand GlobalsCommand { get; }
    public event Action? GlobalsRequested;

    public RelayCommand AddCommand { get; }
    public AsyncRelayCommand<object?> RemoveCommand { get; }
    public AsyncRelayCommand<object?> DeleteCommand { get; }
    public AsyncRelayCommand<object?> RenameCommand { get; }
    /// <summary>Asks for a name, adds an environment, and opens it in the editor (the sidebar's New menu).</summary>
    public AsyncRelayCommand NewEnvironmentCommand { get; }
    public RelayCommand<object?> EditCommand { get; }
    public AsyncRelayCommand ImportCommand { get; }
    public AsyncRelayCommand<object?> ExportCommand { get; }
    public RelayCommand<object?> SetDefaultCommand { get; }

    /// <summary>Set by the view to pick a Postman environment file; null when cancelled.</summary>
    public Func<Task<string?>>? AskImportPath { get; set; }

    /// <summary>Set by the view to pick an export file; takes a suggested file name, returns the path or null.</summary>
    public Func<string, Task<string?>>? AskExportPath { get; set; }

    /// <summary>Set by the view: asks for a new environment's name; null when cancelled.</summary>
    public Func<Task<string?>>? AskEnvironmentName { get; set; }

    /// <summary>Set by the view: takes the current name, returns the new one or null when cancelled.</summary>
    public Func<string, Task<string?>>? AskRename { get; set; }

    /// <summary>Set by the view: asked before deleting an environment; false keeps it.</summary>
    public Func<EnvironmentSet, Task<bool>>? ConfirmDelete { get; set; }

    /// <summary>Alias for ConfirmDelete.</summary>
    public Func<EnvironmentSet, Task<bool>>? ConfirmDeleteEnvironment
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

    async Task NewEnvironmentAsync()
    {
        var name = (AskEnvironmentName != null ? await AskEnvironmentName() : null)?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var env = new EnvironmentSet { Name = CollectionsViewModel.UniqueName(name, Items.Select(e => e.Name)) };
        Items.Add(env);
        Editing = env;
        EditRequested?.Invoke();
    }

    async Task RenameAsync(EnvironmentSet? target = null)
    {
        var env = target ?? Editing;
        if (env == null) return;
        var name = await AskAsync(env.Name);
        if (name == null) return;
        env.Name = CollectionsViewModel.UniqueName(name, Items.Where(e => e != env).Select(e => e.Name));
    }

    async Task<string?> AskAsync(string current)
    {
        var name = (AskRename != null ? await AskRename(current) : null)?.Trim();
        return string.IsNullOrEmpty(name) || name == current ? null : name;
    }

    void ToggleDefault(EnvironmentSet? target = null)
    {
        var env = target ?? Editing;
        if (env == null || !Items.Contains(env)) return;
        DefaultEnvironment = ReferenceEquals(DefaultEnvironment, env) ? null : env;
    }

    async Task DeleteAsync(EnvironmentSet? target = null)
    {
        var env = target ?? Editing;
        if (env == null) return;
        if (ConfirmDelete != null && !await ConfirmDelete(env)) return;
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

    async Task ImportAsync()
    {
        var path = AskImportPath != null ? await AskImportPath() : null;
        if (path == null) return;
        try
        {
            var env = PostmanEnvironment.Import(fileSystem.ReadAllText(path));
            AddImported(env);
            Notice = $"Imported \"{env.Name}\" ({env.Vars.Count} variables).";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PostmanFormatException)
        {
            Notice = $"Import failed: {e.Message}";
        }
    }

    async Task ExportAsync(EnvironmentSet? target = null)
    {
        var env = target ?? Editing;
        if (env == null) { Notice = "Select an environment to export."; return; }
        var safeName = CollectionsViewModel.SafeFileName(env.Name);
        var path = AskExportPath != null ? await AskExportPath(safeName + ".postman_environment.json") : null;
        if (path == null) return;
        try
        {
            fileSystem.WriteAllText(path, PostmanEnvironment.Export(env));
            Notice = $"Exported \"{env.Name}\" to {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = $"Export failed: {e.Message}";
        }
    }
}
