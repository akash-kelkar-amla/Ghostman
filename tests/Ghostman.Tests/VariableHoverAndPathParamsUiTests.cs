using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ghostman.Core.Models;
using Ghostman.Views;

namespace Ghostman.Tests;

/// <summary>Hovering a {{variable}} shows its value and scope; the Params tab lists the URL's :name segments under Path Params.</summary>
public class VariableHoverAndPathParamsUiTests
{
    static VariableTextBox Url(Window w) => (VariableTextBox)UiHarness.Find(w, "UrlBox");

    static string[] TipLines(object? tip) => ((StackPanel)tip!).Children.Cast<TextBlock>().Select(t => t.Text).ToArray();

    [Fact]
    public void Hover_card_shows_the_value_and_the_scope_it_comes_from() => UiHarness.InWindow((w, vm) =>
    {
        vm.Variables.Globals.Add(new Variable { Key = "API_Gateway_Url", Value = "https://global.test/" });
        vm.Variables.Globals.Add(new Variable { Key = "key", Value = "s3cret", Secret = true });
        Assert.Equal(["https://global.test/", "Globals"], TipLines(Url(w).TipFor("API_Gateway_Url")));
        Assert.Equal("••••••••", TipLines(Url(w).TipFor("key"))[0]);   // a secret stays hidden

        var env = new EnvironmentSet { Name = "Knox", Vars = [new Variable { Key = "API_Gateway_Url", Value = "https://knox.test/" }] };
        vm.Environments.Items.Add(env);
        vm.Environments.Selected = env;   // the environment wins over the globals
        Assert.Equal(["https://knox.test/", "Environment \"Knox\""], TipLines(Url(w).TipFor("API_Gateway_Url")));

        Assert.IsType<string>(Url(w).TipFor("nope"));   // undefined: says why
    });

    /// <summary>The brush the URL box paints <paramref name="text"/> with (its first run with that text).</summary>
    static Brush BrushOf(VariableTextBox box, string text)
    {
        var overlay = (TextBlock)box.Template.FindName("PART_Overlay", box);
        return overlay.Inlines.OfType<System.Windows.Documents.Run>().First(r => r.Text == text).Foreground;
    }

    [Fact]
    public void Url_paints_a_path_param_red_until_it_has_a_value_then_green() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.Url = "http://h/v2/accounts/:AccountCode";
        UiHarness.Pump(w);
        Assert.Equal(w.FindResource("MissingVariableBrush"), BrushOf(Url(w), ":AccountCode"));

