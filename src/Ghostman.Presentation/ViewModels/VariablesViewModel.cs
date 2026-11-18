using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;
using Ghostman.Core.Variables;

namespace Ghostman.ViewModels;

/// <summary>
/// The {{variables}} a request can use (ADR 0024): the active environment, then its collection's variables, then the globals.
/// <see cref="Collection"/> follows the selected tab, so {{ suggestions and colours match what Send would use.
/// </summary>
public partial class VariablesViewModel : ObservableObject
{
    readonly VariableListWatcher collectionWatcher;
    Collection? collection;
    EnvironmentSet? watchedEnvironment;

    public VariablesViewModel(EnvironmentsViewModel environments, ObservableCollection<Variable> globals)
    {
        Environments = environments;
        Globals = globals;
        collectionWatcher = new(Changed);
        new VariableListWatcher(Changed).Watch(globals);
        environments.VariablesChanged += Changed;
        environments.GlobalsRequested += () => EditRequested?.Invoke("Global variables", globals);
        UpdateWatchedEnvironment();
    }

    public EnvironmentsViewModel Environments { get; }
    public ObservableCollection<Variable> Globals { get; }

    public string ActiveEnvironmentTitle => Environments.Selected?.Name ?? "No environment";
    public IReadOnlyList<Variable> ActiveEnvironmentVars => (IReadOnlyList<Variable>?)Environments.Selected?.Vars ?? Array.Empty<Variable>();
    public bool HasActiveEnvironment => Environments.Selected != null && Environments.Selected.Vars.Count > 0;
    public bool IsActiveEnvironmentNone => Environments.Selected == null;
    public bool IsActiveEnvironmentEmpty => Environments.Selected != null && Environments.Selected.Vars.Count == 0;

    public string CollectionScopeTitle => Collection != null ? $"{Collection.Name} Variables" : "Collection Variables";
    public IReadOnlyList<Variable> CollectionScopeVars => (IReadOnlyList<Variable>?)Collection?.Variables ?? Array.Empty<Variable>();
    public bool HasCollectionScope => Collection != null && Collection.Variables.Count > 0;
    public bool IsCollectionScopeNone => Collection == null;
    public bool IsCollectionScopeEmpty => Collection != null && Collection.Variables.Count == 0;

    public IReadOnlyList<Variable> GlobalVars => Globals;
    public bool HasGlobals => Globals.Count > 0;

    /// <summary>The collection of the selected tab's stored request; null for an unsaved or history tab.</summary>
    public Collection? Collection
    {
        get => collection;
        set
        {
            if (collection == value) return;
            if (collection != null) collection.PropertyChanged -= OnCollectionPropertyChanged;
            collection = value;
            if (collection != null) collection.PropertyChanged += OnCollectionPropertyChanged;
            collectionWatcher.Watch(value?.Variables);
            Changed();
        }
    }

