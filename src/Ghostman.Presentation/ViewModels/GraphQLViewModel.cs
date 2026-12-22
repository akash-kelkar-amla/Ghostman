using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;
using Ghostman.Core.Variables;

namespace Ghostman.ViewModels;

/// <summary>What a GraphQL tab needs from the app.</summary>
/// <param name="LoadSchemaAsync">Loads the request's schema; throws <see cref="FormatException"/> with a message for the user.</param>
/// <param name="SchemaKey">Names the request's schema in <paramref name="Schemas"/>, with its variables filled in.</param>
/// <param name="Schemas">The schemas loaded in this session, shared by every tab.</param>
/// <param name="CreateCollection">Adds a collection with one request per root field of the schema; returns its name.</param>
public sealed record GraphQLHost(
    Func<RequestDef, CancellationToken, Task<GraphQLSchema>> LoadSchemaAsync,
    Func<RequestDef, string> SchemaKey,
    IDictionary<string, GraphQLSchema> Schemas,
    Func<Task<string?>> AskSchemaPathAsync,
    Func<GraphQLSchema, RequestDef, string>? CreateCollection = null);

/// <summary>A line of the problem list; <see cref="Start"/> is where in the query it is, null for one in the variables.</summary>
public sealed record GraphQLProblemLine(string Text, int? Start)
{
    public override string ToString() => Text;
}

/// <summary>
/// The GraphQL side of a request tab (ADR 0094): operations, problems, completion and the schema explorer. The texts
/// themselves belong to the tab's <see cref="RequestEditorViewModel"/>, like every other part of the request.
/// </summary>
public sealed partial class GraphQLViewModel : ObservableObject
{
    readonly GraphQLHost host;
    CancellationTokenSource? loading;
    List<GraphQLExplorerNode> roots = [];
    IReadOnlyList<string> operationNames = [];

    public GraphQLViewModel(RequestEditorViewModel editor, GraphQLHost host)
    {
        Editor = editor;
        this.host = host;
        LoadSchemaCommand = new(LoadSchemaAsync);
        CancelLoadCommand = new(() => loading?.Cancel());
        UseFileCommand = new(UseFileAsync);
        UseIntrospectionCommand = new(() => SchemaSource = "", () => SchemaSource != "");
        FillVariablesCommand = new(FillVariables);
        CreateCollectionCommand = new(() => { if (Schema is { } s) SchemaStatus = $"Created the collection \"{host.CreateCollection!(s, Editor.Request)}\"."; }, () => Schema != null && host.CreateCollection != null);
        Suggest = (text, caret, invoked) => GraphQLCompletion.Suggest(text, caret, Schema, invoked);
        Describe = (text, index) => GraphQLCompletion.Describe(text, index, Schema);
        editor.PropertyChanged += OnEditorChanged;   // the editor lives as long as this: both belong to the tab
        FollowSchema();
        Refresh();
    }

    public RequestEditorViewModel Editor { get; }

