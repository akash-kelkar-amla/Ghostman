using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

public class ResponseViewModel : ObservableObject
{
    const string Empty = "No response yet";
    const int MaxMatches = 10_000;

    /// <summary>Longer bodies use a plain text box: a rich document of tens of thousands of runs would make the window sluggish.</summary>
    public const int MaxRichChars = 200_000;

    public static ResponseView[] ViewModes { get; } = Enum.GetValues<ResponseView>();

    string status = Empty, body = "", headers = "", notice = "", searchText = "", treeMessage = "";
    ResponseResult? last;
    SavedResponse? selectedSaved;
    ResponseView viewMode = ResponseView.Pretty;
    readonly List<int> matches = new();
    readonly List<JsonTreeNode> treeMatches = new();
    int currentMatch = -1;
    ColouredText? coloured;

    public ResponseViewModel()
    {
        CopyCommand = new(Copy);
        ExpandAllCommand = new(() => SetExpanded(true));
        CollapseAllCommand = new(() => SetExpanded(false));
        NextMatchCommand = new(() => StepMatch(+1));
        PreviousMatchCommand = new(() => StepMatch(-1));
    }

    public string Status { get => status; set => Set(ref status, value); }

    /// <summary>The body text as the current view shows it (indented JSON, or raw).</summary>
    public string Body { get => body; private set => Set(ref body, value); }
    public string Headers { get => headers; private set => Set(ref headers, value); }

    /// <summary>One-line feedback about the last save, rename, export or copy; cleared when another response is shown.</summary>
    public string Notice { get => notice; set => Set(ref notice, value); }

    /// <summary>The response currently shown, live or saved. Null before the first send.</summary>
    public ResponseResult? Last
    {
        get => last;
        private set { last = value; Raise(); Raise(nameof(HasResponse)); Raise(nameof(CanSave)); }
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

    // ---- views: pretty / raw / tree ----

    public ResponseView ViewMode
    {
        get => viewMode;
        set
        {
            if (viewMode == value) return;
            viewMode = value;
            Raise();
            Raise(nameof(IsTextView));
            Raise(nameof(IsTreeView));
            Redisplay();
        }
    }

    public bool IsTextView => viewMode != ResponseView.Tree;
    public bool IsTreeView => viewMode == ResponseView.Tree;

    /// <summary>
    /// The text shown in the rich view, with its coloured tokens: JSON gets colours in Pretty view; Raw view, non-JSON
    /// text and the like carry no tokens and show plain. Null in Tree view, for an empty body, and for bodies over
    /// <see cref="MaxRichChars"/>, which use the plain text box. The rich view also marks the current search match.
    /// </summary>
    public ColouredText? Coloured { get => coloured; private set { coloured = value; Raise(); } }

    public bool UseRichView => coloured != null;

    /// <summary>The plain text box is shown only for bodies too large for the rich view.</summary>
    public bool UsePlainBox => IsTextView && coloured == null && body.Length > 0;

    /// <summary>The text that Copy and Export use: the raw body in Raw view, otherwise indented when it is JSON.</summary>
    public string DisplayText => last == null ? "" : viewMode == ResponseView.Raw ? last.Body : BodyFormatter.Pretty(last.Body, IndentSize?.Invoke() ?? 2);

    /// <summary>Spaces per indent level for the Pretty view, read from Settings; set by the app. Until set, 2.</summary>
    public Func<int>? IndentSize { get; set; }

    /// <summary>Call when the indent size has changed, so the response on screen follows.</summary>
    public void RefreshIndent() => Redisplay();

    /// <summary>Root of the JSON tree (zero or one node); empty when the body is not JSON.</summary>
    public ObservableCollection<JsonTreeNode> JsonTree { get; } = new();

    /// <summary>Why the tree is empty, e.g. "Response is not JSON."; blank when there is a tree.</summary>
    public string TreeMessage { get => treeMessage; private set => Set(ref treeMessage, value); }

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

    public string SearchText
    {
        get => searchText;
        set { if (Set(ref searchText, value)) RecomputeMatches(); }
    }

    public int MatchCount => IsTextView ? matches.Count : treeMatches.Count;

    /// <summary>"3 of 12", "No matches", or blank when nothing is being searched.</summary>
    public string SearchSummary =>
        searchText == "" ? "" :
        MatchCount == 0 ? "No matches" :
        $"{currentMatch + 1} of {MatchCount}{(MatchCount >= MaxMatches ? "+" : "")}";

    /// <summary>The current match, for the view to select and scroll to; null when there is none or in Tree view.</summary>
    public TextSpan? HighlightSpan => IsTextView && currentMatch >= 0 && currentMatch < matches.Count ? new TextSpan(matches[currentMatch], searchText.Length) : null;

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

        if (searchText != "")
        {
            if (IsTextView)
            {
                for (var at = 0; matches.Count < MaxMatches && (at = body.IndexOf(searchText, at, StringComparison.OrdinalIgnoreCase)) >= 0; at += searchText.Length)
                    matches.Add(at);
                if (matches.Count > 0) currentMatch = 0;
            }
            else if (IsTreeView && JsonTree.Count > 0)
            {
                FindTreeMatches();
                if (treeMatches.Count > 0)
                {
                    currentMatch = 0;
                    treeMatches[0].IsCurrentMatch = true;
                }
            }
        }

        RaiseSearchState();
    }

