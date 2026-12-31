using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;

namespace Ghostman.ViewModels;

public partial class ResponseViewModel : ObservableObject
{
    const string Empty = "No response yet";
    const int MaxMatches = 10_000;

    /// <summary>Longer bodies use a plain text box: a rich document of tens of thousands of runs would make the window sluggish.</summary>
    public const int MaxRichChars = 200_000;

    static readonly ResponseView[] TextModes = [ResponseView.Pretty, ResponseView.Raw, ResponseView.Tree];
    static readonly ResponseView[] HtmlModes = [.. TextModes, ResponseView.Preview];

    [ObservableProperty]
    string status = Empty;

    [ObservableProperty]
    string body = "";

    [ObservableProperty]
    string headers = "";

    [ObservableProperty]
    string notice = "";

    [ObservableProperty]
    string treeMessage = "";

    [ObservableProperty]
    ColouredText? coloured;

    [ObservableProperty]
    string searchText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScriptError))]
    string scriptError = "";

    ResponseResult? last;
    SavedResponse? selectedSaved;
    ResponseView viewMode = ResponseView.Pretty;
    readonly List<int> matches = new();
    readonly List<JsonTreeNode> treeMatches = new();
    int currentMatch = -1;

    public ResponseViewModel()
    {
        CopyCommand = new(Copy);
        ExpandAllCommand = new(() => SetExpanded(true));
        CollapseAllCommand = new(() => SetExpanded(false));
        NextMatchCommand = new(() => StepMatch(+1));
        PreviousMatchCommand = new(() => StepMatch(-1));
        OpenInBrowserCommand = new(() => OpenInBrowser?.Invoke(PreviewHtml), () => CanPreview);
    }

    /// <summary>The response currently shown, live or saved. Null before the first send.</summary>
    public ResponseResult? Last
    {
        get => last;
        private set
        {
            last = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasResponse));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(CanPreview));
            OnPropertyChanged(nameof(ViewModes));
            OnPropertyChanged(nameof(PreviewHtml));
            OpenInBrowserCommand.NotifyCanExecuteChanged();
            LoadExternalResources = false;   // lifted for one response only (ADR 0075)
            if (viewMode == ResponseView.Preview && !CanPreview) ViewMode = ResponseView.Pretty;
            else OnPropertyChanged(nameof(ViewMode));   // a picker whose items just changed selects it again
        }
    }

    /// <summary>True when there is a real HTTP response to export or copy (not an error, not empty).</summary>
    public bool HasResponse => last?.IsHttpResponse == true;

    /// <summary>Only a live response can be saved; a saved one is already stored.</summary>
    public bool CanSave => HasResponse && selectedSaved == null;

    /// <summary>
    /// The saved response being viewed, or null while a live one is shown. Choosing one displays it;
    /// null is ignored as input because list controls clear their selection while items change.
    /// </summary>
    public SavedResponse? SelectedSaved
    {
        get => selectedSaved;
        set { if (value != null) ShowSaved(value); }
    }

    // ---- views: pretty / raw / tree / preview ----

    /// <summary>The views offered for the response shown: Preview only when it is HTML (ADR 0075).</summary>
    public ResponseView[] ViewModes => CanPreview ? HtmlModes : TextModes;

    /// <summary>Preview is chosen only while the response is HTML; otherwise the view stays (or goes back to) Pretty.</summary>
    public ResponseView ViewMode
    {
        get => viewMode;
        set
        {
            if (value == ResponseView.Preview && !CanPreview) value = ResponseView.Pretty;
            if (viewMode == value) { OnPropertyChanged(); return; }   // a refused choice puts the picker back
            viewMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsTextView));
            OnPropertyChanged(nameof(IsTreeView));
            OnPropertyChanged(nameof(IsPreviewView));
            Redisplay();
        }
    }

    public bool IsTextView => viewMode is ResponseView.Pretty or ResponseView.Raw;
    public bool IsTreeView => viewMode == ResponseView.Tree;
    public bool IsPreviewView => viewMode == ResponseView.Preview;

    // ---- preview (ADR 0075) ----

    /// <summary>True when the response is HTML: its Content-Type says so, or the body starts like an HTML document.</summary>
    public bool CanPreview => last is { IsHttpResponse: true } r && IsHtml(r);

    /// <summary>The page to render in Preview: the body of an HTML response, else empty.</summary>
    public string PreviewHtml => CanPreview ? last!.Body : "";

    /// <summary>Lets the preview load images, styles and fonts from the network; off again for every new response.</summary>
    [ObservableProperty]
    bool loadExternalResources;

    /// <summary>Set by the app: opens the HTML in the system browser, with its scripts blocked (ADR 0075).</summary>
    public Action<string>? OpenInBrowser { get; set; }

    public RelayCommand OpenInBrowserCommand { get; }

    internal static bool IsHtml(ResponseResult r)
    {
        foreach (var line in r.Headers.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon < 0 || !line[..colon].Trim().Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
            var type = line[(colon + 1)..].Split(';')[0].Trim();
            if (type.Equals("text/html", StringComparison.OrdinalIgnoreCase) || type.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        var start = r.Body.AsSpan().TrimStart();
        return start.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
    }

    public bool UseRichView => Coloured != null;

    /// <summary>The plain text box is shown only for bodies too large for the rich view.</summary>
    public bool UsePlainBox => IsTextView && Coloured == null && Body.Length > 0;

    /// <summary>The text that Copy and Export use: the raw body in Raw view, otherwise indented when it is JSON.</summary>
    public string DisplayText => last == null ? "" : viewMode == ResponseView.Raw ? last.Body : BodyFormatter.Pretty(last.Body, IndentSize?.Invoke() ?? 2);

    /// <summary>Spaces per indent level for the Pretty view, read from Settings; set by the app. Until set, 2.</summary>
    public Func<int>? IndentSize { get; set; }

    /// <summary>Call when the indent size has changed, so the response on screen follows.</summary>
    public void RefreshIndent() => Redisplay();

    /// <summary>Root of the JSON tree (zero or one node); empty when the body is not JSON.</summary>
    public ObservableCollection<JsonTreeNode> JsonTree { get; } = new();

    /// <summary>
    /// The tree's visible lines in order: a node, then its children while it is expanded. The view shows them in a
    /// virtualized list, since a tree control makes a container for every visible node (5,000 took seconds, #214).
    /// </summary>
    public ObservableCollection<JsonTreeNode> TreeRows { get; } = new();
    bool settingExpanded;

    public RelayCommand ExpandAllCommand { get; }
    public RelayCommand CollapseAllCommand { get; }

    // ---- copy ----

    public RelayCommand CopyCommand { get; }

    /// <summary>Set by the view: puts text on the clipboard.</summary>
    public Action<string>? CopyToClipboard { get; set; }

    void Copy()
    {
        if (!HasResponse || CopyToClipboard == null) return;
        try
        {
            CopyToClipboard(DisplayText);
            Notice = "Copied to clipboard.";
        }
        catch (ExternalException e)   // the clipboard can be locked by another program
        {
            Notice = $"Could not copy: {e.Message}";
        }
    }

    // ---- search in the shown text ----

    partial void OnSearchTextChanged(string value) => RecomputeMatches();

    public int MatchCount => IsTextView ? matches.Count : treeMatches.Count;

    /// <summary>"3 of 12", "No matches", or blank when nothing is being searched.</summary>
    public string SearchSummary =>
        SearchText == "" ? "" :
        MatchCount == 0 ? "No matches" :
        $"{currentMatch + 1} of {MatchCount}{(MatchCount >= MaxMatches ? "+" : "")}";

    /// <summary>The current match, for the view to select and scroll to; null when there is none or in Tree view.</summary>
    public TextSpan? HighlightSpan => IsTextView && currentMatch >= 0 && currentMatch < matches.Count ? new TextSpan(matches[currentMatch], SearchText.Length) : null;

    /// <summary>The current matching tree node in Tree view; null when none or not in Tree view.</summary>
    public JsonTreeNode? CurrentTreeMatch => IsTreeView && currentMatch >= 0 && currentMatch < treeMatches.Count ? treeMatches[currentMatch] : null;

    public RelayCommand NextMatchCommand { get; }
    public RelayCommand PreviousMatchCommand { get; }

    void StepMatch(int direction)
    {
        if (IsTextView)
        {
            if (matches.Count == 0) return;
            currentMatch = (currentMatch + direction + matches.Count) % matches.Count;
            RaiseSearchState();
        }
        else if (IsTreeView)
        {
            if (treeMatches.Count == 0) return;
            treeMatches[currentMatch].IsCurrentMatch = false;
            currentMatch = (currentMatch + direction + treeMatches.Count) % treeMatches.Count;
            var next = treeMatches[currentMatch];
            next.IsCurrentMatch = true;
            EnsureAncestorsExpanded(next);
            RaiseSearchState();
        }
    }

    void RecomputeMatches()
    {
        matches.Clear();
        ClearTreeMatches();
        currentMatch = -1;

        if (SearchText != "")
        {
            if (IsTextView)
            {
                for (var at = 0; matches.Count < MaxMatches && (at = Body.IndexOf(SearchText, at, StringComparison.OrdinalIgnoreCase)) >= 0; at += SearchText.Length)
                    matches.Add(at);
                if (matches.Count > 0) currentMatch = 0;
            }
            else if (IsTreeView && JsonTree.Count > 0)
            {
                Traverse(JsonTree[0]);
                if (treeMatches.Count > 0)
                {
                    currentMatch = 0;
                    treeMatches[0].IsCurrentMatch = true;
                    EnsureAncestorsExpanded(treeMatches[0]);
                }
            }
        }

        RaiseSearchState();

        void Traverse(JsonTreeNode node)
        {
            if (treeMatches.Count >= MaxMatches) return;
            if (node.Label.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
                || (node.Value != null && node.Value.Contains(SearchText, StringComparison.OrdinalIgnoreCase)))
            {
                node.IsMatch = true;
                treeMatches.Add(node);
            }
            foreach (var child in node.Children) Traverse(child);
        }
    }

    void ClearTreeMatches()
    {
        foreach (var m in treeMatches) { m.IsMatch = false; m.IsCurrentMatch = false; }
        treeMatches.Clear();
    }

    static void EnsureAncestorsExpanded(JsonTreeNode node)
    {
        for (var p = node.Parent; p != null; p = p.Parent)
            p.IsExpanded = true;
    }

    void RaiseSearchState()
    {
        OnPropertyChanged(nameof(MatchCount));
        OnPropertyChanged(nameof(SearchSummary));
        OnPropertyChanged(nameof(HighlightSpan));
        OnPropertyChanged(nameof(CurrentTreeMatch));
    }

    // ---- script results (ADR 0035): kept with the live response in memory, never saved ----

    public ObservableCollection<ScriptTest> Tests { get; } = new();
    public ObservableCollection<ConsoleLine> ConsoleLines { get; } = new();

    public bool HasScriptError => ScriptError != "";

    public bool HasTests => Tests.Count > 0;
    public bool HasConsole => ConsoleLines.Count > 0;

    /// <summary>"Test Results (2/3)": passed of all, like Postman; no count when no test ran.</summary>
    public string TestsHeader => Tests.Count == 0 ? "Test Results" : $"Test Results ({Tests.Count(t => t.Passed)}/{Tests.Count})";
    public string TestSummaryText => Tests.Count == 0 ? "" : $"Tests: {Tests.Count(t => t.Passed)}/{Tests.Count} passed";
    public bool AllTestsPassed => Tests.Count > 0 && Tests.All(t => t.Passed);
    public bool HasFailedTests => Tests.Any(t => !t.Passed);
    public string ConsoleHeader => ConsoleLines.Count == 0 ? "Console" : $"Console ({ConsoleLines.Count})";

    /// <summary>Shows what the scripts around the last send produced: pre-request first, then post-response.</summary>
    public void ShowScripts(ScriptReport? preRequest, ScriptReport? postResponse)
    {
        ClearScripts();
        foreach (var (which, report) in new[] { ("Pre-request", preRequest), ("Post-response", postResponse) })
        {
            if (report == null) continue;
            foreach (var line in report.Console) ConsoleLines.Add(line);
            foreach (var test in report.Tests) Tests.Add(test);
            if (report.Error == null) continue;
            ConsoleLines.Add(new("error", $"{which} script: {report.Error}"));
            ScriptError = $"The {which.ToLowerInvariant()} script stopped: {report.Error}";
        }
        RaiseScripts();
    }

    void ClearScripts()
    {
        if (Tests.Count == 0 && ConsoleLines.Count == 0 && ScriptError == "") return;
        Tests.Clear();
        ConsoleLines.Clear();
        ScriptError = "";
        RaiseScripts();
    }

    void RaiseScripts()
    {
        OnPropertyChanged(nameof(HasTests));
        OnPropertyChanged(nameof(HasConsole));
        OnPropertyChanged(nameof(TestsHeader));
        OnPropertyChanged(nameof(TestSummaryText));
        OnPropertyChanged(nameof(AllTestsPassed));
        OnPropertyChanged(nameof(HasFailedTests));
        OnPropertyChanged(nameof(ConsoleHeader));
    }

    // ---- showing responses ----

    /// <summary>Shows a live response; script results of an earlier send are cleared (<see cref="ShowScripts"/> adds this send's).</summary>
    /// <param name="graphQL">The request was a GraphQL one: a 200 that carries <c>errors</c> is said to have failed (ADR 0094).</param>
    public void Show(ResponseResult r, bool graphQL = false)
    {
        SetSelectedSaved(null);
        ClearScripts();
        Display(r, r.Streamed ? $"Closed   {MessagesText}   {r.ElapsedMs} ms   {r.SizeBytes} B" : Describe(r));
        var errors = graphQL && r.IsHttpResponse ? GraphQLErrors.Read(r.Body) : [];
        Notice = r.ViaBrowser ? ViaBrowserNotice : r.BotCheckBlocked ? BotCheckNotice
            : errors.Count > 0 ? $"{errors.Count} GraphQL error{(errors.Count == 1 ? "" : "s")}: {errors[0]}"
            : !r.Streamed && r.IsHttpResponse && Messages is [.., { Kind: nameof(StreamEventKind.Closed) } end] ? $"Incomplete: {end.Text}" : "";
    }

    // ---- live messages of a GraphQL subscription or a deferred query (ADR 0094) ----

    public ObservableCollection<StreamMessageViewModel> Messages { get; } = new();
    int messageCount;   // Messages also has the lines that say what the connection did
    public string MessagesHeader => $"Messages ({messageCount})";
    string MessagesText => $"{messageCount} message{(messageCount == 1 ? "" : "s")}";

    /// <summary>True while the response shown is, or was, a stream: the Messages tab is there.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CancelText))]
    bool isStream;

    /// <summary>What stops the send: a stream keeps what arrived, any other request is given up.</summary>
    public string CancelText => IsStream ? "Stop" : "Cancel";

    /// <summary>The message whose text is shown whole under the list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedMessageText))]
    [NotifyPropertyChangedFor(nameof(SelectedMessageColoured))]
    StreamMessageViewModel? selectedMessage;

    public string SelectedMessageText => SelectedMessage is { } m ? BodyFormatter.Pretty(m.Text, IndentSize?.Invoke() ?? 2) : "";
    public ColouredText? SelectedMessageColoured => SelectedMessageText is { Length: > 0 and <= MaxRichChars } t ? new(t, JsonHighlighter.Tokenize(t)) : null;

    /// <summary>A send begins: what the last one streamed goes.</summary>
    public void BeginSend()
    {
        Status = "Sending...";
        Notice = "";   // it was about the last response
        ClearStream();
    }

    readonly ConcurrentQueue<StreamEvent> arrived = new();
    int showScheduled;

    /// <summary>
    /// Takes what a stream reports, from whatever thread it reads on, and shows it here on the thread this is called on.
    /// It is shown a few times a second, not per message: a server can send thousands at once.
    /// </summary>
    public Action<StreamEvent> ReceiveStream()
    {
        var ui = SynchronizationContext.Current;
        return e =>
        {
            arrived.Enqueue(e);
            if (Interlocked.Exchange(ref showScheduled, 1) == 1) return;
            _ = Task.Delay(50).ContinueWith(_ =>
            {
                if (ui != null) ui.Post(_ => ShowArrived(), null); else ShowArrived();
            }, TaskScheduler.Default);
        };
    }

    /// <summary>Shows what has arrived and is not on screen yet.</summary>
    public void ShowArrived()
    {
        lock (arrived)
        {
            showScheduled = 0;   // first: what arrives from here on asks for its own round
            var kind = StreamEventKind.Closed;
            var any = false;
            while (arrived.TryDequeue(out var e))
            {
                any = true;
                kind = e.Kind;
                Messages.Add(new(e));
                if (Messages[^1].IsMessage) messageCount++;
            }
            if (!any) return;
            IsStream = true;
            Status = $"{(kind == StreamEventKind.Closed ? "Closed" : "Receiving...")}   {MessagesText}";
            OnPropertyChanged(nameof(MessagesHeader));
        }
    }

    void ClearStream()
    {
        SelectedMessage = null;
        Messages.Clear();
        messageCount = 0;
        IsStream = false;
        OnPropertyChanged(nameof(MessagesHeader));
    }

    /// <summary>Says why the response is a bot-check page and not the API's answer (ADR 0064).</summary>
    public const string BotCheckNotice = "This host answered with a bot check (such as Cloudflare's), so this is the check page, not the API's response. "
        + "On Windows, Ghostman can send it through the Edge engine (Settings > General > Bot checks); on macOS and Linux it cannot pass the check. "
        + "A request that uses a manual proxy or a client certificate is always sent directly, because the Edge engine cannot use them.";

    /// <summary>Says why a response came through the browser engine (ADR 0043): its timing and headers differ from a direct send.</summary>
    public const string ViaBrowserNotice = "Sent through the Edge engine because this host has a bot check. Hosts are listed in Settings > General > Bot checks.";

    public void ShowSaved(SavedResponse saved)
    {
        SetSelectedSaved(saved);
        ClearScripts();
        ClearStream();
        var shown = ResponseResult.FromSaved(saved);
        Display(shown, Describe(shown));   // which example it is shows in the collection tree, not here
        Notice = "";
    }

    public void Clear()
    {
        SetSelectedSaved(null);
        ClearScripts();
        ClearStream();
        Last = null;
        Status = Empty;
        OnPropertyChanged(nameof(StatusToolTip));
        Headers = Notice = "";
        Redisplay();
    }

    void SetSelectedSaved(SavedResponse? value)
    {
        selectedSaved = value;
        OnPropertyChanged(nameof(SelectedSaved));
        OnPropertyChanged(nameof(CanSave));
    }

    void Display(ResponseResult r, string statusLine)
    {
        Last = r;
        Status = statusLine;
        OnPropertyChanged(nameof(StatusToolTip));
        Headers = r.Headers;
        Redisplay();
    }

    // Recomputes everything derived from the response and the view mode.
    void Redisplay()
    {
        Body = DisplayText;
        Coloured = ComputeColoured();
        OnPropertyChanged(nameof(UseRichView));
        OnPropertyChanged(nameof(UsePlainBox));
        RebuildTree();
        RecomputeMatches();      // after Body so the highlight lands on the new text
        OnPropertyChanged(nameof(DisplayText));
    }

    ColouredText? ComputeColoured()
    {
        if (!IsTextView || Body.Length == 0 || Body.Length > MaxRichChars) return null;
        return new ColouredText(Body, viewMode == ResponseView.Pretty ? JsonHighlighter.Tokenize(Body) : []);
    }

    void RebuildTree()
    {
        JsonTree.Clear();
        TreeMessage = "";
        if (viewMode == ResponseView.Tree && last != null)     // built only when the tree is on screen
        {
            var root = JsonTreeBuilder.Build(last.Body);
            if (root == null) TreeMessage = last.IsHttpResponse ? "Response is not JSON." : "";
            else { Watch(root); JsonTree.Add(root); }
        }
        RefreshRows();

        void Watch(JsonTreeNode node)
        {
            node.PropertyChanged += OnNodeChanged;
            foreach (var child in node.Children) Watch(child);
        }
    }

    void OnNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JsonTreeNode.IsExpanded) && !settingExpanded) RefreshRows();
    }

    // Brings TreeRows in line with the expanded nodes. An expand or collapse changes one run of lines, so only that run
    // is removed and inserted: the list keeps its scroll position and selection.
    void RefreshRows() => SyncRows(TreeRows, JsonTree, n => n.IsExpanded ? n.Children : []);

    /// <summary>Makes <paramref name="shown"/> the lines of the open tree under <paramref name="roots"/> by replacing only the run of lines that differs.</summary>
    internal static void SyncRows<T>(ObservableCollection<T> shown, IEnumerable<T> roots, Func<T, IEnumerable<T>> children) where T : class
    {
        var rows = new List<T>();
        void Add(T node)
        {
            rows.Add(node);
            foreach (var child in children(node)) Add(child);
        }
        foreach (var root in roots) Add(root);
        var same = 0;
        while (same < rows.Count && same < shown.Count && rows[same] == shown[same]) same++;
        var tail = 0;
        while (tail < rows.Count - same && tail < shown.Count - same && rows[^(tail + 1)] == shown[^(tail + 1)]) tail++;
        for (var i = shown.Count - tail - 1; i >= same; i--) shown.RemoveAt(i);
        for (var i = same; i < rows.Count - tail; i++) shown.Insert(i, rows[i]);
    }

    void SetExpanded(bool expanded)
    {
        settingExpanded = true;
        try { foreach (var root in JsonTree) Visit(root, root, expanded); }
        finally { settingExpanded = false; }
        RefreshRows();

        static void Visit(JsonTreeNode node, JsonTreeNode root, bool expanded)
        {
            node.IsExpanded = expanded || node == root;   // the root stays open so something remains visible
            foreach (var child in node.Children) Visit(child, root, expanded);
        }
    }

    /// <summary>The whole status line, which the window may clip, plus the framework's own text for a failure (#59).</summary>
    public string StatusToolTip => last?.ErrorDetail is { } detail && detail != last.Error ? $"{Status}\n\n{detail}" : Status;

    static string Describe(ResponseResult r) => r.Error != null
        ? $"Error: {r.Error}"   // no timing: a failed send has nothing worth timing (#59)
        : $"{r.Status} {r.Reason}   {r.ElapsedMs} ms   {r.SizeBytes} B{(r.ViaBrowser ? "   via Edge" : "")}{(r.RedirectedTo != null ? "   from " + r.RedirectedTo : "")}";
}
