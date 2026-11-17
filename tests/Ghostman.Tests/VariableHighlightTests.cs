using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;
using Ghostman.ViewModels;
using Ghostman.Views;

namespace Ghostman.Tests;

public class VariableHighlightTests
{
    static EnvironmentSet Env(params string[] names) => new() { Name = "e", Vars = new(names.Select(n => new Variable { Key = n, Value = "1" })) };

    // ---- Core: scanning, flagging, completing ----

    [Fact]
    public void Find_returns_each_braced_variable_and_ignores_unclosed_ones()
    {
        const string text = "a {{one}} b {{ two }} {{open";

        Assert.Equal(["{{one}}", "{{ two }}"], VariableScanner.Find(text).Select(t => text.Substring(t.Start, t.Length)));
    }

    [Fact]
    public void Flag_marks_only_unknown_variables_as_missing()
    {
        const string text = "{{a}} {{ b }} {{c}}";

        var kinds = VariableScanner.Flag(VariableScanner.Find(text), text, name => name == "a" || name == "b").Select(t => t.Kind);

        Assert.Equal([JsonTokenKind.Variable, JsonTokenKind.Variable, JsonTokenKind.MissingVariable], kinds);
    }

    [Theory]
    [InlineData("{{", 2, 2, "")]
    [InlineData("x {{ho", 6, 4, "ho")]
    [InlineData("{{a}} {{b", 9, 8, "b")]
    public void Completing_finds_the_name_being_typed(string text, int caret, int start, string prefix) =>
        Assert.Equal((start, prefix), VariableScanner.Completing(text, caret));

    [Theory]
    [InlineData("{{a}}", 5)]       // caret after a finished variable
    [InlineData("{{a b", 5)]       // a space ends the name
    [InlineData("plain", 3)]
    [InlineData("{{a", 99)]
    public void Completing_is_null_outside_an_unfinished_variable(string text, int caret) =>
        Assert.Null(VariableScanner.Completing(text, caret));

    [Fact]
    public void Complete_replaces_the_prefix_closes_the_braces_and_puts_the_caret_after_them()
    {
        Assert.Equal((6, "host}}", 12), VariableScanner.Complete("url/{{ho", 8, "host"));
        Assert.Equal((2, "host", 8), VariableScanner.Complete("{{h}}/x", 3, "host"));   // already closed: no second }}
    }

    // ---- view models ----

    [Fact]
    public void Scope_knows_enabled_environment_variables_and_lists_names_by_prefix()
    {
        var env = Env("host", "Hostname", "port");
        env.Vars.Add(new Variable { Key = "hidden", Enabled = false });
        var vm = new VariablesViewModel(new EnvironmentsViewModel([env], env.Id), new());

        Assert.True(vm.IsKnown("host"));
        Assert.False(vm.IsKnown("hidden"));
        Assert.False(vm.IsKnown("nope"));
        Assert.Equal(["host", "Hostname"], vm.Names("HOS"));
        Assert.Equal(["host", "Hostname", "port"], vm.Names(""));
    }

    [Fact]
    public void Environments_say_when_what_is_known_changes()
    {
        var env = Env("a");
        var vm = new EnvironmentsViewModel([env, Env("b")], env.Id);
        var raised = 0;
        vm.VariablesChanged += () => raised++;

        env.Vars[0].Key = "z";
        env.Vars.Add(new Variable { Key = "n" });
        env.Vars[1].Enabled = false;
        Assert.Equal(3, raised);

        vm.Selected = vm.Items[1];
        Assert.Equal(4, raised);
        env.Vars[0].Key = "again";       // no longer the active environment
        Assert.Equal(4, raised);
    }

    [Fact]
    public void The_editor_flags_unknown_body_variables_and_follows_the_environment()
    {
        var env = Env("id");
        var envs = new VariablesViewModel(new EnvironmentsViewModel([env], env.Id), new());
        var editor = new RequestEditorViewModel { Body = "{\"a\": {{id}}, \"b\": {{nope}}}", IsKnownVariable = envs.IsKnown };
        envs.VariablesChanged += editor.RefreshVariables;
        IEnumerable<JsonTokenKind> Kinds() => editor.BodyColoured!.Tokens.Where(t => t.Kind is JsonTokenKind.Variable or JsonTokenKind.MissingVariable).Select(t => t.Kind);

        Assert.Equal([JsonTokenKind.Variable, JsonTokenKind.MissingVariable], Kinds());

        env.Vars.Add(new Variable { Key = "nope" });

        Assert.Equal([JsonTokenKind.Variable, JsonTokenKind.Variable], Kinds());
    }