    void ClearTreeMatches()
    {
        foreach (var node in treeMatches)
        {
            node.IsMatch = false;
            node.IsCurrentMatch = false;
        }
        treeMatches.Clear();
    }

    void FindTreeMatches()
    {
        foreach (var root in JsonTree)
            Traverse(root);

        void Traverse(JsonTreeNode node)
        {
            if (treeMatches.Count >= MaxMatches) return;
            if (node.Matches(searchText))
            {
                node.IsMatch = true;
                treeMatches.Add(node);
                EnsureAncestorsExpanded(node);
            }
            foreach (var child in node.Children)
                Traverse(child);
        }
    }

    static void EnsureAncestorsExpanded(JsonTreeNode node)
    {
        for (var p = node.Parent; p != null; p = p.Parent)
            p.IsExpanded = true;
    }

    void RaiseSearchState()
    {
        Raise(nameof(MatchCount));
        Raise(nameof(SearchSummary));
        Raise(nameof(HighlightSpan));
        Raise(nameof(CurrentTreeMatch));
    }

    // ---- script results (ADR 0035): kept with the live response in memory, never saved ----

    public ObservableCollection<ScriptTest> Tests { get; } = new();
    public ObservableCollection<ConsoleLine> ConsoleLines { get; } = new();

    string scriptError = "";

    /// <summary>Why a script stopped early, naming which one; empty when every script ran to the end.</summary>
    public string ScriptError { get => scriptError; private set { Set(ref scriptError, value); Raise(nameof(HasScriptError)); } }
    public bool HasScriptError => scriptError != "";

    public bool HasTests => Tests.Count > 0;
    public bool HasConsole => ConsoleLines.Count > 0;

    /// <summary>"Test Results (2/3)": passed of all, like Postman; no count when no test ran.</summary>
    public string TestsHeader => Tests.Count == 0 ? "Test Results" : $"Test Results ({Tests.Count(t => t.Passed)}/{Tests.Count})";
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
        if (Tests.Count == 0 && ConsoleLines.Count == 0 && scriptError == "") return;
        Tests.Clear();
        ConsoleLines.Clear();
        ScriptError = "";
        RaiseScripts();
    }

    void RaiseScripts()
    {
        Raise(nameof(HasTests));
        Raise(nameof(HasConsole));
        Raise(nameof(TestsHeader));
        Raise(nameof(ConsoleHeader));
    }

    // ---- showing responses ----

    /// <summary>Shows a live response; script results of an earlier send are cleared (<see cref="ShowScripts"/> adds this send's).</summary>
    public void Show(ResponseResult r)
    {
        SetSelectedSaved(null);
        ClearScripts();
        Display(r, Describe(r));
        Notice = r.ViaBrowser ? ViaBrowserNotice : "";
    }

    /// <summary>Says why a response came through the browser engine (ADR 0043): its timing and headers differ from a direct send.</summary>
    public const string ViaBrowserNotice = "Sent through the Edge engine because this host has a bot check. Hosts are listed in Settings > General > Bot checks.";

    public void ShowSaved(SavedResponse saved)
    {
        SetSelectedSaved(saved);
        ClearScripts();
        var shown = ResponseResult.FromSaved(saved);
        Display(shown, Describe(shown));   // which example it is shows in the collection tree, not here
        Notice = "";
    }

    public void Clear()
    {
        SetSelectedSaved(null);
        ClearScripts();
        Last = null;
        Status = Empty;
        Headers = Notice = "";
        Redisplay();
    }

    void SetSelectedSaved(SavedResponse? value)
    {
        selectedSaved = value;
        Raise(nameof(SelectedSaved));
        Raise(nameof(CanSave));
    }

    void Display(ResponseResult r, string statusLine)
    {
        Last = r;
        Status = statusLine;
        Headers = r.Headers;
        Redisplay();
    }

    // Recomputes everything derived from the response and the view mode.
    void Redisplay()
    {
        Body = DisplayText;
        Coloured = ComputeColoured();
        Raise(nameof(UseRichView));
        Raise(nameof(UsePlainBox));
        RebuildTree();
        RecomputeMatches();      // after Body so the highlight lands on the new text
        Raise(nameof(DisplayText));
    }

    ColouredText? ComputeColoured()
    {
        if (!IsTextView || body.Length == 0 || body.Length > MaxRichChars) return null;
        return new ColouredText(body, viewMode == ResponseView.Pretty ? JsonHighlighter.Tokenize(body) : []);
    }

    void RebuildTree()
    {
        JsonTree.Clear();
        TreeMessage = "";
        if (viewMode != ResponseView.Tree || last == null) return;     // built only when the tree is on screen
        var root = JsonTreeBuilder.Build(last.Body);
        if (root == null) TreeMessage = last.IsHttpResponse ? "Response is not JSON." : "";
        else JsonTree.Add(root);
    }

    void SetExpanded(bool expanded)
    {
        foreach (var root in JsonTree) Visit(root, root, expanded);

        static void Visit(JsonTreeNode node, JsonTreeNode root, bool expanded)
        {
            node.IsExpanded = expanded || node == root;   // the root stays open so something remains visible
            foreach (var child in node.Children) Visit(child, root, expanded);
        }
    }

    static string Describe(ResponseResult r) => r.Error != null
        ? $"Error: {r.Error}  ({r.ElapsedMs} ms)"
        : $"{r.Status} {r.Reason}   {r.ElapsedMs} ms   {r.SizeBytes} B{(r.ViaBrowser ? "   via Edge" : "")}";
}
