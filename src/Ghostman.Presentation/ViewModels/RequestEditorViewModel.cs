using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;
using Ghostman.Core.Variables;

namespace Ghostman.ViewModels;

/// <summary>Edits a working copy of a request; loading a request never touches the original.</summary>
public partial class RequestEditorViewModel : ObservableObject
{
    public static string[] Methods { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];
    public static AuthType[] AuthTypes { get; } = Enum.GetValues<AuthType>();
    public static BodyType[] BodyTypes { get; } = Enum.GetValues<BodyType>();
    /// <summary>The picker's label for a body type: Postman's names, not the enum's (#221).</summary>
    public static string BodyTypeLabel(BodyType t) => t switch
    {
        BodyType.UrlEncoded => "x-www-form-urlencoded",
        BodyType.FormData => "form-data",
        BodyType.GraphQL => "GraphQL",
        _ => t.ToString().ToLowerInvariant(),   // raw, binary
    };
    public static RawLanguage[] RawLanguages { get; } = Enum.GetValues<RawLanguage>();

    public RequestEditorViewModel()
    {
        BrowseFileCommand = new(o => { if (o is FormField field) BrowseFile(field); }, o => o is FormField);
        BrowseBinaryFileCommand = new(BrowseBinaryFileAsync);
        ClearBinaryFileCommand = new(() => BinaryFilePath = "");
        BeautifyCommand = new(Beautify);
        ToggleParamsBulkEditCommand = new(ToggleParamsBulkEdit);
        ToggleHeadersBulkEditCommand = new(ToggleHeadersBulkEdit);
        GenerateDocumentationCommand = new(GenerateDocumentationInternalAsync);
        CancelGenerateDocumentationCommand = new(() => docsCts?.Cancel());
        ToggleDocsPreviewCommand = new(() => IsDocsPreview = !IsDocsPreview);
        CopyDocumentationCommand = new(() => CopyToClipboard?.Invoke(ComposedDocumentation));
        GenerateTestsCommand = new(GenerateTestsInternalAsync);
        CancelGenerateTestsCommand = new(() => testsCts?.Cancel());
        Watch();
        RefreshParentAuthSummary();
    }

    public RequestDef Request { get; private set; } = new();

    bool syncingQueryParams;

    public string Name { get => Request.Name; set { Request.Name = value; OnPropertyChanged(); } }
    public string Method { get => Request.Method; set { Request.Method = value; OnPropertyChanged(); } }
    public string Url
    {
        get => Request.Url;
        set
        {
            Request.Url = value;
            OnPropertyChanged();
            SyncPathVariables();
            SyncParamsFromUrl();
        }
    }
    public string Body { get => Request.Body; set { Request.Body = value; BeautifyMessage = ""; OnPropertyChanged(); OnPropertyChanged(nameof(HasBody)); RaiseBodyColoured(); } }
    public RawLanguage RawLanguage { get => Request.RawLanguage; set { Request.RawLanguage = value; OnPropertyChanged(); RaiseBodyColoured(); } }