    void OnCollectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Collection.Name))
            Changed();
    }

    void UpdateWatchedEnvironment()
    {
        if (watchedEnvironment != null) watchedEnvironment.PropertyChanged -= OnEnvironmentPropertyChanged;
        watchedEnvironment = Environments.Selected;
        if (watchedEnvironment != null) watchedEnvironment.PropertyChanged += OnEnvironmentPropertyChanged;
    }

    void OnEnvironmentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EnvironmentSet.Name))
            Changed();
    }

    /// <summary>Every variable a request stored in <paramref name="owner"/> can use, in lookup order.</summary>
    public EnvironmentSet? ScopeFor(Collection? owner) => VariableScope.Merge(Environments.Selected, owner?.Variables, Globals);

    /// <summary>The same lists kept apart, so a script's write lands in the scope it names (ADR 0035).</summary>
    public ScriptScopes ScriptScopesFor(Collection? owner) => new(Environments.Selected, owner?.Variables, Globals);

    /// <summary>
    /// Names a script can pass to <c>get</c>/<c>set</c> of a scope, for completion in the script editors:
    /// <c>gm.environment</c>, <c>gm.collectionVariables</c>, <c>gm.globals</c>, or <c>gm.variables</c> for every scope.
    /// </summary>
    public IEnumerable<string> ScriptNames(string scope)
    {
        IEnumerable<Variable>? list = scope switch
        {
            "gm.environment" => Environments.Selected?.Vars,
            "gm.collectionVariables" => collection?.Variables,
            "gm.globals" => Globals,
            "gm.variables" => ScopeFor(collection)?.Vars,
            _ => null,
        };
        return (list ?? []).Where(v => v.Key != "").Select(v => v.Key);
    }

    public bool IsKnown(string name) => VariableScope.IsKnown(ScopeFor(collection), name);

    public IReadOnlyList<string> Names(string prefix) => VariableScope.Names(ScopeFor(collection), prefix);

    /// <summary>
    /// The value Send would use for {{name}} and the scope it comes from (e.g. <c>Environment "Dev"</c>), following
    /// the lookup order; a secret's value is masked. Null when the name is not defined.
    /// </summary>
    public (string Value, string Scope)? Lookup(string name)
    {
        static Variable? In(IEnumerable<Variable>? list, string name) => list?.FirstOrDefault(v => v.Enabled && v.Key == name);
        var (found, scope) = In(Environments.Selected?.Vars, name) is { } e ? (e, $"Environment \"{Environments.Selected!.Name}\"")
            : In(collection?.Variables, name) is { } c ? (c, $"Collection \"{collection!.Name}\"")
            : In(Globals, name) is { } g ? (g, "Globals")
            : (null, "");
        if (found == null) return null;
        return (found.Secret ? "••••••••" : found.Value == "" ? "(empty)" : found.Value, scope);
    }

    /// <summary>Why a {{name}} is red: the places it was looked for.</summary>
    public string MissingMessage(string name)
    {
        var places = new List<string>();
        if (Environments.Selected is { } env) places.Add($"\"{env.Name}\"");
        if (collection != null) places.Add($"the variables of \"{collection.Name}\"");
        places.Add("the globals");
        return $"\"{name}\" is not defined in {string.Join(", ", places.SkipLast(1))}{(places.Count > 1 ? " or " : "")}{places[^1]}";
    }

    /// <summary>Raised when any variable the selected tab can see changes, is added or removed, or the scope moves.</summary>
    public event Action? VariablesChanged;

    /// <summary>Set by the view to open the variables dialog for a list (title, list); null when tested headlessly.</summary>
    public Action<string, ObservableCollection<Variable>>? EditRequested { get; set; }

    void Changed()
    {
        UpdateWatchedEnvironment();
        VariablesChanged?.Invoke();
        OnPropertyChanged(nameof(ActiveEnvironmentTitle));
        OnPropertyChanged(nameof(ActiveEnvironmentVars));
        OnPropertyChanged(nameof(HasActiveEnvironment));
        OnPropertyChanged(nameof(IsActiveEnvironmentNone));
        OnPropertyChanged(nameof(IsActiveEnvironmentEmpty));
        OnPropertyChanged(nameof(Collection));
        OnPropertyChanged(nameof(CollectionScopeTitle));
        OnPropertyChanged(nameof(CollectionScopeVars));
        OnPropertyChanged(nameof(HasCollectionScope));
        OnPropertyChanged(nameof(IsCollectionScopeNone));
        OnPropertyChanged(nameof(IsCollectionScopeEmpty));
        OnPropertyChanged(nameof(GlobalVars));
        OnPropertyChanged(nameof(HasGlobals));
    }
}

/// <summary>Calls back when a key/value list (variables, path params) gains or loses a row, or a row is edited. Watches one list at a time.</summary>
public sealed class VariableListWatcher(Action changed)
{
    IEnumerable<KeyValue>? list;

    /// <summary>Takes an observable list (e.g. <c>ObservableCollection&lt;Variable&gt;</c>); null stops watching.</summary>
    public void Watch(IEnumerable<KeyValue>? next)
    {
        if (list != null)
        {
            ((INotifyCollectionChanged)list).CollectionChanged -= OnList;
            foreach (var v in list) v.PropertyChanged -= OnItem;
        }
        list = next;
        if (list != null)
        {
            ((INotifyCollectionChanged)list).CollectionChanged += OnList;
            foreach (var v in list) v.PropertyChanged += OnItem;
        }
    }

    void OnList(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (KeyValue v in e.OldItems ?? Array.Empty<KeyValue>()) v.PropertyChanged -= OnItem;
        foreach (KeyValue v in e.NewItems ?? Array.Empty<KeyValue>()) v.PropertyChanged += OnItem;
        changed();
    }

    void OnItem(object? sender, PropertyChangedEventArgs e) => changed();
}
