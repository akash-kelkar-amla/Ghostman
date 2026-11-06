using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>The Authorization tab shows only the selected method's fields; No Auth shows none.</summary>
public class AuthorizationTabTests
{
    static readonly string[] Sections = ["BearerSection", "BasicSection", "ApiKeySection"];

    static string[] Visible(Window w) =>
        [.. Sections.Where(n => ((FrameworkElement)w.FindName(n)).Visibility == Visibility.Visible)];

    [Fact]
    public void Tab_is_called_Authorization() => UiHarness.InWindow((w, _) =>
    {
        var picker = (ComboBox)w.FindName("AuthTypePicker");
        var tab = (TabItem)((FrameworkElement)picker.Parent).Parent;
        Assert.Equal("Authorization", tab.Header);
    });

    [Theory]
    [InlineData(AuthType.None, new string[0])]
    [InlineData(AuthType.Bearer, new[] { "BearerSection" })]
    [InlineData(AuthType.Basic, new[] { "BasicSection" })]
    [InlineData(AuthType.ApiKey, new[] { "ApiKeySection" })]
    public void Only_the_selected_methods_fields_show(AuthType type, string[] expected) => UiHarness.InWindow((w, _) =>
    {
        ((ComboBox)w.FindName("AuthTypePicker")).SelectedItem = type;
        UiHarness.Pump(w);

        Assert.Equal(expected, Visible(w));
        Assert.Equal(type == AuthType.None ? Visibility.Visible : Visibility.Collapsed, ((FrameworkElement)w.FindName("NoAuthNote")).Visibility);
    });

    [Fact]
    public void Switching_tabs_shows_that_requests_method_and_values_survive_switching_type() => UiHarness.InWindow((w, vm) =>
    {
        var picker = (ComboBox)w.FindName("AuthTypePicker");
        picker.SelectedItem = AuthType.Bearer;
        vm.Editor.Auth.Token = "t-1";

        vm.Tabs.NewCommand.Execute(null);   // a new tab: No Auth
        UiHarness.Pump(w);
        Assert.Empty(Visible(w));

        vm.Tabs.Selected = vm.Tabs.Items[0];
        UiHarness.Pump(w);
        Assert.Equal(["BearerSection"], Visible(w));

        picker.SelectedItem = AuthType.Basic;
        picker.SelectedItem = AuthType.Bearer;
        Assert.Equal("t-1", vm.Editor.Auth.Token);
    });
}
