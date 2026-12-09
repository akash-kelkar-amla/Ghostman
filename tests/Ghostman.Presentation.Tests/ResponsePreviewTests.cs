using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>The Preview view of an HTML response (ADR 0075): when it is offered, what it shows, and what it resets.</summary>
public class ResponsePreviewTests
{
    const string Page = "<html><body><h1>Bad gateway</h1></body></html>";

    static ResponseResult Response(string headers, string body) => new(502, "Bad Gateway", 5, body.Length, headers, body, null);

    [Theory]
    [InlineData("Content-Type: text/html; charset=utf-8", "plain words")]
    [InlineData("Server: x\ncontent-type: TEXT/HTML", "plain words")]
    [InlineData("Content-Type: application/xhtml+xml", "plain words")]
    [InlineData("Content-Type: text/plain", "  \n<!doctype html><html></html>")]
    [InlineData("", "<HTML><body>hi</body></HTML>")]
    public void Html_by_content_type_or_by_how_the_body_starts_can_be_previewed(string headers, string body)
    {
        var vm = new ResponseViewModel();
        vm.Show(Response(headers, body));

        Assert.True(vm.CanPreview);
        Assert.Equal(body, vm.PreviewHtml);
        Assert.Contains(ResponseView.Preview, vm.ViewModes);
    }

    [Theory]
    [InlineData("Content-Type: application/json", "{\"html\":\"<html>\"}")]
    [InlineData("Content-Type: text/plain", "see <html> below")]
    [InlineData("X-Content-Type: text/html", "{}")]
    [InlineData("Content-Type: text/htmlx", "{}")]
    public void Other_responses_offer_no_preview(string headers, string body)
    {
        var vm = new ResponseViewModel();
        vm.Show(Response(headers, body));

        Assert.False(vm.CanPreview);
        Assert.Equal("", vm.PreviewHtml);
        Assert.Equal([ResponseView.Pretty, ResponseView.Raw, ResponseView.Tree], vm.ViewModes);
    }

    [Fact]
    public void A_failed_send_or_no_response_offers_no_preview()
    {
        var vm = new ResponseViewModel();
        Assert.False(vm.CanPreview);

        vm.Show(new ResponseResult(0, "", 0, 0, "", Page, "Could not connect"));
        Assert.False(vm.CanPreview);
    }

    [Fact]
    public void Preview_shows_the_page_and_hides_the_text_and_tree_views()
    {
        var vm = new ResponseViewModel();
        vm.Show(Response("Content-Type: text/html", Page));

        vm.ViewMode = ResponseView.Preview;

        Assert.True(vm.IsPreviewView);
        Assert.False(vm.IsTextView);
        Assert.False(vm.IsTreeView);
        Assert.Null(vm.Coloured);
        Assert.Equal(Page, vm.PreviewHtml);
    }

    [Fact]
    public void Preview_cannot_be_chosen_for_a_response_that_is_not_html()
    {
        var vm = new ResponseViewModel();
        vm.Show(Response("Content-Type: application/json", "{}"));
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.ViewMode = ResponseView.Preview;   // e.g. a tab restored in Preview before any response

        Assert.Equal(ResponseView.Pretty, vm.ViewMode);
        Assert.Contains(nameof(ResponseViewModel.ViewMode), raised);   // the picker is put back
    }

    [Fact]
    public void A_response_that_is_not_html_moves_the_view_from_preview_back_to_pretty()
    {
        var vm = new ResponseViewModel();
        vm.Show(Response("Content-Type: text/html", Page));
        vm.ViewMode = ResponseView.Preview;

        vm.Show(Response("Content-Type: application/json", "{\"a\":1}"));

        Assert.Equal(ResponseView.Pretty, vm.ViewMode);
        Assert.True(vm.IsTextView);
        Assert.Contains("\"a\": 1", vm.Body);
    }

    [Fact]
    public void A_new_html_response_stays_in_preview()
    {
        var vm = new ResponseViewModel();
        vm.Show(Response("Content-Type: text/html", Page));
        vm.ViewMode = ResponseView.Preview;

        vm.Show(Response("Content-Type: text/html", "<html>two</html>"));

        Assert.Equal(ResponseView.Preview, vm.ViewMode);
        Assert.Equal("<html>two</html>", vm.PreviewHtml);
    }

    [Fact]
    public void External_resources_are_off_again_for_every_new_response()
    {
        var vm = new ResponseViewModel();
        vm.Show(Response("Content-Type: text/html", Page));
        vm.LoadExternalResources = true;

        vm.Show(Response("Content-Type: text/html", Page));
        Assert.False(vm.LoadExternalResources);

        vm.LoadExternalResources = true;
        vm.Clear();
        Assert.False(vm.LoadExternalResources);
    }

    [Fact]
    public void Open_in_browser_hands_the_page_to_the_app_only_for_html()
    {
        string? opened = null;
        var vm = new ResponseViewModel { OpenInBrowser = html => opened = html };

        vm.Show(Response("Content-Type: application/json", "{}"));
        Assert.False(vm.OpenInBrowserCommand.CanExecute(null));

        vm.Show(Response("Content-Type: text/html", Page));
        Assert.True(vm.OpenInBrowserCommand.CanExecute(null));
        vm.OpenInBrowserCommand.Execute(null);
        Assert.Equal(Page, opened);
    }

    [Fact]
    public void Tabs_reach_the_app_s_open_in_browser()
    {
        string? opened = null;
        using var http = new HttpClient();
        var main = new MainViewModel(new MemStore(new AppData()), new RequestExecutor(http));
        main.OpenHtmlInBrowser = html => opened = html;
        main.Response.Show(Response("Content-Type: text/html", Page));

        main.Response.OpenInBrowserCommand.Execute(null);

        Assert.Equal(Page, opened);
    }
}
