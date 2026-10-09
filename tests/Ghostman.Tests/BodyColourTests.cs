using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class BodyColourTests
{
    static string Text(string body, IReadOnlyList<JsonToken> tokens, JsonTokenKind kind) =>
        string.Join("|", tokens.Where(t => t.Kind == kind).Select(t => body.Substring(t.Start, t.Length)));

    static void AssertOrderedAndDisjoint(IReadOnlyList<JsonToken> tokens) =>
        Assert.True(tokens.Zip(tokens.Skip(1)).All(p => p.First.Start + p.First.Length <= p.Second.Start), "tokens run in order and never overlap");

    // ---- tokenizers ----

    [Fact]
    public void Loose_json_colours_invalid_text_and_gives_variables_their_own_token_inside_and_outside_strings()
    {
        const string body = """{"id": {{id}}, "name": "hi {{first}}!", "half": tru""";

        var tokens = JsonHighlighter.TokenizeLoose(body);

        Assert.Equal("{{id}}|{{first}}", Text(body, tokens, JsonTokenKind.Variable));
        Assert.Equal("\"id\"|\"name\"|\"half\"", Text(body, tokens, JsonTokenKind.Key));
        Assert.Equal("\"hi |!\"", Text(body, tokens, JsonTokenKind.String));
        Assert.Equal("tru", Text(body, tokens, JsonTokenKind.Literal));
        AssertOrderedAndDisjoint(tokens);
    }

    [Fact]
    public void Strict_tokenize_is_unchanged_so_responses_never_colour_invalid_text_or_variables()
    {
        Assert.Empty(JsonHighlighter.Tokenize("""{"a": {{x}}}"""));
        Assert.DoesNotContain(JsonHighlighter.Tokenize("""{"a":"{{x}}"}"""), t => t.Kind == JsonTokenKind.Variable);
    }

    [Fact]
    public void Xml_tags_attributes_values_comments_and_variables_are_coloured_and_text_is_left_plain()
    {
        const string body = """<?xml version="1.0"?><!-- note --><a id="x{{id}}y"><b>hi {{name}}</b><c/></a>""";

        var tokens = BodyHighlighter.Tokenize(body, RawLanguage.Xml);

        Assert.Equal("xml|a|b|b|c|a", Text(body, tokens, JsonTokenKind.Key));
        Assert.Equal("version|id", Text(body, tokens, JsonTokenKind.Literal));
        Assert.Equal("\"1.0\"|\"x|y\"", Text(body, tokens, JsonTokenKind.String));
        Assert.Equal("{{id}}|{{name}}", Text(body, tokens, JsonTokenKind.Variable));
        Assert.Contains("<!-- note -->", Text(body, tokens, JsonTokenKind.Punctuation));
        Assert.DoesNotContain(tokens, t => body.Substring(t.Start, t.Length).StartsWith("hi"));
        AssertOrderedAndDisjoint(tokens);
    }

    [Theory]
    [InlineData("{\"a\":1}", RawLanguage.Auto, true)]
    [InlineData("<a/>", RawLanguage.Auto, true)]
    [InlineData("hello", RawLanguage.Auto, false)]
    [InlineData("{\"a\":1}", RawLanguage.Text, false)]
    [InlineData("<p>x</p>", RawLanguage.Html, false)]
    [InlineData("let a = 1;", RawLanguage.JavaScript, false)]
    [InlineData("hi {{name}}", RawLanguage.Text, true)]
    [InlineData("", RawLanguage.Json, false)]
    public void The_language_decides_whether_a_body_is_coloured(string body, RawLanguage language, bool coloured) =>
        Assert.Equal(coloured, BodyHighlighter.Tokenize(body, language).Count > 0);

    [Fact]
    public void A_huge_body_is_not_coloured()
    {
        var body = "[" + string.Join(",", Enumerable.Repeat("1", BodyHighlighter.MaxLength)) + "]";

        Assert.Empty(BodyHighlighter.Tokenize(body, RawLanguage.Json));
    }

    [Fact]
    public void Detect_goes_by_the_first_character() =>
        Assert.Equal([RawLanguage.Json, RawLanguage.Json, RawLanguage.Xml, RawLanguage.Text], new[] { " {", "[", "\n<a", "x" }.Select(RawLanguages.Detect));

    // ---- view model ----

    [Fact]
    public void The_editor_offers_coloured_text_only_when_the_language_has_colours_and_follows_edits()
    {
        var vm = new RequestEditorViewModel { Body = "{\"a\":1}" };
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.True(vm.UseColouredBody);
        Assert.Equal("{\"a\":1}", vm.BodyColoured!.Text);

        vm.RawLanguage = RawLanguage.Text;
        Assert.False(vm.UseColouredBody);
        Assert.Null(vm.BodyColoured);

        vm.RawLanguage = RawLanguage.Json;
        vm.Body = "{\"b\":2}";
        Assert.Equal("{\"b\":2}", vm.BodyColoured!.Text);
        Assert.Contains(nameof(RequestEditorViewModel.BodyColoured), raised);
        Assert.Contains(nameof(RequestEditorViewModel.UseColouredBody), raised);
    }

    // ---- the window ----

    // Shows the request's Body tab (the 4th tab of the request editor).
    static void ShowBodyTab(Window w)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(w);
        while (queue.Count > 0)
        {
            var d = queue.Dequeue();
            if (d is TabControl { Name: "", Items.Count: 4 } tabs) { tabs.SelectedIndex = 3; break; }
            foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) queue.Enqueue(child);
        }
        UiHarness.Pump(w);
        w.UpdateLayout();
    }

    static Point Where(Window w, RichTextBox rich, int index)
    {
        var at = rich.Document.ContentStart;
        for (var counted = 0; at != null && counted < index;)
        {
            if (at.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                var take = Math.Min(at.GetTextInRun(LogicalDirection.Forward).Length, index - counted);
                at = at.GetPositionAtOffset(take);
                counted += take;
            }
            else at = at.GetNextContextPosition(LogicalDirection.Forward);
        }
        return rich.TransformToAncestor(w).Transform(at!.GetCharacterRect(LogicalDirection.Forward).TopLeft);
    }

    static Point Where(Window w, TextBox box, int index) =>
        box.TransformToAncestor(w).Transform(box.GetRectFromCharacterIndex(index).TopLeft);

    static void AssertLevel(Window w, TextBox box, RichTextBox under, params int[] indexes)
    {
        foreach (var i in indexes)
        {
            var (a, b) = (Where(w, box, i), Where(w, under, i));
            Assert.True(Math.Abs(a.X - b.X) < 1 && Math.Abs(a.Y - b.Y) < 1, $"char {i}: box ({a.X:F1},{a.Y:F1}) vs coloured copy ({b.X:F1},{b.Y:F1})");
        }
    }

    [Fact]
    public void The_coloured_copy_sits_exactly_under_the_box_and_the_box_text_is_hidden() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.RawLanguage = RawLanguage.Json;
        vm.Editor.Body = "{\n  \"name\": \"ann\",\n  \"id\": {{id}}\n}";
        ShowBodyTab(w);
        var box = (TextBox)w.FindName("RawBodyBox");
        var under = (RichTextBox)w.FindName("RawBodyColoured");

        Assert.True(under.IsVisible);
        Assert.Equal(Brushes.Transparent, box.Foreground);
        AssertLevel(w, box, under, 0, 5, 20, vm.Editor.Body.Length - 2);
    });

    [Fact]
    public void Scrolling_the_box_scrolls_the_coloured_copy_with_it() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.RawLanguage = RawLanguage.Json;
        vm.Editor.Body = "[\n" + string.Join(",\n", Enumerable.Range(1, 120).Select(i => $"  {{\"id\": {i}, \"note\": \"{new string('x', 300)}\"}}")) + "\n]";
        ShowBodyTab(w);
        var box = (TextBox)w.FindName("RawBodyBox");
        var under = (RichTextBox)w.FindName("RawBodyColoured");

        box.ScrollToVerticalOffset(300);
        box.ScrollToHorizontalOffset(150);
        UiHarness.Pump(w);

        Assert.True(box.VerticalOffset > 0 && box.HorizontalOffset > 0);
        Assert.Equal(box.VerticalOffset, under.VerticalOffset, 1);
        Assert.Equal(box.HorizontalOffset, under.HorizontalOffset, 1);
        var line = box.GetFirstVisibleLineIndex();
        AssertLevel(w, box, under, box.GetCharacterIndexFromLineIndex(line + 2) + 40);
    });

    [Fact]
    public void A_language_without_colours_shows_the_box_text_normally_and_hides_the_copy() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.RawLanguage = RawLanguage.Text;
        vm.Editor.Body = "plain";
        ShowBodyTab(w);
        var box = (TextBox)w.FindName("RawBodyBox");
        var under = (RichTextBox)w.FindName("RawBodyColoured");

        Assert.False(under.IsVisible);
        Assert.NotEqual(Brushes.Transparent, box.Foreground);
        Assert.NotEqual(Brushes.Transparent, box.Background);
    });

    [Fact]
    public void Variables_follow_the_theme_in_the_coloured_copy() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.RawLanguage = RawLanguage.Json;
        vm.Editor.Body = "{\"a\": {{v}}}";
        vm.Theme = ThemeChoice.Light;
        ShowBodyTab(w);
        var under = (RichTextBox)w.FindName("RawBodyColoured");
        Brush Variable() => under.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<Run>()).First(r => r.Text == "{{v}}").Foreground;
        var light = ((SolidColorBrush)Variable()).Color;

        vm.Theme = ThemeChoice.Dark;
        UiHarness.Pump(w);

        Assert.NotEqual(light, ((SolidColorBrush)Variable()).Color);
    });
}
