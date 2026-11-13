using System.Windows;

namespace Ghostman.Tests;

/// <summary>The QA test bed (qa/tools/ui.ps1) finds controls by these names; renaming one silently breaks it.</summary>
public class AutomationIdTests
{
    static readonly string[] Names =
    [
        "UrlBox", "MethodPicker", "SendButton", "SaveButton", "SaveAsButton", "RequestNameBox", "NewTabButton", "TabStrip", "TabListButton",
        "EnvironmentPicker", "EditEnvironmentButton", "HistoryList", "Tree", "FilterBox", "ImportButton", "ExportButton",
        "SignInButton", "SharingStatus", "ConflictList", "ParamsGrid", "HeadersGrid", "AuthTypePicker", "AuthTokenBox", "AuthUserBox", "AuthPassBox", "ApiKeyNameBox", "ApiKeyValueBox", "ApiKeyInQueryCheck",
        "BodyTypePicker", "RawLanguagePicker", "BeautifyButton", "RawBodyBox", "RawBodyColoured", "UrlEncodedGrid", "FormDataGrid",
        "StatusText", "NoticeText", "SaveResponseButton", "ExportResponseButton", "ViewModePicker", "CopyButton", "SearchBox",
        "ResponseBodyColoured", "ResponseBody", "ResponseTree", "ResponseHeadersBox",
        "CancelSendButton", "CodeButton", "PathParamsGrid", "SidebarNewButton", "Breadcrumb", "CookieGrid", "ResponseCookiesTab", "DeleteCookieButton", "ClearCookiesButton", "SettingsButton", "AuthPassMasked", "ShowPasswordCheck",
        "ScriptsTab", "PreRequestScriptTab", "PostResponseScriptTab", "PreRequestScriptBox", "PostResponseScriptBox", "PreRequestScriptColoured", "PostResponseScriptColoured", "TestResultsTab", "TestResultsList", "ConsoleTab", "ConsoleList",
    ];

    [Fact]
    public void Every_control_the_QA_tools_rely_on_exists_with_its_name() => UiHarness.InWindow((window, _) =>
    {
        var missing = Names.Where(n => UiHarness.Find(window, n) is not FrameworkElement).ToList();

        Assert.True(missing.Count == 0, "missing: " + string.Join(", ", missing));
    });
}
