using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Grpc;
using Ghostman.Core.Models;
using Google.Protobuf.Reflection;

namespace Ghostman.ViewModels;

/// <summary>
/// What a gRPC tab needs from the app (ADR 0080): variables, settings, files, history, the shared schema cache, and
/// the auth the request is sent with (its own, or inherited from its folder or collection).
/// </summary>
public sealed record GrpcHost(
    Func<string, string> Resolve,
    Func<RequestDef, RequestSettings> Settings,
    Func<string, byte[]> ReadFile,
    Func<Task<string?>> AskDescriptorSetPathAsync,
    Dictionary<string, GrpcSchema> SchemaCache,
    Action<RequestDef>? Sent = null,
    Func<RequestDef, AuthDef>? EffectiveAuth = null);

/// <summary>
/// One gRPC request tab (ADR 0080): server URL, schema (reflection or a descriptor set), method, metadata and a JSON
/// message; Invoke runs the call and shows the response messages, metadata, trailers and status. Client and
/// bidirectional streaming keep the call open so more messages can be sent before End stream. Edits go straight into
/// <see cref="Request"/>, the tab's working copy.
/// </summary>
public sealed partial class GrpcViewModel : ObservableObject, IDisposable
{
    readonly GrpcHost host;
    GrpcSchema? schema;
    GrpcCall? call;
    CancellationTokenSource? cts;
    bool streamOpen;

    public GrpcViewModel(RequestDef request, GrpcHost host)
    {
        Request = request;
        this.host = host;
        if (request.GrpcMethod != null) Methods.Add(request.GrpcMethod);
        LoadSchemaCommand = new(() => LoadSchemaAsync(refresh: true), () => !IsLoadingSchema);
        ChooseDescriptorSetCommand = new(ChooseDescriptorSetAsync);
        UseReflectionCommand = new(() => SetDescriptorSet(null), () => Request.GrpcDescriptorSet != null);
        ExampleMessageCommand = new(ExampleMessageAsync);
        InvokeCommand = new(InvokeAsync, () => call == null);
        SendMessageCommand = new(SendMessageAsync, () => streamOpen);
        EndStreamCommand = new(EndStreamAsync, () => streamOpen);
        CancelCommand = new(() => cts?.Cancel(), () => call != null);
        request.Auth.PropertyChanged += OnAuthChanged;
    }

    void OnAuthChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPropertyChanged(nameof(AuthWarning));

    public RequestDef Request { get; }

    public string Url
    {
        get => Request.Url;
        set { if (Request.Url != value) { Request.Url = value; OnPropertyChanged(); } }
    }

    public string Message
    {
        get => Request.GrpcMessage ?? "";
        set { if (Message != value) { Request.GrpcMessage = value; OnPropertyChanged(); } }
    }

    /// <summary>Metadata sent with the call: the request's header rows.</summary>
    public ObservableCollection<KeyValue> Metadata => Request.Headers;

    /// <summary>Why the auth the request is sent with cannot go over gRPC (OAuth 1.0, AWS, query string...); null when it can.</summary>
    public string? AuthWarning => GrpcAuth.Metadata(EffectiveAuth(), text => text).Error;

    /// <summary>Where the schema comes from, for the view.</summary>
    public string SchemaSource => Request.GrpcDescriptorSet is { } path ? Path.GetFileName(path) : "Server reflection";

    /// <summary>Every method of the loaded schema as <c>package.Service/Method</c>; before loading, the saved one.</summary>
    public ObservableCollection<string> Methods { get; } = new();