    // ---- the window ----

    static VariableTextBox Url(Window w) => (VariableTextBox)w.FindName("UrlBox");

    static TextBlock Overlay(VariableTextBox box) => (TextBlock)box.Template.FindName("PART_Overlay", box);

    static IEnumerable<(string Text, Color Colour)> Runs(VariableTextBox box) =>
        Overlay(box).Inlines.OfType<Run>().Select(r => (r.Text, ((SolidColorBrush)r.Foreground).Color));

    static Color Brush(Window w, string key) => ((SolidColorBrush)w.FindResource(key)).Color;

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    [Fact]
    public void Known_variables_get_the_variable_colour_and_unknown_ones_red_in_a_single_line_box() => UiHarness.InWindow((w, vm) =>
    {
        vm.Environments.Items.Add(Env("host"));
        vm.Environments.Selected = vm.Environments.Items[0];
        vm.Theme = ThemeChoice.Dark;
        vm.Editor.Url = "{{host}}/x/{{nope}}";
        UiHarness.Pump(w);

        var runs = Runs(Url(w)).ToList();

        Assert.Equal(["{{host}}", "/x/", "{{nope}}"], runs.Select(r => r.Text));
        Assert.Equal(Brush(w, "VariableBrush"), runs[0].Colour);
        Assert.Equal(Brush(w, "TextBrush"), runs[1].Colour);
        Assert.Equal(Brush(w, "MissingVariableBrush"), runs[2].Colour);
        Assert.Equal(Colors.Transparent, ((SolidColorBrush)Url(w).Foreground).Color);   // the overlay shows the text, not the box
    });

    [Fact]
    public void Editing_the_environment_recolours_the_box_at_once() => UiHarness.InWindow((w, vm) =>
    {
        var env = Env();
        vm.Environments.Items.Add(env);
        vm.Environments.Selected = env;
        vm.Editor.Url = "{{late}}";
        UiHarness.Pump(w);
        Assert.Equal(Brush(w, "MissingVariableBrush"), Runs(Url(w)).Single().Colour);

        env.Vars.Add(new Variable { Key = "late" });
        UiHarness.Pump(w);

        Assert.Equal(Brush(w, "VariableBrush"), Runs(Url(w)).Single().Colour);
    });

    [Fact]
    public void Variable_colours_follow_the_theme_and_the_two_kinds_differ_in_both_themes() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.Url = "{{a}}";
        var seen = new List<(Color Known, Color Missing)>();
        foreach (var theme in new[] { ThemeChoice.Light, ThemeChoice.Dark })
        {
            vm.Theme = theme;
            UiHarness.Pump(w);
            seen.Add((Brush(w, "VariableBrush"), Brush(w, "MissingVariableBrush")));
            Assert.Equal(seen[^1].Missing, Runs(Url(w)).Single().Colour);   // no environment chosen: the variable is unknown
        }

