using System.Runtime.InteropServices;
using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class ResponseViewerTests
{
    const string Json = "{\"users\":[{\"id\":1,\"name\":\"ann\"},{\"id\":2,\"name\":\"bob\"}],\"ok\":true,\"none\":null}";

    static ResponseResult Ok(string body) => new(200, "OK", 5, body.Length, "H: v", body, null);

    static ResponseViewModel Shown(string body)
    {
        var vm = new ResponseViewModel();
        vm.Show(Ok(body));
        return vm;
    }

    // ---- JSON tree (Core) ----

    [Fact]
    public void Tree_has_objects_arrays_and_primitives_with_readable_lines()
    {
        var root = JsonTreeBuilder.Build(Json)!;

        Assert.Equal("root {3}", root.Display);
        var users = root.Children[0];
        Assert.Equal("users [2]", users.Display);
        Assert.Equal("[0] {2}", users.Children[0].Display);
        Assert.Equal("id: 1", users.Children[0].Children[0].Display);
        Assert.Equal("name: \"ann\"", users.Children[0].Children[1].Display);
        Assert.Equal("ok: true", root.Children[1].Display);
        Assert.Equal("none: null", root.Children[2].Display);
    }

    [Fact]
    public void Tree_expands_the_first_two_levels_only()
    {
        var root = JsonTreeBuilder.Build(Json)!;

        Assert.True(root.IsExpanded);
        Assert.True(root.Children[0].IsExpanded);                  // users
        Assert.False(root.Children[0].Children[0].IsExpanded);     // users[0], depth 2
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("{ broken")]
    public void Tree_is_null_for_text_that_is_not_json(string body) => Assert.Null(JsonTreeBuilder.Build(body));

    [Fact]
    public void Tree_for_a_json_primitive_is_a_single_line()
    {
        Assert.Equal("root: 42", JsonTreeBuilder.Build("42")!.Display);
        Assert.Equal("root: \"hi\"", JsonTreeBuilder.Build("\"hi\"")!.Display);
    }

    [Fact]
    public void Tree_escapes_string_values_and_keeps_unicode()
    {
        var node = JsonTreeBuilder.Build("{\"s\":\"a\\\"b\\né\"}")!.Children[0];

        Assert.Equal("s: \"a\\\"b\\né\"", node.Display);
    }

    [Fact]
    public void Tree_is_cut_off_at_the_node_limit_with_a_marker()
    {
        var big = "[" + string.Join(",", Enumerable.Range(0, 100)) + "]";

        var root = JsonTreeBuilder.Build(big, maxNodes: 10)!;

        Assert.Equal(10, root.Children.Count - 1 + 1);            // 9 items fit after the root, plus the marker
        Assert.Equal("…", root.Children[^1].Label);
        Assert.Contains("truncated after 10 nodes", root.Children[^1].Value);
    }

    [Fact]
    public void Tree_exactly_at_the_limit_is_not_marked_truncated()
    {
        var root = JsonTreeBuilder.Build("[1,2,3]", maxNodes: 4)!;     // root + 3 items

        Assert.Equal(3, root.Children.Count);
        Assert.DoesNotContain(root.Children, c => c.Label == "…");
    }

    [Fact]
    public void Tree_nodes_notify_when_expanded_changes()
    {
        var node = new JsonTreeNode("n", JsonValueKind.Object);
        var raised = 0;
        node.PropertyChanged += (_, _) => raised++;

        node.IsExpanded = true;
        node.IsExpanded = true;

        Assert.Equal(1, raised);
    }

    [Fact]
    public void Tree_nodes_have_parent_references_wired()
    {
        var root = JsonTreeBuilder.Build(Json)!;
        Assert.Null(root.Parent);

        var users = root.Children[0];
        Assert.Same(root, users.Parent);

        var user0 = users.Children[0];
        Assert.Same(users, user0.Parent);

        var id = user0.Children[0];
        Assert.Same(user0, id.Parent);
    }

    [Fact]
    public void Tree_nodes_notify_when_match_flags_change()
    {
        var node = new JsonTreeNode("key", JsonValueKind.String, "\"val\"");
        var matchCount = 0;
        var currentMatchCount = 0;
        node.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(JsonTreeNode.IsMatch)) matchCount++;
            if (e.PropertyName == nameof(JsonTreeNode.IsCurrentMatch)) currentMatchCount++;
        };

        node.IsMatch = true;
        node.IsMatch = true;
        Assert.Equal(1, matchCount);

        node.IsCurrentMatch = true;
        node.IsCurrentMatch = true;
        Assert.Equal(1, currentMatchCount);
    }

    [Fact]
    public void Tree_nodes_Matches_evaluates_key_and_value()
    {
        var node = new JsonTreeNode("userName", JsonValueKind.String, "\"JohnDoe\"");

        Assert.True(node.Matches("username"));
        Assert.True(node.Matches("johndoe"));
        Assert.True(node.Matches("name"));
        Assert.True(node.Matches("doe"));
        Assert.False(node.Matches("xyz"));
    }

    // ---- Pretty / Raw ----

    [Fact]
    public void Pretty_is_the_default_and_indents_json()
    {
        var vm = Shown(Json);

        Assert.Equal(ResponseView.Pretty, vm.ViewMode);
        Assert.Contains("\n  \"users\": [", vm.Body);
    }

    [Fact]
    public void Raw_shows_the_body_exactly_as_received_and_switching_back_re_indents()
    {
        var vm = Shown(Json);

        vm.ViewMode = ResponseView.Raw;
        Assert.Equal(Json, vm.Body);

        vm.ViewMode = ResponseView.Pretty;
        Assert.Contains("\n  ", vm.Body);
    }

    [Fact]
    public void Non_json_is_unchanged_in_every_text_view()
    {
        var vm = Shown("plain <b>text</b>");

        Assert.Equal("plain <b>text</b>", vm.Body);
        vm.ViewMode = ResponseView.Raw;
        Assert.Equal("plain <b>text</b>", vm.Body);
    }

    [Fact]
    public void The_chosen_view_sticks_when_the_next_response_arrives()
    {
        var vm = Shown(Json);
        vm.ViewMode = ResponseView.Raw;

        vm.Show(Ok("{\"next\":1}"));

        Assert.Equal(ResponseView.Raw, vm.ViewMode);
        Assert.Equal("{\"next\":1}", vm.Body);
    }

    [Fact]
    public void View_flags_follow_the_mode()
    {
        var vm = new ResponseViewModel();
        Assert.True(vm.IsTextView);

        vm.ViewMode = ResponseView.Tree;
        Assert.True(vm.IsTreeView);
        Assert.False(vm.IsTextView);
    }

    // ---- tree view model ----

    [Fact]
    public void Tree_view_builds_the_tree_for_json_and_a_message_otherwise()
    {
        var vm = Shown(Json);
        Assert.Empty(vm.JsonTree);                               // not built while a text view is shown

        vm.ViewMode = ResponseView.Tree;
        Assert.Equal("root {3}", vm.JsonTree.Single().Display);
        Assert.Equal("", vm.TreeMessage);

        vm.Show(Ok("not json"));
        Assert.Empty(vm.JsonTree);
        Assert.Equal("Response is not JSON.", vm.TreeMessage);
    }

    [Fact]
    public void Tree_follows_new_responses_and_clears_with_the_response()
    {
        var vm = Shown(Json);
        vm.ViewMode = ResponseView.Tree;

        vm.Show(Ok("[1,2]"));
        Assert.Equal("root [2]", vm.JsonTree.Single().Display);

        vm.Clear();
        Assert.Empty(vm.JsonTree);
        Assert.Equal("", vm.TreeMessage);
    }

    [Fact]
    public void Expand_all_and_collapse_all_keep_the_root_open()
    {
        var vm = Shown(Json);
        vm.ViewMode = ResponseView.Tree;
        var root = vm.JsonTree.Single();
        var deep = root.Children[0].Children[0];

        vm.ExpandAllCommand.Execute(null);
        Assert.True(deep.IsExpanded);

        vm.CollapseAllCommand.Execute(null);
        Assert.False(deep.IsExpanded);
        Assert.False(root.Children[0].IsExpanded);
        Assert.True(root.IsExpanded);
    }

    // ---- indent size ----

    [Fact]
    public void Pretty_view_and_copy_indent_by_the_size_from_settings_and_follow_a_change()
    {
        var indent = 4;
        var vm = new ResponseViewModel { IndentSize = () => indent };
        string? copied = null;
        vm.CopyToClipboard = t => copied = t;

        vm.Show(Ok("{\"a\":{\"b\":1}}"));
        Assert.Equal("{\n    \"a\": {\n        \"b\": 1\n    }\n}", vm.Body.Replace("\r\n", "\n"));
        Assert.Equal(vm.Body, vm.Coloured!.Text);

        indent = 8;
        vm.RefreshIndent();
        vm.CopyCommand.Execute(null);
        Assert.Equal("{\n        \"a\": {\n                \"b\": 1\n        }\n}", vm.Body.Replace("\r\n", "\n"));
        Assert.Equal(vm.Body, copied);
    }

    [Fact]
    public void Raw_view_is_not_touched_by_the_indent_size()
    {
        var vm = new ResponseViewModel { IndentSize = () => 10, ViewMode = ResponseView.Raw };

        vm.Show(Ok("{\"a\":\n  1}"));

        Assert.Equal("{\"a\":\n  1}", vm.Body);
    }

    // ---- copy ----

    [Fact]
    public void Copy_puts_the_shown_text_on_the_clipboard_pretty_or_raw()
    {
        var vm = Shown(Json);
        string? copied = null;
        vm.CopyToClipboard = t => copied = t;

        vm.CopyCommand.Execute(null);
        Assert.Contains("\n  \"users\"", copied);
        Assert.Equal("Copied to clipboard.", vm.Notice);

        vm.ViewMode = ResponseView.Raw;
        vm.CopyCommand.Execute(null);
        Assert.Equal(Json, copied);
    }

    [Fact]
    public void Copy_in_tree_view_copies_the_indented_text()
    {
        var vm = Shown(Json);
        vm.ViewMode = ResponseView.Tree;
        string? copied = null;
        vm.CopyToClipboard = t => copied = t;

        vm.CopyCommand.Execute(null);

        Assert.Equal(BodyFormatter.Pretty(Json), copied);
    }

    [Fact]
    public void Copy_without_a_response_or_a_clipboard_does_nothing_and_a_locked_clipboard_is_reported()
    {
        var empty = new ResponseViewModel();
        var called = false;
        empty.CopyToClipboard = _ => called = true;
        empty.CopyCommand.Execute(null);
        Assert.False(called);

        var noClipboard = Shown(Json);
        noClipboard.CopyCommand.Execute(null);
        Assert.Equal("", noClipboard.Notice);

        var locked = Shown(Json);
        locked.CopyToClipboard = _ => throw new ExternalException("CLIPBRD_E_CANT_OPEN");
        locked.CopyCommand.Execute(null);
        Assert.StartsWith("Could not copy:", locked.Notice);
    }

    // ---- search ----

    [Fact]
    public void Search_finds_case_insensitive_matches_and_selects_the_first()
    {
        var vm = Shown("Name name NAME other");

        vm.SearchText = "name";

        Assert.Equal(3, vm.MatchCount);
        Assert.Equal("1 of 3", vm.SearchSummary);
        Assert.Equal(new TextSpan(0, 4), vm.HighlightSpan);
    }

    [Fact]
    public void Next_and_previous_wrap_around()
    {
        var vm = Shown("ab ab ab");
        vm.SearchText = "ab";

        vm.NextMatchCommand.Execute(null);
        Assert.Equal(new TextSpan(3, 2), vm.HighlightSpan);
        vm.NextMatchCommand.Execute(null);
        vm.NextMatchCommand.Execute(null);                       // wraps to the first
        Assert.Equal(new TextSpan(0, 2), vm.HighlightSpan);
        Assert.Equal("1 of 3", vm.SearchSummary);

        vm.PreviousMatchCommand.Execute(null);                   // wraps to the last
        Assert.Equal(new TextSpan(6, 2), vm.HighlightSpan);
    }

    [Fact]
    public void Matches_do_not_overlap()
    {
        var vm = Shown("aaaa");

        vm.SearchText = "aa";

        Assert.Equal(2, vm.MatchCount);
    }

    [Fact]
    public void No_match_empty_search_and_stepping_with_no_matches_are_handled()
    {
        var vm = Shown("hello");

        Assert.Equal("", vm.SearchSummary);

        vm.SearchText = "zzz";
        Assert.Equal("No matches", vm.SearchSummary);
        Assert.Null(vm.HighlightSpan);
        vm.NextMatchCommand.Execute(null);
        vm.PreviousMatchCommand.Execute(null);
        Assert.Null(vm.HighlightSpan);

        vm.SearchText = "";
        Assert.Equal("", vm.SearchSummary);
        Assert.Equal(0, vm.MatchCount);
    }

    [Fact]
    public void Search_runs_on_the_text_that_is_shown_so_it_follows_pretty_and_raw()
    {
        var vm = Shown("{\"a\":1,\"b\":2}");
        vm.SearchText = "\"b\"";
        var prettyStart = vm.HighlightSpan!.Value.Start;

        vm.ViewMode = ResponseView.Raw;

        Assert.NotEqual(prettyStart, vm.HighlightSpan!.Value.Start);
        Assert.Equal("{\"a\":1,\"b\":2}".IndexOf("\"b\"", StringComparison.Ordinal), vm.HighlightSpan.Value.Start);
    }

    [Fact]
    public void A_new_response_is_searched_again_with_the_same_text()
    {
        var vm = Shown("alpha");
        vm.SearchText = "ta";
        Assert.Equal("No matches", vm.SearchSummary);

        vm.Show(Ok("beta gamma theta"));

        Assert.Equal(2, vm.MatchCount);
        Assert.Equal(new TextSpan(2, 2), vm.HighlightSpan);
    }

    [Fact]
    public void Search_works_in_tree_view_and_navigates_matches()
    {
        var vm = Shown("{\"users\":[{\"name\":\"ann\"},{\"name\":\"bob\"}],\"count\":2}");
        vm.ViewMode = ResponseView.Tree;

        vm.SearchText = "name";
        Assert.Equal(2, vm.MatchCount);
        Assert.Equal("1 of 2", vm.SearchSummary);
        Assert.Null(vm.HighlightSpan);
        Assert.NotNull(vm.CurrentTreeMatch);
        Assert.Equal("name", vm.CurrentTreeMatch!.Label);

        var root = vm.JsonTree.Single();
        var users = root.Children[0];
        var annName = users.Children[0].Children[0];
        var bobName = users.Children[1].Children[0];

        Assert.True(annName.IsMatch);
        Assert.True(annName.IsCurrentMatch);
        Assert.True(bobName.IsMatch);
        Assert.False(bobName.IsCurrentMatch);

        // Next wraps and changes current match
        vm.NextMatchCommand.Execute(null);
        Assert.Equal("2 of 2", vm.SearchSummary);
        Assert.False(annName.IsCurrentMatch);
        Assert.True(bobName.IsCurrentMatch);

        vm.NextMatchCommand.Execute(null);
        Assert.Equal("1 of 2", vm.SearchSummary);
        Assert.True(annName.IsCurrentMatch);

        vm.PreviousMatchCommand.Execute(null);
        Assert.Equal("2 of 2", vm.SearchSummary);
        Assert.True(bobName.IsCurrentMatch);
    }

    [Fact]
    public void Search_in_tree_view_auto_expands_collapsed_ancestors()
    {
        var vm = Shown("{\"level1\":{\"level2\":{\"level3\":{\"target\":\"found\"}}}}");
        vm.ViewMode = ResponseView.Tree;

        vm.CollapseAllCommand.Execute(null);
        var root = vm.JsonTree.Single();
        var l1 = root.Children[0];
        var l2 = l1.Children[0];
        var l3 = l2.Children[0];
        var target = l3.Children[0];

        Assert.False(l1.IsExpanded);
        Assert.False(l2.IsExpanded);
        Assert.False(l3.IsExpanded);

        vm.SearchText = "found";
        Assert.Equal(1, vm.MatchCount);
        Assert.True(target.IsMatch);
        Assert.True(target.IsCurrentMatch);

        // Ancestors are now auto-expanded so the match is visible
        Assert.True(root.IsExpanded);
        Assert.True(l1.IsExpanded);
        Assert.True(l2.IsExpanded);
        Assert.True(l3.IsExpanded);
    }

    [Fact]
    public void Search_switches_between_tree_and_text_views()
    {
        var vm = Shown("{\"key\":\"value\"}");
        vm.SearchText = "value";

        Assert.Equal(1, vm.MatchCount);
        Assert.NotNull(vm.HighlightSpan);

        vm.ViewMode = ResponseView.Tree;
        Assert.Equal(1, vm.MatchCount);
        Assert.Equal("1 of 1", vm.SearchSummary);
        Assert.Null(vm.HighlightSpan);
        Assert.NotNull(vm.CurrentTreeMatch);
        Assert.True(vm.CurrentTreeMatch!.IsCurrentMatch);

        vm.ViewMode = ResponseView.Pretty;
        Assert.Equal(1, vm.MatchCount);
        Assert.NotNull(vm.HighlightSpan);
        Assert.Null(vm.CurrentTreeMatch);
    }

    [Fact]
    public void Non_json_in_tree_view_shows_no_matches_when_searched()
    {
        var vm = Shown("ab ab");
        vm.ViewMode = ResponseView.Tree;
        vm.SearchText = "ab";

        Assert.Equal(0, vm.MatchCount);
        Assert.Equal("No matches", vm.SearchSummary);
        Assert.Null(vm.CurrentTreeMatch);

        vm.ViewMode = ResponseView.Pretty;
        Assert.Equal(2, vm.MatchCount);
        Assert.Equal("1 of 2", vm.SearchSummary);
    }

    [Fact]
    public void Matches_are_capped_so_a_huge_body_stays_responsive()
    {
        var vm = Shown(new string('a', 20_000));

        vm.SearchText = "a";

        Assert.Equal(10_000, vm.MatchCount);
        Assert.EndsWith("+", vm.SearchSummary);
    }

    [Fact]
    public void Search_state_changes_are_announced()
    {
        var vm = Shown("ab");
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.SearchText = "a";

        Assert.Contains(nameof(ResponseViewModel.HighlightSpan), raised);
        Assert.Contains(nameof(ResponseViewModel.SearchSummary), raised);
        Assert.Contains(nameof(ResponseViewModel.MatchCount), raised);
    }

    // ---- saved responses and export go through the same views ----

    [Fact]
    public void A_saved_response_is_shown_pretty_even_though_it_is_stored_as_received()
    {
        var vm = new ResponseViewModel();

        vm.ShowSaved(Ok(Json).ToSaved(DateTime.UtcNow));

        Assert.Equal(Json, vm.Last!.Body);
        Assert.Contains("\n  ", vm.Body);
    }

    // ---- Tree lines for the virtualized list (#214) ----

    [Fact]
    public void Tree_rows_are_the_visible_lines_and_follow_expand_and_collapse()
    {
        var vm = Shown(Json);
        vm.ViewMode = ResponseView.Tree;
        Assert.Equal(["root", "users", "[0]", "[1]", "ok", "none"], vm.TreeRows.Select(n => n.Label));

        var users = vm.JsonTree[0].Children[0];
        users.Children[1].IsExpanded = true;
        Assert.Equal(["root", "users", "[0]", "[1]", "id", "name", "ok", "none"], vm.TreeRows.Select(n => n.Label));
        Assert.Equal(3, vm.TreeRows[4].Depth);

        users.IsExpanded = false;
        Assert.Equal(["root", "users", "ok", "none"], vm.TreeRows.Select(n => n.Label));

        users.IsExpanded = true;   // [1] kept its own expanded state
        Assert.Equal(["root", "users", "[0]", "[1]", "id", "name", "ok", "none"], vm.TreeRows.Select(n => n.Label));
    }

    [Fact]
    public void Tree_rows_follow_expand_all_collapse_all_and_leave_the_tree_view()
    {
        var vm = Shown(Json);
        vm.ViewMode = ResponseView.Tree;

        vm.ExpandAllCommand.Execute(null);
        Assert.Equal(10, vm.TreeRows.Count);   // every node
        vm.CollapseAllCommand.Execute(null);
        Assert.Equal(["root", "users", "ok", "none"], vm.TreeRows.Select(n => n.Label));   // the root stays open

        vm.ViewMode = ResponseView.Raw;
        Assert.Empty(vm.TreeRows);
    }
}
