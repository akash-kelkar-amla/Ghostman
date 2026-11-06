using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ghostman.Core.Models;
using Ghostman.Views;

namespace Ghostman.Tests;

/// <summary>Hovering a {{variable}} shows its value and scope; the Params tab lists the URL's :name segments under Path Params.</summary>
public class VariableHoverAndPathParamsUiTests
{
    static VariableTextBox Url(Window w) => (VariableTextBox)w.FindName("UrlBox");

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
        var query = (DataGrid)w.FindName("ParamsGrid");
        var header = (TextBlock)w.FindName("PathParamsHeader");

        var gap = header.TranslatePoint(new Point(0, 0), query).Y - query.ActualHeight;

        Assert.InRange(gap, 0, 20);   // only the header's margin, not the leftover height of the tab
    });

    [Fact]
    public void Path_params_appear_for_colon_segments_and_follow_the_url() => UiHarness.InWindow((w, vm) =>
    {
        var grid = (DataGrid)w.FindName("PathParamsGrid");
        vm.Tabs.Selected.Editor.Url = "http://h/plain";
        UiHarness.Pump(w);
        Assert.Equal(Visibility.Collapsed, grid.Visibility);

        vm.Tabs.Selected.Editor.Url = "{{API_Gateway_Url}}v2/accounts/:AccountCode";
        UiHarness.Pump(w);
        Assert.Equal(Visibility.Visible, grid.Visibility);
        Assert.Equal("AccountCode", Assert.Single(vm.Tabs.Selected.Editor.PathVariables).Key);
    });
}