    void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case null or "":
                FollowSchema();
                OnPropertyChanged(nameof(SchemaSource));
                Refresh();
                break;
            case nameof(RequestEditorViewModel.Url) or nameof(RequestEditorViewModel.GraphQLSchemaSource):
                FollowSchema();
                break;
            case nameof(RequestEditorViewModel.BodyColoured):   // an environment or variable changed
                FollowSchema();
                OnPropertyChanged(nameof(QueryColoured));
                break;
            case nameof(RequestEditorViewModel.GraphQLQuery) or nameof(RequestEditorViewModel.GraphQLVariables) or nameof(RequestEditorViewModel.GraphQLOperation):
                Refresh();
                break;
        }
    }

    // ---- the query ----

    /// <summary>For the editor: what fits at the caret, and what the name under the mouse is.</summary>
    public Func<string, int, bool, ScriptCompletionResult?> Suggest { get; }
    public Func<string, int, string?> Describe { get; }

    public ColouredText? QueryColoured => GraphQLDocuments.Colours(Editor.GraphQLQuery) is { Count: > 0 } tokens
        ? new(Editor.GraphQLQuery, VariableScanner.Flag(tokens, Editor.GraphQLQuery, Editor.IsKnownVariable ?? (_ => true)))
        : null;

    /// <summary>The problems with a place in the query, which the editor underlines.</summary>
    [ObservableProperty]
    IReadOnlyList<GqlProblem> problems = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblems))]
    IReadOnlyList<GraphQLProblemLine> problemLines = [];
    public bool HasProblems => ProblemLines.Count > 0;

    /// <summary>The named operations of the query; the picker is there when a choice has to be made.</summary>
    public IReadOnlyList<string> OperationNames => operationNames;

    [ObservableProperty]
    bool hasOperationChoice;

    public string? SelectedOperation
    {
        get => GraphQLDocuments.Chosen(Editor.GraphQLQuery, Editor.GraphQLOperation)?.Name;
        set { if (value != null) Editor.GraphQLOperation = value; }   // the picker clears itself while its items change
    }

    // Everything that follows from the query and its variables. ponytail: run on every key; debounce if queries of 100 KB feel slow.
    void Refresh()
    {
        var (query, operation) = (Editor.GraphQLQuery, Editor.GraphQLOperation);
        var operations = GraphQLDocuments.Operations(query);
        List<string> names = [.. operations.Select(o => o.Name).Where(n => n != "").Distinct()];
        if (!names.SequenceEqual(operationNames))
        {
            operationNames = names;
            OnPropertyChanged(nameof(OperationNames));
        }
        HasOperationChoice = operations.Count > 1;
        OnPropertyChanged(nameof(SelectedOperation));
        OnPropertyChanged(nameof(QueryColoured));

        Problems = GraphQLValidator.Check(query, Schema);
        List<GraphQLProblemLine> lines = [.. Problems.Select(p => new GraphQLProblemLine($"Line {query.AsSpan(0, Math.Min(p.Start, query.Length)).Count('\n') + 1}: {p.Message}", p.Start))];
        if (operations.Count > 1 && GraphQLDocuments.Chosen(query, operation) == null) lines.Add(new("Choose which operation to run.", null));
        lines.AddRange(GraphQLValidator.CheckVariables(query, operation, Editor.GraphQLVariables, Schema).Select(p => new GraphQLProblemLine("Variables: " + p, null)));
        if (!lines.SequenceEqual(ProblemLines)) ProblemLines = lines;
        Editor.Request.GraphQLTypes = Schema == null ? null : GraphQLQueryEdits.UsedTypes(query, operation, Schema);
        RefreshChecks();
    }

    /// <summary>Puts an example into the variables JSON for each variable the operation declares and that has none yet.</summary>
    public RelayCommand FillVariablesCommand { get; }

    void FillVariables()
    {
        if (GraphQLQueryEdits.FillVariables(Editor.GraphQLQuery, Editor.GraphQLOperation, Editor.GraphQLVariables, Schema) is { } filled)
            Editor.GraphQLVariables = filled == "{}" ? "" : filled;
        else Editor.BeautifyMessage = "The query or its variables JSON cannot be read; see the problems listed.";
    }

    // ---- the schema ----

    public GraphQLSchema? Schema { get; private set; }
    public bool HasSchema => Schema != null;

    [ObservableProperty]
    string schemaStatus = "";

    [ObservableProperty]
    bool isLoadingSchema;

    public string LoadText => HasSchema ? "Refresh" : "Load schema";

    /// <summary>A schema file or URL; empty asks the server itself (introspection).</summary>
    public string SchemaSource
    {
        get => Editor.GraphQLSchemaSource;
        set
        {
            if (value == SchemaSource) return;
            Editor.GraphQLSchemaSource = value;
            OnPropertyChanged();
            UseIntrospectionCommand.NotifyCanExecuteChanged();
        }
    }

    public AsyncRelayCommand LoadSchemaCommand { get; }
    public RelayCommand CancelLoadCommand { get; }
    public AsyncRelayCommand UseFileCommand { get; }
    public RelayCommand UseIntrospectionCommand { get; }
    public RelayCommand CreateCollectionCommand { get; }

    /// <summary>Takes the schema another tab or an earlier load already got for this address, if there is one.</summary>
    public void FollowSchema() => Use(host.Schemas.TryGetValue(host.SchemaKey(Editor.Request), out var known) ? known : null);

    async Task LoadSchemaAsync()
    {
        using var cts = new CancellationTokenSource();
        loading = cts;
        IsLoadingSchema = true;
        SchemaStatus = "Loading the schema...";
        var key = host.SchemaKey(Editor.Request);   // the address may be edited while the server answers
        try
        {
            host.Schemas[key] = await host.LoadSchemaAsync(Editor.Request, cts.Token);
            SchemaStatus = "";
            FollowSchema();
        }
        catch (FormatException e) { SchemaStatus = cts.IsCancellationRequested ? "Cancelled." : e.Message; }
        catch (OperationCanceledException) { SchemaStatus = "Cancelled."; }
        finally
        {
            loading = null;
            IsLoadingSchema = false;
        }
    }

    async Task UseFileAsync()
    {
        if (await host.AskSchemaPathAsync() is not { } path) return;
        SchemaSource = path;
        await LoadSchemaAsync();
    }

    void Use(GraphQLSchema? next)
    {
        UseIntrospectionCommand.NotifyCanExecuteChanged();
        if (ReferenceEquals(next, Schema)) return;
        Schema = next;
        if (next != null) SchemaStatus = $"{next.Types.Count()} types";
        else if (!IsLoadingSchema) SchemaStatus = "";
        OnPropertyChanged(nameof(Schema));
        OnPropertyChanged(nameof(HasSchema));
        OnPropertyChanged(nameof(LoadText));
        CreateCollectionCommand.NotifyCanExecuteChanged();
        BuildExplorer();
        Refresh();
    }

    // ---- the explorer ----

    /// <summary>The explorer's visible lines in order (see <see cref="ResponseViewModel.TreeRows"/>).</summary>
    public ObservableCollection<GraphQLExplorerNode> Rows { get; } = new();

    [ObservableProperty]
    string explorerSearch = "";

    partial void OnExplorerSearchChanged(string value) => BuildExplorer();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedNode))]
    GraphQLExplorerNode? selectedNode;
    public bool HasSelectedNode => SelectedNode != null;

    void BuildExplorer()
    {
        roots = Schema is { } schema ? [.. Roots(schema, ExplorerSearch.Trim())] : [];
        RefreshRows();
        RefreshChecks();
    }

    IEnumerable<GraphQLExplorerNode> Roots(GraphQLSchema schema, string search)
    {
        bool Fits(string name) => search == "" || name.Contains(search, StringComparison.OrdinalIgnoreCase);

        foreach (var (operation, title) in new[] { ("query", "Queries"), ("mutation", "Mutations"), ("subscription", "Subscriptions") })
        {
            if (schema.Root(operation) is not { } root) continue;
            var fields = root.Fields.Where(f => Fits(f.Name)).ToList();
            if (fields.Count > 0)
                yield return Follow(new(null, title, null, root.Description, make: p => fields.Select(f => Field(p, operation, [], f, schema))), expand: search != "" || operation == "query");
        }

        var types = schema.Types.Select(t => (Type: t, Named: Fits(t.Name), Members: Members(t).Where(m => Fits(m.Name)).ToList())).Where(t => t.Named || t.Members.Count > 0).ToList();
        if (types.Count > 0)
            yield return Follow(new(null, "Types", null, make: p => types.Select(t =>
            {
                var members = t.Named ? Members(t.Type).ToList() : t.Members;
                return Follow(new(p, t.Type.Name, t.Type.Kind.ToString().ToLowerInvariant(), t.Type.Description,
                    make: members.Count == 0 ? null : q => members.Select(m => Follow(new(q, m.Name, m.Type, m.Description, m.Deprecated)))), expand: !t.Named);
            })), expand: search != "");
    }

    static IEnumerable<(string Name, string? Type, string? Description, string? Deprecated)> Members(GqlType type) =>
    [
        .. type.Fields.Select(f => (f.Name + (f.Args.Count == 0 ? "" : $"({string.Join(", ", f.Args)})"), (string?)f.Type.ToString(), f.Description, f.Deprecated)),
        .. type.Inputs.Select(i => (i.Name, (string?)(i.Type + (i.Default == null ? "" : $" = {i.Default}")), i.Description, i.Deprecated)),
        .. type.Values.Select(v => (v.Name, (string?)null, v.Description, v.Deprecated)),
        .. type.PossibleTypes.Select(p => (p, (string?)"possible type", (string?)null, (string?)null)),
    ];

    GraphQLExplorerNode Field(GraphQLExplorerNode parent, string operation, IReadOnlyList<string> above, GqlField field, GraphQLSchema schema)
    {
        IReadOnlyList<string> path = [.. above, field.Name];
        var inner = schema.Type(field.Type.Named)?.Fields ?? [];
        return Follow(new(parent, field.Name, field.Type.ToString(), field.Description, field.Deprecated,
            field.Args.Count + inner.Count == 0 ? null : p =>
            [
                .. field.Args.Select(a => Follow(new(p, a.Name, a.Type + (a.Default == null ? "" : $" = {a.Default}"), a.Description, a.Deprecated, toggle: Toggle)
                    { Operation = operation, Path = path, Argument = a.Name })),
                .. inner.Select(f => Field(p, operation, path, f, schema)),
            ], Toggle) { Operation = operation, Path = path });
    }

    GraphQLExplorerNode Follow(GraphQLExplorerNode node, bool expand = false)
    {
        node.IsExpanded = expand;
        node.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(GraphQLExplorerNode.IsExpanded)) return;
            RefreshRows();
            RefreshChecks();   // the children may have been made just now
        };
        return node;
    }

    void RefreshRows()
    {
        var rows = new List<GraphQLExplorerNode>();
        void Add(GraphQLExplorerNode node)
        {
            rows.Add(node);
            if (node.IsExpanded) foreach (var child in node.Children) Add(child);
        }
        foreach (var root in roots) Add(root);
        ResponseViewModel.SyncRows(Rows, rows);
    }

    void RefreshChecks()
    {
        var selected = new Dictionary<string, HashSet<string>>();
        foreach (var root in roots) Show(root);

        void Show(GraphQLExplorerNode node)
        {
            if (node.CanCheck)
            {
                if (!selected.TryGetValue(node.Operation, out var keys))
                    selected[node.Operation] = keys = GraphQLQueryEdits.Selected(Editor.GraphQLQuery, Editor.GraphQLOperation, node.Operation);
                node.ShowChecked(keys.Contains(node.Key));
            }
            foreach (var child in node.Made) Show(child);
        }
    }

    void Toggle(GraphQLExplorerNode node)
    {
        var before = GraphQLDocuments.Operations(Editor.GraphQLQuery).Count;
        var edited = Schema == null ? null
            : GraphQLQueryEdits.Toggle(Editor.GraphQLQuery, Editor.GraphQLOperation, node.Operation, node.Path, node.Argument, Schema, Editor.BeautifyIndent?.Invoke() ?? 2);
        if (edited == null)
        {
            SchemaStatus = "Fix the query first: it has a syntax error.";
            return;
        }
        SchemaStatus = $"{Schema!.Types.Count()} types";
        Editor.GraphQLQuery = edited;
        // A field of another kind got an operation of its own: that is the one to run now.
        if (GraphQLDocuments.Operations(edited) is { Count: > 1 } operations && operations.Count > before) Editor.GraphQLOperation = operations[^1].Name;
    }
}
