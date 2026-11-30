using System.Windows;

namespace Ghostman.Tests;

/// <summary>The QA test bed (qa/tools/ui.ps1) finds controls by these names; renaming one silently breaks it.</summary>
public class AutomationIdTests
{
    static readonly string[] Names =
    [
        "UrlBox", "MethodPicker", "SendButton", "SaveButton", "SaveAsButton", "RequestNameBox", "NewTabButton", "TabStrip", "TabListButton",
        "EnvironmentPicker", "EditEnvironmentButton", "HistoryList", "Tree", "FilterBox", "ImportButton",
        "SignInButton", "SharingStatus", "ConflictList", "RecoverableList", "ParamsGrid", "HeadersGrid", "AuthTypePicker", "AuthTokenBox", "AuthUserBox", "AuthPassBox", "ApiKeyNameBox", "ApiKeyValueBox", "ApiKeyInQueryCheck",
        "BodyTypePicker", "RawLanguagePicker", "BeautifyButton", "RawBodyBox", "UrlEncodedGrid", "FormDataGrid",
        "StatusText", "NoticeText", "SaveResponseButton", "ExportResponseButton", "ViewModePicker", "CopyButton", "SearchBox",
        "ResponseBody", "ResponseTree", "ResponseHeadersBox",
        "CancelSendButton", "CodeButton", "PathParamsGrid", "SidebarNewButton", "Breadcrumb", "CookieGrid", "ResponseCookiesTab", "DeleteCookieButton", "ClearCookiesButton", "SettingsButton", "AuthPassMasked", "ShowPasswordCheck",
        "ScriptsTab", "PreRequestScriptTab", "PostResponseScriptTab", "PreRequestScriptBox", "PostResponseScriptBox", "TestResultsTab", "TestResultsList", "ConsoleTab", "ConsoleList",
    ];

    [Fact]
    public void Every_control_the_QA_tools_rely_on_exists_with_its_name() => UiHarness.InWindow((window, _) =>
    {
        var missing = Names.Where(n => UiHarness.Find(window, n) is not FrameworkElement).ToList();

        Assert.True(missing.Count == 0, "missing: " + string.Join(", ", missing));
    });

    [Theory]   // #46: inputs a screen reader announced without a name
    [InlineData("MethodPicker", "Method")]
    [InlineData("UrlBox", "URL")]
    [InlineData("FilterBox", "Filter requests")]
    [InlineData("BodyTypePicker", "Body type")]
    [InlineData("RawLanguagePicker", "Raw body language")]
    [InlineData("ViewModePicker", "Response view mode")]
    [InlineData("SearchBox", "Find in body")]
    [InlineData("PreviousMatchButton", "Previous match")]
    [InlineData("NextMatchButton", "Next match")]
    [InlineData("NoEnvironmentButton", "No environment")]
    public void Inputs_have_a_screen_reader_name(string control, string name) => UiHarness.InWindow((window, _) =>
        Assert.Equal(name, System.Windows.Automation.AutomationProperties.GetName((DependencyObject)UiHarness.Find(window, control))));

    [Fact]
    public void Request_tabs_and_their_close_buttons_are_named_by_what_they_are() => UiHarness.InWindow((window, vm) =>
    {
        vm.Tabs.Selected.Editor.Url = "http://x.test";
        UiHarness.Pump(window);
        var strip = (System.Windows.Controls.TabControl)UiHarness.Find(window, "TabStrip");
        var item = (System.Windows.Controls.TabItem)strip.ItemContainerGenerator.ContainerFromItem(vm.Tabs.Selected);
        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(item);

        Assert.Equal("GET http://x.test", peer.GetName());
        var close = Descendants(item).OfType<System.Windows.Controls.Button>().Single();
        Assert.Equal("Close tab", System.Windows.Automation.AutomationProperties.GetName(close));
    });

    static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }
}
