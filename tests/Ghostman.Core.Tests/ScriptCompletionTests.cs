using Ghostman.Core.Http;
using Ghostman.Core.Scripting;

namespace Ghostman.Tests;

/// <summary>ADR 0035, point 11: what the script editors offer at the caret.</summary>
public class ScriptCompletionTests
{
    static IEnumerable<string> Names(string scope) => scope switch
    {
        "pm.environment" => ["token", "baseUrl", "tenant"],
        "pm.globals" => ["apiKey"],
        "pm.variables" => ["token", "baseUrl", "tenant", "apiKey", "token"],
        _ => [],
    };

    // The caret goes where | is.
    static ScriptCompletionResult? At(string marked, bool invoked = false) =>
        ScriptCompletion.Suggest(marked.Replace("|", ""), marked.IndexOf('|'), Names, invoked);

    static string[] Offered(string marked) => At(marked)?.Items.Select(i => i.Text).ToArray() ?? [];

    [Fact]
    public void After_pm_dot_every_pm_member_is_offered()
    {
        var result = At("pm.|");

        Assert.Equal(3, result!.Start);
        Assert.Equal(["environment", "collectionVariables", "globals", "variables", "request", "response", "info", "test", "expect"], result.Items.Select(i => i.Text));
    }

    [Theory]
    [InlineData("pm.env|", new[] { "environment" })]
    [InlineData("pm.environment.|", new[] { "get", "set", "unset", "has" })]
    [InlineData("pm.environment.s|", new[] { "set" })]
    [InlineData("pm.response.|", new[] { "code", "status", "responseTime", "headers", "text", "json", "to" })]
    [InlineData("pm.response.headers.|", new[] { "get" })]
    [InlineData("pm.response.to.have.|", new[] { "status", "header", "jsonBody" })]
    [InlineData("pm.request.headers.u|", new[] { "upsert" })]
    [InlineData("CryptoJS.enc.|", new[] { "Hex", "Base64", "Utf8" })]
    [InlineData("pm . response . j|", new[] { "json" })]
    [InlineData("console.|", new[] { "log", "info", "warn", "error" })]
    [InlineData("var x = 1;\n  pm.var|", new[] { "variables" })]
    [InlineData("PM.ENV|", new string[0])]   // the path itself must match: there is no PM object
    [InlineData("pm.ENV|", new[] { "environment" })]   // the prefix matches in any case
    public void Members_follow_the_path_before_the_caret(string marked, string[] expected)
    {
        Assert.Equal(expected, Offered(marked));
    }

    [Fact]
    public void The_start_is_where_the_typed_prefix_begins()
    {
        var result = At("x; pm.environment.se|");

        Assert.Equal("x; pm.environment.".Length, result!.Start);
    }

    [Theory]
    [InlineData("p|", new[] { "pm" })]
    [InlineData("co|", new[] { "console" })]
    [InlineData("Cr|", new[] { "CryptoJS" })]
    [InlineData("var j = J|", new[] { "JSON" })]
    public void Top_level_names_are_offered_once_a_letter_is_typed(string marked, string[] expected)
    {
        Assert.Equal(expected, Offered(marked));
    }

    [Fact]
    public void Ctrl_space_offers_the_top_level_names_on_an_empty_line()
    {
        Assert.Null(At("x;\n|"));
        Assert.Equal(["pm", "console", "JSON", "CryptoJS", "btoa", "atob"], At("x;\n|", invoked: true)!.Items.Select(i => i.Text));
    }

    [Theory]
    [InlineData("pm|")]                  // already typed in full
    [InlineData("pm.environment.get|")]
    [InlineData("foo.|")]                // unknown object
    [InlineData("pm.nothing.|")]
    [InlineData("pm.test.|")]            // a function, not an object
    [InlineData("12|")]
    public void Nothing_is_offered_when_nothing_fits(string marked)
    {
        Assert.Null(At(marked));
    }

    [Theory]
    [InlineData("// pm.|")]
    [InlineData("/* pm.\n env| */")]
    [InlineData("var s = 'pm.|")]
    [InlineData("var s = \"pm.|")]
    [InlineData("var s = `pm.|")]
    [InlineData("var s = 'it\\'s pm.|")]
    public void Nothing_is_offered_inside_comments_and_strings(string marked)
    {
        Assert.Null(At(marked));
    }

    [Theory]
    [InlineData("/* done */ pm.|")]
    [InlineData("// note\npm.|")]
    [InlineData("var s = 'a'; pm.|")]
    public void Code_after_a_closed_comment_or_string_is_completed(string marked)
    {
        Assert.Contains("environment", Offered(marked));
    }

    [Theory]
    [InlineData("pm.environment.get('|", new[] { "baseUrl", "tenant", "token" })]
    [InlineData("pm.environment.set(\"t|", new[] { "tenant", "token" })]
    [InlineData("pm.environment.unset( 'to|", new[] { "token" })]
    [InlineData("pm.globals.has('|", new[] { "apiKey" })]
    [InlineData("pm.variables.get('|", new[] { "apiKey", "baseUrl", "tenant", "token" })]   // every scope, each name once
    [InlineData("pm.collectionVariables.get('|", new string[0])]
    [InlineData("pm.variables.replaceIn('|", new string[0])]
    [InlineData("console.log('|", new string[0])]
    public void Variable_names_are_offered_inside_a_get_or_set_call(string marked, string[] expected)
    {
        Assert.Equal(expected, Offered(marked));
    }

    [Fact]
    public void A_variable_name_replaces_only_what_is_inside_the_quotes()
    {
        var result = At("pm.environment.get('to|");

        Assert.Equal("pm.environment.get('".Length, result!.Start);
        Assert.Equal("pm.environment variable", Assert.Single(result.Items).Detail);
    }

    [Fact]
    public void A_caret_past_the_end_is_clamped()
    {
        Assert.NotNull(ScriptCompletion.Suggest("pm.", 99, Names));
    }

    /// <summary>Completion never offers something the runner would reject as "not supported" or leave undefined.</summary>
    [Fact]
    public void Every_offered_member_exists_in_the_runner()
    {
        var paths = ScriptCompletion.Members.SelectMany(kv => kv.Value.Select(i => kv.Key == "" ? i.Text : $"{kv.Key}.{i.Text}")).ToList();
        var script = string.Join("\n", paths.Select(p => $"console.log('{p}', typeof {p});"));
        var response = new ResponseResult(200, "OK", 1, 2, "A: b", "{}", null);

        var report = ScriptRunner.Run(script, new("test", "r", response, new Ghostman.Core.Models.RequestDef()), new(new(), new(), new()));

        Assert.Null(report.Error);
        Assert.Equal(paths.Count, report.Console.Count);
        Assert.All(report.Console, line => Assert.DoesNotContain("undefined", line.Text));
    }
}
