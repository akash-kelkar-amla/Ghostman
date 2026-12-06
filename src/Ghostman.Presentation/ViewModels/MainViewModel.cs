using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Ai;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.Core.Updates;
using Ghostman.Core.Variables;

namespace Ghostman.ViewModels;

/// <summary>Wires the feature view models together; holds no feature logic itself.</summary>
public partial class MainViewModel : ObservableObject
{
    readonly AppData data;
    readonly IAppDataStore store;
    readonly RequestExecutor executor;

    public MainViewModel(IAppDataStore store, RequestExecutor executor, ISharingClient? sharingClient = null, ISignIn? signIn = null,
        AccountViewModel? account = null, IUpdateChecker? updateChecker = null, GeminiClient? geminiClient = null)
    {
        Account = account;
        this.store = store;
        this.executor = executor;
        data = store.Load();

        Tabs = new(SendAsync);
        Collections = new(data.Collections);
        History = new(data.History);
        Environments = new(data.Envs, data.ActiveEnvId);
        Variables = new(Environments, data.Globals);
        Sharing = new(data.Collections, sharingClient, signIn, data, store);
        if (account != null)
        {
            Sharing.Membership.SignedIn = account.SignedIn;
            account.CountUnsynced = () => data.Collections.Sum(CollectionSync.Unsynced);
        }
        Cookies = new(executor.Cookies);
        Updates = new(data.Settings, updateChecker);
        Gemini = new(data.Settings, () => Tabs.Selected, geminiClient) { CopyToClipboard = text => SetClipboardText?.Invoke(text) };
        SettingsCommand = new(() => SettingsRequested?.Invoke());
        TogglePaneLayoutCommand = new(() => PaneLayout = IsSideBySide ? Core.Models.PaneLayout.Stacked : Core.Models.PaneLayout.SideBySide);
        CodeCommand = new(() =>
        {
            var tab = Tabs.Selected;
            if (tab.Origin != null) tab.Editor.Request.FolderId = tab.Origin.FolderId;
            CodeRequested?.Invoke(new CodeViewModel(RequestParents.Resolve(CollectionOf(tab), tab.Editor.Request), ScopeOf(tab)));
        });
        RestoreUi();

        Collections.RequestOpened += r => Tabs.Open(r, r);
        Collections.ExampleOpened += (r, example) => Tabs.OpenExample(r, example);
        Collections.ExampleDeleted += OnExampleDeleted;
        History.RequestOpened += r => Tabs.Open(r);
        Collections.SettingsRequested += EditParent;
        Collections.RunRequested += OpenRunner;
        Collections.RequestRenamed += OnRequestRenamed;
        Collections.TreeChanged += FollowSelectedTab;
        Collections.ShareRequested += Sharing.Open;
        Sharing.RequestsUpdated += RefreshTabs;
        Variables.VariablesChanged += () => { foreach (var tab in Tabs.Items) tab.Editor.RefreshVariables(); };

        // Every tab has its own editor and response view; each uses the one file picker and clipboard the view provides.
        foreach (var tab in Tabs.Items) Wire(tab);
        Tabs.Items.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (RequestTabViewModel tab in e.NewItems) Wire(tab);
        };
        Tabs.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(Editor)); OnPropertyChanged(nameof(Response)); FollowSelectedTab(); };
        FollowSelectedTab();

        SaveCommand = new(SaveAsync);
        SaveAsCommand = new(() => SaveAsAsync());
        SaveResponseCommand = new(SaveResponseAsync);
        RenameResponseCommand = new(RenameResponseAsync);
        DeleteResponseCommand = new(DeleteResponse);
        ExportResponseCommand = new(ExportResponseAsync);
        if (store.ReadOnly) readOnlyStart = Fingerprint();
    }

    // A read-only store (a newer or unreadable file kept as it was, ADR 0028) saves nothing. What the session started
    // with, so closing asks only when something was changed that will be lost (#186).
    string? readOnlyStart;

    /// <summary>The user's data and open tabs, without window placement or splitter positions (those are not work).</summary>
    string Fingerprint()
    {
        CaptureUi();
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            data.Collections, data.Envs, data.Globals, data.History, data.Settings, data.Theme,
            ActiveEnvId = Environments.Selected?.Id, data.Ui.Tabs, data.Ui.SelectedTab,
        });
    }

    /// <summary>The message closing shows when a read-only store would lose changes made in this session.</summary>
    public const string ReadOnlyChangesLost =
        "This data file is kept as it was at start-up (Ghostman said why when it started), so the changes made in this session cannot be saved.";

    public TabsViewModel Tabs { get; }
    public CollectionsViewModel Collections { get; }
    public HistoryViewModel History { get; }
    public EnvironmentsViewModel Environments { get; }
    /// <summary>What {{variables}} the selected tab can use: environment, its collection, globals (ADR 0024).</summary>
    public VariablesViewModel Variables { get; }
    public SharingViewModel Sharing { get; }
    /// <summary>Profiles and moving between them (ADR 0034); null when GHOSTMAN_DATA names the data file.</summary>
    public AccountViewModel? Account { get; }
    public CookiesViewModel Cookies { get; }
    public UpdatesViewModel Updates { get; }
    public GeminiViewModel Gemini { get; }
    public static IReadOnlyList<string> GeminiModels => GeminiClient.SupportedModels;

    /// <summary>How every request is sent (timeout, redirects, TLS); the Settings dialog edits it in place (ADR 0023).</summary>
    public RequestSettings Settings => data.Settings;
    /// <summary>The indent sizes Settings offers.</summary>
    public static int[] IndentSizes { get; } = [2, 4, 6, 8, 10];

    /// <summary>
    /// Spaces per indent level, for Beautify of a request body and for the response's Pretty view. The next Beautify
    /// uses it; responses already on screen are indented again at once.
    /// </summary>
    public int IndentSize
    {
        get => Settings.BeautifyIndent;
        set
        {
            if (Settings.BeautifyIndent == value) return;
            Settings.BeautifyIndent = value;
            OnPropertyChanged();
            foreach (var tab in Tabs.Items) tab.Response.RefreshIndent();
        }
    }

    /// <summary>Monospace fonts Settings offers; any installed font can be typed instead.</summary>
    public static string[] EditorFonts { get; } = ["Cascadia Mono", "Cascadia Code", "Consolas", "Courier New", "Lucida Console"];
    public static int[] EditorFontSizes { get; } = [10, 11, 12, 13, 14, 16, 18, 20, 24];

    /// <summary>Font of the code editors; blank goes back to the default. The view applies it to every editor at once.</summary>
    public string EditorFont
    {
        get => Settings.EditorFont;
        set
        {
            var font = string.IsNullOrWhiteSpace(value) ? RequestSettings.DefaultEditorFont : value;
            if (Settings.EditorFont == font) return;
            Settings.EditorFont = font;
            OnPropertyChanged();
        }
    }

    /// <summary>Font size of the code editors, kept between 8 and 32.</summary>
    public int EditorFontSize
    {
        get => Settings.EditorFontSize;
        set
        {
            var size = Math.Clamp(value, 8, 32);
            if (Settings.EditorFontSize == size) return;
            Settings.EditorFontSize = size;
            OnPropertyChanged();
        }
    }

    /// <summary>Whether long lines in the code editors wrap.</summary>
    public bool WordWrap
    {
        get => Settings.WordWrap;
        set
        {
            if (Settings.WordWrap == value) return;
            Settings.WordWrap = value;
            OnPropertyChanged();
        }
    }
    /// <summary>
    /// The hosts sent through the browser engine (ADR 0043), one per line, for Settings. A pasted URL keeps only its
    /// host; blank lines and repeats are dropped.
    /// </summary>
    public string BrowserHostsText
    {
        get { lock (Settings.BrowserHosts) return string.Join(Environment.NewLine, Settings.BrowserHosts); }
        set
        {
            Settings.BrowserHosts = [.. value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(h => Uri.TryCreate(h, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : h)
                .Distinct(StringComparer.OrdinalIgnoreCase)];
            OnPropertyChanged();
        }
    }

    public RelayCommand SettingsCommand { get; }
    public event Action? SettingsRequested;

    /// <summary>Choices for the pane layout picker in Settings.</summary>
    public static readonly IReadOnlyList<string> PaneLayouts = ["Stacked", "Side-by-side"];

    string paneLayout = Core.Models.PaneLayout.Stacked;
    public string PaneLayout
    {
        get => paneLayout;
        set
        {
            var normalized = NormalizeLayout(value);
            if (paneLayout == normalized) return;
            paneLayout = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSideBySide));
            OnPropertyChanged(nameof(PaneLayoutToggleTooltip));
            OnPropertyChanged(nameof(PaneLayoutToggleGlyph));
        }
    }

    public bool IsSideBySide => PaneLayout == Core.Models.PaneLayout.SideBySide;

    public string PaneLayoutToggleTooltip => IsSideBySide
        ? "Switch to stacked layout (Alt+L)"
        : "Switch to side-by-side layout (Alt+L)";

    public string PaneLayoutToggleGlyph => IsSideBySide ? "\uE799" : "\uE740";

    public RelayCommand TogglePaneLayoutCommand { get; }

    public static string NormalizeLayout(string? layout) => Core.Models.PaneLayout.Normalize(layout);

    public double? StackedSplitRatio { get => data.Ui.StackedSplitRatio; set => data.Ui.StackedSplitRatio = value; }
    public double? SideBySideSplitRatio { get => data.Ui.SideBySideSplitRatio; set => data.Ui.SideBySideSplitRatio = value; }

    /// <summary>Shows the selected request as code (cURL, PowerShell, ...) with the active environment's values filled in.</summary>
    public RelayCommand CodeCommand { get; }
    public event Action<CodeViewModel>? CodeRequested;

    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand SaveAsCommand { get; }
    public AsyncRelayCommand SaveResponseCommand { get; }
    public AsyncRelayCommand RenameResponseCommand { get; }
    public RelayCommand DeleteResponseCommand { get; }
    public AsyncRelayCommand ExportResponseCommand { get; }

    /// <summary>Set by the view to show the save dialog; returns true when the user confirmed.</summary>
    public Func<SaveRequestViewModel, Task<bool>>? AskSaveTarget { get; set; }

    /// <summary>Set by the view to pick a CSV/JSON data file for the Collection Runner.</summary>
    public Func<Task<string?>>? AskDataFilePathAsync { get; set; }
    /// <summary>Set by the view to pick a single binary file asynchronously; null when cancelled.</summary>
    public Func<Task<string?>>? AskBinaryFilePathAsync { get; set; }
    /// <summary>Set by the view: lets the user pick files to upload in a form-data field; null or empty when cancelled.</summary>
    public Func<IReadOnlyList<string>?>? AskFilePaths { get; set; }

    /// <summary>Set by the view: puts text on the clipboard.</summary>
    public Action<string>? SetClipboardText { get; set; }

    /// <summary>Set by the view to pick an export file; takes a suggested file name, returns the chosen path or null.</summary>
    public Func<string, Task<string?>>? AskExportPath { get; set; }

    /// <summary>Set by the view: asked when Save would replace a teammate's newer version of the stored request; true saves anyway. Unset counts as no.</summary>
    public Func<RequestTabViewModel, Task<bool>>? ConfirmOverwriteNewer { get; set; }

    /// <summary>Set by the view to ask for a new name; takes the current name, returns the new one or null.</summary>
    public Func<string, Task<string?>>? AskRename { get; set; }

    public const int MaxSafeResponseBytes = 2 * 1024 * 1024; // 2 MB

    /// <summary>Set by the view: asked when saving a response body exceeding 2 MB; returns true to save anyway, false to cancel.</summary>
    public Func<double, bool>? AskSaveLargeResponse { get; set; }

    /// <summary>The selected tab's editor and response, so views bind to one shared panel.</summary>
    public RequestEditorViewModel Editor => Tabs.Selected.Editor;
    public ResponseViewModel Response => Tabs.Selected.Response;

    /// <summary>Header names to offer for <c>typed</c>: those in open tabs and saved requests first, then the common ones.</summary>
    public Func<string, IReadOnlyList<string>> HeaderNames => typed => Core.Http.HeaderNames.Suggest(typed,
        Tabs.Items.Select(t => t.Editor.Request).Concat(Collections.Items.SelectMany(c => c.Requests))
            .SelectMany(r => r.Headers).Select(h => h.Key));

    /// <summary>Window position from the last session; the view applies it on start and updates it on close.</summary>
    public WindowPlacement? Window { get => data.Ui.Window; set => data.Ui.Window = value; }

    public void RestoreUiState()
    {
        var ui = data.Ui;
        PaneLayout = ui.PaneLayout;
        Collections.Filter = ui.Filter;
        var stored = data.Collections.SelectMany(c => c.Requests).ToList();
        var tabs = ui.Tabs.Select(t => (t.Request, Origin: t.RequestId == null ? null : stored.FirstOrDefault(r => r.Id == t.RequestId))).ToList();
        Tabs.Restore(tabs, ui.SelectedTab);
        for (var i = 0; i < Tabs.Items.Count && i < ui.Tabs.Count; i++)
        {
            if (Enum.TryParse<ResponseView>(ui.Tabs[i].ViewMode, out var mode)) Tabs.Items[i].Response.ViewMode = mode;
            if (ui.Tabs[i].Stale) Tabs.Items[i].MarkStale();
            if (ui.Tabs[i].ExampleId is { } exampleId && Tabs.Items[i].Origin?.SavedResponses.FirstOrDefault(s => s.Id == exampleId) is { } example) Tabs.Items[i].ShowExample(example);
        }
    }

    void RestoreUi() => RestoreUiState();

    public void CaptureUiState()
    {
        var requestTabs = Tabs.Items.Where(t => t.IsRequest).ToList();
        var selectedIndex = Tabs.Selected.IsRequest ? requestTabs.IndexOf(Tabs.Selected) : 0;
        data.Ui = new()
        {
            PaneLayout = PaneLayout,
            StackedSplitRatio = data.Ui.StackedSplitRatio,
            SideBySideSplitRatio = data.Ui.SideBySideSplitRatio,
            Filter = Collections.Filter,
            SelectedTab = Math.Max(0, selectedIndex),
            Window = data.Ui.Window,
            Tabs = requestTabs.Select(t =>
            {
                var stored = t.Origin != null && data.Collections.Any(c => c.Requests.Contains(t.Origin)); // not a request that was deleted under the tab
                if (stored) t.Editor.Request.FolderId = t.Origin!.FolderId;
                return new TabState
                {
                    Request = t.Editor.Request,
                    RequestId = stored ? t.Origin!.Id : null,
                    ViewMode = t.Response.ViewMode.ToString(),
                    Stale = t.IsStale,
                    ExampleId = stored && t.Example is { } e && t.Origin!.SavedResponses.Contains(e) ? e.Id : null,
                };
            }).ToList(),
        };
    }

    void CaptureUi() => CaptureUiState();

    public static ThemeChoice[] Themes { get; } = Enum.GetValues<ThemeChoice>();

    public ThemeChoice Theme
    {
        get => data.Theme;
        set { if (data.Theme == value) return; data.Theme = value; OnPropertyChanged(); }
    }

    /// <summary>Told once by <see cref="IAppDataStore.Load"/> (e.g. an unreadable file was set aside); the view shows it on start.</summary>
    public string? StartupWarning => (store.Warning, store.Notice) switch
    {
        ({ } warning, { } notice) => $"{warning}\n\n{notice}",
        var (warning, notice) => warning ?? notice,
    };

    /// <summary>Set by the view: shows a save problem to the user.</summary>
    public Action<string>? ShowSaveError { get; set; }

    bool autoSaveFailing;

    /// <summary>
    /// Saves everything. Never throws for I/O problems: returns a message for the user instead, and the data stays in
    /// memory. A read-only store saves nothing: no message when nothing was changed, otherwise <see cref="ReadOnlyChangesLost"/>.
    /// </summary>
    public string? Persist()
    {
        if (readOnlyStart != null) return Fingerprint() == readOnlyStart ? null : ReadOnlyChangesLost;
        data.ActiveEnvId = Environments.Selected?.Id;
        CaptureUi();
        try { store.Save(data); return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Could not save your data: {e.Message}";
        }
    }

    /// <summary>
    /// Called on a timer by the view. Reports a failure once, not on every retry, until a save works again. Does nothing
    /// when the store is read-only: the start-up warning already said nothing will be saved, and retrying cannot help.
    /// Closing the window still goes through <see cref="Persist"/>, so unsaved work is not dropped without a question.
    /// </summary>
    public void AutoSave()
    {
        if (store.ReadOnly) return;
        var error = Persist();
        var report = error != null && !autoSaveFailing;
        autoSaveFailing = error != null;
        if (report) ShowSaveError?.Invoke(error + "\nGhostman keeps your changes and will keep trying.");
    }

    // Writes to the tab that sent the request, even if the user has switched tabs meanwhile. The request's scripts run
    // around it (ADR 0035); their variable writes land in the real lists, so autosave keeps them.
    async Task SendAsync(RequestTabViewModel tab, CancellationToken ct)
    {
        var request = tab.Editor.Request;
        if (tab.Origin != null) request.FolderId = tab.Origin.FolderId;
        tab.Response.Status = "Sending...";
        var sent = request.Clone();   // taken now: the user may edit the tab while the request is in flight (#115)
        var result = await ScriptedRequest.SendAsync(executor, request, Variables.ScriptScopesFor(CollectionOf(tab)), data.Settings, ct, CollectionOf(tab));
        tab.Response.Show(result.Response);
        tab.Response.ShowScripts(result.PreRequest, result.PostResponse);
        Cookies.Refresh();   // the response's Cookies tab shows what the jar holds now
        History.Add(sent);
    }

    // Save overwrites a request that is already stored; otherwise it behaves like Save as.
    // Environments and Settings tabs persist their values directly without opening Save request.
    async Task SaveAsync()
    {
        var tab = Tabs.Selected;
        if (tab.IsEnvironments || tab.IsSettings)
        {
            if (Persist() is { } error) ShowSaveError?.Invoke(error);
            if (tab.IsEnvironments) Sharing.SyncSoon();
            return;
        }
        // A teammate saved this request after the tab took it: replacing it would erase their change without a word.
        if (tab.IsStale && (ConfirmOverwriteNewer == null || !await ConfirmOverwriteNewer(tab)))
        {
            tab.Response.Notice = "Not saved: a teammate changed this request. Use Save as to keep yours as a copy, or close the tab and reopen it to see theirs.";
            return;
        }
        var saved = Collections.Overwrite(tab.Editor.Request.Clone(), tab.Origin);
        if (saved != null)
        {
            tab.Origin = saved;
            tab.Editor.Request.FolderId = saved.FolderId;
            Sharing.SyncSoon(); // a saved change reaches teammates right away
        }
        else
        {
            await SaveAsAsync();
        }
    }

    // A teammate's saved change shows in tabs that have no unsaved edits; a tab with edits keeps them (its Save then wins).
    void RefreshTabs(IReadOnlyList<RequestDef> updated)
    {
        foreach (var tab in Tabs.Items.Where(t => t.Origin != null && updated.Contains(t.Origin) && !t.IsDirty))
        {
            var origin = tab.Origin!;
            tab.Editor.Load(origin);
            tab.Origin = origin; // takes the loaded request as the new "unchanged" baseline
        }
    }

    /// <returns>True when the request was stored; false when the user cancelled.</returns>
    async Task<bool> SaveAsAsync()
    {
        var tab = Tabs.Selected;
        if (tab.IsEnvironments || tab.IsSettings) return false;
        var editor = tab.Editor;
        var dialog = new SaveRequestViewModel(Collections.Items, Collections.Current, editor.Name != "" ? editor.Name : editor.Url, Collections.CurrentFolder);
        if (AskSaveTarget == null || !await AskSaveTarget(dialog)) return false;

        var target = dialog.NewCollectionName.Trim() != "" ? Collections.Create(dialog.NewCollectionName) : dialog.SelectedCollection;
        if (target == null) return false;
        editor.Name = dialog.Name.Trim();
        tab.Origin = Collections.AddTo(target, editor.Request.Clone(), dialog.TargetFolder);
        editor.Request.FolderId = tab.Origin.FolderId;
        Sharing.SyncSoon();
        return true;
    }

    // Opens a normal tab for a collection or folder's auth, scripts and variables (ADR 0036).
    // Changes apply live so any request send or code preview immediately uses them.
    void EditParent(Collection owner, IRequestParent parent)
    {
        Tabs.OpenParentSettings(parent, () =>
        {
            var settings = new ParentSettingsViewModel(parent, new VariablesViewModel(Environments, data.Globals) { Collection = owner });
            void ApplyLive()
            {
                settings.Apply();
                Sharing.SyncSoon();   // a folder's auth and scripts reach teammates right away
                foreach (var tab in Tabs.Items) tab.Editor.RefreshParentAuthSummary();
            }
            settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(ParentSettingsViewModel.PreRequestScript) or nameof(ParentSettingsViewModel.PostResponseScript))
                    ApplyLive();
            };
            settings.Auth.PropertyChanged += (_, _) => ApplyLive();
            return settings;
        });
    }

    void OpenRunner(Collection owner, IRequestParent parent)
    {
        Tabs.OpenRunner(parent, () =>
        {
            var runner = new CollectionRunnerViewModel(owner, parent as Folder, async (col, reqs, opts, progress, ct) =>
            {
                var summary = await Core.Scripting.CollectionRunner.RunAsync(
                    executor,
                    col,
                    reqs,
                    Variables.ScriptScopesFor(col),
                    opts,
                    data.Settings,
                    progress,
                    ct);
                Cookies.Refresh();
                return summary;
            });
            runner.AskDataFilePathAsync = () => AskDataFilePathAsync?.Invoke() ?? Task.FromResult<string?>(null);
            return runner;
        });
    }

    /// <summary>The collection that stores the tab's request; null for an unsaved or history tab.</summary>
    Collection? CollectionOf(RequestTabViewModel? tab) =>
        tab?.Origin is { } origin ? data.Collections.FirstOrDefault(c => c.Requests.Contains(origin)) : null;

    /// <summary>The variables a tab sends with: active environment, then its collection's, then globals.</summary>
    EnvironmentSet? ScopeOf(RequestTabViewModel tab) => Variables.ScopeFor(CollectionOf(tab));

    // Suggestions and colours in the shared editor panel, and the breadcrumb, follow the selected tab's collection.
    void FollowSelectedTab()
    {
        if (Tabs.Selected?.Origin is { } origin)
            Tabs.Selected.Editor.Request.FolderId = origin.FolderId;
        Variables.Collection = CollectionOf(Tabs.Selected);
        Tabs.Selected?.Editor.RefreshParentAuthSummary();
        OnPropertyChanged(nameof(Breadcrumb));
    }

    /// <summary>
    /// Where the selected tab's request is stored: the collection, then its folders, outermost first. The view shows it
    /// before the editable request name. Empty for an unsaved or history tab.
    /// </summary>
    public IReadOnlyList<string> Breadcrumb =>
        Tabs.Selected.Origin is { } origin && CollectionOf(Tabs.Selected) is { } c
            ? [c.Name, .. FolderTree.ChainOf(c, origin.FolderId).Select(f => f.Name), .. Tabs.Selected.Example != null ? [origin.Name] : Array.Empty<string>()]
            : [];   // an example tab also names its request; the name box then holds the example's name

    void Wire(RequestTabViewModel tab)
    {
        tab.Editor.AskFilePaths = () => AskFilePaths?.Invoke();
        tab.Editor.AskBinaryFilePathAsync = () => AskBinaryFilePathAsync?.Invoke() ?? Task.FromResult<string?>(null);
        tab.Editor.IsKnownVariable = name => VariableScope.IsKnown(ScopeOf(tab), name);
        tab.Editor.BeautifyIndent = () => Settings.BeautifyIndent;
        tab.Editor.GetCollection = () => CollectionOf(tab);
        tab.Editor.Origin = tab.Origin;
        tab.Editor.RefreshParentAuthSummary();
        // Save, Save as or a restore can put the tab's request in another collection: the scope follows.
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RequestTabViewModel.Origin))
            {
                tab.Editor.Origin = tab.Origin;
                if (tab == Tabs.Selected) FollowSelectedTab();
                tab.Editor.RefreshVariables();
                tab.Editor.RefreshParentAuthSummary();
            }
        };
        tab.Response.IndentSize = () => Settings.BeautifyIndent;
        tab.Response.CopyToClipboard =text => SetClipboardText?.Invoke(text);
    }

    // A tab editing the renamed request follows the new name; otherwise its next Save would put the old one back.
    void OnRequestRenamed(RequestDef request, string oldName)
    {
        foreach (var tab in Tabs.Items.Where(t => t.Origin == request && t.Editor.Name == oldName))
            tab.Editor.Name = request.Name;
    }

    // Adds the live response to the stored request's saved responses. A request that is not stored yet
    // goes through the save dialog first; cancelling it saves nothing.
    async Task SaveResponseAsync()
    {
        var tab = Tabs.Selected;
        var response = tab.Response;
        if (!response.CanSave) return;
        var shown = response.Last!;

        var bodyBytes = Encoding.UTF8.GetByteCount(tab.Response.Body ?? "");
        if (bodyBytes >= MaxSafeResponseBytes)
        {
            var sizeMb = (double)bodyBytes / (1024 * 1024);
            if (AskSaveLargeResponse != null && !AskSaveLargeResponse(sizeMb))
            {
                response.Notice = "Response not saved.";
                return;
            }
        }

        if (!Collections.IsStored(tab.Origin) && !await SaveAsAsync())
        {
            response.Notice = "Response not saved.";
            return;
        }
        var saved = shown.ToSaved(DateTime.UtcNow);
        tab.Origin!.SavedResponses.Add(saved);
        response.SelectedSaved = saved;
        response.Notice = $"Saved as \"{saved.Name}\".";
        Sharing.SyncSoon();
    }

    async Task RenameResponseAsync()
    {
        var response = Tabs.Selected.Response;
        if (response.SelectedSaved is not { } saved) return;
        var name = (AskRename != null ? await AskRename(saved.Name) : null)?.Trim();
        if (string.IsNullOrEmpty(name) || name == saved.Name) return;
        saved.Name = name;
        response.Notice = "Renamed.";
    }

    void DeleteResponse()
    {
        var tab = Tabs.Selected;
        if (tab.Response.SelectedSaved is not { } saved || tab.Origin == null) return;
        tab.Origin.SavedResponses.Remove(saved);
        OnExampleDeleted(tab.Origin, saved);
        tab.Response.Notice = "Saved response deleted.";
    }

    // The deleted example's own tab closes (asking first if it has unsaved edits); any other tab showing it moves to the
    // request's latest remaining example, or clears.
    void OnExampleDeleted(RequestDef owner, SavedResponse example)
    {
        foreach (var tab in Tabs.Items.Where(t => t.Example == example).ToList()) tab.CloseCommand.Execute(null);
        foreach (var tab in Tabs.Items.Where(t => t.Response.SelectedSaved == example))
        {
            if (owner.SavedResponses.LastOrDefault() is { } latest) tab.Response.ShowSaved(latest);
            else tab.Response.Clear();
        }
    }

    async Task ExportResponseAsync()
    {
        var response = Tabs.Selected.Response;
        if (response.Last is not { IsHttpResponse: true } shown) return;
        var path = AskExportPath != null ? await AskExportPath(ResponseFile.SuggestedName(shown)) : null;
        if (path == null) return;
        try
        {
            ResponseFile.WriteText(path, response.DisplayText);   // what the viewer shows: indented or raw
            response.Notice = $"Exported to {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            response.Notice = $"Export failed: {e.Message}";
        }
    }
}
