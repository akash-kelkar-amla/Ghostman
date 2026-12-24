using System.Net;
using System.Text;
using System.Text.Json;
using Ghostman.Core.Ai;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class GeminiViewModelTests
{
    sealed class StubHandler(string replyText) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var payload = JsonSerializer.Serialize(new
            {
                id = "v1_vm",
                status = "completed",
                steps = new[]
                {
                    new
                    {
                        type = "model_output",
                        content = new[] { new { type = "text", text = replyText } },
                    },
                },
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            });
        }
    }

    static RequestTabViewModel NewTab() => new((_, _) => Task.CompletedTask, _ => Task.CompletedTask);

    [Fact]
    public async Task ExplainResponseCommand_requires_response_first()
    {
        var tab = NewTab();
        var vm = new GeminiViewModel(new RequestSettings { GeminiApiKey = "k" }, () => tab);

        await vm.ExplainResponseCommand.ExecuteAsync(null);

        Assert.True(vm.HasError);
        Assert.Contains("Send a request first", vm.ErrorMessage);
    }

    [Fact]
    public async Task GenerateTestsCommand_and_InsertTestsCommand_append_to_post_response_script()
    {
        var tab = NewTab();
        tab.Editor.PostResponseScript = "console.log('existing');";
        tab.Response.Show(new ResponseResult(200, "OK", 10, 2, "", "{}", null));
        var client = new AiClient(new AiProviderFactory(new HttpClient(new StubHandler("gm.test('ok', function () { gm.expect(gm.response.status).to.equal(200); });"))));
        var vm = new GeminiViewModel(new RequestSettings { GeminiApiKey = "k" }, () => tab, aiClient: client);

        await vm.GenerateTestsCommand.ExecuteAsync(null);

        Assert.True(vm.CanInsertTests);
        Assert.Contains("gm.test('ok'", vm.ResultText);

        vm.InsertTestsCommand.Execute(null);

        Assert.False(vm.CanInsertTests);
        Assert.Contains("console.log('existing');", tab.Editor.PostResponseScript);
        Assert.Contains("gm.test('ok'", tab.Editor.PostResponseScript);
    }

    [Fact]
    public async Task BuildRequestCommand_populates_active_request_editor()
    {
        var tab = NewTab();
        var structured = JsonSerializer.Serialize(new
        {
            name = "List items",
            method = "GET",
            url = "https://api.example.com/items",
            headers = new[] { new { key = "Accept", value = "application/json" } },
            body = "",
            rawLanguage = "Auto",
        });
        var client = new AiClient(new AiProviderFactory(new HttpClient(new StubHandler(structured))));
        var vm = new GeminiViewModel(new RequestSettings { GeminiApiKey = "k" }, () => tab, aiClient: client)
        {
            Prompt = "Get all items as JSON",
        };

        await vm.BuildRequestCommand.ExecuteAsync(null);

        Assert.False(vm.HasError);
        Assert.Equal("List items", tab.Editor.Name);
        Assert.Equal("GET", tab.Editor.Method);
        Assert.Equal("https://api.example.com/items", tab.Editor.Url);
        Assert.Contains(tab.Editor.Headers, h => h.Key == "Accept" && h.Value == "application/json");
    }
}
