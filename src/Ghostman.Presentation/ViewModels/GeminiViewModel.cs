using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Ai;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>AI assistant powered by the Gemini Interactions API: explains responses, generates tests, and builds requests.</summary>
public partial class GeminiViewModel : ObservableObject
{
    readonly RequestSettings settings;
    readonly Func<RequestTabViewModel> getActiveTab;
    readonly IGeminiClient client;

    [ObservableProperty]
    string prompt = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    string resultText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    string errorMessage = "";

    [ObservableProperty]
    string statusText = "Ask Gemini to explain a response, generate gm.test(...) assertions, or build a request from a prompt.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    bool isBusy;

    [ObservableProperty]
    bool canInsertTests;

    public GeminiViewModel(RequestSettings settings, Func<RequestTabViewModel> getActiveTab, IGeminiClient? client = null)
    {
        this.settings = settings;
        this.getActiveTab = getActiveTab;
        this.client = client ?? new GeminiClient();

        ExplainResponseCommand = new(ExplainResponseAsync);
        GenerateTestsCommand = new(GenerateTestsAsync);
        InsertTestsCommand = new(InsertTests);
        BuildRequestCommand = new(BuildRequestAsync);
        CopyResultCommand = new(() => { if (HasResult) CopyToClipboard?.Invoke(ResultText); });
        ClearCommand = new(Clear);
    }

    public bool IsNotBusy => !IsBusy;
    public bool HasResult => !string.IsNullOrWhiteSpace(ResultText);
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasApiKey => !string.IsNullOrEmpty(GeminiClient.ResolveApiKey(settings));

    public static IReadOnlyList<string> Models => GeminiClient.SupportedModels;

    public string SelectedModel
    {
        get => string.IsNullOrWhiteSpace(settings.GeminiModel) ? GeminiClient.DefaultModel : settings.GeminiModel;
        set
        {
            if (settings.GeminiModel == value) return;
            settings.GeminiModel = string.IsNullOrWhiteSpace(value) ? GeminiClient.DefaultModel : value;
            OnPropertyChanged();
        }
    }

    public Action<string>? CopyToClipboard { get; set; }

    public AsyncRelayCommand ExplainResponseCommand { get; }
    public AsyncRelayCommand GenerateTestsCommand { get; }
    public RelayCommand InsertTestsCommand { get; }
    public AsyncRelayCommand BuildRequestCommand { get; }
    public RelayCommand CopyResultCommand { get; }
    public RelayCommand ClearCommand { get; }

    public void RefreshApiKeyState() => OnPropertyChanged(nameof(HasApiKey));

    async Task ExplainResponseAsync()
    {
        var tab = getActiveTab();
        if (tab.Response.Last is not { } response)
        {
            ErrorMessage = "Send a request first so Gemini has a response to explain.";
            return;
        }

        await RunAsync("Explaining response...", async ct =>
        {
            CanInsertTests = false;
            var apiKey = GeminiClient.ResolveApiKey(settings);
            ResultText = await client.ExplainResponseAsync(tab.Editor.Request, response, Prompt, apiKey, SelectedModel, ct);
            StatusText = $"Explained using {SelectedModel}.";
        });
    }

    async Task GenerateTestsAsync()
    {
        var tab = getActiveTab();
        if (tab.Response.Last is not { } response)
        {
            ErrorMessage = "Send a request first so Gemini has a response to generate tests from.";
            return;
        }

        await RunAsync("Generating Post-response tests...", async ct =>
        {
            var apiKey = GeminiClient.ResolveApiKey(settings);
            ResultText = await client.GenerateTestsAsync(tab.Editor.Request, response, apiKey, SelectedModel, ct);
            CanInsertTests = !string.IsNullOrWhiteSpace(ResultText);
            StatusText = $"Generated tests using {SelectedModel}. Click 'Insert into Post-response' to apply.";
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

        await RunAsync("Building request...", async ct =>
        {
            CanInsertTests = false;
            var apiKey = GeminiClient.ResolveApiKey(settings);
            var generated = await client.BuildRequestFromPromptAsync(Prompt, apiKey, SelectedModel, ct);
            ApplyGeneratedRequest(getActiveTab().Editor, generated);
            ResultText = $"Built {generated.Method} {generated.Url}" +
                         (generated.Headers.Count > 0 ? $"\nHeaders: {generated.Headers.Count}" : "") +
                         (!string.IsNullOrWhiteSpace(generated.Body) ? $"\nBody ({generated.RawLanguage}):\n{generated.Body}" : "");
            StatusText = $"Applied generated request using {SelectedModel}.";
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
        StatusText = "Ask Gemini to explain a response, generate gm.test(...) assertions, or build a request from a prompt.";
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
            StatusText = "Gemini request failed.";
        }
        finally
        {
            IsBusy = false;
            RefreshApiKeyState();
        }
    }
}
