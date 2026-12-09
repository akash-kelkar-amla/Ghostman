using System.Net;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>ADR 0043 in the view models: the Settings host list and how a response sent through the browser engine is shown.</summary>
public class BrowserHostsViewModelTests
{
    class MemoryStore(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    class Respond(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(respond(r));
    }

    static MainViewModel Vm(AppData data, RequestExecutor? executor = null) => new(new MemoryStore(data), executor ?? new RequestExecutor(new HttpClient()));

    [Fact]
    public void Host_list_text_keeps_one_host_per_line_without_blanks_or_repeats()
    {
        var data = new AppData();
        var vm = Vm(data);

        vm.BrowserHostsText = "api.one.test\r\n\r\n  API.ONE.test  \nhttps://api.two.test/token?x=1\n";

        Assert.Equal(["api.one.test", "api.two.test"], data.Settings.BrowserHosts);
        Assert.Equal($"api.one.test{Environment.NewLine}api.two.test", vm.BrowserHostsText);
    }

    [Fact]
    public void Clearing_the_host_list_text_empties_the_list()
    {
        var data = new AppData();
        data.Settings.BrowserHosts.Add("api.test");
        var vm = Vm(data);

        vm.BrowserHostsText = "";

        Assert.Empty(data.Settings.BrowserHosts);
    }

    [Fact]
    public void Challenged_send_shows_via_Edge_and_the_host_lands_in_Settings()
    {
        var challenge = new Respond(_ =>
        {
            var res = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("Just a moment...") };
            res.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
            return res;
        });
        var executor = new RequestExecutor(new HttpClient(challenge)) { Browser = new Respond(_ => new(HttpStatusCode.OK) { Content = new StringContent("{}") }) };
        var data = new AppData();
        var vm = Vm(data, executor);

        vm.Editor.Url = "https://api.test/token";
        vm.Tabs.Selected.SendCommand.Execute(null);
        Assert.True(SpinWait.SpinUntil(() => vm.History.Items.Count > 0, TimeSpan.FromSeconds(5)), "send did not finish");

        Assert.StartsWith("200", vm.Tabs.Selected.Response.Status);
        Assert.EndsWith("via Edge", vm.Tabs.Selected.Response.Status);
        Assert.Equal(ResponseViewModel.ViaBrowserNotice, vm.Tabs.Selected.Response.Notice);
        Assert.Equal("api.test", vm.BrowserHostsText);
    }

    [Fact]
    public void A_bot_check_that_could_not_be_resent_says_why_it_is_a_check_page()
    {
        var response = new ResponseViewModel();

        response.Show(new ResponseResult(403, "Forbidden", 40, 30, "", "<title>Just a moment...</title>", null, BotCheckBlocked: true));

        Assert.Equal(ResponseViewModel.BotCheckNotice, response.Notice);
        Assert.Contains("on macOS and Linux it cannot pass the check", response.Notice);
    }

    [Fact]
    public void Direct_response_has_no_browser_notice()
    {
        var response = new ResponseViewModel();

        response.Show(new ResponseResult(200, "OK", 5, 2, "", "{}", null));

        Assert.DoesNotContain("via Edge", response.Status);
        Assert.Equal("", response.Notice);
    }

    // #215: a host the bot-check fallback adds while Settings is open shows when Settings is back on screen.
    [Fact]
    public void Host_added_while_settings_is_open_shows_when_settings_is_selected_again()
    {
        var data = new AppData();
        var vm = Vm(data);
        vm.Tabs.OpenSettings();
        var settings = vm.Tabs.Selected;
        vm.Tabs.Selected = vm.Tabs.Items.First(t => !t.IsSettings);
        var notified = false;
        vm.PropertyChanged += (_, e) => notified |= e.PropertyName == nameof(MainViewModel.BrowserHostsText);

        lock (data.Settings.BrowserHosts) data.Settings.BrowserHosts.Add("api.bot.test");   // what RequestExecutor does
        vm.Tabs.Selected = settings;

        Assert.True(notified);
        Assert.Equal("api.bot.test", vm.BrowserHostsText);
        vm.BrowserHostsText = "";                                                            // the user clears it there
        Assert.Empty(data.Settings.BrowserHosts);
    }
}
