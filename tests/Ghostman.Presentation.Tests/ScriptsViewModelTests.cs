using System.Net;
using System.Text;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>ADR 0035, step 3 (view models): editing scripts, sending with them, showing their results.</summary>
public class ScriptsViewModelTests
{
    class MemoryStore(AppData data) : IAppDataStore
    {
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    class JsonHandler(string body) : HttpMessageHandler
    {
        public int Sent { get; private set; }
        public string? LastUrl { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Sent++;
            LastUrl = r.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    readonly JsonHandler handler = new("""{"token":"abc"}""");
    readonly AppData data = new();

    MainViewModel Vm()
    {
        var vm = new MainViewModel(new MemoryStore(data), new RequestExecutor(new HttpClient(handler)));
        vm.Environments.Items.Add(new EnvironmentSet { Name = "Dev" });
        vm.Environments.Selected = vm.Environments.Items[0];
        return vm;
    }

    // Waits on the calling thread, like MainViewModelTests.SendOne: the history list must be changed where it was made.
    static void Send(MainViewModel vm)
    {
        var before = vm.History.Items.Count;
        vm.Tabs.Selected.SendCommand.Execute(null);
        Assert.True(SpinWait.SpinUntil(() => vm.History.Items.Count > before, TimeSpan.FromSeconds(10)), "send did not finish");
    }

    [Fact]
    public void Editing_a_script_marks_the_tab_changed_and_the_scripts_tab_as_used()
    {
        var vm = Vm();
        var tab = vm.Tabs.Selected;
        Assert.False(vm.Editor.HasPreRequestScript);
        Assert.False(vm.Editor.HasPostResponseScript);
        Assert.False(vm.Editor.HasScripts);

        vm.Editor.PostResponseScript = "gm.test('x', function () {});";

        Assert.True(tab.IsDirty);
        Assert.False(vm.Editor.HasPreRequestScript);
        Assert.True(vm.Editor.HasPostResponseScript);
        Assert.True(vm.Editor.HasScripts);
        Assert.Equal("gm.test('x', function () {});", vm.Editor.Request.PostResponseScript);

        vm.Editor.PostResponseScript = "";

        Assert.False(vm.Editor.HasPostResponseScript);
        Assert.False(vm.Editor.HasScripts);
        Assert.Null(vm.Editor.Request.PostResponseScript);
        Assert.False(tab.IsDirty);

        vm.Editor.PreRequestScript = "console.log('pre');";
        Assert.True(vm.Editor.HasPreRequestScript);
        Assert.False(vm.Editor.HasPostResponseScript);
        Assert.True(vm.Editor.HasScripts);

        vm.Editor.PreRequestScript = "   ";
        Assert.False(vm.Editor.HasPreRequestScript);
        Assert.False(vm.Editor.HasScripts);
    }

    [Fact]
    public void Send_runs_the_scripts_stores_the_token_and_shows_tests_and_console()
    {
        var vm = Vm();
        vm.Editor.Url = "http://x.test/login";
        vm.Editor.PostResponseScript = """
            gm.environment.set('token', gm.response.json().token);
            gm.test('has a token', function () { if (!gm.response.json().token) throw new Error('no token'); });
            gm.test('is 201', function () { if (gm.response.code !== 201) throw new Error('got ' + gm.response.code); });
            console.log('token', gm.environment.get('token'));
            """;

        Send(vm);

        Assert.Equal("abc", vm.Environments.Selected!.Vars.Single(v => v.Key == "token").Value);
        Assert.Equal("Test Results (1/2)", vm.Response.TestsHeader);
        Assert.Equal("got 200", vm.Response.Tests[1].Error);
        Assert.Equal("token abc", Assert.Single(vm.Response.ConsoleLines).Text);
        Assert.Equal("Console (1)", vm.Response.ConsoleHeader);
    }

    [Fact]
    public void A_failing_pre_request_script_sends_nothing_and_says_why()
    {
        var vm = Vm();
        vm.Editor.Url = "http://x.test";
        vm.Editor.PreRequestScript = "throw new Error('no signing key');";

        Send(vm);

        Assert.Equal(0, handler.Sent);
        Assert.Contains("pre-request script failed, so the request was not sent: no signing key (line 1)", vm.Response.Status);
        Assert.Equal("The pre-request script stopped: no signing key (line 1)", vm.Response.ScriptError);
        Assert.Equal(new ConsoleLine("error", "Pre-request script: no signing key (line 1)"), Assert.Single(vm.Response.ConsoleLines));
    }

    [Fact]
    public void A_pre_request_variable_is_used_by_the_same_send()
    {
        var vm = Vm();
        vm.Editor.Url = "http://x.test/{{id}}";
        vm.Editor.PreRequestScript = "gm.collectionVariables.set('ignored', '1'); gm.globals.set('id', '42');";

        Send(vm);

        Assert.Equal("http://x.test/42", handler.LastUrl);
        Assert.Equal("http://x.test/{{id}}", vm.History.Items[0].Url);   // history keeps the request as written
        Assert.DoesNotContain(data.Globals, v => v.Key == "ignored");   // an unsaved tab has no collection: that write goes nowhere
    }

    [Fact]
    public void Setting_a_collection_variable_on_an_unsaved_tab_warns_in_console()
    {
        var vm = Vm();
        vm.Editor.Url = "http://x.test";
        vm.Editor.PreRequestScript = "gm.collectionVariables.set('c', '2');";

        Send(vm);

        Assert.Contains(vm.Response.ConsoleLines, l => l.Level == "warn" && l.Text == "gm.collectionVariables.set(\"c\") was ignored: this request is not saved in a collection.");
    }

    [Fact]
    public void Showing_another_response_clears_the_script_results()
    {
        var response = new ResponseViewModel();
        var post = new ScriptReport();
        post.Tests.Add(new("a", true, null));
        post.Console.Add(new("log", "hi"));
        response.ShowScripts(null, post);
        Assert.True(response.HasTests && response.HasConsole);

        response.Show(new ResponseResult(200, "OK", 1, 0, "", "", null));

        Assert.False(response.HasTests || response.HasConsole || response.HasScriptError);
        Assert.Equal(("Test Results", "Console"), (response.TestsHeader, response.ConsoleHeader));
    }

    [Fact]
    public void A_post_response_error_is_shown_with_the_tests_that_ran_before_it()
    {
        var response = new ResponseViewModel();
        var post = ScriptRunner.Run("gm.test('first', function () {});\n\nnope();", new("test", "r", null), new(null, new(), new()));

        response.ShowScripts(null, post);

        Assert.Equal("Test Results (1/1)", response.TestsHeader);
        Assert.Equal("The post-response script stopped: nope is not defined (line 3)", response.ScriptError);
        Assert.Equal("error", response.ConsoleLines.Last().Level);
    }

    [Fact]
    public void Each_script_offers_its_coloured_text_and_follows_edits()
    {
        var editor = new RequestEditorViewModel();
        var raised = new List<string?>();
        editor.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.Null(editor.PreRequestScriptColoured);   // nothing to colour: the box shows its own text

        editor.PreRequestScript = "var a = 1;";
        editor.PostResponseScript = "gm.test('x');";

        Assert.Equal("var a = 1;", editor.PreRequestScriptColoured!.Text);
        Assert.Equal([JsonTokenKind.Literal, JsonTokenKind.Variable, JsonTokenKind.Number], editor.PreRequestScriptColoured.Tokens.Select(t => t.Kind));
        Assert.Equal("gm.test('x');", editor.PostResponseScriptColoured!.Text);
        Assert.Contains(nameof(RequestEditorViewModel.PreRequestScriptColoured), raised);
        Assert.Contains(nameof(RequestEditorViewModel.PostResponseScriptColoured), raised);

        editor.PreRequestScript = "x + y";
        Assert.Null(editor.PreRequestScriptColoured);
    }

    [Fact]
    public void Script_completion_gets_the_names_of_each_scope()
    {
        var vm = Vm();
        vm.Environments.Selected!.Vars.Add(new Variable { Key = "token" });
        vm.Variables.Globals.Add(new Variable { Key = "apiKey" });
        vm.Variables.Globals.Add(new Variable { Key = "" });

        Assert.Equal(["token"], vm.Variables.ScriptNames("gm.environment"));
        Assert.Equal(["apiKey"], vm.Variables.ScriptNames("gm.globals"));
        Assert.Empty(vm.Variables.ScriptNames("gm.collectionVariables"));   // the selected tab is unsaved
        Assert.Equal(["token", "apiKey"], vm.Variables.ScriptNames("gm.variables"));
    }
}
