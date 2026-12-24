using System.Net;
using System.Text;
using Ghostman.Core.Ai;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;
using Ghostman.ViewModels;
using Ghostman.Tests;

namespace Ghostman.Presentation.Tests;

public class AiTestRunnerViewModelTests
{
    [Fact]
    public async Task Generating_tests_or_documentation_shows_as_running_and_can_be_cancelled()
    {
        var editor = new RequestEditorViewModel
        {
            GenerateTestsAsync = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return ""; },
            GenerateDocumentationAsync = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return ""; },
        };

        var tests = editor.GenerateTestsCommand.ExecuteAsync(null);
        var docs = editor.GenerateDocumentationCommand.ExecuteAsync(null);
        Assert.True(editor.GenerateTestsCommand.IsRunning);
        Assert.False(editor.GenerateTestsCommand.CanExecute(null));
        Assert.True(editor.GenerateDocumentationCommand.IsRunning);
        Assert.False(editor.GenerateDocumentationCommand.CanExecute(null));

        editor.CancelGenerateTestsCommand.Execute(null);
        editor.CancelGenerateDocumentationCommand.Execute(null);
        await Task.WhenAll(tests, docs);

        Assert.Equal("Test generation cancelled.", editor.TestsErrorMessage);
        Assert.Equal("Documentation generation cancelled.", editor.DocsErrorMessage);
        Assert.False(editor.GenerateTestsCommand.IsRunning);
        Assert.False(editor.GenerateDocumentationCommand.IsRunning);
    }

    [Fact]
    public async Task RequestEditorViewModel_generates_post_response_tests_via_delegate()
    {
        var editor = new RequestEditorViewModel();
        editor.Load(new RequestDef { Name = "Get User", Method = "GET", Url = "https://api.example.com/users/1" });

        editor.TestInstructions = "Assert status 200";
        editor.GenerateTestsAsync = (instructions, _) =>
            Task.FromResult($"// {instructions}\ngm.test('ok', function () {{ gm.expect(gm.response.status).to.equal(200); }});");

        await editor.GenerateTestsCommand.ExecuteAsync(null);

        Assert.Contains("Assert status 200", editor.PostResponseScript);
        Assert.Contains("gm.test('ok'", editor.PostResponseScript);
        Assert.False(editor.HasTestsError);

        editor.GenerateTestsAsync = (_, _) =>
            Task.FromResult("gm.test('has json', function () { gm.expect(gm.response.json()).to.have.property('id'); });");
        await editor.GenerateTestsCommand.ExecuteAsync(null);

        Assert.Contains("gm.test('ok'", editor.PostResponseScript);
        Assert.Contains("gm.test('has json'", editor.PostResponseScript);
    }

    [Fact]
    public async Task AiTestRunnerViewModel_generates_and_runs_tests_for_selected_requests()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(AiReply.Json("gm.test('status 200', function () { gm.expect(gm.response.status).to.equal(200); });"), Encoding.UTF8, "application/json"),
        });
        var client = new AiClient(new AiProviderFactory(new HttpClient(handler)));
        var settings = new RequestSettings { GeminiApiKey = "test-key" };

        var col = new Collection { Name = "Shop" };
        var folder = col.AddFolder("Products");
        var r1 = new RequestDef { Name = "List Products", FolderId = folder.Id, Method = "GET", Url = "https://api.example.com/products" };
        var r2 = new RequestDef { Name = "Skipped Request", FolderId = folder.Id, Method = "POST", Url = "https://api.example.com/products" };
        col.Requests.Add(r1);
        col.Requests.Add(r2);

        var changedCount = 0;
        var executedRequests = new List<RequestDef>();

        var vm = new AiTestRunnerViewModel(
            col,
            folder,
            settings,
            client,
            (owner, reqs, opts, progress, ct) =>
            {
                executedRequests.AddRange(reqs);
                var steps = new List<RunStepResult>();
                for (var i = 0; i < reqs.Count; i++)
                {
                    var req = reqs[i];
                    var res = new ResponseResult(200, "OK", 15, 2, "", "[]", null);
                    var post = new ScriptReport();
                    post.Tests.Add(new ScriptTest("status 200", true, null));
                    var step = new RunStepResult(1, i + 1, req, req.Name, req.Method, req.Url, new ScriptedResult(res, null, post), null, null);
                    steps.Add(step);
                    progress.Report(step);
                }
                return Task.FromResult(new CollectionRunResult(steps, reqs.Count, reqs.Count, 0, 15, false));
            },
            () => changedCount++);

        Assert.Equal("Folder: Products", vm.ScopeLabel);
        Assert.Equal(2, vm.Requests.Count);
        vm.Requests[1].IsSelected = false;

        await vm.GenerateAndRunCommand.ExecuteAsync(null);

        Assert.True(changedCount > 0);
        Assert.Contains("gm.test('status 200'", r1.PostResponseScript);
        Assert.True(string.IsNullOrEmpty(r2.PostResponseScript));
        Assert.Single(executedRequests);
        Assert.Equal(1, vm.TotalRequestsRun);
        Assert.Equal(1, vm.PassedTestsCount);
        Assert.Equal(0, vm.FailedTestsCount);
        Assert.Single(vm.Results);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task AiTestRunnerViewModel_reports_error_when_api_key_missing()
    {
        var prevEnv = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        Environment.SetEnvironmentVariable("GEMINI_API_KEY", null);
        try
        {
            var col = new Collection { Name = "Shop" };
            col.Requests.Add(new RequestDef { Name = "Ping", Method = "GET", Url = "/ping" });
            var vm = new AiTestRunnerViewModel(
                col,
                null,
                new RequestSettings(),
                new AiClient(new AiProviderFactory(new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK))))),
                (_, _, _, _, _) => Task.FromResult(new CollectionRunResult([], 0, 0, 0, 0, false)));

            await vm.GenerateTestsCommand.ExecuteAsync(null);

            Assert.True(vm.HasError);
            Assert.Contains("Gemini API key", vm.ErrorMessage);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GEMINI_API_KEY", prevEnv);
        }
    }

    [Fact]
    public void CollectionsViewModel_raises_AiTestsRequested_for_collection_and_folder()
    {
        var col = new Collection { Name = "API" };
        var folder = col.AddFolder("Auth");
        var collectionsVm = new CollectionsViewModel(new System.Collections.ObjectModel.ObservableCollection<Collection>([col]));

        (Collection Owner, object Target, bool Auto)? received = null;
        collectionsVm.AiTestsRequested += (o, t, a) => received = (o, t, a);

        collectionsVm.Selected = folder;
        collectionsVm.OpenAiTestRunnerCommand.Execute(null);

        Assert.NotNull(received);
        Assert.Same(col, received!.Value.Owner);
        Assert.Same(folder, received.Value.Target);
        Assert.False(received.Value.Auto);
    }

    [Fact]
    public async Task Batch_tests_use_the_selected_provider_and_need_no_key_when_it_needs_none()
    {
        Uri? sentTo = null;
        var handler = new StubHandler((request, _) =>
        {
            sentTo = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"gm.test('ok', function () {});"}}]}""", Encoding.UTF8, "application/json"),
            };
        });
        var col = new Collection { Name = "Shop" };
        var request = new RequestDef { Name = "Ping", Method = "GET", Url = "/ping" };
        col.Requests.Add(request);
        var settings = new RequestSettings();
        settings.Ai.ActiveProvider = AiProviderKind.Ollama;
        var vm = new AiTestRunnerViewModel(col, null, settings, new AiClient(new AiProviderFactory(new HttpClient(handler))),
            (_, _, _, _, _) => Task.FromResult(new CollectionRunResult([], 0, 0, 0, 0, false)));

        await vm.GenerateTestsCommand.ExecuteAsync(null);

        Assert.Equal("", vm.ErrorMessage);
        Assert.Equal("localhost", sentTo?.Host);
        Assert.StartsWith("gm.test(", request.PostResponseScript);
    }
}
