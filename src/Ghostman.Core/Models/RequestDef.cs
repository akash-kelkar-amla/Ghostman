using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Ghostman.Core.Sharing;

namespace Ghostman.Core.Models;

public class RequestDef : INotifyPropertyChanged, ISyncItem
{
    string name = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Notifies on change so a rename shows up in the tree.</summary>
    public string Name
    {
        get => name;
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new(nameof(Name)));
        }
    }

    /// <summary>Stable identity across machines, used to match a request in a shared collection.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Server revision this request was last synced at (0 = never synced). Local sync bookkeeping.</summary>
    public long Revision { get; set; }
    /// <summary>Content hash at the last sync; a different <see cref="ContentHash"/> means unsynced local edits.</summary>
    public string SyncedHash { get; set; } = "";

    /// <summary>Fields a newer Ghostman wrote that this version does not know: kept and sent back unchanged (ADR 0049, point 5).</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
    /// <summary>How many times a pull changed this stored request (not saved). A tab compares it with the value it saw to tell that its copy is out of date.</summary>
    [JsonIgnore] public int PullCount { get; set; }

    string? changedBy;

    /// <inheritdoc/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChangedBy
    {
        get => changedBy;
        set { if (changedBy != value) { changedBy = value; PropertyChanged?.Invoke(this, new(nameof(ChangedBy))); } }
    }

    string? folderId;
    string? collectionId;

    /// <summary>The collection this request belongs to in a personal workspace (null = directly in collection scope) (ADR 0054).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CollectionId
    {
        get => collectionId;
        set { if (collectionId != value) { collectionId = value; PropertyChanged?.Invoke(this, new(nameof(CollectionId))); } }
    }

    /// <summary>The folder this request sits in (null = directly in the collection). Part of the shared content, so moving a request syncs.</summary>
    public string? FolderId
    {
        get => folderId;
        set { if (folderId != value) { folderId = value; PropertyChanged?.Invoke(this, new(nameof(FolderId))); } }
    }

    /// <summary>HTTP or gRPC (ADR 0080). Not stored while Http, so HTTP requests serialize and hash as before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RequestKind Kind { get; set; }

    string? grpcMethod, grpcMessage, grpcDescriptorSet;

    /// <summary>The gRPC method as <c>package.Service/Method</c> (ADR 0080). Null when empty so HTTP requests hash identically.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GrpcMethod { get => grpcMethod; set => grpcMethod = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>The gRPC request message as JSON text (ADR 0080). Null when empty.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GrpcMessage { get => grpcMessage; set => grpcMessage = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>Path of a descriptor set (<c>.protoset</c>) holding the schema; null asks the server by reflection (ADR 0080).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GrpcDescriptorSet { get => grpcDescriptorSet; set => grpcDescriptorSet = string.IsNullOrEmpty(value) ? null : value; }

    public string Method { get; set; } = "GET";

    /// <summary>What the tree and history show before the name: "gRPC" for a gRPC request, "GQL" for a GraphQL one, else the HTTP method. Not stored.</summary>
    [JsonIgnore] public string Badge => Kind == RequestKind.Grpc ? "gRPC" : IsGraphQL ? "GQL" : Method;

    /// <summary>An HTTP request with a GraphQL body: it gets the GraphQL editor (ADR 0094). Not stored.</summary>
    [JsonIgnore] public bool IsGraphQL => Kind == RequestKind.Http && BodyType == BodyType.GraphQL;

    /// <summary>The schema types the query uses, as SDL, while the tab knows the schema: context for the AI prompts. Neither stored nor copied.</summary>
    [JsonIgnore] public string? GraphQLTypes { get; set; }

    public string Url { get; set; } = "";
    public ObservableCollection<KeyValue> Params { get; set; } = new();

    /// <summary>Values for the URL's <c>/:name</c> segments (ADR 0025), kept in step with the URL by the editor.</summary>
    [JsonIgnore] public ObservableCollection<KeyValue> PathVariables { get; set; } = new();

    /// <summary>
    /// <see cref="PathVariables"/> as stored: left out while empty, so requests without path variables serialize - and
    /// hash - exactly as before, and a shared collection does not look edited.
    /// </summary>
    [JsonPropertyName("PathVariables"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObservableCollection<KeyValue>? StoredPathVariables
    {
        get => PathVariables.Count == 0 ? null : PathVariables;
        set => PathVariables = value ?? new();
    }

    public ObservableCollection<KeyValue> Headers { get; set; } = new();
    public string Body { get; set; } = "";
    public BodyType BodyType { get; set; } = BodyType.Raw;
    /// <summary>Language of the raw body; picks its Content-Type.</summary>
    public RawLanguage RawLanguage { get; set; } = RawLanguage.Auto;
    /// <summary>Fields sent when <see cref="BodyType"/> is UrlEncoded. Kept apart from <see cref="FormDataFields"/> so switching type loses nothing.</summary>
    public ObservableCollection<KeyValue> UrlEncodedFields { get; set; } = new();
    public ObservableCollection<FormField> FormDataFields { get; set; } = new();
    string? graphQLQuery, graphQLVariables, binaryFilePath;

    /// <summary>GraphQL query sent when <see cref="BodyType"/> is GraphQL. Null when empty so non-GraphQL requests hash identically.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GraphQLQuery { get => graphQLQuery; set => graphQLQuery = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>GraphQL variables JSON sent when <see cref="BodyType"/> is GraphQL. Null when empty so non-GraphQL requests hash identically.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GraphQLVariables { get => graphQLVariables; set => graphQLVariables = string.IsNullOrEmpty(value) ? null : value; }

    string? graphQLOperation, graphQLSchemaSource, graphQLSubscriptionUrl, graphQLConnectionParams;

    /// <summary>The operation to run when the query holds several (<c>operationName</c>, ADR 0094). Null when empty.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GraphQLOperation { get => graphQLOperation; set => graphQLOperation = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>Where the GraphQL schema comes from: a file path or an http(s) URL; null asks the server by introspection (ADR 0094).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GraphQLSchemaSource { get => graphQLSchemaSource; set => graphQLSchemaSource = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>Files uploaded with a GraphQL request: Key is the variable's path (<c>input.avatar</c>), Value the file (ADR 0094).</summary>
    [JsonIgnore] public ObservableCollection<FormField> GraphQLFiles { get; set; } = new();

    /// <summary><see cref="GraphQLFiles"/> as stored: left out while empty, so other requests hash as before.</summary>
    [JsonPropertyName("GraphQLFiles"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObservableCollection<FormField>? StoredGraphQLFiles
    {
        get => GraphQLFiles.Count == 0 ? null : GraphQLFiles;
        set => GraphQLFiles = value ?? new();
    }

    /// <summary>Sends the query's hash first and the query only when the server does not know it (automatic persisted queries, ADR 0094).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GraphQLPersisted { get; set; }

    /// <summary>How a subscription connects (ADR 0094). Not stored while Auto.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public GraphQLTransport GraphQLTransport { get; set; }

    /// <summary>The URL subscriptions connect to when it is not the request's own (ADR 0094). Null when empty.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GraphQLSubscriptionUrl { get => graphQLSubscriptionUrl; set => graphQLSubscriptionUrl = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>
    /// The <c>connection_init</c> payload of a WebSocket subscription as JSON (ADR 0094). It usually carries a token, so it
    /// is encrypted when saved and never synced, like an auth secret.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GraphQLConnectionParams { get => graphQLConnectionParams; set => graphQLConnectionParams = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>File path sent raw when <see cref="BodyType"/> is Binary. Null when empty so non-Binary requests hash identically.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BinaryFilePath { get => binaryFilePath; set => binaryFilePath = string.IsNullOrEmpty(value) ? null : value; }
    /// <summary>A new request inherits from its folder or collection, as in Postman (ADR 0036); a stored one keeps the type it was saved with.</summary>
    public AuthDef Auth { get; set; } = new() { Type = AuthType.Inherit };
    string? preRequestScript, postResponseScript, documentation;

    /// <summary>
    /// JavaScript run before the request is sent (ADR 0035). Null when empty and then not stored, so requests without
    /// scripts serialize and hash as before. Shared with the request.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreRequestScript { get => preRequestScript; set => preRequestScript = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>JavaScript run after the response arrives (Postman's Tests tab). Stored like <see cref="PreRequestScript"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PostResponseScript { get => postResponseScript; set => postResponseScript = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>Markdown documentation for this request (ADR 0087). Null when empty so requests without docs hash identically.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Documentation { get => documentation; set => documentation = string.IsNullOrEmpty(value) ? null : value; }

    /// <summary>Overrides the global <see cref="RequestSettings.TimeoutSeconds"/> for this request; null uses it (ADR 0086). Not stored while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TimeoutSeconds { get; set; }

    /// <summary>Overrides the global <see cref="RequestSettings.FollowRedirects"/>; null uses it (ADR 0086).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? FollowRedirects { get; set; }

    /// <summary>Overrides the global <see cref="RequestSettings.VerifyTls"/>; null uses it (ADR 0086).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? VerifyTls { get; set; }

    /// <summary>Responses kept with a stored request. Not part of the editable working copy (see <see cref="Clone"/>).</summary>
    public ObservableCollection<SavedResponse> SavedResponses { get; set; } = new();

    /// <summary>
    /// Deep copy of the editable parts, so editing a request never mutates the saved one until it is saved.
    /// Saved responses belong to the stored request and are not copied.
    /// </summary>
    public RequestDef Clone()
    {
        var copy = new RequestDef
        {
            Name = Name,
            Id = Id,
            Revision = Revision,
            SyncedHash = SyncedHash,
            FolderId = FolderId,
            CollectionId = CollectionId,
            Kind = Kind,
            GrpcMethod = GrpcMethod,
            GrpcMessage = GrpcMessage,
            GrpcDescriptorSet = GrpcDescriptorSet,
            Method = Method,
            Url = Url,
            Body = Body,
            BodyType = BodyType,
            RawLanguage = RawLanguage,
            GraphQLQuery = GraphQLQuery,
            GraphQLVariables = GraphQLVariables,
            GraphQLOperation = GraphQLOperation,
            GraphQLSchemaSource = GraphQLSchemaSource,
            GraphQLPersisted = GraphQLPersisted,
            GraphQLTransport = GraphQLTransport,
            GraphQLSubscriptionUrl = GraphQLSubscriptionUrl,
            GraphQLConnectionParams = GraphQLConnectionParams,
            BinaryFilePath = BinaryFilePath,
            PreRequestScript = PreRequestScript,
            PostResponseScript = PostResponseScript,
            Documentation = Documentation,
            Auth = Auth?.Clone() ?? new() { Type = AuthType.Inherit },
            TimeoutSeconds = TimeoutSeconds,
            FollowRedirects = FollowRedirects,
            VerifyTls = VerifyTls,
            SavedResponses = new(),
            Extra = Extra == null ? null : new(Extra),
        };

        foreach (var p in Params)
            copy.Params.Add(new KeyValue { Key = p.Key, Value = p.Value, Enabled = p.Enabled, Description = p.Description });

        foreach (var p in PathVariables)
            copy.PathVariables.Add(new KeyValue { Key = p.Key, Value = p.Value, Enabled = p.Enabled, Description = p.Description });

        foreach (var h in Headers)
            copy.Headers.Add(new KeyValue { Key = h.Key, Value = h.Value, Enabled = h.Enabled, Description = h.Description });

        foreach (var u in UrlEncodedFields)
            copy.UrlEncodedFields.Add(new KeyValue { Key = u.Key, Value = u.Value, Enabled = u.Enabled, Description = u.Description });

        foreach (var f in FormDataFields)
            copy.FormDataFields.Add(new FormField { Key = f.Key, Value = f.Value, Enabled = f.Enabled, IsFile = f.IsFile, Description = f.Description });

        foreach (var f in GraphQLFiles)
            copy.GraphQLFiles.Add(new FormField { Key = f.Key, Value = f.Value, Enabled = f.Enabled, IsFile = f.IsFile, Description = f.Description });

        return copy;
    }

    /// <summary>Independent deep copy including saved responses (unlike <see cref="Clone"/>, which is the editable working copy).</summary>
    public RequestDef Duplicate()
    {
        var copy = Clone();
        copy.ResetIdentity();
        foreach (var s in SavedResponses)
        {
            copy.SavedResponses.Add(new SavedResponse
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = s.Name,
                Status = s.Status,
                Reason = s.Reason,
                ElapsedMs = s.ElapsedMs,
                SizeBytes = s.SizeBytes,
                Headers = s.Headers,
                Body = s.Body,
                SavedAt = s.SavedAt,
            });
        }
        return copy;
    }

    /// <summary>Gives this request a new identity (new id, never synced), e.g. after a move or a Save as, so it is not mistaken for the original.</summary>
    public void ResetIdentity()
    {
        Id = Guid.NewGuid().ToString("N");
        Revision = 0;
        SyncedHash = "";
    }

    /// <summary>Takes over the content of <paramref name="o"/> in place, so anything holding this instance (tabs, the tree) stays linked. Identity and sync fields are left alone.</summary>
    public void CopyFrom(RequestDef o)
    {
        Name = o.Name;
        FolderId = o.FolderId;
        CollectionId = o.CollectionId;
        Kind = o.Kind;
        GrpcMethod = o.GrpcMethod;
        GrpcMessage = o.GrpcMessage;
        GrpcDescriptorSet = o.GrpcDescriptorSet;
        Method = o.Method;
        Url = o.Url;
        Params = o.Params;
        PathVariables = o.PathVariables;
        Headers = o.Headers;
        Body = o.Body;
        BodyType = o.BodyType;
        RawLanguage = o.RawLanguage;
        GraphQLQuery = o.GraphQLQuery;
        GraphQLVariables = o.GraphQLVariables;
        GraphQLOperation = o.GraphQLOperation;
        GraphQLSchemaSource = o.GraphQLSchemaSource;
        GraphQLPersisted = o.GraphQLPersisted;
        GraphQLTransport = o.GraphQLTransport;
        GraphQLSubscriptionUrl = o.GraphQLSubscriptionUrl;
        GraphQLConnectionParams = o.GraphQLConnectionParams;
        GraphQLFiles = o.GraphQLFiles;
        BinaryFilePath = o.BinaryFilePath;
        UrlEncodedFields = o.UrlEncodedFields;
        FormDataFields = o.FormDataFields;
        Auth = o.Auth;
        PreRequestScript = o.PreRequestScript;
        PostResponseScript = o.PostResponseScript;
        Documentation = o.Documentation;
        TimeoutSeconds = o.TimeoutSeconds;
        FollowRedirects = o.FollowRedirects;
        VerifyTls = o.VerifyTls;
        SavedResponses = o.SavedResponses;
        Extra = o.Extra;
        PropertyChanged?.Invoke(this, new(string.Empty)); // the tree shows Method too
    }

    /// <summary>Hash of everything that is shared (sync bookkeeping excluded).</summary>
    public string ContentHash() =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, HashedShape)));

    /// <summary>
    /// What <see cref="ContentHash"/> covers: what sync sends (ADR 0082), so the auth without its secrets and no saved
    /// responses (an empty list, so a request without any hashes as before).
    /// </summary>
    static readonly ObservableCollection<SavedResponse> NoResponses = new();

    static readonly JsonSerializerOptions HashedShape = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                type =>
                {
                    if (type.Type == typeof(RequestDef))
                    {
                        foreach (var prop in type.Properties)
                        {
                            if (prop.Name == nameof(Revision)) prop.Get = _ => 0L;
                            else if (prop.Name == nameof(SyncedHash)) prop.Get = _ => string.Empty;
                            else if (prop.Name == nameof(Auth)) prop.Get = o => SyncSecrets.Blank(((RequestDef)o).Auth);
                            else if (prop.Name == nameof(SavedResponses)) prop.Get = _ => NoResponses;
                        }
                        for (var i = type.Properties.Count - 1; i >= 0; i--)
                            if (type.Properties[i].Name is nameof(ChangedBy) or nameof(GraphQLConnectionParams)) type.Properties.RemoveAt(i); // a local marker and a secret, not content
                    }
                },
            },
        },
    };

    public override string ToString() => string.IsNullOrEmpty(Name) ? $"{Method} {Url}" : Name;
}