        Assert.NotEqual(seen[0].Known, seen[1].Known);
        Assert.NotEqual(seen[0].Missing, seen[1].Missing);
        Assert.All(seen, s => Assert.NotEqual(s.Known, s.Missing));
    });

    [Fact]
    public void The_painted_text_sits_exactly_over_the_box_text() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.Url = "https://{{host}}/path";
        UiHarness.Pump(w);
        var box = Url(w);
        var text = Overlay(box);
        var host = text.Inlines.OfType<Run>().First(r => r.Text == "{{host}}");

        var painted = text.TransformToAncestor(w).Transform(host.ContentStart.GetCharacterRect(LogicalDirection.Forward).TopLeft);
        var typed = box.TransformToAncestor(w).Transform(box.GetRectFromCharacterIndex(8).TopLeft);

        Assert.True(Math.Abs(painted.X - typed.X) < 1 && Math.Abs(painted.Y - typed.Y) < 1, $"painted {painted} vs box {typed}");
    });

    [Fact]
    public void Grid_cells_show_coloured_variables_too() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.Headers.Add(new Variable { Key = "X-Id", Value = "{{nope}}" });
        var grid = Logical<DataGrid>(w).First(g => ReferenceEquals(g.ItemsSource, vm.Editor.Headers));
        ShowTab(grid);
        UiHarness.Pump(w);
        grid.UpdateLayout();

        var cell = Descendants<VariableTextBox>(grid).First(b => b.Text == "{{nope}}");

        Assert.Equal(Brush(w, "MissingVariableBrush"), Runs(cell).Single().Colour);
    });

    static IEnumerable<T> Logical<T>(DependencyObject root) where T : DependencyObject =>
        LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(c => (c is T t ? [t] : Enumerable.Empty<T>()).Concat(Logical<T>(c)));

    // Selects the tab(s) a control sits in so it is on screen.
    static void ShowTab(DependencyObject d)
    {
        for (; d != null; d = LogicalTreeHelper.GetParent(d))
            if (d is TabItem tab) tab.IsSelected = true;
    }

    static Popup SuggestionsOf(VariableTextBox box) => LogicalTreeHelper.GetChildren(box).OfType<Popup>().Single();

    static void Press(VariableTextBox box, Key key) =>
        box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    static VariableTextBox Typing(Window w, MainViewModel vm, VariableTextBox box, string text)
    {
        vm.Environments.Items.Add(Env("host", "hostname", "token"));
        vm.Environments.Selected = vm.Environments.Items[0];
        ShowTab(box);
        UiHarness.Pump(w);
        Keyboard.Focus(box);
        box.Text = text;
        box.CaretIndex = text.Length;
        UiHarness.Pump(w);
        return box;
    }

    [Fact]
    public void Typing_two_braces_offers_the_variables_and_enter_inserts_the_chosen_one() => UiHarness.InWindow((w, vm) =>
    {
        var box = Typing(w, vm, Url(w), "http://{{ho");
        var popup = SuggestionsOf(box);
        var list = (ListBox)((Border)popup.Child).Child;

        Assert.True(popup.IsOpen);
        Assert.Equal(["host", "hostname"], list.Items.Cast<string>());

        Press(box, Key.Down);
        Press(box, Key.Enter);
        UiHarness.Pump(w);

        Assert.Equal("http://{{hostname}}", box.Text);
        Assert.Equal(box.Text.Length, box.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.Equal("http://{{hostname}}", vm.Editor.Url);
    });

    // Starts editing the first header row's Key (or Value) cell and types into its box.
    static VariableTextBox EditHeaderCell(Window w, MainViewModel vm, int column, string text)
    {
        vm.Editor.Headers.Add(new Variable());
        var grid = Logical<DataGrid>(w).First(g => ReferenceEquals(g.ItemsSource, vm.Editor.Headers));
        ShowTab(grid);
        UiHarness.Pump(w);
        grid.CurrentCell = new DataGridCellInfo(vm.Editor.Headers[0], grid.Columns[column]);
        grid.BeginEdit();
        UiHarness.Pump(w);
        var box = Descendants<VariableTextBox>(grid).Single(b => !b.IsReadOnly);
        Keyboard.Focus(box);
        box.Text = text;
        box.CaretIndex = text.Length;
        UiHarness.Pump(w);
        return box;
    }

    [Fact]
    public void A_header_key_cell_offers_used_and_common_header_names_and_enter_replaces_the_text() => UiHarness.InWindow((w, vm) =>
    {
        vm.Tabs.NewCommand.Execute(null);
        vm.Editor.Headers.Add(new Variable { Key = "X-Content-Tenant" });   // used in another open tab
        vm.Tabs.Selected = vm.Tabs.Items[0];
        var box = EditHeaderCell(w, vm, 1, "conte");
        var popup = SuggestionsOf(box);
        var names = ((ListBox)((Border)popup.Child).Child).Items.Cast<string>().ToList();

        Assert.True(popup.IsOpen);
        Assert.Contains("Content-Type", names);
        Assert.Contains("X-Content-Tenant", names);

        while (((ListBox)((Border)popup.Child).Child).SelectedItem is not "Content-Type") Press(box, Key.Down);
        Press(box, Key.Enter);
        UiHarness.Pump(w);

        Assert.Equal("Content-Type", box.Text);
        Assert.False(popup.IsOpen);
    });

    [Fact]
    public void A_header_value_cell_does_not_offer_header_names() => UiHarness.InWindow((w, vm) =>
    {
        var box = EditHeaderCell(w, vm, 2, "conte");

        Assert.False(SuggestionsOf(box).IsOpen);
    });

    [Fact]
    public void Inserting_a_suggestion_can_be_undone() => UiHarness.InWindow((w, vm) =>
    {
        var box = Typing(w, vm, Url(w), "http://{{ho");
        box.Text = "http://{{ho";        // a fresh baseline so one undo step is the insertion
        box.CaretIndex = box.Text.Length;
        UiHarness.Pump(w);

        Press(box, Key.Enter);
        Assert.Equal("http://{{host}}", box.Text);
        box.Undo();

        Assert.Equal("http://{{ho", box.Text);
    });

    [Fact]
    public void Hovering_names_why_a_variable_is_undefined() => UiHarness.InWindow((w, vm) =>
    {
        var box = Url(w);
        vm.Editor.Url = "{{host}} {{nope}}";
        UiHarness.Pump(w);
        Assert.Equal("\"nope\" is not defined in the globals", box.MissingAt(10));   // no environment, unsaved tab: globals only

        vm.Environments.Items.Add(Env("host"));
        vm.Environments.Selected = vm.Environments.Items[0];

        Assert.Null(box.MissingAt(2));                                            // defined
        Assert.Null(box.MissingAt(8));                                            // between the two
        Assert.Equal("\"nope\" is not defined in \"e\" or the globals", box.MissingAt(10));
    });

    [Fact]
    public void No_popup_without_an_open_variable_or_matches_and_escape_closes_it() => UiHarness.InWindow((w, vm) =>
    {
        var box = Typing(w, vm, Url(w), "plain text");
        var popup = SuggestionsOf(box);
        Assert.False(popup.IsOpen);

        box.Text = "{{zzz";
        box.CaretIndex = 5;
        UiHarness.Pump(w);
        Assert.False(popup.IsOpen);

        box.Text = "{{";
        box.CaretIndex = 2;
        UiHarness.Pump(w);
        Assert.True(popup.IsOpen);

        Press(box, Key.Escape);
        Assert.False(popup.IsOpen);
    });

    [Fact]
    public void The_body_box_also_offers_variables() => UiHarness.InWindow((w, vm) =>
    {
        vm.Variables.Globals.Add(new Variable { Key = "host" });
        var body = (CodeEditor)w.FindName("RawBodyBox");
        body.Text = "{\"a\": \"{{h";
        body.CaretOffset = body.Text.Length;
        body.SuggestVariables();
        UiHarness.Pump(w);

        var token = VariableScanner.Completing(body.Text, body.CaretOffset);
        Assert.NotNull(token);
        Assert.Equal("h", token.Value.Prefix);
        var names = vm.Variables.Names(token.Value.Prefix);
        Assert.Contains("host", names);
    });

    [Fact]
    public void Unknown_variables_in_the_body_are_red() => UiHarness.InWindow((w, vm) =>
    {
        vm.Theme = ThemeChoice.Dark;
        vm.Editor.RawLanguage = RawLanguage.Json;
        vm.Editor.Body = "{\"a\": {{nope}}}";
        UiHarness.Pump(w);
        var body = (CodeEditor)w.FindName("RawBodyBox");

        var token = vm.Editor.BodyColoured!.Tokens.First(t => vm.Editor.Body.Substring(t.Start, t.Length) == "{{nope}}");
        Assert.Equal(JsonTokenKind.MissingVariable, token.Kind);
        var brush = body.Colorizer.GetBrushForKind(token.Kind);
        Assert.Equal(Brush(w, "MissingVariableBrush"), ((SolidColorBrush)brush!).Color);
    });
}
