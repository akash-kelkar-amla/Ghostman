using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Ai;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>
/// AI assistant ViewModel supporting HTTP API providers (Gemini, OpenAI, Anthropic, Ollama, OpenAI-compatible)
/// and local CLI coding agents (Claude Code, Gemini CLI, Codex, Custom CLI) (ADR 0093).
/// </summary>
public partial class GeminiViewModel : ObservableObject
{
    readonly RequestSettings settings;
    readonly Func<RequestTabViewModel> getActiveTab;
    readonly IGeminiClient client;
    readonly IAiClient? aiClient;
    readonly IAiProviderFactory? providerFactory;
    readonly IAiCliRunner cliRunner;

    [ObservableProperty]
    string prompt = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    string resultText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    string errorMessage = "";

    [ObservableProperty]
    string statusText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(TestConnectionCommand))]
    bool isBusy;

    [ObservableProperty]
    bool canInsertTests;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestStatus))]
    [NotifyPropertyChangedFor(nameof(TestFailed))]
    string testStatusText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestFailed))]
    bool testSucceeded;

    public GeminiViewModel(
        RequestSettings settings,
        Func<RequestTabViewModel> getActiveTab,
        IGeminiClient? client = null,
        IAiClient? aiClient = null,
        IAiProviderFactory? providerFactory = null,
        IAiCliRunner? cliRunner = null)
    {
        this.settings = settings;
        this.getActiveTab = getActiveTab;
        this.client = client ?? new GeminiClient();
        this.aiClient = aiClient;
        this.providerFactory = providerFactory;
        this.cliRunner = cliRunner ?? ProcessAiCliRunner.Instance;

        this.settings.Ai ??= new AiSettings();
        this.settings.Ai.MigrateFromLegacyGemini(this.settings);

        StatusText = DefaultStatusText();

        ExplainResponseCommand = new(ExplainResponseAsync);
        GenerateTestsCommand = new(GenerateTestsAsync);
        InsertTestsCommand = new(InsertTests);
        BuildRequestCommand = new(BuildRequestAsync);
        TestConnectionCommand = new(TestConnectionAsync, () => IsNotBusy);
        CopyResultCommand = new(() => { if (HasResult) CopyToClipboard?.Invoke(ResultText); });
        ClearCommand = new(Clear);
    }

    public bool IsNotBusy => !IsBusy;
    public bool HasResult => !string.IsNullOrWhiteSpace(ResultText);
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasTestStatus => !string.IsNullOrWhiteSpace(TestStatusText);
    public bool TestFailed => HasTestStatus && !TestSucceeded;

    public IReadOnlyList<AiProviderDescriptor> Providers => providerFactory?.SupportedProviders ?? AiProviderFactory.Catalog;

    public AiProviderKind SelectedProvider
    {
        get => settings.Ai.ActiveProvider;
        set
        {
            if (settings.Ai.ActiveProvider == value) return;
            settings.Ai.ActiveProvider = value;
            TestStatusText = "";
            ErrorMessage = "";
            if (!IsBusy) StatusText = DefaultStatusText();
            NotifyProviderChanged();
        }
    }

    public AiProviderDescriptor SelectedProviderInfo => AiProviderFactory.Describe(SelectedProvider);
    public string ProviderDisplayName => SelectedProviderInfo.DisplayName;
    public bool IsCliProvider => SelectedProviderInfo.IsCliAgent;
    public bool IsApiProvider => !SelectedProviderInfo.IsCliAgent;
    public bool RequiresApiKey => SelectedProviderInfo.RequiresApiKey;
    public bool SupportsBaseUrl => SelectedProviderInfo.SupportsBaseUrl;
    public string DefaultBaseUrlWatermark => string.IsNullOrWhiteSpace(SelectedProviderInfo.DefaultBaseUrl)
        ? "https://your-endpoint/v1"
        : SelectedProviderInfo.DefaultBaseUrl;

    public bool HasApiKey => !IsApiProvider || !RequiresApiKey || !string.IsNullOrEmpty(ResolveActiveApiKey());

    public string ApiKey
    {
        get
        {
            var cfg = settings.Ai.Get(SelectedProvider);
            if (!string.IsNullOrEmpty(cfg?.ApiKey)) return cfg.ApiKey;
            return SelectedProvider == AiProviderKind.Gemini ? settings.GeminiApiKey : "";
        }
        set
        {
            var normalized = value ?? "";
            settings.Ai.GetOrCreate(SelectedProvider).ApiKey = normalized;
            if (SelectedProvider == AiProviderKind.Gemini)
                settings.GeminiApiKey = normalized;
            TestStatusText = "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasApiKey));
        }
    }

    public string ApiKeyHelpText => string.IsNullOrEmpty(SelectedProviderInfo.ApiKeyEnvVar)
        ? "Stored encrypted on this device. Optional if your endpoint does not require authentication."
        : $"Stored encrypted on this device. Leave blank to use the {SelectedProviderInfo.ApiKeyEnvVar} environment variable.";

    public IReadOnlyList<string> Models => SelectedProviderInfo.DefaultModels;
    public bool HasPresetModels => Models.Count > 0;

    public string SelectedModel
    {
        get
        {
            var cfg = settings.Ai.Get(SelectedProvider);
            if (!string.IsNullOrWhiteSpace(cfg?.Model)) return cfg.Model;
            if (SelectedProvider == AiProviderKind.Gemini && !string.IsNullOrWhiteSpace(settings.GeminiModel))
                return settings.GeminiModel;
            return SelectedProviderInfo.DefaultModel;
        }
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? SelectedProviderInfo.DefaultModel : value.Trim();
            settings.Ai.GetOrCreate(SelectedProvider).Model = normalized;
            if (SelectedProvider == AiProviderKind.Gemini)
                settings.GeminiModel = string.IsNullOrWhiteSpace(normalized) ? GeminiClient.DefaultModel : normalized;
            TestStatusText = "";
            OnPropertyChanged();
        }
    }

    public string BaseUrl
    {
        get => settings.Ai.Get(SelectedProvider)?.BaseUrl ?? "";
        set
        {
            settings.Ai.GetOrCreate(SelectedProvider).BaseUrl = value?.Trim() ?? "";
            TestStatusText = "";
            OnPropertyChanged();
        }
    }

    public string ExecutablePath
    {
        get => settings.Ai.Get(SelectedProvider)?.ExecutablePath ?? "";
        set
        {
            settings.Ai.GetOrCreate(SelectedProvider).ExecutablePath = value?.Trim() ?? "";
            TestStatusText = "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(CliDetectionStatus));
            OnPropertyChanged(nameof(IsCliFound));
        }
    }

    public string ExtraArgs
    {
        get => settings.Ai.Get(SelectedProvider)?.ExtraArgs ?? "";
        set
        {
            settings.Ai.GetOrCreate(SelectedProvider).ExtraArgs = value ?? "";
            TestStatusText = "";
            OnPropertyChanged();
        }
    }

    public string? DetectedCliPath
    {
        get
        {
            if (!IsCliProvider) return null;
            if (!string.IsNullOrWhiteSpace(ExecutablePath))
                return cliRunner.FindExecutable(ExecutablePath) ?? (File.Exists(ExecutablePath) ? ExecutablePath : null);
            var defaultCmd = CliAgentProvider.DefaultCommandFor(SelectedProvider);
            return string.IsNullOrWhiteSpace(defaultCmd) ? null : cliRunner.FindExecutable(defaultCmd);
        }
    }

    public bool IsCliFound => DetectedCliPath != null;

    public string CliDetectionStatus
    {
        get
        {
            if (!IsCliProvider) return "";
            if (DetectedCliPath is { } path)
                return $"Found at {path}";
            if (SelectedProvider == AiProviderKind.CustomCli && string.IsNullOrWhiteSpace(ExecutablePath))
                return "Enter an executable path below.";
            var target = !string.IsNullOrWhiteSpace(ExecutablePath)
                ? ExecutablePath
                : CliAgentProvider.DefaultCommandFor(SelectedProvider);
            return $"Not found on PATH ('{target}'). Install it or set its path below.";
        }
    }

    public Action<string>? CopyToClipboard { get; set; }

    public AsyncRelayCommand ExplainResponseCommand { get; }
    public AsyncRelayCommand GenerateTestsCommand { get; }
    public RelayCommand InsertTestsCommand { get; }
    public AsyncRelayCommand BuildRequestCommand { get; }
    public AsyncRelayCommand TestConnectionCommand { get; }
    public RelayCommand CopyResultCommand { get; }
    public RelayCommand ClearCommand { get; }

    public void RefreshApiKeyState()
    {
        OnPropertyChanged(nameof(HasApiKey));
        OnPropertyChanged(nameof(CliDetectionStatus));
        OnPropertyChanged(nameof(IsCliFound));
    }

    string DefaultStatusText() =>
        $"Ask {ProviderDisplayName} to explain a response, generate gm.test(...) assertions, or build a request from a prompt.";

    string ResolveActiveApiKey()
    {
        if (providerFactory != null)
            return providerFactory.ResolveApiKey(SelectedProvider, settings);
        return SelectedProvider == AiProviderKind.Gemini ? GeminiClient.ResolveApiKey(settings) : ApiKey.Trim();
    }

    void NotifyProviderChanged()
    {
        OnPropertyChanged(nameof(SelectedProvider));
        OnPropertyChanged(nameof(SelectedProviderInfo));
        OnPropertyChanged(nameof(ProviderDisplayName));
        OnPropertyChanged(nameof(IsCliProvider));
        OnPropertyChanged(nameof(IsApiProvider));
        OnPropertyChanged(nameof(RequiresApiKey));
        OnPropertyChanged(nameof(SupportsBaseUrl));
        OnPropertyChanged(nameof(DefaultBaseUrlWatermark));
        OnPropertyChanged(nameof(HasApiKey));
        OnPropertyChanged(nameof(ApiKey));
        OnPropertyChanged(nameof(ApiKeyHelpText));
        OnPropertyChanged(nameof(Models));
        OnPropertyChanged(nameof(HasPresetModels));
        OnPropertyChanged(nameof(SelectedModel));
        OnPropertyChanged(nameof(BaseUrl));
        OnPropertyChanged(nameof(ExecutablePath));
        OnPropertyChanged(nameof(ExtraArgs));
        OnPropertyChanged(nameof(CliDetectionStatus));
        OnPropertyChanged(nameof(IsCliFound));
    }

    async Task TestConnectionAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        TestStatusText = $"Testing {ProviderDisplayName}...";
        TestSucceeded = false;
        var sw = Stopwatch.StartNew();
        try
        {
            if (aiClient != null)
            {
                await aiClient.TestConnectionAsync(SelectedProvider, settings);
            }
            else
            {
                var apiKey = ResolveActiveApiKey();
                var req = new Core.Models.RequestDef { Method = "GET", Url = "https://example.com" };
                var res = new Core.Http.ResponseResult(200, "OK", 1, 2, "", "OK", null);
                await client.ExplainResponseAsync(req, res, "Reply with OK.", apiKey, SelectedModel);
            }
            sw.Stop();
            TestSucceeded = true;
            TestStatusText = $"Connected to {ProviderDisplayName} ({sw.ElapsedMilliseconds} ms).";
        }
        catch (Exception ex)
        {
            sw.Stop();
            TestSucceeded = false;
            TestStatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
            RefreshApiKeyState();
        }
    }

    async Task ExplainResponseAsync()
    {
        var tab = getActiveTab();
        if (tab.Response.Last is not { } response)
        {
            ErrorMessage = $"Send a request first so {ProviderDisplayName} has a response to explain.";
            return;
        }

        await RunAsync($"Explaining response with {ProviderDisplayName}...", async ct =>
        {
            CanInsertTests = false;
            ResultText = aiClient != null
                ? await aiClient.ExplainResponseAsync(tab.Editor.Request, response, Prompt, settings, ct)
                : await client.ExplainResponseAsync(tab.Editor.Request, response, Prompt, ResolveActiveApiKey(), SelectedModel, ct);
            var label = string.IsNullOrWhiteSpace(SelectedModel) ? ProviderDisplayName : $"{ProviderDisplayName} ({SelectedModel})";
            StatusText = $"Explained using {label}.";
        });
    }

    async Task GenerateTestsAsync()
    {
        var tab = getActiveTab();
        if (tab.Response.Last is not { } response)
        {
            ErrorMessage = $"Send a request first so {ProviderDisplayName} has a response to generate tests from.";
            return;
        }

        await RunAsync($"Generating Post-response tests with {ProviderDisplayName}...", async ct =>
        {
            ResultText = aiClient != null
                ? await aiClient.GenerateTestsAsync(tab.Editor.Request, response, settings, ct)
                : await client.GenerateTestsAsync(tab.Editor.Request, response, ResolveActiveApiKey(), SelectedModel, ct);
            CanInsertTests = !string.IsNullOrWhiteSpace(ResultText);
            var label = string.IsNullOrWhiteSpace(SelectedModel) ? ProviderDisplayName : $"{ProviderDisplayName} ({SelectedModel})";
            StatusText = $"Generated tests using {label}. Click 'Insert into Post-response' to apply.";
        });
    }

    void InsertTests()
    {
        if (string.IsNullOrWhiteSpace(ResultText)) return;
        var editor = getActiveTab().Editor;
        var existing = editor.PostResponseScript.TrimEnd();
        editor.PostResponseScript = string.IsNullOrEmpty(existing)
            ? ResultText.Trim()
            : existing + "\n\n" + ResultText.Trim();
        CanInsertTests = false;
        StatusText = "Inserted generated tests into the Post-response script tab.";
    }

    async Task BuildRequestAsync()
    {
        if (string.IsNullOrWhiteSpace(Prompt))
        {
            ErrorMessage = "Enter a description of the HTTP request in the prompt box first.";
            return;
        }

        await RunAsync($"Building request with {ProviderDisplayName}...", async ct =>
        {
            CanInsertTests = false;
            var generated = aiClient != null
                ? await aiClient.BuildRequestFromPromptAsync(Prompt, settings, ct)
                : await client.BuildRequestFromPromptAsync(Prompt, ResolveActiveApiKey(), SelectedModel, ct);
            ApplyGeneratedRequest(getActiveTab().Editor, generated);
            ResultText = $"Built {generated.Method} {generated.Url}" +
                         (generated.Headers.Count > 0 ? $"\nHeaders: {generated.Headers.Count}" : "") +
                         (!string.IsNullOrWhiteSpace(generated.Body) ? $"\nBody ({generated.RawLanguage}):\n{generated.Body}" : "");
            var label = string.IsNullOrWhiteSpace(SelectedModel) ? ProviderDisplayName : $"{ProviderDisplayName} ({SelectedModel})";
            StatusText = $"Applied generated request using {label}.";
        });
    }

    internal static void ApplyGeneratedRequest(RequestEditorViewModel editor, GeneratedRequest generated)
    {
        if (!string.IsNullOrWhiteSpace(generated.Name)
            && (string.IsNullOrWhiteSpace(editor.Name) || editor.Name == "New request"))
        {
            editor.Name = generated.Name;
        }

        if (!string.IsNullOrWhiteSpace(generated.Method))
            editor.Method = generated.Method;

        if (!string.IsNullOrWhiteSpace(generated.Url))
            editor.Url = generated.Url;

        if (generated.Headers.Count > 0)
        {
            editor.Headers.Clear();
            foreach (var (key, value) in generated.Headers)
                editor.Headers.Add(new KeyValue { Key = key, Value = value, Enabled = true });
        }

        if (!string.IsNullOrEmpty(generated.Body))
        {
            editor.BodyType = BodyType.Raw;
            editor.RawLanguage = generated.RawLanguage;
            editor.Body = generated.Body;
        }
    }

    void Clear()
    {
        ResultText = "";
        ErrorMessage = "";
        CanInsertTests = false;
        StatusText = DefaultStatusText();
    }

    async Task RunAsync(string busyStatus, Func<CancellationToken, Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        ErrorMessage = "";
        StatusText = busyStatus;
        try
        {
            await action(CancellationToken.None);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusText = $"{ProviderDisplayName} request failed.";
        }
        finally
        {
            IsBusy = false;
            RefreshApiKeyState();
        }
    }
}