    /// <summary>JavaScript run before the request is sent (ADR 0035). The empty text means no script.</summary>
    public string PreRequestScript { get => Request.PreRequestScript ?? ""; set { Request.PreRequestScript = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasPreRequestScript)); OnPropertyChanged(nameof(HasScripts)); OnPropertyChanged(nameof(PreRequestScriptColoured)); } }

    /// <summary>JavaScript run after the response arrives (Postman's Tests).</summary>
    public string PostResponseScript { get => Request.PostResponseScript ?? ""; set { Request.PostResponseScript = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasPostResponseScript)); OnPropertyChanged(nameof(HasScripts)); OnPropertyChanged(nameof(PostResponseScriptColoured)); } }

    /// <summary>Markdown documentation for this request (ADR 0087). Empty text means no documentation.</summary>
    public string Documentation
    {
        get => Request.Documentation ?? "";
        set
        {
            var normalized = string.IsNullOrEmpty(value) ? null : value;
            if (Request.Documentation == normalized) return;
            Request.Documentation = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasDocumentation));
            OnPropertyChanged(nameof(ComposedDocumentation));
        }
    }

    /// <summary>True when the pre-request script has non-whitespace content; the Pre-request tab marks itself.</summary>
    public bool HasPreRequestScript => !string.IsNullOrWhiteSpace(Request.PreRequestScript);

    /// <summary>True when the post-response script has non-whitespace content; the Post-response tab marks itself.</summary>
    public bool HasPostResponseScript => !string.IsNullOrWhiteSpace(Request.PostResponseScript);

    /// <summary>True when either script has content; the Scripts tab marks itself so a script is not forgotten.</summary>
    public bool HasScripts => HasPreRequestScript || HasPostResponseScript;

    /// <summary>True when the request has documentation; the Docs tab marks itself.</summary>
    public bool HasDocumentation => !string.IsNullOrWhiteSpace(Request.Documentation);

    /// <summary>Full composed Markdown for this request (header + documentation).</summary>
    public string ComposedDocumentation => Core.Ai.DocumentationComposer.ComposeRequest(Request);

    /// <summary>The app's global send settings, to show what "Use global" means; set by the app. Until set, the defaults.</summary>
    public Func<RequestSettings>? GlobalSettings { get; set; }
    RequestSettings Global => GlobalSettings?.Invoke() ?? new();

    /// <summary>
    /// The request's own timeout in seconds (ADR 0086); null (an empty box) uses the global one, 0 waits forever.
    /// Decimal because that is what a number box holds.
    /// </summary>
    public decimal? TimeoutSeconds
    {
        get => Request.TimeoutSeconds;
        set { Request.TimeoutSeconds = value is { } v ? (int)Math.Clamp(v, 0, int.MaxValue) : null; OnPropertyChanged(); OnPropertyChanged(nameof(HasSettings)); }
    }

    /// <summary>What an empty timeout box means, e.g. "Global: 60 s".</summary>
    public string TimeoutWatermark => Global.TimeoutSeconds > 0 ? $"Global: {Global.TimeoutSeconds} s" : "Global: no limit";

    /// <summary>
    /// The choices for an on/off setting: 0 uses the global value, 1 is on, 2 is off. Fixed, so a change of the global
    /// value never resets a picker's selection; what "global" is shows beside it.
    /// </summary>
    public static IReadOnlyList<string> OverrideChoices { get; } = ["Use global", "On", "Off"];
    public string FollowRedirectsGlobal => "Global: " + (Global.FollowRedirects ? "on" : "off");
    public string VerifyTlsGlobal => "Global: " + (Global.VerifyTls ? "on" : "off");

    /// <summary>Re-reads the global values shown beside the overrides (they change in the Settings dialog).</summary>
    public void RefreshGlobals()
    {
        OnPropertyChanged(nameof(TimeoutWatermark)); OnPropertyChanged(nameof(FollowRedirectsGlobal)); OnPropertyChanged(nameof(VerifyTlsGlobal));
    }

    public int FollowRedirectsChoice
    {
        get => ChoiceOf(Request.FollowRedirects);
        set { Request.FollowRedirects = ValueOf(value); OnPropertyChanged(); OnPropertyChanged(nameof(HasSettings)); }
    }

    public int VerifyTlsChoice
    {
        get => ChoiceOf(Request.VerifyTls);
        set { Request.VerifyTls = ValueOf(value); OnPropertyChanged(); OnPropertyChanged(nameof(HasSettings)); }
    }

    static int ChoiceOf(bool? value) => value switch { null => 0, true => 1, false => 2 };
    static bool? ValueOf(int choice) => choice switch { 1 => true, 2 => false, _ => null };

    /// <summary>True when the request overrides any global setting; the Settings tab marks itself, so an override (TLS off) is seen.</summary>
    public bool HasSettings => Request.TimeoutSeconds != null || Request.FollowRedirects != null || Request.VerifyTls != null
        || IsGraphQLBody && (GraphQLPersisted || GraphQLTransportChoice != 0 || GraphQLSubscriptionUrl != "" || GraphQLConnectionParams != "");

    // The other request tabs mark themselves the same way when they hold something.
    public bool HasParams => Params.Any(HasKey) || PathVariables.Count > 0;
    public bool HasHeaders => Headers.Any(HasKey);
    public bool HasAuth => Auth.Type is not (AuthType.None or AuthType.Inherit);
    public bool HasBody => BodyType switch
    {
        BodyType.UrlEncoded => UrlEncodedFields.Any(HasKey),
        BodyType.FormData => FormDataFields.Any(HasKey),
        BodyType.GraphQL => !string.IsNullOrWhiteSpace(GraphQLQuery) || !string.IsNullOrWhiteSpace(GraphQLVariables),
        BodyType.Binary => !string.IsNullOrWhiteSpace(BinaryFilePath),
        _ => !string.IsNullOrWhiteSpace(Body),
    };
    static bool HasKey(KeyValue row) => row.Key != "";

    /// <summary>
    /// Rows and auth fields are edited in place, without an editor property changing, so their changes are passed on
    /// here: the tab marks update, and so does the request tab's unsaved mark (it listens to the editor).
    /// </summary>
    void Watch()
    {
        Watch(Params, syncUrl: true); Watch(PathVariables); Watch(Headers); Watch(UrlEncodedFields); Watch(FormDataFields); Watch(GraphQLFiles);
        Auth.PropertyChanged += (_, _) => { RaiseContent(); RefreshParentAuthSummary(); };
        Request.PropertyChanged += (_, e) => { if (e?.PropertyName is nameof(RequestDef.FolderId) or "" or null) RefreshParentAuthSummary(); };
    }

    void Watch<T>(ObservableCollection<T> rows, bool syncUrl = false) where T : KeyValue
    {
        void OnRowChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            RaiseContent();
            if (syncUrl && e.PropertyName is nameof(KeyValue.Key) or nameof(KeyValue.Value) or nameof(KeyValue.Enabled) or "" or null)
                SyncUrlFromParams();
        }

        foreach (var row in rows) row.PropertyChanged += OnRowChanged;
        rows.CollectionChanged += (_, e) =>
        {
            foreach (T row in e.NewItems ?? Array.Empty<T>()) row.PropertyChanged += OnRowChanged;
            RaiseContent();
            if (syncUrl && !(e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add &&
                             e.NewItems != null &&
                             e.NewItems.Cast<KeyValue>().All(r => r.Key.Length == 0)))
            {
                SyncUrlFromParams();
            }
        };
    }

    void SyncParamsFromUrl()
    {
        if (syncingQueryParams) return;
        syncingQueryParams = true;
        try
        {
            QueryParams.SyncFromUrl(Request.Url, Params);
            if (IsParamsBulkEdit) ParamsBulkText = BulkEdit.ToText(Params);
            RaiseContent();
        }
        finally { syncingQueryParams = false; }
    }

    void SyncUrlFromParams()
    {
        if (syncingQueryParams) return;
        syncingQueryParams = true;
        try
        {
            var next = QueryParams.ApplyToUrl(Request.Url, Params);
            if (next != Request.Url)
            {
                Request.Url = next;
                OnPropertyChanged(nameof(Url));
                SyncPathVariables();
            }
        }
        finally { syncingQueryParams = false; }
    }

    void RaiseContent()
    {
        OnPropertyChanged(nameof(HasParams)); OnPropertyChanged(nameof(HasHeaders)); OnPropertyChanged(nameof(HasAuth)); OnPropertyChanged(nameof(HasBody));
    }

    /// <summary>Each script with its colour tokens, for the coloured copy shown under its editor; null when there is nothing to colour.</summary>
    public ColouredText? PreRequestScriptColoured => ScriptColoured(PreRequestScript);
    public ColouredText? PostResponseScriptColoured => ScriptColoured(PostResponseScript);

    internal static ColouredText? ScriptColoured(string script) => ScriptSyntax.Tokenize(script) is { Count: > 0 } tokens ? new(script, tokens) : null;

    /// <summary>The raw body with its colour tokens, for the coloured copy shown under the editor; null when the language has no colours.</summary>
    public ColouredText? BodyColoured => BodyHighlighter.Tokenize(Body, RawLanguage) is { Count: > 0 } tokens ? new(Body, VariableScanner.Flag(tokens, Body, IsKnownVariable ?? (_ => true))) : null;
    public bool UseColouredBody => BodyColoured != null;

    /// <summary>Tells whether a {{variable}} exists in the active environment; set by the app. Until set, every variable counts as known.</summary>
    public Func<string, bool>? IsKnownVariable { get; set; }

    /// <summary>Call when what counts as a known variable has changed, so the body's colours follow.</summary>
    public void RefreshVariables() => RaiseBodyColoured();

    void RaiseBodyColoured()
    {
        OnPropertyChanged(nameof(BodyColoured));
        OnPropertyChanged(nameof(UseColouredBody));
        OnPropertyChanged(nameof(GraphQLVariablesColoured));
    }
    public ObservableCollection<KeyValue> Params => Request.Params;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParamsBulkButtonText))]
    bool isParamsBulkEdit;

    public string ParamsBulkButtonText => IsParamsBulkEdit ? "Key-Value Edit" : "Bulk Edit";

    string paramsBulkText = "";
    public string ParamsBulkText
    {
        get => paramsBulkText;
        set
        {
            if (SetProperty(ref paramsBulkText, value ?? ""))
            {
                if (IsParamsBulkEdit)
                {
                    SyncCollection(Params, BulkEdit.Parse(paramsBulkText, Params));
                    RaiseContent();
                }
            }
        }
    }

    public RelayCommand ToggleParamsBulkEditCommand { get; }

    void ToggleParamsBulkEdit()
    {
        IsParamsBulkEdit = !IsParamsBulkEdit;
        if (IsParamsBulkEdit)
            ParamsBulkText = BulkEdit.ToText(Params);
        else
        {
            SyncCollection(Params, BulkEdit.Parse(ParamsBulkText, Params));
            RaiseContent();
        }
    }

    /// <summary>One row per <c>/:name</c> segment of the URL (ADR 0025); the user fills in the values.</summary>
    public ObservableCollection<KeyValue> PathVariables => Request.PathVariables;
    public bool HasPathVariables => PathVariables.Count > 0;

    void SyncPathVariables()
    {
        var had = HasPathVariables;
        Core.Http.PathVariables.Sync(Url, PathVariables);
        if (had != HasPathVariables) OnPropertyChanged(nameof(HasPathVariables));
    }
    public ObservableCollection<KeyValue> Headers => Request.Headers;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeadersBulkButtonText))]
    bool isHeadersBulkEdit;

    public string HeadersBulkButtonText => IsHeadersBulkEdit ? "Key-Value Edit" : "Bulk Edit";

    string headersBulkText = "";
    public string HeadersBulkText
    {
        get => headersBulkText;
        set
        {
            if (SetProperty(ref headersBulkText, value ?? ""))
            {
                if (IsHeadersBulkEdit)
                {
                    SyncCollection(Headers, BulkEdit.Parse(headersBulkText, Headers));
                    RaiseContent();
                }
            }
        }
    }

    public RelayCommand ToggleHeadersBulkEditCommand { get; }

    void ToggleHeadersBulkEdit()
    {
        IsHeadersBulkEdit = !IsHeadersBulkEdit;
        if (IsHeadersBulkEdit)
            HeadersBulkText = BulkEdit.ToText(Headers);
        else
        {
            SyncCollection(Headers, BulkEdit.Parse(HeadersBulkText, Headers));
            RaiseContent();
        }
    }

    static void SyncCollection(ObservableCollection<KeyValue> collection, List<KeyValue> items)
    {
        collection.Clear();
        foreach (var item in items)
            collection.Add(item);
    }
    public AuthDef Auth => Request.Auth;

    RequestDef? origin;
    Collection? collection;
    Func<Collection?>? getCollection;

    /// <summary>The stored request this editor is editing (null if unsaved or history).</summary>
    public RequestDef? Origin
    {
        get => origin;
        set
        {
            if (origin == value) return;
            origin = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsStoredInCollection));
            RefreshParentAuthSummary();
        }
    }

    /// <summary>The collection this request belongs to; may be set directly or resolved via GetCollection.</summary>
    public Collection? Collection
    {
        get => collection ?? getCollection?.Invoke();
        set
        {
            if (collection == value) return;
            collection = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsStoredInCollection));
            RefreshParentAuthSummary();
        }
    }

    /// <summary>Callback to resolve the parent collection dynamically (e.g. from MainViewModel).</summary>
    public Func<Collection?>? GetCollection
    {
        get => getCollection;
        set
        {
            getCollection = value;
            OnPropertyChanged(nameof(IsStoredInCollection));
            RefreshParentAuthSummary();
        }
    }

    /// <summary>True when the request is stored in a collection (QA-048).</summary>
    public bool IsStoredInCollection => Origin != null || Collection != null;

    /// <summary>Summary message describing inherited authorization (QA-048).</summary>
    public string ParentAuthSummary => ComputeParentAuthSummary();

    public void RefreshParentAuthSummary()
    {
        Auth.ParentAuthSummary = ParentAuthSummary;
        OnPropertyChanged(nameof(ParentAuthSummary));
    }

    string ComputeParentAuthSummary()
    {
        var col = Collection;
        if (!IsStoredInCollection || col == null)
            return "This request is not saved in a collection yet. Inherited authorization will take effect once saved into a collection or folder.";

        var parents = RequestParents.Of(col, Request);
        var provider = parents.LastOrDefault(p => p.Auth != null && p.Auth.Type != AuthType.Inherit);
        if (provider == null)
            return "No parent auth configured.";

        var kind = provider is Folder ? "folder" : "collection";
        if (provider.Auth!.Type == AuthType.None)
            return $"Parent {kind} '{provider.Name}' sets No Auth. No authorization header will be sent.";

        return $"Inheriting {AuthTypeName(provider.Auth.Type)} from {kind} '{provider.Name}'.";
    }

    static string AuthTypeName(AuthType type) => type switch
    {
        AuthType.Bearer => "Bearer Token",
        AuthType.Basic => "Basic Auth",
        AuthType.ApiKey => "API Key",
        AuthType.OAuth1 => "OAuth 1.0",
        AuthType.OAuth2 => "OAuth 2.0",
        AuthType.Digest => "Digest Auth",
        AuthType.Aws => "AWS Signature",
        AuthType.Ntlm => "NTLM Authentication",
        AuthType.Hawk => "Hawk Authentication",
        AuthType.None => "No Auth",
        _ => type.ToString(),
    };

    public static string AuthTypeDescription(AuthType type) => type switch
    {
        AuthType.None => "No authorization header or query parameter is sent with this request.",
        AuthType.Inherit => "Uses the authorization configured on the nearest parent folder, or the collection if no folder sets one.",
        AuthType.Bearer => "Sends a static or variable-backed Bearer token in the Authorization header.",
        AuthType.Basic => "Encodes username and password as Base64 in the Authorization: Basic header.",
        AuthType.ApiKey => "Sends a custom key-value pair in either a request header or URL query parameter.",
        AuthType.OAuth1 => "Signs requests per RFC 5849 using consumer and token credentials (HMAC-SHA1, HMAC-SHA256, or PLAINTEXT).",
        AuthType.OAuth2 => "Authorizes requests with an OAuth 2.0 access token in a header or query parameter, with built-in token acquisition.",
        AuthType.Digest => "Authenticates via RFC 2617/7616 HTTP Digest with automatic 401 challenge-response or preemptive parameters.",
        AuthType.Aws => "Signs requests with AWS Signature Version 4 (SigV4) using your AccessKey, SecretKey, region, and service.",
        AuthType.Ntlm => "Authenticates against Windows or corporate endpoints using NTLM challenge-response credentials.",
        AuthType.Hawk => "Signs requests using Hawk MAC authentication (sha256 or sha1) with optional payload hashing.",
        _ => "",
    };

    public BodyType BodyType
    {
        get => Request.BodyType;
        set
        {
            if (Request.BodyType == value) return;
            Request.BodyType = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsRawBody));
            OnPropertyChanged(nameof(IsUrlEncodedBody));
            OnPropertyChanged(nameof(IsFormDataBody));
            OnPropertyChanged(nameof(IsGraphQLBody));
            OnPropertyChanged(nameof(IsBinaryBody));
            OnPropertyChanged(nameof(ShowBeautify));
            OnPropertyChanged(nameof(HasBody));
            OnPropertyChanged(nameof(HasSettings));
            OnPropertyChanged(nameof(BodyTabTitle));
        }
    }

    // One panel per body type is shown; the others keep their content so switching type loses nothing.
    public bool IsRawBody => BodyType == BodyType.Raw;
    public bool IsUrlEncodedBody => BodyType == BodyType.UrlEncoded;
    public bool IsFormDataBody => BodyType == BodyType.FormData;
    public bool IsGraphQLBody => BodyType == BodyType.GraphQL;
    public bool IsBinaryBody => BodyType == BodyType.Binary;
    /// <summary>A GraphQL request's body is its query (ADR 0094).</summary>
    public string BodyTabTitle => IsGraphQLBody ? "Query" : "Body";
    public bool ShowBeautify => IsRawBody || IsGraphQLBody;

    public string BinaryFilePath
    {
        get => Request.BinaryFilePath ?? "";
        set
        {
            if (BinaryFilePath == value) return;
            Request.BinaryFilePath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasBody));
            OnPropertyChanged(nameof(BinaryFileMimeType));
        }
    }

    public string BinaryFileMimeType =>
        string.IsNullOrWhiteSpace(BinaryFilePath)
            ? "application/octet-stream"
            : MimeTypes.For(Path.GetExtension(BinaryFilePath));

    public string GraphQLQuery
    {
        get => Request.GraphQLQuery ?? "";
        set { if (GraphQLQuery == value) return; Request.GraphQLQuery = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasBody)); BeautifyMessage = ""; }
    }

    public string GraphQLVariables
    {
        get => Request.GraphQLVariables ?? "";
        set { if (GraphQLVariables == value) return; Request.GraphQLVariables = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasBody)); OnPropertyChanged(nameof(GraphQLVariablesColoured)); BeautifyMessage = ""; }
    }

    public ColouredText? GraphQLVariablesColoured =>
        BodyHighlighter.Tokenize(GraphQLVariables, RawLanguage.Json) is { Count: > 0 } tokens
            ? new(GraphQLVariables, VariableScanner.Flag(tokens, GraphQLVariables, IsKnownVariable ?? (_ => true)))
            : null;

    // ---- the rest of a GraphQL request (ADR 0094) ----

    /// <summary>The operation to run when the query has several; empty when that is not chosen.</summary>
    public string GraphQLOperation
    {
        get => Request.GraphQLOperation ?? "";
        set { if (GraphQLOperation == value) return; Request.GraphQLOperation = value; OnPropertyChanged(); }
    }

    /// <summary>A schema file or URL; empty asks the server (introspection).</summary>
    public string GraphQLSchemaSource
    {
        get => Request.GraphQLSchemaSource ?? "";
        set { if (GraphQLSchemaSource == value) return; Request.GraphQLSchemaSource = value; OnPropertyChanged(); }
    }

    /// <summary>Upload rows: the key is the variable's path, the value the file.</summary>
    public ObservableCollection<FormField> GraphQLFiles => Request.GraphQLFiles;

    /// <summary>The picker's labels, in the order of <see cref="GraphQLTransport"/>.</summary>
    public static IReadOnlyList<string> GraphQLTransports { get; } = ["Automatic", "WebSocket (graphql-transport-ws)", "WebSocket, legacy (graphql-ws)", "Server-sent events"];
    public int GraphQLTransportChoice
    {
        get => (int)Request.GraphQLTransport;
        set { if (value < 0) return; Request.GraphQLTransport = (GraphQLTransport)value; OnPropertyChanged(); OnPropertyChanged(nameof(HasSettings)); }
    }

    public string GraphQLSubscriptionUrl
    {
        get => Request.GraphQLSubscriptionUrl ?? "";
        set { Request.GraphQLSubscriptionUrl = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasSettings)); }
    }

    /// <summary>JSON sent as the payload of connection_init; often holds a token, so it is kept like a password.</summary>
    public string GraphQLConnectionParams
    {
        get => Request.GraphQLConnectionParams ?? "";
        set { Request.GraphQLConnectionParams = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasSettings)); }
    }

    public bool GraphQLPersisted
    {
        get => Request.GraphQLPersisted;
        set { Request.GraphQLPersisted = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasSettings)); }
    }

    public ObservableCollection<KeyValue> UrlEncodedFields => Request.UrlEncodedFields;
    public ObservableCollection<FormField> FormDataFields => Request.FormDataFields;

    /// <summary>Set by the view: lets the user pick one or more files to upload; null or empty when cancelled.</summary>
    public Func<IReadOnlyList<string>?>? AskFilePaths { get; set; }

    /// <summary>
    /// Picks files for a form-data row and marks it as a file field. The first file goes in the row; each further
    /// file gets a row of its own right below with the same key, which is how several files for one field are sent.
    /// </summary>
    /// <summary>Set by the view: lets the user pick a single binary file asynchronously; null when cancelled.</summary>
    public Func<Task<string?>>? AskBinaryFilePathAsync { get; set; }

    public RelayCommand<object?> BrowseFileCommand { get; }
    public AsyncRelayCommand BrowseBinaryFileCommand { get; }
    public RelayCommand ClearBinaryFileCommand { get; }

    async Task BrowseBinaryFileAsync()
    {
        var path = AskBinaryFilePathAsync != null ? await AskBinaryFilePathAsync() : null;
        if (string.IsNullOrEmpty(path) && AskFilePaths?.Invoke() is { Count: > 0 } paths)
            path = paths[0];
        if (!string.IsNullOrEmpty(path)) BinaryFilePath = path;
    }

    void BrowseFile(FormField field)
    {
        if (AskFilePaths?.Invoke() is not { Count: > 0 } paths) return;
        field.Value = paths[0];
        field.IsFile = true;
        var next = FormDataFields.IndexOf(field) is var i and >= 0 ? i + 1 : FormDataFields.Count;
        foreach (var path in paths.Skip(1))
            FormDataFields.Insert(next++, new FormField { Key = field.Key, Value = path, IsFile = true, Enabled = field.Enabled });
    }

    /// <summary>Formats the raw body as JSON or XML in place and says what happened (or why it could not).</summary>
    public RelayCommand BeautifyCommand { get; }

    [ObservableProperty]
    string beautifyMessage = "";

    /// <summary>Spaces per indent level for Beautify, read from Settings each time; set by the app. Until set, 2.</summary>
    public Func<int>? BeautifyIndent { get; set; }

    void Beautify()
    {
        if (IsGraphQLBody)
        {
            var indent = BeautifyIndent?.Invoke() ?? 2;
            var query = GraphQLDocuments.Prettify(GraphQLQuery, indent);
            var variables = BodyBeautifier.Beautify(GraphQLVariables, RawLanguage.Json, indent);
            GraphQLQuery = query.Text;
            GraphQLVariables = variables.Text;
            BeautifyMessage = string.IsNullOrWhiteSpace(GraphQLVariables) ? query.Message
                : string.IsNullOrWhiteSpace(GraphQLQuery) ? "Variables: " + variables.Message
                : $"{query.Message} Variables: {variables.Message}";
            return;
        }
        var raw = BodyBeautifier.Beautify(Body, RawLanguage, BeautifyIndent?.Invoke() ?? 2);
        if (raw.Text != Body) Body = raw.Text;
        BeautifyMessage = raw.Message;
    }

    /// <summary>
    /// Fills the request from a pasted curl command, like pasting one into Postman's URL box. The request keeps its
    /// name, folder and identity, so Save still overwrites the stored request. False when the text is not a curl command.
    /// </summary>
    public bool ImportCurl(string text)
    {
        if (CurlImporter.Parse(text) is not { } parsed) return false;
        var (name, folder) = (Request.Name, Request.FolderId);
        Request.CopyFrom(parsed);
        (Request.Name, Request.FolderId) = (name, folder);
        Core.Http.PathVariables.Sync(Request.Url, Request.PathVariables);
        Request.Url = QueryParams.ReconcileOnLoad(Request.Url, Request.Params);
        Watch();
        if (IsParamsBulkEdit) ParamsBulkText = BulkEdit.ToText(Params);
        if (IsHeadersBulkEdit) HeadersBulkText = BulkEdit.ToText(Headers);
        BeautifyMessage = "";
        OnPropertyChanged(string.Empty);
        return true;
    }

    CancellationTokenSource? docsCts;

    /// <summary>Set by the host: generates Markdown documentation for the current request.</summary>
    public Func<string?, CancellationToken, Task<string>>? GenerateDocumentationAsync { get; set; }
    public Action<string>? CopyToClipboard { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotGeneratingDocs))]
    bool isGeneratingDocs;

    public bool IsNotGeneratingDocs => !IsGeneratingDocs;

    [ObservableProperty]
    bool isDocsPreview;

    [ObservableProperty]
    string docsInstructions = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocsError))]
    string docsErrorMessage = "";

    public bool HasDocsError => !string.IsNullOrWhiteSpace(DocsErrorMessage);

    public AsyncRelayCommand GenerateDocumentationCommand { get; }
    public RelayCommand CancelGenerateDocumentationCommand { get; }
    public RelayCommand ToggleDocsPreviewCommand { get; }
    public RelayCommand CopyDocumentationCommand { get; }

    async Task GenerateDocumentationInternalAsync()
    {
        if (IsGeneratingDocs || GenerateDocumentationAsync == null) return;
        DocsErrorMessage = "";
        IsGeneratingDocs = true;
        using var cts = new CancellationTokenSource();
        docsCts = cts;
        try
        {
            var generated = await GenerateDocumentationAsync(DocsInstructions, cts.Token);
            Documentation = generated;
        }
        catch (OperationCanceledException)
        {
            DocsErrorMessage = "Documentation generation cancelled.";
        }
        catch (Exception ex)
        {
            DocsErrorMessage = ex.Message;
        }
        finally
        {
            docsCts = null;
            IsGeneratingDocs = false;
        }
    }

    CancellationTokenSource? testsCts;

    /// <summary>Set by the host: generates Ghostman post-response tests for the current request.</summary>
    public Func<string?, CancellationToken, Task<string>>? GenerateTestsAsync { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotGeneratingTests))]
    bool isGeneratingTests;

    public bool IsNotGeneratingTests => !IsGeneratingTests;

    [ObservableProperty]
    string testInstructions = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestsError))]
    string testsErrorMessage = "";

    public bool HasTestsError => !string.IsNullOrWhiteSpace(TestsErrorMessage);

    public AsyncRelayCommand GenerateTestsCommand { get; }
    public RelayCommand CancelGenerateTestsCommand { get; }

    async Task GenerateTestsInternalAsync()
    {
        if (IsGeneratingTests || GenerateTestsAsync == null) return;
        TestsErrorMessage = "";
        IsGeneratingTests = true;
        using var cts = new CancellationTokenSource();
        testsCts = cts;
        try
        {
            var generated = await GenerateTestsAsync(TestInstructions, cts.Token);
            if (!string.IsNullOrWhiteSpace(generated))
            {
                PostResponseScript = string.IsNullOrWhiteSpace(PostResponseScript)
                    ? generated.Trim()
                    : $"{PostResponseScript.TrimEnd()}\n\n{generated.Trim()}";
            }
        }
        catch (OperationCanceledException)
        {
            TestsErrorMessage = "Test generation cancelled.";
        }
        catch (Exception ex)
        {
            TestsErrorMessage = ex.Message;
        }
        finally
        {
            testsCts = null;
            IsGeneratingTests = false;
        }
    }

    public void Load(RequestDef request)
    {
        BeautifyMessage = "";
        Request = request.Clone();
        Core.Http.PathVariables.Sync(Request.Url, Request.PathVariables);   // requests saved before path params existed
        Request.Url = QueryParams.ReconcileOnLoad(Request.Url, Request.Params);
        Watch();
        if (IsParamsBulkEdit) ParamsBulkText = BulkEdit.ToText(Params);
        if (IsHeadersBulkEdit) HeadersBulkText = BulkEdit.ToText(Headers);
        RefreshParentAuthSummary();
        OnPropertyChanged(string.Empty); // refresh every binding
    }
}
