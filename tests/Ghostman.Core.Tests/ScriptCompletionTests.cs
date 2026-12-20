using Ghostman.Core.Http;
using Ghostman.Core.Scripting;

namespace Ghostman.Tests;

/// <summary>ADR 0035, point 11: what the script editors offer at the caret.</summary>
public class ScriptCompletionTests
{
    static IEnumerable<string> Names(string scope) => scope switch
    {
        "gm.environment" => ["token", "baseUrl", "tenant"],
        "gm.globals" => ["apiKey"],
        "gm.variables" => ["token", "baseUrl", "tenant", "apiKey", "token"],
        _ => [],
    };

    // The caret goes where | is.
    static ScriptCompletionResult? At(string marked, bool invoked = false) =>
        ScriptCompletion.Suggest(marked.Replace("|", ""), marked.IndexOf('|'), Names, invoked);

    static string[] Offered(string marked) => At(marked)?.Items.Select(i => i.Text).ToArray() ?? [];

    [Fact]
    public void After_gm_dot_every_gm_member_is_offered()
    {
        var result = At("gm.|");

        Assert.Equal(3, result!.Start);
        Assert.Equal(["environment", "collectionVariables", "globals", "iterationData", "execution", "variables", "request", "response", "sendRequest", "info", "test", "expect"], result.Items.Select(i => i.Text));
    }

    [Theory]
    [InlineData("gm.env|", new[] { "environment" })]
    [InlineData("gm.environment.|", new[] { "get", "set", "unset", "has" })]
    [InlineData("gm.environment.s|", new[] { "set" })]
    [InlineData("gm.response.|", new[] { "code", "status", "responseTime", "headers", "text", "json", "to" })]
    [InlineData("gm.response.headers.|", new[] { "get" })]
    [InlineData("gm.response.to.have.|", new[] { "status", "header", "jsonBody" })]
    [InlineData("gm.request.headers.u|", new[] { "upsert" })]
    [InlineData("CryptoJS.enc.|", new[] { "Hex", "Base64", "Utf8" })]
    [InlineData("gm . response . j|", new[] { "json" })]
    [InlineData("pm.response.headers.|", new[] { "get" })]   // Postman's name is an alias of gm
    [InlineData("console.|", new[] { "log", "info", "warn", "error" })]
    [InlineData("var x = 1;\n  gm.var|", new[] { "variables" })]
    [InlineData("PM.ENV|", new string[0])]   // the path itself must match: there is no PM object
    [InlineData("gm.ENV|", new[] { "environment" })]   // the prefix matches in any case
    public void Members_follow_the_path_before_the_caret(string marked, string[] expected)
    {
        Assert.Equal(expected, Offered(marked));
    }

    [Fact]
    public void The_start_is_where_the_typed_prefix_begins()
    {
        var result = At("x; gm.environment.se|");

        Assert.Equal("x; gm.environment.".Length, result!.Start);
    }

    [Theory]
    [InlineData("g|", new[] { "gm" })]
    [InlineData("co|", new[] { "console" })]
    [InlineData("Cr|", new[] { "CryptoJS" })]
    [InlineData("var x = J|", new[] { "JSON" })]
    public void Top_level_names_are_offered_once_a_letter_is_typed(string marked, string[] expected)
    {
        Assert.Equal(expected, Offered(marked));
    }

    [Theory]
    [InlineData("const token = 1;\nto|", new[] { "token" })]
    [InlineData("to|\nvar token, other;", new[] { "token" })]                       // declared further down counts too
    [InlineData("function sign(key) {}\nlet secret;\ns|", new[] { "sign", "secret" })]
    [InlineData("const { id, name: label } = x;\nl|", new[] { "label" })]
    [InlineData("var count; var console2;\nco|", new[] { "count", "console2", "console" })]   // the script's names first
    [InlineData("var j = J|", new[] { "j", "JSON" })]                               // any case, like the members
    [InlineData("// var hidden\nvar s = 'let quoted';\nh|", new string[0])]
    [InlineData("let tok|", new string[0])]                                         // the name being declared is not offered to itself
    [InlineData("var token;\nlet to|", new[] { "token" })]
    [InlineData("var JSON;\nJ|", new[] { "JSON" })]                                 // once, even when it shadows a top-level name
    [InlineData("var token;\ngm.to|", new string[0])]                               // not after a dot
    public void Names_the_script_declares_are_offered_with_the_top_level_names(string marked, string[] expected)
    {
        Assert.Equal(expected, Offered(marked));
    }

