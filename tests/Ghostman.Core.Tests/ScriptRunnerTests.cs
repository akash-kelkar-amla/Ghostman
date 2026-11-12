using Ghostman.Core.Http;
using Ghostman.Core.Scripting;

namespace Ghostman.Tests;

/// <summary>The pm API of ADR 0035 step 1: variables, response, info, tests, console, and loud failures.</summary>
public class ScriptRunnerTests
{
    static readonly ResponseResult Ok = new(200, "OK", 42, 25, "Content-Type: application/json\nX-Trace: abc", """{"access_token":"t0k","n":[1,2]}""", null);

    static ScriptReport Run(string script, VariableSnapshot? vars = null, ResponseResult? response = null) =>
        ScriptRunner.Run(script, new(response == null ? "prerequest" : "test", "Login", response), vars ?? new(new(), new(), new()));

    static string Log(ScriptReport r) => string.Join("\n", r.Console.Select(l => l.Text));

    [Fact]
    public void A_token_from_the_response_is_written_to_the_environment()
    {
        var report = Run("pm.environment.set('token', pm.response.json().access_token);", response: Ok);

        Assert.Null(report.Error);
        Assert.Equal(new VariableWrite(ScriptScope.Environment, "token", "t0k"), Assert.Single(report.Writes));
    }

    [Fact]
    public void Each_scope_gets_its_own_writes()
    {
        var report = Run("pm.environment.set('a', 'e'); pm.collectionVariables.set('a', 'c'); pm.globals.set('a', 'g'); pm.globals.unset('b');");

        Assert.Equal(
            [new(ScriptScope.Environment, "a", "e"), new(ScriptScope.Collection, "a", "c"), new(ScriptScope.Globals, "a", "g"), new(ScriptScope.Globals, "b", null)],
            report.Writes);
    }

    [Fact]
    public void Variables_read_environment_then_collection_then_globals_and_see_earlier_writes()
    {
        var vars = new VariableSnapshot(new() { ["e"] = "env" }, new() { ["e"] = "coll", ["c"] = "coll" }, new() { ["c"] = "glob", ["g"] = "glob" });

        var report = Run("console.log(pm.variables.get('e'), pm.variables.get('c'), pm.variables.get('g'), String(pm.variables.get('none')));" +
                         "pm.globals.set('g', 'new'); console.log(pm.globals.get('g'), pm.globals.has('g'), pm.environment.has('g'));", vars);

        Assert.Equal("env coll glob undefined\nnew true false", Log(report));
    }

    [Fact]
    public void The_snapshot_given_to_the_script_is_not_changed()
    {
        var vars = new VariableSnapshot(new() { ["a"] = "1" }, new(), new());

        Run("pm.environment.set('a', '2'); pm.environment.unset('a');", vars);

        Assert.Equal("1", vars.Environment!["a"]);
    }

    [Theory]
    [InlineData("42", "42")]
    [InlineData("true", "true")]
    [InlineData("{ a: 1 }", "{\"a\":1}")]
    [InlineData("undefined", "")]
    public void Values_that_are_not_strings_are_stored_as_text(string js, string stored)
    {
        var report = Run($"pm.globals.set('v', {js});");

        Assert.Equal(stored, Assert.Single(report.Writes).Value);
    }

    [Fact]
    public void Setting_an_environment_variable_with_no_environment_is_dropped_with_a_warning()
    {
        var report = Run("pm.environment.set('token', 'x');", new(null, new(), new()));

        Assert.Empty(report.Writes);
        Assert.Equal(new ConsoleLine("warn", "pm.environment.set(\"token\") was ignored: no environment is selected."), Assert.Single(report.Console));
    }

    [Fact]
    public void ReplaceIn_resolves_variables_in_lookup_order()
    {
        var report = Run("console.log(pm.variables.replaceIn('{{host}}/{{v}}'));", new(new() { ["host"] = "h" }, new() { ["v"] = "1" }, new() { ["v"] = "2" }));

        Assert.Equal("h/1", Log(report));
    }

    [Fact]
    public void The_response_is_readable_in_a_post_response_script()
    {
        var report = Run("console.log(pm.response.code, pm.response.status, pm.response.responseTime, pm.response.headers.get('x-trace'), String(pm.response.headers.get('nope')), pm.response.text().length);", response: Ok);

        Assert.Equal($"200 OK 42 abc undefined {Ok.Body.Length}", Log(report));
    }

    [Fact]
    public void A_pre_request_script_has_no_response_and_knows_its_event()
    {
        var report = Run("console.log(String(pm.response), pm.info.eventName, pm.info.requestName);");

        Assert.Equal("undefined prerequest Login", Log(report));
    }

    [Fact]
    public void Tests_record_pass_and_fail_and_the_script_goes_on()
    {
        var report = Run("pm.test('ok', function () {}); pm.test('bad', function () { throw new Error('expected 1 to equal 2'); });" +
                         "pm.test('thrown text', function () { throw 'nope'; }); console.log('after');", response: Ok);

        Assert.Null(report.Error);
        Assert.Equal([new("ok", true, null), new("bad", false, "expected 1 to equal 2"), new("thrown text", false, "nope")], report.Tests);
        Assert.Equal("after", Log(report));
    }

    [Fact]
    public void Console_levels_and_values_are_kept()
    {
        var report = Run("console.log('a', 1, { b: [2] }, null, undefined); console.warn('w'); console.error('e'); console.info('i');");

        Assert.Equal([new("log", "a 1 {\"b\":[2]} null undefined"), new("warn", "w"), new("error", "e"), new("info", "i")], report.Console);
    }

    [Fact]
    public void Console_output_is_capped()
    {
        var report = Run("for (var i = 0; i < 5000; i++) console.log(i);");

        Assert.Equal(ScriptRunner.ConsoleLimit + 1, report.Console.Count);
        Assert.Equal("Console output stopped after 1,000 lines.", report.Console[^1].Text);
    }

    // No line: Jint keeps a stack frame for function calls only, and these fail on the property read.
    [Theory]
    [InlineData("pm.sendRequest('http://x.test', function () {});", "pm.sendRequest is not supported by Ghostman yet.")]
    [InlineData("pm.cookies.get('a');", "pm.cookies is not supported by Ghostman yet.")]
    [InlineData("postman.setNextRequest('next');", "postman.setNextRequest is not supported by Ghostman yet.")]
    public void Unsupported_members_fail_loudly(string script, string expected)
    {
        Assert.Equal(expected, Run(script).Error);
    }

    [Fact]
    public void An_error_reports_its_line_and_keeps_the_writes_made_before_it()
    {
        var report = Run("pm.globals.set('first', '1');\nundefinedFunction();\npm.globals.set('second', '2');");

        Assert.Equal("undefinedFunction is not defined (line 2)", report.Error);
        Assert.Equal("first", Assert.Single(report.Writes).Key);
    }

    [Fact]
    public void A_syntax_error_is_reported_with_its_line()
    {
        var report = Run("var ok = 1;\nvar = ;");

        Assert.StartsWith("Unexpected token", report.Error);
        Assert.EndsWith("(line 2)", report.Error);
    }

    [Fact]
    public void Invalid_json_in_the_response_is_a_script_error()
    {
        var report = Run("pm.response.json();", response: Ok with { Body = "<html>" });

        Assert.NotNull(report.Error);
    }
}
