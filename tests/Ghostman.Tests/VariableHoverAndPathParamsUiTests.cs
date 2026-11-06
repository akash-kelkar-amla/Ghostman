using System.Windows;
using System.Windows.Controls;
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