    [Fact]
    public void A_declared_name_says_where_it_comes_from_and_shows_on_ctrl_space()
    {
        var result = At("var token;\n|", invoked: true);

        Assert.Equal(new ScriptSuggestion("token", "declared in this script"), result!.Items[0]);
        Assert.Equal(8, result.Items.Count);
    }

    [Fact]
    public void Ctrl_space_offers_the_top_level_names_on_an_empty_line()
    {
        Assert.Null(At("x;\n|"));
        Assert.Equal(["gm", "console", "JSON", "CryptoJS", "btoa", "atob", "require"], At("x;\n|", invoked: true)!.Items.Select(i => i.Text));
    }

    [Theory]
    [InlineData("gm|")]                  // already typed in full
    [InlineData("gm.environment.get|")]
    [InlineData("foo.|")]                // unknown object
    [InlineData("gm.nothing.|")]
    [InlineData("gm.test.|")]            // a function, not an object
    [InlineData("12|")]
    public void Nothing_is_offered_when_nothing_fits(string marked)
    {
        Assert.Null(At(marked));
    }

    [Theory]
    [InlineData("// gm.|")]
    [InlineData("/* gm.\n env| */")]
    [InlineData("var s = 'gm.|")]
    [InlineData("var s = \"gm.|")]
    [InlineData("var s = `gm.|")]
    [InlineData("var s = 'it\\'s gm.|")]
    public void Nothing_is_offered_inside_comments_and_strings(string marked)
    {
        Assert.Null(At(marked));
    }

    [Theory]
    [InlineData("/* done */ gm.|")]
    [InlineData("// note\ngm.|")]
    [InlineData("var s = 'a'; gm.|")]
    public void Code_after_a_closed_comment_or_string_is_completed(string marked)
    {
        Assert.Contains("environment", Offered(marked));
    }

    [Theory]
    [InlineData("gm.environment.get('|", new[] { "baseUrl", "tenant", "token" })]
    [InlineData("gm.environment.set(\"t|", new[] { "tenant", "token" })]
    [InlineData("gm.environment.unset( 'to|", new[] { "token" })]
    [InlineData("gm.globals.has('|", new[] { "apiKey" })]
    [InlineData("gm.variables.get('|", new[] { "apiKey", "baseUrl", "tenant", "token" })]   // every scope, each name once
    [InlineData("gm.collectionVariables.get('|", new string[0])]
    [InlineData("gm.variables.replaceIn('|", new string[0])]
    [InlineData("console.log('|", new string[0])]
    public void Variable_names_are_offered_inside_a_get_or_set_call(string marked, string[] expected)
    {
        Assert.Equal(expected, Offered(marked));
    }

    [Fact]
    public void A_variable_name_replaces_only_what_is_inside_the_quotes()
    {
        var result = At("gm.environment.get('to|");

        Assert.Equal("gm.environment.get('".Length, result!.Start);
        Assert.Equal("gm.environment variable", Assert.Single(result.Items).Detail);
    }

