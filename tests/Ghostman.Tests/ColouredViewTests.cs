using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Ghostman.Core.Http;
using Ghostman.ViewModels;
using Ghostman.Views;
using static Ghostman.Tests.UiHarness;

namespace Ghostman.Tests;

public class ColouredViewTests
{
    const string Json = "{\"users\":[{\"id\":1,\"name\":\"ann admin\",\"active\":true,\"manager\":null}],\"total\":1}";

    static ResponseResult Ok(string body) => new(200, "OK", 1, body.Length, "", body, null);

    // ---- pretty-printed output stays readable ----

    [Fact]
    public void Pretty_keeps_quotes_and_non_ascii_readable_instead_of_unicode_escapes()
    {
        var pretty = BodyFormatter.Pretty("{\"s\":\"say \\\"hi\\\" é 日本\"}");

        Assert.Contains("\"say \\\"hi\\\" é 日本\"", pretty);
        Assert.DoesNotContain("\\u", pretty);
    }

    // ---- view model: when each control is used ----

    [Fact]
    public void Pretty_json_is_coloured_and_the_rich_view_is_used()
    {
        var vm = new ResponseViewModel();

        vm.Show(Ok(Json));

        Assert.NotNull(vm.Coloured);
        Assert.Equal(vm.Body, vm.Coloured!.Text);                       // the search offsets and the painted text agree
        Assert.Contains(vm.Coloured.Tokens, t => t.Kind == JsonTokenKind.Key);
        Assert.True(vm.UseRichView);
        Assert.False(vm.UsePlainBox);
    }

    [Fact]
    public void Raw_uses_the_rich_view_but_without_colours()
    {
        var vm = new ResponseViewModel();
        vm.Show(Ok(Json));

        vm.ViewMode = ResponseView.Raw;

        Assert.Equal(Json, vm.Coloured!.Text);
        Assert.Empty(vm.Coloured.Tokens);
        Assert.True(vm.UseRichView);
    }

    [Fact]
    public void Non_json_text_in_pretty_view_shows_plain_in_the_rich_view()
    {
        var vm = new ResponseViewModel();

        vm.Show(Ok("<html>not json</html>"));

        Assert.Empty(vm.Coloured!.Tokens);
        Assert.True(vm.UseRichView);
    }

    [Fact]
    public void Tree_view_and_an_empty_body_use_neither_text_control()
    {
        var vm = new ResponseViewModel();
        vm.Show(Ok(Json));

        vm.ViewMode = ResponseView.Tree;
        Assert.Null(vm.Coloured);
        Assert.False(vm.UseRichView);
        Assert.False(vm.UsePlainBox);

        vm.ViewMode = ResponseView.Pretty;
        vm.Show(Ok(""));
        Assert.Null(vm.Coloured);
        Assert.False(vm.UsePlainBox);
    }

    [Fact]
    public void A_body_over_the_limit_uses_the_plain_box()
    {
        var vm = new ResponseViewModel();

        vm.Show(Ok("{\"t\":\"" + new string('x', ResponseViewModel.MaxRichChars) + "\"}"));

        Assert.Null(vm.Coloured);
        Assert.False(vm.UseRichView);
        Assert.True(vm.UsePlainBox);
    }

    [Fact]
    public void Switching_views_announces_which_control_to_show()
    {
        var vm = new ResponseViewModel();
        vm.Show(Ok(Json));
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.ViewMode = ResponseView.Tree;

        Assert.Contains(nameof(ResponseViewModel.UseRichView), raised);
        Assert.Contains(nameof(ResponseViewModel.UsePlainBox), raised);
        Assert.Contains(nameof(ResponseViewModel.Coloured), raised);
    }

    // ---- the real window ----

    static CodeEditor Editor(Window w) => (CodeEditor)w.FindName("ResponseBody");

    // The indented body uses the platform line ending (CRLF on Windows); the document text is compared with line endings normalised.
    static string Normalize(string text) => text.Replace("\r\n", "\n");

    [Fact]
    public void The_pretty_view_paints_each_kind_of_token_in_its_own_colour_and_keeps_the_text_intact() => InWindow((window, vm) =>
    {
        var box = Editor(window);

        Assert.True(box.IsVisible);
        Assert.Equal(Normalize(vm.Response.Body), Normalize(box.Text));
        Assert.NotNull(box.ColouredText);
        Assert.NotEmpty(box.ColouredText.Tokens);

        var keyBrush = box.Colorizer.GetBrushForKind(JsonTokenKind.Key);
        var strBrush = box.Colorizer.GetBrushForKind(JsonTokenKind.String);
        var numBrush = box.Colorizer.GetBrushForKind(JsonTokenKind.Number);
        var litBrush = box.Colorizer.GetBrushForKind(JsonTokenKind.Literal);

        Assert.NotNull(keyBrush);
        Assert.NotNull(strBrush);
        Assert.NotNull(numBrush);
        Assert.NotNull(litBrush);
        Assert.Equal(4, new[] { keyBrush, strBrush, numBrush, litBrush }.Distinct().Count());
    }, Json);

