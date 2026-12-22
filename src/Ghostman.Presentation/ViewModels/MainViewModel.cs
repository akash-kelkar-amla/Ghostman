using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Ai;
using Ghostman.Core.GraphQL;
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
    readonly CookieJarStore? cookieJar;
    readonly IGeminiClient geminiClient;
    readonly IAiClient? aiClient;
    readonly IOAuth2TokenClient? oauth2TokenClient;
    readonly IFileSystem fileSystem;
    readonly Func<Collection, Ghostman.Core.Mock.IMockServer>? mockServerFactory;

    public MainViewModel(IAppDataStore store, RequestExecutor executor, ISharingClient? sharingClient = null, ISignIn? signIn = null,
        AccountViewModel? account = null, IUpdateChecker? updateChecker = null, IGeminiClient? geminiClient = null, IWorkspacePrompts? prompts = null,
        CookieJarStore? cookieJar = null, IFileSystem? fileSystem = null, IOAuth2TokenClient? oauth2TokenClient = null,
        Func<Collection, Ghostman.Core.Mock.IMockServer>? mockServerFactory = null,
        IAiClient? aiClient = null, IAiProviderFactory? aiProviderFactory = null, IAiCliRunner? aiCliRunner = null)
    {
        Account = account;
        this.store = store;
        this.executor = executor;
        this.cookieJar = cookieJar;
        this.geminiClient = geminiClient ?? new GeminiClient();
        this.aiClient = aiClient;
        this.fileSystem = fileSystem ?? PhysicalFileSystem.Instance;
        this.oauth2TokenClient = oauth2TokenClient;
        this.mockServerFactory = mockServerFactory;
        data = store.Load();

        Collections = new(data.Collections, this.fileSystem);
        History = new(data.History);
        Environments = new(data.Envs, data.ActiveEnvId, data.DefaultEnvId, this.fileSystem);
        Variables = new(Environments, data.Globals);
        Tabs = new(SendAsync, new TabHost(
            () => Chosen(AskFilePaths?.Invoke()),
            async () => Chosen(await (AskBinaryFilePathAsync?.Invoke() ?? Task.FromResult<string?>(null))),
            (tab, name) => VariableScope.IsKnown(ScopeOf(tab), name),
            () => Settings.BeautifyIndent,
            CollectionOf,
            text => SetClipboardText?.Invoke(text),
            tab => { if (ReferenceEquals(tab, Tabs?.Selected)) FollowSelectedTab(); },
            html => OpenHtmlInBrowser?.Invoke(html),
            () => Settings,
            (tab, instructions, ct) => GenerateRequestDocAsync(tab, instructions, ct),
            (tab, instructions, ct) => GenerateRequestTestsAsync(tab, instructions, ct),
            (tab, request) => new GrpcViewModel(request, new GrpcHost(
                text => VariableResolver.Resolve(text, ScopeOf(tab)),
                r => data.Settings.For(r),
                this.fileSystem.ReadAllBytes,
                async () => Chosen(await (AskDescriptorSetPathAsync?.Invoke() ?? Task.FromResult<string?>(null))),
                grpcSchemas,
                sent => History.Add(sent),
                r => RequestParents.EffectiveAuth(CollectionOf(tab), r))),
            tab => new GraphQLViewModel(tab.Editor, new GraphQLHost(
                (r, ct) => GraphQLSchemaLoader.LoadAsync(executor, RequestParents.Resolve(CollectionOf(tab), r), ScopeOf(tab), data.Settings, ct),
                r => GraphQLSchemaLoader.Key(r, ScopeOf(tab)),
                graphQLSchemas,
                async () => Chosen(await (AskGraphQLSchemaPathAsync?.Invoke() ?? Task.FromResult<string?>(null))),
                (schema, r) => Collections.Add(GraphQLCollection.Create(r.Name != "" ? r.Name : "GraphQL API", schema, r, RequestParents.EffectiveAuth(CollectionOf(tab), r)))))));
        Sharing = new(data.Collections, sharingClient, signIn, data, store);
        if (account != null)
        {
            Sharing.Membership.SignedIn = account.SignedIn;
            Sharing.Teams.SignedIn = account.SignedIn;
            account.CountUnsynced = () => data.Collections.Sum(CollectionSync.Unsynced);
            account.ForgetSession = () => Cookies?.ClearCommand.Execute(null);   // the close that follows saves the empty jar: the file goes
        }
        Cookies = new(executor.Cookies, () => cookieJar != null && data.Settings.PersistCookies);
        if (cookieJar != null && data.Settings.PersistCookies) cookieJar.Load(executor.Cookies);   // the jar of the last run (ADR 0077)
        Cookies.Refresh();
        Updates = new(data.Settings, updateChecker);
        Network = new(data.Settings);
        Gemini = new(data.Settings, () => Tabs.Selected, this.geminiClient, this.aiClient, aiProviderFactory, aiCliRunner) { CopyToClipboard = text => SetClipboardText?.Invoke(text) };

        SettingsCommand = new(() => SettingsRequested?.Invoke());
        TogglePaneLayoutCommand = new(() => PaneLayout = IsSideBySide ? Core.Models.PaneLayout.Stacked : Core.Models.PaneLayout.SideBySide);
        ToggleSidebarCommand = new(() => IsSidebarCollapsed = !IsSidebarCollapsed);
        CodeCommand = new(() =>
        {
            var tab = Tabs.Selected;
            CodeRequested?.Invoke(new CodeViewModel(RequestParents.Resolve(CollectionOf(tab), tab.Editor.Request), ScopeOf(tab), data.Settings));
        });
        RestoreUi();

        Collections.RequestOpened += r => Tabs.Open(r, r);
        Collections.ExampleOpened += (r, example) => Tabs.OpenExample(r, example);
        Collections.ExampleDeleted += OnExampleDeleted;
        History.RequestOpened += r => Tabs.Open(r);
        Collections.SettingsRequested += EditParent;
        Collections.RunRequested += OpenRunner;
        Collections.DocumentationRequested += OpenDocumentation;
        Collections.AiTestsRequested += OpenAiTestRunner;
        Collections.MockServerRequested += OpenMockServer;
        Collections.RequestRenamed += OnRequestRenamed;
        Collections.TreeChanged += FollowSelectedTab;
        Collections.ShareRequested += Sharing.Open;
        Collections.CollectionCreated += c => _ = HandleNewCollectionInActiveTeamAsync(c);
        Collections.ScopeFilter = IsCollectionInActiveTeam;
        Sharing.Membership.VisibleStateUpdated += Collections.RefreshScope;
        Sharing.Teams.BeforeSwitchTeamAsync = ConfirmAndCloseTabsForTeamSwitchAsync;
        Sharing.Teams.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TeamsViewModel.ActiveTeamId) or nameof(TeamsViewModel.TeamsEnabled))
                Collections.RefreshScope();
        };
        Sharing.RequestsUpdated += RefreshTabs;
        Variables.VariablesChanged += () => { foreach (var tab in Tabs.Items) tab.Editor.RefreshVariables(); };

        Tabs.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Editor));
            OnPropertyChanged(nameof(Response));
            FollowSelectedTab();
            // A send (or a run) may have added a bot-check host since Settings was last on screen (#215).
            if (Tabs.Selected?.IsSettings == true) OnPropertyChanged(nameof(BrowserHostsText));
        };
        FollowSelectedTab();

        SaveCommand = new(SaveAsync);
        SaveAsCommand = new(() => SaveAsAsync());
        SaveResponseCommand = new(SaveResponseAsync);
        RenameResponseCommand = new(RenameResponseAsync);
        DeleteResponseCommand = new(DeleteResponse);
        ExportResponseCommand = new(ExportResponseAsync);
        if (prompts != null) AttachPrompts(prompts);
        if (store.ReadOnly) readOnlyStart = Fingerprint();
    }

    public IWorkspacePrompts Prompts { get; private set; } = NullWorkspacePrompts.Instance;

    /// <summary>Wires all prompt, picker, and clipboard delegates across workspace ViewModels to <paramref name="prompts"/>.</summary>
    public void AttachPrompts(IWorkspacePrompts prompts)
    {
        Prompts = prompts;
        AskSaveTarget = prompts.AskSaveTargetAsync;
        AskDataFilePathAsync = prompts.AskDataFilePathAsync;
        AskBinaryFilePathAsync = prompts.AskBinaryFilePathAsync;
        AskDescriptorSetPathAsync = prompts.AskDescriptorSetPathAsync;
        AskGraphQLSchemaPathAsync = prompts.AskGraphQLSchemaPathAsync;
        Network.AskCertificateFile = prompts.AskCertificateFilePathAsync;
        AskFilePaths = prompts.AskFormFilePaths;
        SetClipboardText = prompts.SetClipboardText;
        AskExportPath = prompts.AskExportResponsePathAsync;
        ConfirmOverwriteNewer = prompts.ConfirmOverwriteNewerAsync;
        AskRename = prompts.AskRenameResponseAsync;
        AskSaveLargeResponse = prompts.AskSaveLargeResponse;
        ShowSaveError = prompts.ShowSaveError;
        Tabs.ConfirmClose = prompts.ConfirmCloseTabAsync;
        Environments.AskEnvironmentName = prompts.AskEnvironmentNameAsync;
        Environments.AskRename = prompts.AskRenameEnvironmentAsync;
        Environments.ConfirmDelete = prompts.ConfirmDeleteEnvironmentAsync;
        Environments.AskImportPath = prompts.AskImportEnvironmentPathAsync;
        Environments.AskExportPath = prompts.AskExportEnvironmentPathAsync;
        Sharing.AskFirstSyncAction = prompts.AskFirstSyncActionAsync;
        Sharing.AskTokenLeakWarning = prompts.AskTokenLeakWarningAsync;
        if (Account != null)
        {
            Account.AskCopyLocal = prompts.AskCopyLocalOnSignInAsync;
            Account.AskKeep = () => prompts.AskKeepAccountDataOnSignOutAsync(Account.Current);
            Account.ConfirmRemove = prompts.ConfirmRemoveUnsyncedAccountAsync;
            Account.ConfirmRemoveAccount = prompts.ConfirmRemoveAccountAsync;
            Account.ShowMessage = prompts.ShowAccountMessage;
        }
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
            ActiveEnvId = Environments.Selected?.Id, DefaultEnvId = Environments.DefaultEnvironment?.Id, data.Ui.Tabs, data.Ui.SelectedTab,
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
    /// <summary>Shows the account menu button whenever profiles are enabled or sharing is configured.</summary>
    public bool ShowAccountButton => Account != null || Sharing.IsConfigured;
    public CookiesViewModel Cookies { get; }
    public UpdatesViewModel Updates { get; }
    /// <summary>Proxy and certificate settings (ADR 0076).</summary>
    public NetworkSettingsViewModel Network { get; }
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

    /// <summary>The sidebar (environments, collections, history) is hidden to give the workspace the full width.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarToggleTooltip))]
    bool isSidebarCollapsed;

    public string SidebarToggleTooltip => IsSidebarCollapsed ? "Show sidebar" : "Hide sidebar";

    public RelayCommand ToggleSidebarCommand { get; }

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
    /// <summary>Asks for a gRPC descriptor set file (ADR 0080).</summary>
    public Func<Task<string?>>? AskDescriptorSetPathAsync { get; set; }

    /// <summary>Asks for a GraphQL schema file (ADR 0094).</summary>
    public Func<Task<string?>>? AskGraphQLSchemaPathAsync { get; set; }

    /// <summary>GraphQL schemas by address or source, shared by every tab until one refreshes (ADR 0094).</summary>
    readonly Dictionary<string, GraphQLSchema> graphQLSchemas = new();

    /// <summary>gRPC schemas by server or file, shared by every gRPC tab until one refreshes (ADR 0080).</summary>
    readonly Dictionary<string, Ghostman.Core.Grpc.GrpcSchema> grpcSchemas = new();
    /// <summary>Set by the view: lets the user pick files to upload in a form-data field; null or empty when cancelled.</summary>
    public Func<IReadOnlyList<string>?>? AskFilePaths { get; set; }

    /// <summary>
    /// Records files the user picked so requests may upload them (ADR 0084). The view calls it for pickers it opens
    /// itself, such as the form-data grid's.
    /// </summary>
    public void AllowChosenFiles(IEnumerable<string> paths) => ChosenFiles.Allow(Settings, paths);

    IReadOnlyList<string>? Chosen(IReadOnlyList<string>? paths) { if (paths != null) AllowChosenFiles(paths); return paths; }
    string? Chosen(string? path) { if (path != null) AllowChosenFiles([path]); return path; }

    /// <summary>Set by the view: puts text on the clipboard.</summary>
    public Action<string>? SetClipboardText { get; set; }

    /// <summary>Set by the app: opens an HTML response in the system browser (ADR 0075).</summary>
    public Action<string>? OpenHtmlInBrowser { get; set; }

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

    public void RestoreUiState() => UiStateSerializer.Restore(data, Tabs, Collections, layout => PaneLayout = layout, id => Sharing.Teams.ActiveTeamId = id);

    void RestoreUi() => RestoreUiState();

    public void CaptureUiState() => UiStateSerializer.Capture(data, Tabs, Collections, PaneLayout, Sharing.Teams.ActiveTeamId);

    void CaptureUi() => CaptureUiState();

    bool IsCollectionInActiveTeam(Collection collection) =>
        IsCollectionInTeamScope(collection, Sharing.Teams.ActiveTeamId);

    bool IsCollectionInTeamScope(Collection collection, string? teamId)
    {
        if (!Sharing.Teams.TeamsEnabled) return true;
        if (string.IsNullOrEmpty(teamId)) return true;
        if (teamId == TeamsViewModel.PersonalScopeId)
            return !Sharing.Membership.IsSharedWithAnyTeam(collection);
        var teamName = Sharing.Teams.Teams.FirstOrDefault(t => t.Id == teamId)?.Name;
        return Sharing.Membership.SharesWithTeam(collection, teamId, teamName);
    }

    async Task<bool> ConfirmAndCloseTabsForTeamSwitchAsync(string? targetTeamId)
    {
        var toClose = GetRequestTabsToCloseForTeam(targetTeamId);
        if (toClose.Count == 0) return true;

        if (Sharing.Teams.ConfirmAsync != null)
        {
            var label = Sharing.Teams.GetTeamLabel(targetTeamId);
            var dirtyCount = toClose.Count(t => t.IsDirty);
            var requestWord = toClose.Count == 1 ? "request" : "requests";
            var unsavedDetail = dirtyCount > 0 ? $" ({dirtyCount} with unsaved changes)" : "";
            var message =
                $"Switch to \"{label}\"? {toClose.Count} open {requestWord} not shared with this workspace will be closed{unsavedDetail}.\n\nAny unsaved changes will be lost.";
            if (!await Sharing.Teams.ConfirmAsync(message))
                return false;
        }

        Tabs.CloseManyImmediate(toClose);
        return true;
    }

    List<RequestTabViewModel> GetRequestTabsToCloseForTeam(string? targetTeamId)
    {
        if (!Sharing.Teams.TeamsEnabled || string.IsNullOrEmpty(targetTeamId))
            return [];
        return Tabs.Items
            .Where(t => t.Kind == TabKind.Request && ShouldCloseTabForTeam(t, targetTeamId))
            .ToList();
    }

    bool ShouldCloseTabForTeam(RequestTabViewModel tab, string targetTeamId)
    {
        if (tab.Origin != null && CollectionOf(tab) is { } collection)
            return !IsCollectionInTeamScope(collection, targetTeamId);
        return tab.IsDirty
            || !string.IsNullOrWhiteSpace(tab.Editor.Url)
            || !string.IsNullOrWhiteSpace(tab.Editor.Name);
    }

    async Task HandleNewCollectionInActiveTeamAsync(Collection created)
    {
        var active = Sharing.Teams.ActiveTeamId;
        if (string.IsNullOrEmpty(active) || active == TeamsViewModel.PersonalScopeId) return;
        var shared = await Sharing.Membership.ShareNewCollectionWithTeamAsync(created, active);
        if (shared)
        {
            Collections.RefreshScope();
            return;
        }
        Sharing.Teams.ActiveTeamId = null;
        Collections.Notice = "Created locally; switched to All workspaces because it could not be shared with the team.";
    }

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

    /// <summary>Technical details for <see cref="StartupWarning"/> (paths, schema versions, backup path), shown only when expanded.</summary>
    public string? StartupWarningDetails => store.WarningDetails;

    /// <summary>True when the data file was written by a newer version of Ghostman.</summary>
    public bool IsNewerDataVersion => store.IsNewerVersion;

    /// <summary>True when a compatible backup exists to restore for a newer data file.</summary>
    public bool CanRestoreBackup => store.BackupToRestore != null;

    /// <summary>Restores the compatible backup over the data file, keeping a copy of the newer file first.</summary>
    public void RestoreBackup() => store.RestoreBackup();

    /// <summary>Set by the desktop shell: restarts Ghostman (e.g. after restoring a backup).</summary>
    public Action? RestartRequested { get; set; }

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
        data.DefaultEnvId = Environments.DefaultEnvironment?.Id;
        CaptureUi();
        try
        {
            store.Save(data);
            cookieJar?.Save(executor.Cookies, data.Settings.PersistCookies);   // skipped when the jar has not changed
            return null;
        }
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
        tab.Response.BeginSend();
        var sent = request.Clone();   // taken now: the user may edit the tab while the request is in flight (#115)
        var result = await ScriptedRequest.SendAsync(executor, request, Variables.ScriptScopesFor(CollectionOf(tab)), data.Settings, ct, CollectionOf(tab), progress: OnUiThread(tab.Response.OnStreamEvent));
        tab.Response.Show(result.Response, sent.IsGraphQL);
        tab.Response.ShowScripts(result.PreRequest, result.PostResponse);
        Cookies.Refresh();   // the response's Cookies tab shows what the jar holds now
        History.Add(sent);
    }

    // A stream reports from whatever thread it reads on; posting keeps the order, and puts every message before the response.
    static Action<StreamEvent> OnUiThread(Action<StreamEvent> show) =>
        SynchronizationContext.Current is { } ui ? e => ui.Post(_ => show(e), null) : show;

    // Save overwrites a request that is already stored; otherwise it behaves like Save as.
    // Environments and Settings tabs persist their values directly without opening Save request.
    async Task SaveAsync()
    {
        var tab = Tabs.Selected;
        if (tab.IsEnvironments || tab.IsSettings || tab.IsTeams)
        {
            if (tab.IsTeams) return;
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
            Sharing.SyncSoon(); // a saved change reaches teammates right away
        }
        else
        {
            await SaveAsAsync();
        }
    }

    /// <returns>True when the request was stored; false when the user cancelled.</returns>
    async Task<bool> SaveAsAsync()
    {
        var tab = Tabs.Selected;
        if (tab.IsEnvironments || tab.IsSettings || tab.IsTeams) return false;
        var editor = tab.Editor;
        var dialog = new SaveRequestViewModel(Collections.Items, Collections.Current, editor.Name != "" ? editor.Name : editor.Url, Collections.CurrentFolder);
        if (AskSaveTarget == null || !await AskSaveTarget(dialog)) return false;

        var target = dialog.NewCollectionName.Trim() != "" ? Collections.Create(dialog.NewCollectionName) : dialog.SelectedCollection;
        if (target == null) return false;
        editor.Name = dialog.Name.Trim();
        tab.Origin = Collections.AddTo(target, editor.Request.Clone(), dialog.TargetFolder);
        Sharing.SyncSoon();
        return true;
    }

    /// <summary>
    /// Where the selected tab's request is stored: the collection, then its folders, outermost first. The view shows it
    /// before the editable request name. Empty for an unsaved or history tab.
    /// </summary>
    public IReadOnlyList<string> Breadcrumb =>
        Tabs.Selected.Origin is { } origin && CollectionOf(Tabs.Selected) is { } c
            ? [c.Name, .. FolderTree.ChainOf(c, origin.FolderId).Select(f => f.Name), .. Tabs.Selected.Example != null ? [origin.Name] : Array.Empty<string>()]
            : [];

    Collection? CollectionOf(RequestTabViewModel? tab) =>
        tab?.Origin is { } origin ? data.Collections.FirstOrDefault(c => c.Requests.Contains(origin)) : null;

    EnvironmentSet? ScopeOf(RequestTabViewModel tab) => Variables.ScopeFor(CollectionOf(tab));

    void FollowSelectedTab()
    {
        Variables.Collection = CollectionOf(Tabs.Selected);
        Tabs.Selected?.Editor.RefreshParentAuthSummary();
        Tabs.Selected?.GraphQL?.FollowSchema();   // another tab may have loaded it
        Cookies?.Refresh();   // its caption follows Settings' "Keep cookies between runs"
        OnPropertyChanged(nameof(Breadcrumb));
    }

    void RefreshTabs(IReadOnlyList<RequestDef> updated)
    {
        foreach (var tab in Tabs.Items.Where(t => t.Origin != null && updated.Contains(t.Origin) && !t.IsDirty))
        {
            var origin = tab.Origin!;
            tab.Editor.Load(origin);
            tab.Origin = origin;
        }
    }

    void OnRequestRenamed(RequestDef request, string oldName)
    {
        foreach (var tab in Tabs.Items.Where(t => t.Origin == request && t.Editor.Name == oldName))
            tab.Editor.Name = request.Name;
    }

    void OnExampleDeleted(RequestDef owner, SavedResponse example)
    {
        foreach (var tab in Tabs.Items.Where(t => t.Example == example).ToList()) tab.CloseCommand.Execute(null);
        foreach (var tab in Tabs.Items.Where(t => t.Response.SelectedSaved == example))
        {
            if (owner.SavedResponses.LastOrDefault() is { } latest) tab.Response.ShowSaved(latest);
            else tab.Response.Clear();
        }
    }

    void EditParent(Collection owner, IRequestParent parent)
    {
        Tabs.OpenParentSettings(parent, () =>
        {
            var settings = new ParentSettingsViewModel(parent, new VariablesViewModel(Environments, data.Globals) { Collection = owner });
            void ApplyLive()
            {
                settings.Apply();
                Sharing.SyncSoon();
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

    (string ApiKey, string Model) ResolveGeminiConfig()
    {
        var kind = data.Settings.Ai?.ActiveProvider ?? AiProviderKind.Gemini;
        var descriptor = AiProviderFactory.Describe(kind);
        var apiKey = Core.Ai.GeminiClient.ResolveApiKey(data.Settings);
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException($"{descriptor.DisplayName} API key is not configured. Add it in Settings > {descriptor.DisplayName} or set {descriptor.ApiKeyEnvVar}.");
        var model = string.IsNullOrWhiteSpace(data.Settings.GeminiModel) ? Core.Ai.GeminiClient.DefaultModel : data.Settings.GeminiModel;
        return (apiKey, model);
    }

    async Task<string> GenerateRequestDocAsync(RequestTabViewModel tab, string? instructions, CancellationToken ct)
    {
        if (aiClient != null)
            return await aiClient.GenerateRequestDocumentationAsync(tab.Editor.Request, tab.Response.Last, instructions, data.Settings, ct);
        var (apiKey, model) = ResolveGeminiConfig();
        return await geminiClient.GenerateRequestDocumentationAsync(tab.Editor.Request, tab.Response.Last, instructions, apiKey, model, ct);
    }

    async Task<string> GenerateRequestTestsAsync(RequestTabViewModel tab, string? instructions, CancellationToken ct)
    {
        if (aiClient != null)
            return await aiClient.GenerateRequestTestsAsync(tab.Editor.Request, tab.Response.Last, instructions, data.Settings, ct);
        var (apiKey, model) = ResolveGeminiConfig();
        return await geminiClient.GenerateRequestTestsAsync(tab.Editor.Request, tab.Response.Last, instructions, apiKey, model, ct);
    }

    async Task<Core.Scripting.CollectionRunResult> ExecuteCollectionRunAsync(
        Collection col,
        IReadOnlyList<RequestDef> reqs,
        Core.Scripting.CollectionRunOptions opts,
        IProgress<Core.Scripting.RunStepResult> progress,
        CancellationToken ct)
    {
        var summary = await Core.Scripting.CollectionRunner.RunAsync(
            executor, col, reqs, Variables.ScriptScopesFor(col), opts, data.Settings, progress, ct);
        Cookies.Refresh();
        return summary;
    }

    void OpenAiTestRunner(Collection owner, object target, bool autoGenerate)
    {
        if (target is RequestDef req)
        {
            var tab = Tabs.Open(req, req);
            if (autoGenerate)
                _ = tab.Editor.GenerateTestsCommand.ExecuteAsync(null);
            return;
        }

        if (target is IRequestParent parent)
        {
            var tab = Tabs.OpenAiTestRunner(parent, () => new AiTestRunnerViewModel(
                owner,
                parent as Folder,
                data.Settings,
                geminiClient,
                ExecuteCollectionRunAsync,
                () => Sharing.SyncSoon()));
            if (autoGenerate)
                _ = tab.AiTestRunner?.GenerateTestsCommand.ExecuteAsync(null);
        }
    }

    /// <summary>Posts work from background threads (e.g. mock server hit log) onto the UI thread.</summary>
    public Action<Action>? PostToUi { get; set; }

    public bool IsAnyMockRunning => Tabs.Items.Any(t => t.MockServer?.IsRunning == true);

    public string RunningMockSummary
    {
        get
        {
            var running = Tabs.Items.Where(t => t.MockServer?.IsRunning == true).Select(t => t.MockServer!).ToList();
            if (running.Count == 0) return "";
            if (running.Count == 1) return $"Mock running: {running[0].TargetName} ({running[0].Url})";
            return $"{running.Count} mock servers running";
        }
    }

    public CommunityToolkit.Mvvm.Input.RelayCommand StopAllMocksCommand => stopAllMocksCommand ??= new(StopAllMocks);
    CommunityToolkit.Mvvm.Input.RelayCommand? stopAllMocksCommand;

    public void StopAllMocks()
    {
        foreach (var tab in Tabs.Items)
            tab.MockServer?.Stop();
        RaiseMockStatus();
    }

    void RaiseMockStatus()
    {
        OnPropertyChanged(nameof(IsAnyMockRunning));
        OnPropertyChanged(nameof(RunningMockSummary));
    }

    /// <summary>Acquires an OAuth 2.0 access token using the injected <see cref="IOAuth2TokenClient"/> when configured (ADR 0092).</summary>
    public Task<OAuth2TokenResult> RequestOAuth2TokenAsync(AuthDef auth, EnvironmentSet? env = null, CancellationToken ct = default) =>
        oauth2TokenClient != null
            ? oauth2TokenClient.RequestTokenAsync(auth, env, ct: ct)
            : OAuth2TokenClient.RequestTokenAsync(auth, env, ct: ct);

    void OpenMockServer(Collection collection)
    {
        Tabs.OpenMockServer(collection, () => new MockServerViewModel(
            collection,
            postToUi: action => (PostToUi ?? (a => a()))(action),
            onStateChanged: _ => RaiseMockStatus(),
            serverFactory: mockServerFactory)
        {
            CopyToClipboard = text => SetClipboardText?.Invoke(text),
            SetMockUrlVariable = url =>
            {
                if (Environments.Selected is not { } env)
                    return "Select an active environment first to save {{mockUrl}}.";
                var existing = env.Vars.FirstOrDefault(v => string.Equals(v.Key, "mockUrl", StringComparison.Ordinal));
                if (existing != null)
                {
                    existing.Value = url;
                    existing.Enabled = true;
                }
                else
                {
                    env.Vars.Add(new Variable { Key = "mockUrl", Value = url, Enabled = true, Description = $"Local mock for {collection.Name}" });
                }
                Sharing.SyncSoon();
                return $"Saved {{{{mockUrl}}}} = {url} in \"{env.Name}\".";
            },
        });
        RaiseMockStatus();
    }

    void OpenDocumentation(Collection owner, object target, bool autoGenerate)
    {
        if (target is RequestDef req)
        {
            var tab = Tabs.Open(req, req);
            if (autoGenerate)
                _ = tab.Editor.GenerateDocumentationCommand.ExecuteAsync(null);
            return;
        }

        if (target is IRequestParent parent)
        {
            var tab = Tabs.OpenDocumentation(parent, () => new DocumentationViewModel(
                owner,
                parent as Folder,
                data.Settings,
                geminiClient,
                () => Sharing.SyncSoon())
            {
                CopyToClipboard = text => SetClipboardText?.Invoke(text),
                ExportMarkdownAsync = async (fileName, content) =>
                {
                    if (Prompts == null) return;
                    var path = await Prompts.AskExportResponsePathAsync(fileName);
                    if (!string.IsNullOrWhiteSpace(path))
                        await fileSystem.WriteAllTextAsync(path, content);
                },
            });
            if (autoGenerate)
                _ = tab.Documentation?.GenerateCommand.ExecuteAsync(null);
        }
    }

    void OpenRunner(Collection owner, IRequestParent parent)
    {
        Tabs.OpenRunner(parent, () =>
        {
            var runner = new CollectionRunnerViewModel(owner, parent as Folder, ExecuteCollectionRunAsync);
            runner.AskDataFilePathAsync = () => AskDataFilePathAsync?.Invoke() ?? Task.FromResult<string?>(null);
            return runner;
        });
    }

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

    async Task ExportResponseAsync()
    {
        var response = Tabs.Selected.Response;
        if (response.Last is not { IsHttpResponse: true } shown) return;
        var path = AskExportPath != null ? await AskExportPath(ResponseFile.SuggestedName(shown)) : null;
        if (path == null) return;
        try
        {
            ResponseFile.WriteText(path, response.DisplayText);
            response.Notice = $"Exported to {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            response.Notice = $"Export failed: {e.Message}";
        }
    }
}