    [Fact]
    public void A_caret_past_the_end_is_clamped()
    {
        Assert.NotNull(ScriptCompletion.Suggest("gm.", 99, Names));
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

    [Theory]
    [InlineData("expect(x).|", new[] { "to", "be", "have", "not", "equal" })]
    [InlineData("expect(x).t|", new[] { "to", "true", "throw", "throws" })]
    [InlineData("expect(x).to.|", new[] { "be", "have", "not", "equal", "deep" })]
    [InlineData("expect(x).to.b|", new[] { "be", "been", "below", "by" })]
    [InlineData("expect(x).to.be.|", new[] { "ok", "true", "false", "a", "an", "oneOf" })]
    [InlineData("pm.expect(x).to.deep.e|", new[] { "equal", "equals", "eq", "eql", "eqls" })]
    [InlineData("gm.expect(a.b).to.have.|", new[] { "property", "lengthOf", "members", "keys" })]
    [InlineData("expect(fn()).to.have.property('a').|", new[] { "to", "be", "have", "equal" })]
    public void Chai_words_are_offered_on_expect_chains(string marked, string[] expectedSubset)
    {
        var offered = Offered(marked);
        foreach (var expected in expectedSubset)
            Assert.Contains(expected, offered);
    }

    /// <summary>Every word in ScriptCompletion.ChaiWords actually exists on Chai's Assertion prototype (ADR 0047).</summary>
    [Fact]
    public void Every_chai_completion_word_exists_on_chai_assertion()
    {
        var chaiWords = ScriptCompletion.ChaiWords.Select(w => w.Text).Distinct().ToList();
        var wordsJson = System.Text.Json.JsonSerializer.Serialize(chaiWords);
        var script = $$"""
            var a = gm.expect(1);
            var missing = [];
            var words = {{wordsJson}};
            for (var i = 0; i < words.length; i++) {
                var w = words[i];
                if (!(w in a)) missing.push(w);
            }
            if (missing.length > 0) throw new Error('Missing from Chai: ' + missing.join(', '));
            """;

        var report = ScriptRunner.Run(script, new("test", "r", null), new(new(), new(), new()));

        Assert.Null(report.Error);
    }

    [Theory]
    [InlineData("require('|", new[] { "lodash", "moment", "crypto-js", "uuid", "cheerio" })]
    [InlineData("require(\"lo|", new[] { "lodash" })]
    [InlineData("const u = require( 'u|", new[] { "uuid" })]
    [InlineData("req|", new[] { "require" })]
    public void Require_and_module_names_are_offered(string marked, string[] expected)
    {
        Assert.Equal(expected, Offered(marked));
    }

    [Theory]
    [InlineData("const _ = require('lodash');\n_.ch|", new[] { "chunk" })]
    [InlineData("let m = require('moment');\nm.u|", new[] { "utc", "unix" })]
    [InlineData("var c = require('crypto-js');\nc.enc.B|", new[] { "Base64", "Base64url" })]
    [InlineData("const crypto = require('crypto-js');\ncrypto.lib.|", new[] { "WordArray" })]
    [InlineData("const id = require('uuid');\nid.v|", new[] { "v1", "v3", "v4", "v5", "v6", "v7", "validate", "version" })]
    [InlineData("const cheerio = require('cheerio');\ncheerio.l|", new[] { "load" })]
    public void Required_module_members_are_offered_on_assigned_variables(string marked, string[] expected)
    {
        Assert.Equal(expected, Offered(marked));
    }

    [Fact]
    public void Every_module_completion_member_exists_in_the_runner()
    {
        var lines = new List<string>();
        var idx = 0;
        foreach (var (path, items) in ScriptCompletion.ModuleMembers)
        {
            var dot = path.IndexOf('.');
            var mod = dot < 0 ? path : path[..dot];
            var rest = dot < 0 ? "" : path[dot..];
            var alias = $"m{idx++}";
            lines.Add($"var {alias} = require('{mod}');");
            foreach (var item in items)
                lines.Add($"console.log('{path}.{item.Text}', typeof {alias}{rest}.{item.Text});");
        }

        var report = ScriptRunner.Run(string.Join("\n", lines), new("test", "r", null), new(new(), new(), new()));

        Assert.Null(report.Error);
        Assert.All(report.Console, line => Assert.DoesNotContain("undefined", line.Text));
    }
}
