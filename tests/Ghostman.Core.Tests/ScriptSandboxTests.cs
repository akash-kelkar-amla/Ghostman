using Ghostman.Core.Scripting;

namespace Ghostman.Tests;

/// <summary>
/// ADR 0035, point 2: a script cannot reach .NET, files, the network or timers, and a runaway one is stopped and
/// reported, never hanging or throwing out of <see cref="ScriptRunner"/>. A Jint upgrade must keep these green.
/// </summary>
public class ScriptSandboxTests
{
    static readonly VariableSnapshot NoVariables = new(null, new(), new());

    static ScriptReport Run(string script, CancellationToken ct = default) =>
        ScriptRunner.Run(script, new("test", "r", null), NoVariables, ct);

    [Theory]
    [InlineData("while (true) {}", "longer than 5 s")]
    [InlineData("var a = []; var chunk = new Array(10000000).join('x'); while (true) a.push(chunk + a.length);", "more than 64 MB")]
    [InlineData("function f() { return f(); } f();", "deeper than 64")]
    public void A_runaway_script_is_stopped_and_reported(string script, string expected)
    {
        var report = Run(script);

        Assert.Contains(expected, report.Error);
    }

    [Fact]
    public void Catastrophic_regex_backtracking_is_stopped_and_reported()
    {
        Run("1;");   // engine and Chai set up once, so only the regex is timed
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var report = Run("/(a+)+$/.test('a'.repeat(40) + 'b');");

        Assert.Contains("regular expression", report.Error, StringComparison.OrdinalIgnoreCase);
        Assert.True(sw.Elapsed < ScriptRunner.TimeLimit, $"took {sw.Elapsed}");   // stopped by the regex limit, not the 5 s one
    }

    [Fact]
    public void A_limit_hit_inside_gm_test_is_not_swallowed_as_a_failed_test()
    {
        var report = Run("gm.test('spin', function () { while (true) {} });");

        Assert.Contains("longer than 5 s", report.Error);
        Assert.Empty(report.Tests);
    }

    [Fact]
    public void Cancelling_stops_a_running_script()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var report = Run("while (true) {}", cts.Token);

        Assert.Equal("Script cancelled.", report.Error);
    }

    [Fact]
    public void Nothing_outside_the_sandbox_is_defined()
    {
        var report = Run("console.log(typeof System, typeof importNamespace, typeof fetch, typeof XMLHttpRequest, typeof process, typeof Function('return this')().System);");

        Assert.Null(report.Error);
        Assert.Equal("undefined undefined undefined undefined undefined undefined", Assert.Single(report.Console).Text);
    }

    [Fact]
    public void Host_functions_do_not_expose_dotnet_members()
    {
        var report = Run("console.log(typeof gm.environment.get.GetType, typeof gm.environment.get.Method, typeof gm.test.Target);");

        Assert.Equal("undefined undefined undefined", Assert.Single(report.Console).Text);
    }

    [Theory]
    [InlineData("require('fs');", "Module 'fs' is not supported by Ghostman yet. Supported modules: lodash, moment, crypto-js, uuid, cheerio.")]
    [InlineData("setTimeout(function () {}, 10);", "setTimeout is not supported by Ghostman yet.")]
    public void Node_and_timer_functions_fail_loudly(string script, string expected)
    {
        var report = Run(script);

        Assert.Equal($"{expected} (line 1)", report.Error);
    }

    [Fact]
    public void A_new_engine_per_run_leaks_nothing_between_runs()
    {
        Run("globalThis.leak = 1; gm.info.extra = 2;");

        var report = Run("console.log(typeof leak);");

        Assert.Equal("undefined", Assert.Single(report.Console).Text);
    }

    [Fact]
    public void Chai_module_defines_no_host_or_node_globals()
    {
        var engine = new Jint.Engine();
        using var stream = typeof(ScriptRunner).Assembly.GetManifestResourceStream("Ghostman.Core.Scripting.Vendor.chai.js")!;
        using var reader = new System.IO.StreamReader(stream, System.Text.Encoding.UTF8);
        var prepared = Jint.Engine.PrepareModule(reader.ReadToEnd(), "chai.js");
        engine.Modules.Add("chai", b => b.AddModule(prepared));
        engine.Modules.Import("chai");

        var result = engine.Evaluate("'' + typeof require + ' ' + typeof process + ' ' + typeof globalThis.fetch + ' ' + typeof setTimeout").ToString();
        Assert.Equal("undefined undefined undefined undefined", result);
    }
}
