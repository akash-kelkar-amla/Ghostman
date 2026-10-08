using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Ghostman.Core.Http;
using Ghostman.ViewModels;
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

    static RichTextBox Rich(Window w) => (RichTextBox)w.FindName("ResponseBodyColoured");

    // The indented body uses the platform line ending (CRLF on Windows); the document text is compared with line endings normalised.
    static string Normalize(string text) => text.Replace("\r\n", "\n");

    static string TextOf(RichTextBox box) => new TextRange(box.Document.ContentStart, box.Document.ContentEnd).Text.Replace("\r\n", "\n").TrimEnd('\n');

    static IEnumerable<Run> Runs(RichTextBox box) => box.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<Run>());

    [Fact]
    public void The_pretty_view_paints_each_kind_of_token_in_its_own_colour_and_keeps_the_text_intact() => InWindow((window, vm) =>
    {
        var box = Rich(window);

        Assert.True(box.IsVisible);
        Assert.Equal(Normalize(vm.Response.Body), TextOf(box));
        string Colour(string text) => ((SolidColorBrush)Runs(box).First(r => r.Text == text).Foreground).Color.ToString();
        var key = Colour("\"users\"");
        var str = Colour("\"ann admin\"");
        var number = Colour("1");
        var literal = Colour("true");
        Assert.Equal(literal, Colour("null"));
        Assert.Equal(key, Colour("\"name\""));                       // all keys alike
        Assert.Equal(4, new[] { key, str, number, literal }.Distinct().Count());
        Assert.Equal(Colour("{"), Colour("["));                       // punctuation alike, and not one of the above
        Assert.DoesNotContain(Colour("{"), new[] { key, str, number, literal });
    }, Json);

    [Fact]
    public void Raw_view_text_has_no_colours() => InWindow((window, vm) =>
    {
        vm.Response.ViewMode = ResponseView.Raw;
        Pump(window);
        var box = Rich(window);

        Assert.Equal(Json, TextOf(box));
        Assert.All(Runs(box), r => Assert.Equal(DependencyProperty.UnsetValue, r.ReadLocalValue(TextElement.ForegroundProperty)));
    }, Json);

    static string Marked(RichTextBox box) =>
        string.Concat(Runs(box).Where(r => r.Background is SolidColorBrush { Color.R: 0xFF, Color.G: 0xE0, Color.B: 0x8A }).Select(r => r.Text));

    [Fact]
    public void The_current_search_match_is_marked_and_moving_to_the_next_moves_the_mark() => InWindow((window, vm) =>
    {
        vm.Response.SearchText = "n";                                 // in "name", "ann", "admin" ... several matches
        Pump(window);
        var box = Rich(window);
        var count = vm.Response.MatchCount;
        Assert.True(count > 2);

        Assert.Equal("n", Marked(box));                              // exactly the one current match
        Assert.Equal(Normalize(vm.Response.Body), TextOf(box));                 // marking never changes the text

        var firstAt = vm.Response.HighlightSpan!.Value.Start;
        vm.Response.NextMatchCommand.Execute(null);
        Pump(window);
        Assert.NotEqual(firstAt, vm.Response.HighlightSpan!.Value.Start);
        Assert.Equal("n", Marked(box));                              // still exactly one

        vm.Response.SearchText = "";
        Pump(window);
        Assert.Equal("", Marked(box));                               // cleared
        Assert.Equal(Normalize(vm.Response.Body), TextOf(box));
    }, Json);

    [Fact]
    public void A_match_that_spans_several_coloured_tokens_is_marked_whole_and_keeps_their_colours() => InWindow((window, vm) =>
    {
        vm.Response.SearchText = "\"name\": \"ann";                   // key, colon, space and the start of a string
        Pump(window);
        var box = Rich(window);

        Assert.Equal("\"name\": \"ann", Marked(box));
        var coloured = Runs(box).Where(r => r.Background is SolidColorBrush && r.Foreground is SolidColorBrush).ToList();
        Assert.True(coloured.Select(r => ((SolidColorBrush)r.Foreground).Color).Distinct().Count() >= 3, "key, punctuation and string colours survive the mark");
        Assert.Equal(Normalize(vm.Response.Body), TextOf(box));
    }, Json);

    [Fact]
    public void Marking_and_unmarking_repeatedly_leaves_the_document_exactly_as_it_was() => InWindow((window, vm) =>
    {
        var box = Rich(window);
        var before = (Text: TextOf(box), Runs: Runs(box).Count());

        foreach (var term in new[] { "id", "\"users\"", "a", "true", "zzz", "" })
        {
            vm.Response.SearchText = term;
            Pump(window);
            vm.Response.NextMatchCommand.Execute(null);
            Pump(window);
        }

        Assert.Equal(before.Text, TextOf(box));
        Assert.Equal(before.Runs, Runs(box).Count());
    }, Json);

    [Fact]
    public void A_match_far_down_a_long_body_is_scrolled_into_view() => InWindow((window, vm) =>
    {
        var box = Rich(window);
        var scroller = (ScrollViewer)box.Template.FindName("PART_ContentHost", box);
        Assert.Equal(0, scroller.VerticalOffset);

        vm.Response.SearchText = "user number 290";
        Pump(window);

        Assert.True(scroller.VerticalOffset > 0, "the view should have scrolled to the match");
        Assert.Equal("user number 290", Marked(box));
    });

    [Fact]
    public void A_new_response_repaints_and_re_marks_with_the_same_search() => InWindow((window, vm) =>
    {
        vm.Response.SearchText = "admin";
        Pump(window);
        Assert.Equal("admin", Marked(Rich(window)));

        vm.Response.Show(Ok("{\"role\":\"admin\",\"also\":\"administrator\"}"));
        Pump(window);

        var box = Rich(window);
        Assert.Equal(Normalize(vm.Response.Body), TextOf(box));
        Assert.Equal("admin", Marked(box));
        Assert.Equal(2, vm.Response.MatchCount);
    }, Json);
}
