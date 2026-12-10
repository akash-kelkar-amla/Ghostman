using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Ghostman.Core.Http;
using Ghostman.Desktop.Storage;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>The Preview view (ADR 0075): its navigation and resource rules, the fallback notice, and the browser files.</summary>
public class ResponsePreviewTests
{
    const string Page = "<html><body><img src=\"https://example.com/a.png\"></body></html>";

    [Theory]
    [InlineData("about:blank", true)]
    [InlineData("data:text/html;charset=utf-8;base64,PGh0bWw+", true)]
    [InlineData("https://example.com/", false)]
    [InlineData("http://localhost/x", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("javascript:alert(1)", false)]
    public void Only_the_page_itself_may_load_in_the_preview(string uri, bool page) =>
        Assert.Equal(page, ResponsePreview.IsPageItself(uri));

    [Theory]
    [InlineData("https://cdn.example.com/site.css", false, false)]
    [InlineData("https://cdn.example.com/site.css", true, true)]
    [InlineData("file:///C:/secret.txt", false, false)]
    [InlineData("http://cdn.example.com/a.png", true, true)]
    [InlineData("data:image/png;base64,iVBOR", false, true)]
    public void Sub_requests_are_blocked_until_external_resources_are_on(string uri, bool external, bool allowed) =>
        Assert.Equal(allowed, ResponsePreview.AllowsResource(uri, external));

    [Theory]
    [InlineData("file:///C:/secret.txt")]
    [InlineData("file://attacker/share/a.png")]
    [InlineData(@"\\attacker\share\a.png")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ms-settings:privacy")]
    [InlineData("ftp://example.com/a.png")]
    [InlineData("blob:https://example.com/1")]
    public void With_external_resources_on_only_http_and_https_load(string uri) =>
        Assert.False(ResponsePreview.AllowsResource(uri, loadExternal: true));

    [Theory]
    [InlineData("https://example.com/docs", "https://example.com/docs")]
    [InlineData("http://example.com/", "http://example.com/")]
    [InlineData("file:///C:/Windows/win.ini", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("ms-settings:privacy", null)]
    [InlineData(@"\\attacker\share\a.exe", null)]
    [InlineData("not a url", null)]
    public void Only_web_links_are_offered_to_the_system_browser(string uri, string? offered) =>
        Assert.Equal(offered, ResponsePreview.LinkTarget(uri)?.AbsoluteUri);

    [AvaloniaFact]
    public void Without_an_engine_preview_shows_the_notice_and_open_in_browser_but_no_resource_toggle()
    {
        var supported = ResponsePreview.Supported;
        ResponsePreview.Supported = () => false;
        try
        {
            var window = TestShell.NewWindow(out var vm);
            window.Show();
            string? opened = null;
            vm.OpenHtmlInBrowser = html => opened = html;
            vm.Response.Show(new ResponseResult(502, "Bad Gateway", 5, Page.Length, "Content-Type: text/html", Page, null));
            Dispatcher.UIThread.RunJobs();
            var picker = window.FindControl<ComboBox>("ViewModePicker")!;
            var preview = window.FindControl<ResponsePreview>("ResponsePreview")!;
            var openButton = window.FindControl<Button>("OpenInBrowserButton")!;
            var toggle = window.FindControl<CheckBox>("LoadExternalResourcesBox")!;

            Assert.Contains(ResponseView.Preview, picker.ItemsSource!.Cast<ResponseView>());
            Assert.False(preview.IsVisible);
            Assert.Null(preview.Child);   // nothing is created until Preview is first opened

            picker.SelectedItem = ResponseView.Preview;
            Dispatcher.UIThread.RunJobs();

            Assert.True(preview.IsVisible);
            Assert.False(preview.InApp);
            var notice = Assert.IsType<TextBlock>(preview.Child);
            Assert.Equal(ResponsePreview.FallbackNotice, notice.Text);
            Assert.True(notice.Focusable);
            Assert.True(openButton.IsEffectivelyVisible);
            Assert.False(toggle.IsVisible);
            Assert.False(window.FindControl<Control>("ResponseBody")!.IsEffectivelyVisible);
            Assert.False(window.FindControl<TextBox>("SearchBox")!.IsEffectivelyVisible);   // nothing to search in a rendered page

            openButton.Command!.Execute(null);
            Assert.Equal(Page, opened);

            // a JSON answer takes the view back to Pretty and drops Preview from the picker
            vm.Response.Show(new ResponseResult(200, "OK", 5, 2, "Content-Type: application/json", "{}", null));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ResponseView.Pretty, picker.SelectedItem);
            Assert.DoesNotContain(ResponseView.Preview, picker.ItemsSource!.Cast<ResponseView>());
            Assert.False(preview.IsVisible);
            window.Close();
        }
        finally { ResponsePreview.Supported = supported; }
    }

    [Theory]
    [InlineData("<html><script>fetch('http://localhost:1')</script></html>", "{0}<html><script>fetch('http://localhost:1')</script></html>")]
    [InlineData("<!DOCTYPE html><html><body>x</body></html>", "<!DOCTYPE html>{0}<html><body>x</body></html>")]
    [InlineData("\n  <!doctype HTML>\n<p>x", "\n  <!doctype HTML>{0}\n<p>x")]
    [InlineData("", "{0}")]
    public void Browser_files_start_with_a_policy_that_blocks_scripts(string page, string expected)
    {
        Assert.Equal(string.Format(expected, PreviewFiles.Policy), PreviewFiles.WithPolicy(page));
        Assert.Contains("default-src 'none'", PreviewFiles.Policy);
        Assert.DoesNotContain("script", PreviewFiles.Policy);
    }

    [Fact]
    public void Browser_files_go_in_a_folder_of_their_own_and_are_deleted_on_exit()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ghostman-preview-test-" + Guid.NewGuid().ToString("N"));
        var stale = Path.Combine(temp, "preview-left-by-a-crash");
        Directory.CreateDirectory(stale);
        var keep = Path.Combine(temp, "PreviewEngine");
        Directory.CreateDirectory(keep);
        try
        {
            string first, second;
            using (var files = new PreviewFiles(temp))
            {
                Assert.False(Directory.Exists(stale));   // an earlier run's leftovers go at start
                first = files.Write(Page);
                second = files.Write("<html>2</html>");

                Assert.NotEqual(first, second);
                Assert.Equal(PreviewFiles.Policy + Page, File.ReadAllText(first));
                Assert.Matches(@"^preview-[0-9a-f]{32}\.html$", Path.GetFileName(first));
                Assert.Equal(Path.GetDirectoryName(first), Path.GetDirectoryName(second));
                Assert.Equal(temp, Path.GetDirectoryName(Path.GetDirectoryName(first)));
            }
            Assert.False(File.Exists(first));
            Assert.False(Directory.Exists(Path.GetDirectoryName(first)));
            Assert.True(Directory.Exists(keep));   // only preview folders are touched
        }
        finally { Directory.Delete(temp, recursive: true); }
    }
}
