using System.Net;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;

namespace Ghostman.Tests;

public class CollectionRunnerTests
{
    sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri?.ToString() ?? "");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true}"""),
            });
        }
    }

    static ScriptScopes EmptyScopes(Dictionary<string, string>? data = null) =>
        new(new EnvironmentSet(), new List<Variable>(), new List<Variable>(), data);

    [Fact]
    public void IterationDataParser_ParsesCsvWithQuotesAndEscapes()
    {
        var csv = "name,note,count\r\n\"Alice, A.\",\"He said \"\"hi\"\"\",1\nBob,plain,2\n";
        var result = IterationDataParser.Parse(csv, "csv");

        Assert.Null(result.Error);
        Assert.Equal("CSV", result.Format);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal("Alice, A.", result.Rows[0]["name"]);
        Assert.Equal("He said \"hi\"", result.Rows[0]["note"]);
        Assert.Equal("1", result.Rows[0]["count"]);
        Assert.Equal("Bob", result.Rows[1]["name"]);
        Assert.Equal("2", result.Rows[1]["count"]);
    }

    [Fact]
    public void IterationDataParser_ParsesJsonArray()
    {
        var json = """[{"user":"alice","id":42,"active":true,"note":null},{"user":"bob","id":7,"active":false}]""";
        var result = IterationDataParser.Parse(json, "json");

        Assert.Null(result.Error);
        Assert.Equal("JSON", result.Format);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal("alice", result.Rows[0]["user"]);
        Assert.Equal("42", result.Rows[0]["id"]);
        Assert.Equal("true", result.Rows[0]["active"]);
        Assert.Equal("", result.Rows[0]["note"]);
        Assert.Equal("bob", result.Rows[1]["user"]);
    }

    [Theory]
    [InlineData("{}", "json")]
    [InlineData("[]", "json")]
    [InlineData("[1, 2]", "json")]
    [InlineData("not json", "json")]
    [InlineData("col1,col2\n", "csv")]
    [InlineData("", "csv")]
    public void IterationDataParser_InvalidInput_ReturnsError(string content, string format)
    {
        var result = IterationDataParser.Parse(content, format);

        Assert.NotNull(result.Error);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public void ScriptRunner_SupportsIterationDataAndSetNextRequest()
    {
        var vars = new VariableSnapshot(
            new Dictionary<string, string> { ["user"] = "envUser" },
            null,
            new Dictionary<string, string> { ["g"] = "globalVal" },
            new Dictionary<string, string> { ["user"] = "csvUser", ["role"] = "admin" });

        var report = ScriptRunner.Run(
            """
            gm.test('data wins over env', function () {
              gm.expect(gm.iterationData.get('user')).to.equal('csvUser');
              gm.expect(gm.variables.get('user')).to.equal('csvUser');
              gm.expect(gm.variables.replaceIn('{{user}}-{{g}}')).to.equal('csvUser-globalVal');
              gm.expect(gm.iterationData.has('role')).to.equal(true);
              gm.expect(gm.iterationData.toObject().role).to.equal('admin');
              gm.expect(gm.info.iteration).to.equal(1);
              gm.expect(gm.info.iterationCount).to.equal(3);
            });
            gm.execution.setNextRequest('Step 3');
            """,
            new ScriptInput("test", "Step 1", new ResponseResult(200, "OK", 10, 2, "", "{}", null), Iteration: 1, IterationCount: 3),
            vars);

        Assert.Null(report.Error);
        Assert.Single(report.Tests);
        Assert.True(report.Tests[0].Passed, report.Tests[0].Error);
        Assert.True(report.HasNextRequest);
        Assert.Equal("Step 3", report.NextRequest);
    }

    [Fact]
    public void CollectRequests_ReturnsTreeOrderForCollectionAndFolder()
    {
        var col = new Collection { Name = "API" };
        var f1 = col.AddFolder("Auth");
        var f1Sub = col.AddFolder("OAuth", f1);
        var rRoot = new RequestDef { Name = "RootReq", Url = "http://x.test/root" };
        var rF1 = new RequestDef { Name = "Login", Url = "http://x.test/login", FolderId = f1.Id };
        var rSub = new RequestDef { Name = "Token", Url = "http://x.test/token", FolderId = f1Sub.Id };
        col.Requests.Add(rRoot);
        col.Requests.Add(rF1);
        col.Requests.Add(rSub);

        var all = CollectionRunner.CollectRequests(col);
        Assert.Equal(["Token", "Login", "RootReq"], all.Select(r => r.Name));

        var authOnly = CollectionRunner.CollectRequests(col, f1);
        Assert.Equal(["Token", "Login"], authOnly.Select(r => r.Name));
    }

    [Fact]
    public async Task RunAsync_RunsSequentiallyAcrossIterationsWithData()
    {
        var handler = new StubHandler();
        var executor = new RequestExecutor(new HttpClient(handler));
        var col = new Collection { Name = "Suite" };
        var r1 = new RequestDef
        {
            Name = "Create",
            Url = "http://example.test/users/{{username}}",
            PostResponseScript = "gm.test('has user', () => gm.expect(gm.iterationData.get('username')).to.be.a('string'));",
        };
        var r2 = new RequestDef { Name = "Check", Url = "http://example.test/check/{{id}}" };
        col.Requests.Add(r1);
        col.Requests.Add(r2);

        var rows = new List<IReadOnlyDictionary<string, string>>
        {
            new Dictionary<string, string> { ["username"] = "alice", ["id"] = "1" },
            new Dictionary<string, string> { ["username"] = "bob", ["id"] = "2" },
        };

        var progressCount = 0;
        var summary = await CollectionRunner.RunAsync(
            executor,
            col,
            [r1, r2],
            EmptyScopes(),
            new CollectionRunOptions(Iterations: 2, DelayMs: 0, DataRows: rows),
            progress: new Progress<RunStepResult>(_ => progressCount++));

        Assert.False(summary.Cancelled);
        Assert.Equal(4, summary.TotalRequests);
        Assert.Equal(2, summary.PassedTests);
        Assert.Equal(0, summary.FailedTests);
        Assert.Equal(
            ["http://example.test/users/alice", "http://example.test/check/1", "http://example.test/users/bob", "http://example.test/check/2"],
            handler.Urls);
    }

    [Fact]
    public async Task RunAsync_SetNextRequest_JumpsAndStops()
    {
        var handler = new StubHandler();
        var executor = new RequestExecutor(new HttpClient(handler));
        var col = new Collection { Name = "Flow" };
        var rA = new RequestDef { Name = "A", Url = "http://example.test/a", PostResponseScript = "gm.execution.setNextRequest('C');" };
        var rB = new RequestDef { Name = "B", Url = "http://example.test/b" };
        var rC = new RequestDef { Name = "C", Url = "http://example.test/c", PostResponseScript = "pm.execution.setNextRequest(null);" };
        var rD = new RequestDef { Name = "D", Url = "http://example.test/d" };
        col.Requests.Add(rA);
        col.Requests.Add(rB);
        col.Requests.Add(rC);
        col.Requests.Add(rD);

        var summary = await CollectionRunner.RunAsync(executor, col, [rA, rB, rC, rD], EmptyScopes());

        Assert.Equal(["http://example.test/a", "http://example.test/c"], handler.Urls);
        Assert.Equal(2, summary.TotalRequests);
        Assert.Equal("C", summary.Steps[0].NextRequestRequested);
        Assert.Equal("(stop)", summary.Steps[1].NextRequestRequested);
    }

    // #218: the legacy postman.setNextRequest of imported Postman collections jumps like pm.execution.setNextRequest.
    [Fact]
    public async Task RunAsync_LegacyPostmanSetNextRequest_Jumps()
    {
        var handler = new StubHandler();
        var executor = new RequestExecutor(new HttpClient(handler));
        var col = new Collection { Name = "Flow" };
        var r1 = new RequestDef { Name = "L1", Url = "http://example.test/1", PostResponseScript = "postman.setNextRequest('L3');" };
        var r2 = new RequestDef { Name = "L2", Url = "http://example.test/2" };
        var r3 = new RequestDef { Name = "L3", Url = "http://example.test/3", PostResponseScript = "postman.setNextRequest(null);" };
        col.Requests.Add(r1);
        col.Requests.Add(r2);
        col.Requests.Add(r3);

        var summary = await CollectionRunner.RunAsync(executor, col, [r1, r2, r3], EmptyScopes());

        Assert.Equal(["http://example.test/1", "http://example.test/3"], handler.Urls);
        Assert.All(summary.Steps, s => Assert.Null(s.Error));
    }

    [Fact]
    public async Task RunAsync_SetNextRequest_UnknownTargetRecordsErrorAndStops()
    {
        var handler = new StubHandler();
        var executor = new RequestExecutor(new HttpClient(handler));
        var col = new Collection { Name = "Flow" };
        var rA = new RequestDef { Name = "A", Url = "http://example.test/a", PostResponseScript = "gm.execution.setNextRequest('DoesNotExist');" };
        var rB = new RequestDef { Name = "B", Url = "http://example.test/b" };

        var summary = await CollectionRunner.RunAsync(executor, col, [rA, rB], EmptyScopes());

        Assert.Single(summary.Steps);
        Assert.Contains("DoesNotExist", summary.Steps[0].Error);
    }

    [Fact]
    public async Task RunAsync_HonorsDelayAndLoopLimit()
    {
        var handler = new StubHandler();
        var executor = new RequestExecutor(new HttpClient(handler));
        var col = new Collection { Name = "Loop" };
        var rA = new RequestDef { Name = "A", Url = "http://example.test/a", PostResponseScript = "gm.execution.setNextRequest('A');" };

        var summary = await CollectionRunner.RunAsync(
            executor,
            col,
            [rA],
            EmptyScopes(),
            new CollectionRunOptions(Iterations: 1, DelayMs: 10, MaxStepsPerIteration: 3));

        Assert.Equal(3, summary.TotalRequests);
    }
}