    public string? SelectedMethod
    {
        get => Request.GrpcMethod;
        set
        {
            if (Request.GrpcMethod == value) return;
            Request.GrpcMethod = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MethodKind));
        }
    }

    /// <summary>The selected method's call kind, once the schema is loaded.</summary>
    public string MethodKind => Descriptor() switch
    {
        null => "",
        { IsClientStreaming: true, IsServerStreaming: true } => "Bidirectional streaming",
        { IsClientStreaming: true } => "Client streaming",
        { IsServerStreaming: true } => "Server streaming",
        _ => "Unary",
    };

    [ObservableProperty] string schemaStatus = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(LoadSchemaCommand))] bool isLoadingSchema;

    /// <summary>Response messages as JSON, in arrival order.</summary>
    public ObservableCollection<string> Responses { get; } = new();
    public ObservableCollection<KeyValue> ResponseMetadata { get; } = new();
    public ObservableCollection<KeyValue> Trailers { get; } = new();
    [ObservableProperty] string status = "";
    [ObservableProperty] bool isError;

    public bool IsCalling => call != null;
    public bool IsStreamOpen => streamOpen;

    public AsyncRelayCommand LoadSchemaCommand { get; }
    public AsyncRelayCommand ChooseDescriptorSetCommand { get; }
    public RelayCommand UseReflectionCommand { get; }
    public AsyncRelayCommand ExampleMessageCommand { get; }
    public AsyncRelayCommand InvokeCommand { get; }
    public AsyncRelayCommand SendMessageCommand { get; }
    public AsyncRelayCommand EndStreamCommand { get; }
    public RelayCommand CancelCommand { get; }

    MethodDescriptor? Descriptor() => schema == null || SelectedMethod == null ? null : schema.FindMethod(SelectedMethod);

    string CacheKey() => Request.GrpcDescriptorSet is { } path ? $"file:{path}" : $"reflection:{host.Resolve(Url).Trim()}";

    AuthDef EffectiveAuth() => host.EffectiveAuth?.Invoke(Request) ?? Request.Auth;

    /// <summary>
    /// What goes out with the call and with reflection: the metadata rows, then the auth's entries, which replace a row
    /// of the same name (as the HTTP auth replaces an Authorization header); or why the auth cannot be sent.
    /// </summary>
    (IReadOnlyList<KeyValue> Metadata, string? Error) CallMetadata()
    {
        var (auth, error) = GrpcAuth.Metadata(EffectiveAuth(), host.Resolve);
        if (error != null) return ([], error);
        var rows = Metadata.Where(m => m.Enabled)
            .Select(m => new KeyValue { Key = host.Resolve(m.Key), Value = host.Resolve(m.Value) })
            .Where(m => !auth.Any(a => a.Key.Equals(m.Key.Trim(), StringComparison.OrdinalIgnoreCase)));
        return ([.. rows, .. auth], null);
    }

    /// <summary>Loads the schema (from the cache unless <paramref name="refresh"/>); false and a status when it cannot.</summary>
    async Task<bool> LoadSchemaAsync(bool refresh)
    {
        var key = CacheKey();
        if (!refresh && host.SchemaCache.TryGetValue(key, out var cached)) return Use(cached);
        IsLoadingSchema = true;
        SchemaStatus = "Loading schema...";
        var settings = host.Settings(Request);
        // A server that accepts the connection but never answers must not leave the tab loading forever.
        var wait = TimeSpan.FromSeconds(settings.TimeoutSeconds > 0 ? settings.TimeoutSeconds : 30);
        using var timeout = new CancellationTokenSource(wait);
        try
        {
            GrpcSchema loaded;
            if (Request.GrpcDescriptorSet is { } path) loaded = GrpcSchema.FromDescriptorSet(host.ReadFile(path));
            else
            {
                var (metadata, authError) = CallMetadata();   // servers that guard reflection want the same auth
                if (authError != null) return SchemaFailed(authError);
                loaded = await GrpcSchema.FromReflectionAsync(host.Resolve(Url), metadata, settings, timeout.Token);
            }
            host.SchemaCache[key] = loaded;
            return Use(loaded);
        }
        catch (Exception) when (timeout.IsCancellationRequested)
        {
            return SchemaFailed($"Could not load the schema: no answer within {wait.TotalSeconds:0} s");
        }
        catch (Exception e) when (e is FormatException or UnauthorizedAccessException or global::Grpc.Core.RpcException || GrpcCaller.IsSetupError(e))
        {
            return SchemaFailed(e is global::Grpc.Core.RpcException rpc
                ? $"Could not load the schema: {rpc.StatusCode} {rpc.Status.Detail}"
                : $"Could not load the schema: {e.Message}");
        }
        finally { IsLoadingSchema = false; }
    }

    bool SchemaFailed(string status)
    {
        schema = null;
        SchemaStatus = status;
        OnPropertyChanged(nameof(MethodKind));
        return false;
    }

    bool Use(GrpcSchema loaded)
    {
        schema = loaded;
        var selected = SelectedMethod;
        Methods.Clear();
        foreach (var method in loaded.Services.SelectMany(s => s.Methods)) Methods.Add(GrpcSchema.NameOf(method));
        if (selected == null || !Methods.Contains(selected)) SelectedMethod = Methods.FirstOrDefault();
        else OnPropertyChanged(nameof(SelectedMethod));
        SchemaStatus = Methods.Count == 0 ? "The schema has no services." : $"{Methods.Count} method{(Methods.Count == 1 ? "" : "s")}";
        OnPropertyChanged(nameof(MethodKind));
        return true;
    }

    async Task ChooseDescriptorSetAsync()
    {
        if (await host.AskDescriptorSetPathAsync() is { } path) SetDescriptorSet(path);
    }

    void SetDescriptorSet(string? path)
    {
        Request.GrpcDescriptorSet = path;
        schema = null;
        OnPropertyChanged(nameof(SchemaSource));
        UseReflectionCommand.NotifyCanExecuteChanged();
        SchemaStatus = "";
    }

    async Task ExampleMessageAsync()
    {
        if (schema == null && !await LoadSchemaAsync(refresh: false)) return;
        if (Descriptor() is { } method) Message = DynamicProtoCodec.Example(method.InputType);
    }

    async Task InvokeAsync()
    {
        if (AuthWarning is { } refused) { Show(refused, error: true); return; }   // before the schema, which would fail the same way
        if (schema == null && !await LoadSchemaAsync(refresh: false)) { Show(SchemaStatus, error: true); return; }
        if (Descriptor() is not { } method) { Show("Choose a method.", error: true); return; }
        var (metadata, authError) = CallMetadata();
        if (authError != null) { Show(authError, error: true); return; }

        Responses.Clear();
        ResponseMetadata.Clear();
        Trailers.Clear();
        var settings = host.Settings(Request);
        // A deadline only for calls that do not wait on the user (client and bidirectional streams stay open until End stream).
        TimeSpan? timeout = !method.IsClientStreaming && settings.TimeoutSeconds > 0 ? TimeSpan.FromSeconds(settings.TimeoutSeconds) : null;
        cts = new CancellationTokenSource();
        GrpcCall started;
        try { started = GrpcCaller.Start(host.Resolve(Url), method, metadata, settings, timeout, cts.Token); }
        catch (Exception e) when (GrpcCaller.IsSetupError(e)) { Show(e.Message, error: true); Reset(); return; }
        call = started;
        Show("Calling...", error: false);
        CallStateChanged();
        try
        {
            if (await started.SendAsync(host.Resolve(Message)) is { } error) { Show(error, error: true); return; }
            if (method.IsClientStreaming) SetStreamOpen(true);
            else await started.CompleteAsync();
            await foreach (var message in started.ReadAllAsync()) Responses.Add(message);
            var result = await started.FinishAsync(Responses.ToList());
            foreach (var (key, value) in result.Headers) ResponseMetadata.Add(new KeyValue { Key = key, Value = value });
            foreach (var (key, value) in result.Trailers) Trailers.Add(new KeyValue { Key = key, Value = value });
            var detail = result.Detail == "" ? "" : $": {result.Detail}";
            Show($"{result.Status}{detail} · {result.ElapsedMs} ms", error: result.Status != global::Grpc.Core.StatusCode.OK);
            host.Sent?.Invoke(Request.Clone());
        }
        finally
        {
            await started.DisposeAsync();
            Reset();
        }
    }

    async Task SendMessageAsync()
    {
        if (call == null) return;
        if (await call.SendAsync(host.Resolve(Message)) is { } error) Show(error, error: true);
    }

    async Task EndStreamAsync()
    {
        SetStreamOpen(false);
        if (call != null) await call.CompleteAsync();
    }

    void Show(string text, bool error)
    {
        Status = text;
        IsError = error;
    }

    void SetStreamOpen(bool open)
    {
        streamOpen = open;
        OnPropertyChanged(nameof(IsStreamOpen));
        SendMessageCommand.NotifyCanExecuteChanged();
        EndStreamCommand.NotifyCanExecuteChanged();
    }

    void Reset()
    {
        call = null;
        cts?.Dispose();
        cts = null;
        SetStreamOpen(false);
        CallStateChanged();
    }

    void CallStateChanged()
    {
        OnPropertyChanged(nameof(IsCalling));
        InvokeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Ends a call still running when the tab closes.</summary>
    public void Dispose()
    {
        Request.Auth.PropertyChanged -= OnAuthChanged;
        cts?.Cancel();
    }
}
