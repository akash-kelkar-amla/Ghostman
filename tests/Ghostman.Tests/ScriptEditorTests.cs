using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;
using Ghostman.ViewModels;
using Ghostman.Views;

namespace Ghostman.Tests;

/// <summary>ADR 0035, point 11, window side: the Scripts tab, its completion popup, and the Test Results and Console tabs.</summary>
public class ScriptEditorTests
{
    static ScriptTextBox Box(Window w, string name) => (ScriptTextBox)w.FindName(name);

    static void ShowTab(DependencyObject d)
    {
        for (; d != null; d = LogicalTreeHelper.GetParent(d))
            if (d is TabItem tab) tab.IsSelected = true;
    }

    static void Press(UIElement box, Key key) =>
        box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    static ScriptTextBox Typing(Window w, string boxName, string text)
    {
        var box = Box(w, boxName);
        ShowTab(box);
        UiHarness.Pump(w);
        Keyboard.Focus(box);
        box.Text = text;
        box.CaretIndex = text.Length;
        box.Suggest(invoked: false);   // what a keystroke does; setting Text above ran before the caret moved
        UiHarness.Pump(w);
        return box;
    }

    static string[] Offered(ScriptTextBox box) => box.Suggestions.Select(s => s.Text).ToArray();

    [Fact]
    public void Both_script_boxes_edit_the_request() => UiHarness.InWindow((w, vm) =>
    {
        Box(w, "PreRequestScriptBox").Text = "gm.globals.set('a', 1);";
        Box(w, "PostResponseScriptBox").Text = "console.log(1);";

        Assert.Equal("gm.globals.set('a', 1);", vm.Editor.Request.PreRequestScript);
        Assert.Equal("console.log(1);", vm.Editor.Request.PostResponseScript);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)w.FindName("ScriptsDot")).Visibility);
    });

    [Fact]
    public void Typing_gm_dot_offers_the_members_and_enter_inserts_the_chosen_one() => UiHarness.InWindow((w, vm) =>
    {
        var box = Typing(w, "PostResponseScriptBox", "gm.");

        Assert.True(box.IsSuggesting);
        Assert.Equal(["environment", "collectionVariables", "globals", "variables", "request", "response", "info", "test", "expect"], Offered(box));

        Press(box, Key.Down);
        Press(box, Key.Down);
        Press(box, Key.Enter);
        UiHarness.Pump(w);

        Assert.Equal("gm.globals", box.Text);
        Assert.Equal(box.Text.Length, box.CaretIndex);
        Assert.False(box.IsSuggesting);
        Assert.Equal("gm.globals", vm.Editor.PostResponseScript);
    });

    [Fact]
    public void Inside_get_the_variables_of_that_scope_are_offered() => UiHarness.InWindow((w, vm) =>
    {
        vm.Environments.Items.Add(new EnvironmentSet { Name = "Dev", Vars = new([new Variable { Key = "token" }, new Variable { Key = "tenant" }]) });
        vm.Environments.Selected = vm.Environments.Items[0];
        vm.Variables.Globals.Add(new Variable { Key = "apiKey" });

        var box = Typing(w, "PreRequestScriptBox", "gm.environment.get('t");

        Assert.Equal(["tenant", "token"], Offered(box));
        Press(box, Key.Tab);
        UiHarness.Pump(w);
        Assert.Equal("gm.environment.get('tenant", box.Text);
    });

    [Fact]
    public void Ctrl_space_offers_the_top_level_names_and_escape_closes() => UiHarness.InWindow((w, vm) =>
    {
        var box = Typing(w, "PreRequestScriptBox", "");
        Assert.False(box.IsSuggesting);

        box.Suggest(invoked: true);   // what Ctrl+Space calls; a raised key event cannot carry the Ctrl state (the real window check covers the key)
        UiHarness.Pump(w);

        Assert.Equal(["gm", "console", "JSON", "CryptoJS", "btoa", "atob"], Offered(box));
        Press(box, Key.Escape);
        Assert.False(box.IsSuggesting);
    });

    [Fact]
    public void No_popup_in_comments_or_once_a_name_is_complete() => UiHarness.InWindow((w, vm) =>
    {
        Assert.False(Typing(w, "PostResponseScriptBox", "// gm.").IsSuggesting);
        Assert.False(Typing(w, "PostResponseScriptBox", "gm").IsSuggesting);
    });

    [Fact]
    public void Picking_a_suggestion_can_be_undone() => UiHarness.InWindow((w, vm) =>
    {
        var box = Typing(w, "PostResponseScriptBox", "console.l");
        Press(box, Key.Enter);
        UiHarness.Pump(w);
        Assert.Equal("console.log", box.Text);

        box.Undo();

        Assert.Equal("console.l", box.Text);
    });

    [Fact]
    public void A_name_the_script_declares_is_offered_and_inserted() => UiHarness.InWindow((w, vm) =>
    {
        var box = Typing(w, "PostResponseScriptBox", "const token = gm.response.json().access_token;\ngm.environment.set('token', to");

        Assert.Equal(["token"], Offered(box));
        Press(box, Key.Enter);
        UiHarness.Pump(w);

        Assert.EndsWith("set('token', token", box.Text);
    });

    [Theory]
    [InlineData("PreRequestScriptBox")]
    [InlineData("PostResponseScriptBox")]
    public void A_script_is_coloured_in_editor(string boxName) => UiHarness.InWindow((w, vm) =>
    {
        var box = Box(w, boxName);
        ShowTab(box);
        box.Text = "// sign\r\nconst key = 'k';\r\ngm.request.headers.add({ key: 'X-Sig', value: CryptoJS.MD5(key).toString() });";
        UiHarness.Pump(w);
        w.UpdateLayout();

        Assert.NotNull(box.ColouredText);
        Assert.NotEmpty(box.ColouredText.Tokens);
        Assert.Contains(box.ColouredText.Tokens, s => s.Kind == Ghostman.Core.Http.JsonTokenKind.Punctuation);
        Assert.Contains(box.ColouredText.Tokens, s => s.Kind == Ghostman.Core.Http.JsonTokenKind.Literal);
        Assert.Contains(box.ColouredText.Tokens, s => s.Kind == Ghostman.Core.Http.JsonTokenKind.String);
    });

    [Fact]
    public void Typing_at_the_end_of_long_scrolled_document_retains_scroll_offset_without_jumping_to_top() => UiHarness.InWindow((w, vm) =>
    {
        var box = Box(w, "PreRequestScriptBox");
        ShowTab(box);

        box.Text = string.Join("\n", Enumerable.Range(1, 150).Select(i => $"const x{i} = {i};"));
        UiHarness.Pump(w);
        w.UpdateLayout();

        box.ScrollToVerticalOffset(box.ExtentHeight);
        UiHarness.Pump(w);
        w.UpdateLayout();

        var scrolledOffset = box.VerticalOffset;
        Assert.True(scrolledOffset > 500, "Document should be scrolled");

        // Append text at the end (as if typing a new line)
        box.Text += "\nconst finalLine = true;";
        UiHarness.Pump(w);

        // Vertical offset must NOT reset to 0
        Assert.True(box.VerticalOffset > 500, $"Expected vertical offset to stay scrolled (> 500), but was {box.VerticalOffset}");
    });

    [Fact]
    public void Test_results_and_console_show_what_the_scripts_produced() => UiHarness.InWindow((w, vm) =>
    {
        var post = ScriptRunner.Run("gm.test('ok', function () {}); gm.test('bad', function () { throw new Error('nope'); }); console.warn('careful');",
            new("test", "r", null), new(null, new(), new()));

        vm.Response.ShowScripts(null, post);
        ShowTab((DependencyObject)w.FindName("TestResultsList"));
        UiHarness.Pump(w);

        Assert.Equal("Test Results (1/2)", ((TabItem)w.FindName("TestResultsTab")).Header);
        Assert.Equal(2, ((ListBox)w.FindName("TestResultsList")).Items.Count);
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)w.FindName("NoTestsText")).Visibility);
        Assert.Equal("Console (1)", ((TabItem)w.FindName("ConsoleTab")).Header);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)w.FindName("ConsoleList")).Visibility);
    });

    [Fact]
    public void Without_results_the_tabs_explain_how_to_get_them() => UiHarness.InWindow((w, vm) =>
    {
        ShowTab((DependencyObject)w.FindName("NoTestsText"));
        UiHarness.Pump(w);

        Assert.Equal("Test Results", ((TabItem)w.FindName("TestResultsTab")).Header);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)w.FindName("NoTestsText")).Visibility);
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)w.FindName("ScriptErrorText")).Visibility);
    });
}
