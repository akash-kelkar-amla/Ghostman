using System.Net;
using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class RequestSettingsTests
{
    // Answers only when the request is cancelled or the gate opens.
    class HangingHandler(Task? gate = null) : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await (gate ?? Task.Delay(Timeout.Infinite, ct)).WaitAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("ok") };
        }
    }

    static readonly RequestDef Get = new() { Url = "http://x.test" };

    [Fact]
    public async Task Cancel_returns_a_cancelled_result_not_an_exception()
    {
        using var cts = new CancellationTokenSource();
        var task = new RequestExecutor(new HttpClient(new HangingHandler())).ExecuteAsync(Get, null, null, cts.Token);

        cts.Cancel();
        var r = await task;

        Assert.Equal("Request cancelled.", r.Error);
        Assert.Equal(0, r.Status);
    }

    [Fact]
    public async Task Timeout_from_settings_names_the_limit()
    {
        var r = await new RequestExecutor(new HttpClient(new HangingHandler())).ExecuteAsync(Get, null, new() { TimeoutSeconds = 1 });

        Assert.Equal("No response within 1 s. Change the timeout in Settings.", r.Error);
    }

    [Fact]
    public async Task Zero_timeout_waits_past_the_HttpClient_default()
    {
        var gate = new TaskCompletionSource();
        var task = new RequestExecutor(new HttpClient(new HangingHandler(gate.Task)) { Timeout = Timeout.InfiniteTimeSpan })
            .ExecuteAsync(Get, null, new() { TimeoutSeconds = 0 });
        await Task.Delay(50);
        Assert.False(task.IsCompleted);

        gate.SetResult();

        Assert.Equal(200, (await task).Status);
    }

    [Fact]
    public void Old_data_without_settings_loads_with_safe_defaults()
    {
        var data = JsonSerializer.Deserialize<AppData>("{\"ActiveEnv\":\"\"}")!;

        Assert.Equal(60, data.Settings.TimeoutSeconds);
        Assert.True(data.Settings.FollowRedirects);
        Assert.True(data.Settings.VerifyTls);
        Assert.Equal(2, data.Settings.BeautifyIndent);
    }

    [Fact]
    public void Beautify_in_a_tab_uses_the_indent_size_from_settings()
    {
        var vm = new MainViewModel(new MemStore(new()), new RequestExecutor(new HttpClient(new HangingHandler())));
        var editor = vm.Tabs.Selected.Editor;
        editor.RawLanguage = RawLanguage.Json;
        editor.Body = "{\"a\":1}";

        vm.Settings.BeautifyIndent = 6;
        editor.BeautifyCommand.Execute(null);

        Assert.Equal("{\n      \"a\": 1\n}", editor.Body);
        Assert.Equal([2, 4, 6, 8, 10], MainViewModel.IndentSizes);
    }

    [Fact]
    public void Changing_the_indent_size_reindents_the_responses_already_shown_in_every_tab()
    {
        var vm = new MainViewModel(new MemStore(new()), new RequestExecutor(new HttpClient(new HangingHandler())));
        var first = vm.Tabs.Selected;
        first.Response.Show(new(200, "OK", 1, 7, "", "{\"a\":1}", null));
        vm.Tabs.NewCommand.Execute(null);
        var second = vm.Tabs.Selected;
        second.Response.Show(new(200, "OK", 1, 7, "", "[true]", null));

        vm.IndentSize = 4;

        Assert.Equal(4, vm.Settings.BeautifyIndent);
        Assert.Equal("{\n    \"a\": 1\n}", first.Response.Body.Replace("\r\n", "\n"));
        Assert.Equal("[\n    true\n]", second.Response.Body.Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task Cancel_in_one_tab_leaves_the_other_tab_sending()
    {
        var gate = new TaskCompletionSource();
        var vm = new MainViewModel(new MemStore(new()), new RequestExecutor(new HttpClient(new HangingHandler(gate.Task))));
        var first = vm.Tabs.Selected;
        first.Editor.Url = "http://x.test/1";
        first.SendCommand.Execute(null);
        vm.Tabs.NewCommand.Execute(null);
        var second = vm.Tabs.Selected;
        second.Editor.Url = "http://x.test/2";
        second.SendCommand.Execute(null);
        Assert.True(first.IsSending && second.IsSending);

        first.CancelCommand.Execute(null);
        await WaitUntil(() => !first.IsSending);
        Assert.Contains("cancelled", first.Response.Status + first.Response.Body);
        Assert.True(second.IsSending);

        gate.SetResult();
        await WaitUntil(() => !second.IsSending);
        Assert.StartsWith("200", second.Response.Status);
    }

    static async Task WaitUntil(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public void Cookies_list_delete_one_and_clear_all()
    {
        var jar = new CookieContainer();
        jar.Add(new Uri("http://a.test/"), new Cookie("session", "1"));
        jar.Add(new Uri("http://a.test/"), new Cookie("theme", "dark"));
        jar.Add(new Uri("http://b.test/api"), new Cookie("id", "7", "/api"));
        var vm = new CookiesViewModel(jar);

        vm.Refresh();
        Assert.Equal("Cookies (3)", vm.Header);
        Assert.Equal(["session", "theme", "id"], vm.Items.Select(c => c.Name).OrderBy(n => n == "id").ThenBy(n => n));

        vm.DeleteCommand.Execute(vm.Items.Single(c => c.Name == "session"));
        Assert.Equal("Session", vm.Items[0].Expires);
        Assert.Equal("theme=dark", jar.GetCookieHeader(new Uri("http://a.test/")));
        Assert.Equal(2, vm.Items.Count);

        vm.ClearCommand.Execute(null);
        Assert.Empty(vm.Items);
        Assert.Equal("Cookies", vm.Header);
        Assert.Equal("", jar.GetCookieHeader(new Uri("http://b.test/api")));
    }

    class MemStore(AppData data) : Ghostman.Core.Storage.IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }
}