        vm.Editor.PathVariables[0].Value = "A1";   // typing in the Path Params grid recolours the URL at once
        UiHarness.Pump(w);
        Assert.Equal(w.FindResource("VariableBrush"), BrushOf(Url(w), ":AccountCode"));
    });

    [Fact]
    public void With_path_params_the_query_grid_shrinks_so_path_params_sit_right_under_it() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.Url = "http://h/:id";
        UiHarness.Pump(w);
        var query = (DataGrid)UiHarness.Find(w, "ParamsGrid");
        var header = (TextBlock)UiHarness.Find(w, "PathParamsHeader");

        var gap = header.TranslatePoint(new Point(0, 0), query).Y - query.ActualHeight;

        Assert.InRange(gap, 0, 20);   // only the header's margin, not the leftover height of the tab
    });

    [Fact]
    public void Path_params_appear_for_colon_segments_and_follow_the_url() => UiHarness.InWindow((w, vm) =>
    {
        var grid = (DataGrid)UiHarness.Find(w, "PathParamsGrid");
        vm.Tabs.Selected.Editor.Url = "http://h/plain";
        UiHarness.Pump(w);
        Assert.Equal(Visibility.Collapsed, grid.Visibility);

        vm.Tabs.Selected.Editor.Url = "{{API_Gateway_Url}}v2/accounts/:AccountCode";
        UiHarness.Pump(w);
        Assert.Equal(Visibility.Visible, grid.Visibility);
        Assert.Equal("AccountCode", Assert.Single(vm.Tabs.Selected.Editor.PathVariables).Key);
    });

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    static void ShowTab(DependencyObject d)
    {
        for (; d != null; d = LogicalTreeHelper.GetParent(d))
            if (d is TabItem tab) tab.IsSelected = true;
    }

    [Fact]
    public void Hover_over_grid_cell_shows_variable_value_and_scope() => UiHarness.InWindow((w, vm) =>
    {
        vm.Variables.Globals.Add(new Variable { Key = "token", Value = "tok_123" });
        vm.Editor.Headers.Add(new Variable { Key = "Authorization", Value = "Bearer {{token}}" });
        var grid = (DataGrid)UiHarness.Find(w, "HeadersGrid");
        ShowTab(grid);
        UiHarness.Pump(w);
        grid.UpdateLayout();

        var cell = Descendants<DataGridCell>(grid).First(c => c.Content is VariableTextBox { Text: "Bearer {{token}}" });
        var box = (VariableTextBox)cell.Content;

        var idx = box.Text.IndexOf("{{token}}");
        var rect = box.GetRectFromCharacterIndex(idx + 2);
        box.UpdateHover(new Point(rect.Left + 2, rect.Top + 2), cell);
        Assert.NotNull(cell.ToolTip);
        Assert.Equal(["tok_123", "Globals"], TipLines(cell.ToolTip));
        Assert.True(box.HoverTip.IsOpen);

        box.ResetHover(cell);
        Assert.Null(cell.ToolTip);
        Assert.False(box.HoverTip.IsOpen);
    });

    [Fact]
    public void Hover_over_undefined_variable_in_grid_cell_shows_missing_message() => UiHarness.InWindow((w, vm) =>
    {
        vm.Editor.Headers.Add(new Variable { Key = "X-Test", Value = "{{undefined_var}}" });
        var grid = (DataGrid)UiHarness.Find(w, "HeadersGrid");
        ShowTab(grid);
        UiHarness.Pump(w);
        grid.UpdateLayout();

        var cell = Descendants<DataGridCell>(grid).First(c => c.Content is VariableTextBox { Text: "{{undefined_var}}" });
        var box = (VariableTextBox)cell.Content;

        var idx = box.Text.IndexOf("{{undefined_var}}");
        var rect = box.GetRectFromCharacterIndex(idx + 2);
        box.UpdateHover(new Point(rect.Left + 2, rect.Top + 2), cell);
        Assert.NotNull(cell.ToolTip);
        Assert.Contains("undefined_var", Assert.IsType<string>(cell.ToolTip));
        Assert.True(box.HoverTip.IsOpen);

        box.ResetHover(cell);
        Assert.False(box.HoverTip.IsOpen);
    });

    [Fact]
    public void Hover_over_raw_body_shows_variable_value_and_scope() => UiHarness.InWindow((w, vm) =>
    {
        var env = new EnvironmentSet { Name = "Dev", Vars = [new Variable { Key = "my_var", Value = "hello_world" }] };
        vm.Environments.Items.Add(env);
        vm.Environments.Selected = env;

        vm.Editor.RawLanguage = RawLanguage.Json;
        vm.Editor.Body = "{\n  \"name\": \"{{my_var}}\"\n}";
        var bodyBox = (VariableTextBox)UiHarness.Find(w, "RawBodyBox");
        ShowTab(bodyBox);
        UiHarness.Pump(w);
        bodyBox.UpdateLayout();

        var varIdx = bodyBox.Text.IndexOf("{{my_var}}");
        var rLeading = bodyBox.GetRectFromCharacterIndex(varIdx + 3, false);

        bodyBox.UpdateHover(new Point(rLeading.Left + 2, rLeading.Top + 2));
        Assert.NotNull(bodyBox.ToolTip);
        Assert.Equal(["hello_world", "Environment \"Dev\""], TipLines(bodyBox.ToolTip));
        Assert.True(bodyBox.HoverTip.IsOpen);

        bodyBox.ResetHover();
        Assert.Null(bodyBox.ToolTip);
        Assert.False(bodyBox.HoverTip.IsOpen);
    });

    [Fact]
    public void Hover_over_auth_field_shows_variable_value_and_scope() => UiHarness.InWindow((w, vm) =>
    {
        vm.Variables.Globals.Add(new Variable { Key = "auth_tok", Value = "secret123", Secret = true });
        ((ComboBox)UiHarness.Find(w, "AuthTypePicker")).SelectedItem = AuthType.Bearer;
        var tokenBox = (VariableTextBox)UiHarness.Find(w, "AuthTokenBox");
        ShowTab(tokenBox);
        tokenBox.Text = "{{auth_tok}}";
        UiHarness.Pump(w);
        tokenBox.UpdateLayout();

        var idx = tokenBox.Text.IndexOf("{{auth_tok}}");
        var rect = tokenBox.GetRectFromCharacterIndex(idx + 2);
        tokenBox.UpdateHover(new Point(rect.Left + 2, rect.Top + 2));
        Assert.NotNull(tokenBox.ToolTip);
        Assert.Equal(["••••••••", "Globals"], TipLines(tokenBox.ToolTip));
        Assert.True(tokenBox.HoverTip.IsOpen);

        tokenBox.ResetHover();
        Assert.Null(tokenBox.ToolTip);
        Assert.False(tokenBox.HoverTip.IsOpen);
    });

    [Fact]
    public void Hover_over_params_grid_shows_variable_value_and_scope() => UiHarness.InWindow((w, vm) =>
    {
        vm.Variables.Globals.Add(new Variable { Key = "search_term", Value = "gadgets" });
        vm.Editor.Params.Add(new Variable { Key = "q", Value = "{{search_term}}" });
        var grid = (DataGrid)UiHarness.Find(w, "ParamsGrid");
        ShowTab(grid);
        UiHarness.Pump(w);
        grid.UpdateLayout();

        var cell = Descendants<DataGridCell>(grid).First(c => c.Content is VariableTextBox { Text: "{{search_term}}" });
        var box = (VariableTextBox)cell.Content;

        var idx = box.Text.IndexOf("{{search_term}}");
        var rect = box.GetRectFromCharacterIndex(idx + 2);
        box.UpdateHover(new Point(rect.Left + 2, rect.Top + 2), cell);
        Assert.NotNull(cell.ToolTip);
        Assert.Equal(["gadgets", "Globals"], TipLines(cell.ToolTip));
        Assert.True(box.HoverTip.IsOpen);

        box.ResetHover(cell);
        Assert.Null(cell.ToolTip);
        Assert.False(box.HoverTip.IsOpen);
    });
}
