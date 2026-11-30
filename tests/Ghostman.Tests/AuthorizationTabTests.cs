using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>The Authorization tab shows only the selected method's fields; No Auth shows none.</summary>
public class AuthorizationTabTests
{
    static readonly string[] Sections =
    [
        "BearerSection", "BasicSection", "ApiKeySection",
        "OAuth1Section", "OAuth2Section", "DigestSection", "AwsSection", "NtlmSection", "HawkSection"
    ];

    static string[] Visible(Window w) =>
        [.. Sections.Where(n => ((FrameworkElement)UiHarness.Find(w, n)).Visibility == Visibility.Visible)];

    [Fact]
    public void Tab_is_called_Authorization() => UiHarness.InWindow((w, _) =>
    {
        var tab = (TabItem)((FrameworkElement)w.FindName("RequestAuth")).Parent;
        Assert.Equal("Authorization", System.Windows.Automation.AutomationProperties.GetName(tab));
    });

    [Fact]
    public void NewRequest_InheritsFromItsParent_AndSaysSo() => UiHarness.InWindow((w, _) =>
    {
        Assert.Equal(AuthType.Inherit, ((ComboBox)UiHarness.Find(w, "AuthTypePicker")).SelectedItem);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)UiHarness.Find(w, "InheritNote")).Visibility);
        Assert.Empty(Visible(w));
    });

    [Theory]
    [InlineData(AuthType.None, new string[0])]
    [InlineData(AuthType.Inherit, new string[0])]
    [InlineData(AuthType.Bearer, new[] { "BearerSection" })]
    [InlineData(AuthType.Basic, new[] { "BasicSection" })]
    [InlineData(AuthType.ApiKey, new[] { "ApiKeySection" })]
    [InlineData(AuthType.OAuth1, new[] { "OAuth1Section" })]
    [InlineData(AuthType.OAuth2, new[] { "OAuth2Section" })]
    [InlineData(AuthType.Digest, new[] { "DigestSection" })]
    [InlineData(AuthType.Aws, new[] { "AwsSection" })]
    [InlineData(AuthType.Ntlm, new[] { "NtlmSection" })]
    [InlineData(AuthType.Hawk, new[] { "HawkSection" })]
    public void Only_the_selected_methods_fields_show(AuthType type, string[] expected) => UiHarness.InWindow((w, _) =>
    {
        ((ComboBox)UiHarness.Find(w, "AuthTypePicker")).SelectedItem = type;
        UiHarness.Pump(w);

        Assert.Equal(expected, Visible(w));
        Assert.Equal(type == AuthType.None ? Visibility.Visible : Visibility.Collapsed, ((FrameworkElement)UiHarness.Find(w, "NoAuthNote")).Visibility);
        Assert.False(string.IsNullOrWhiteSpace(((TextBlock)UiHarness.Find(w, "AuthTypeDescriptionText")).Text));
    });

    [Fact]
    public void Switching_tabs_shows_that_requests_method_and_values_survive_switching_type() => UiHarness.InWindow((w, vm) =>
    {
        var picker = (ComboBox)UiHarness.Find(w, "AuthTypePicker");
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