    [Fact]
    public void Raw_view_text_has_no_colours() => InWindow((window, vm) =>
    {
        vm.Response.ViewMode = ResponseView.Raw;
        Pump(window);
        var box = Editor(window);

        Assert.Equal(Json, box.Text);
        Assert.True(box.ColouredText == null || box.ColouredText.Tokens.Count == 0);
    }, Json);

    [Fact]
    public void The_current_search_match_is_marked_and_moving_to_the_next_moves_the_mark() => InWindow((window, vm) =>
    {
        vm.Response.SearchText = "n";                                 // in "name", "ann", "admin" ... several matches
        Pump(window);
        var box = Editor(window);
        var count = vm.Response.MatchCount;
        Assert.True(count > 2);

        Assert.NotNull(box.HighlightSpan);
        var span = box.HighlightSpan.Value;
        Assert.Equal("n", box.Text.Substring(span.Start, span.Length));
        Assert.Equal(vm.Response.HighlightSpan, box.HighlightSpan);

        var firstAt = span.Start;
        vm.Response.NextMatchCommand.Execute(null);
        Pump(window);
        Assert.NotEqual(firstAt, box.HighlightSpan!.Value.Start);
        Assert.Equal("n", box.Text.Substring(box.HighlightSpan.Value.Start, box.HighlightSpan.Value.Length));

        vm.Response.SearchText = "";
        Pump(window);
        Assert.Null(box.HighlightSpan);
        Assert.Equal(Normalize(vm.Response.Body), Normalize(box.Text));
    }, Json);

    [Fact]
    public void A_match_that_spans_several_coloured_tokens_is_marked_whole_and_keeps_their_colours() => InWindow((window, vm) =>
    {
        vm.Response.SearchText = "\"name\": \"ann";                   // key, colon, space and the start of a string
        Pump(window);
        var box = Editor(window);

        Assert.NotNull(box.HighlightSpan);
        var span = box.HighlightSpan.Value;
        Assert.Equal("\"name\": \"ann", box.Text.Substring(span.Start, span.Length));
        Assert.NotNull(box.Colorizer.GetMatchBrush());
        Assert.Equal(Normalize(vm.Response.Body), Normalize(box.Text));
    }, Json);

    [Fact]
    public void Marking_and_unmarking_repeatedly_leaves_the_document_exactly_as_it_was() => InWindow((window, vm) =>
    {
        var box = Editor(window);
        var before = (Text: box.Text, Length: box.Document.TextLength);

        foreach (var term in new[] { "id", "\"users\"", "a", "true", "zzz", "" })
        {
            vm.Response.SearchText = term;
            Pump(window);
            vm.Response.NextMatchCommand.Execute(null);
            Pump(window);
        }

        Assert.Equal(before.Text, box.Text);
        Assert.Equal(before.Length, box.Document.TextLength);
    }, Json);

    [Fact]
    public void A_match_far_down_a_long_body_is_scrolled_into_view() => InWindow((window, vm) =>
    {
        var box = Editor(window);
        Assert.Equal(0, box.VerticalOffset);

        vm.Response.SearchText = "user number 290";
        Pump(window);

        Assert.True(box.VerticalOffset > 0, "the editor should have scrolled to the match");
        Assert.NotNull(box.HighlightSpan);
        var span = box.HighlightSpan.Value;
        Assert.Equal("user number 290", box.Text.Substring(span.Start, span.Length));
    });

    [Fact]
    public void A_new_response_repaints_and_re_marks_with_the_same_search() => InWindow((window, vm) =>
    {
        vm.Response.SearchText = "admin";
        Pump(window);
        var box = Editor(window);
        Assert.NotNull(box.HighlightSpan);
        Assert.Equal("admin", box.Text.Substring(box.HighlightSpan.Value.Start, box.HighlightSpan.Value.Length));

        vm.Response.Show(Ok("{\"role\":\"admin\",\"also\":\"administrator\"}"));
        Pump(window);

        Assert.Equal(Normalize(vm.Response.Body), Normalize(box.Text));
        Assert.NotNull(box.HighlightSpan);
        Assert.Equal("admin", box.Text.Substring(box.HighlightSpan.Value.Start, box.HighlightSpan.Value.Length));
        Assert.Equal(2, vm.Response.MatchCount);
    }, Json);
}
