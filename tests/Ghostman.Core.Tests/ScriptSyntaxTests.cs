using Ghostman.Core.Http;
using Ghostman.Core.Scripting;

namespace Ghostman.Tests;

/// <summary>ADR 0035, point 11: the colours of the script editors and the names a script declares.</summary>
public class ScriptSyntaxTests
{
    static string Text(string script, JsonTokenKind kind) =>
        string.Join("|", ScriptSyntax.Tokenize(script).Where(t => t.Kind == kind).Select(t => script.Substring(t.Start, t.Length)));

    static string[] Declared(string script) => ScriptSyntax.Declared(script).Select(d => d.Name).ToArray();

    [Fact]
    public void Tokenize_colours_comments_strings_numbers_keywords_api_objects_and_declared_names()
    {
        var script = "// note\nconst token = gm.response.json().access_token; /* two\nlines */\nif (token) { pm.environment.set('token', `t ${token}`); }\nconsole.log(\"n\", 42, 1.5e3, 0xFF, true);";

        Assert.Equal("// note|/* two\nlines */", Text(script, JsonTokenKind.Punctuation));
        Assert.Equal("'token'|`t ${token}`|\"n\"", Text(script, JsonTokenKind.String));
        Assert.Equal("42|1.5e3|0xFF", Text(script, JsonTokenKind.Number));
        Assert.Equal("const|if|true", Text(script, JsonTokenKind.Literal));
        Assert.Equal("gm|pm|console", Text(script, JsonTokenKind.Key));
        Assert.Equal("token|token", Text(script, JsonTokenKind.Variable));   // the declaration and its use; not .access_token
    }

    [Theory]
    [InlineData("x.gm.return", "")]                       // member names keep the text colour, whatever they are called
    [InlineData("var s = 'it\\'s'; var n = 1;", "var|var")]   // an escaped quote does not end the string
    [InlineData("var s = 'open\nvar t = 2;", "var|var")]      // an unclosed string ends with its line
    [InlineData("/* open\nvar t = 2;", "")]                   // an unclosed block comment runs to the end
    [InlineData("a1 = b2", "")]                               // digits inside a name are not numbers
    public void Tokenize_keywords_only_where_they_are_code(string script, string keywords)
    {
        Assert.Equal(keywords, Text(script, JsonTokenKind.Literal));
    }

    // The coloured copy shows a run ending in \r and the next starting with \n as two line breaks.
    [Theory]
    [InlineData("// note\r\nvar a;")]
    [InlineData("var s = 'open\r\nvar a;")]
    [InlineData("var s = \"open\\\r\nvar a;")]
    public void Tokenize_never_splits_a_windows_line_ending(string script)
    {
        Assert.DoesNotContain(ScriptSyntax.Tokenize(script), t => script[t.Start + t.Length - 1] == '\r' || script[t.Start] == '\n');
    }

    [Fact]
    public void Tokenize_skips_an_empty_or_huge_script()
    {
        Assert.Empty(ScriptSyntax.Tokenize(""));
        Assert.Empty(ScriptSyntax.Tokenize(new string('1', ScriptSyntax.MaxLength + 1)));
    }

    [Theory]
    [InlineData("var a = 1; let b; const c = a;", new[] { "a", "b", "c" })]
    [InlineData("const { id, name: label, n = 5 } = gm.response.json();", new[] { "id", "label", "n" })]
    [InlineData("let [first, second] = list;", new[] { "first", "second" })]
    [InlineData("function sign(key, text) {}", new[] { "sign", "key", "text" })]
    [InlineData("gm.test('ok', function (done) {});", new[] { "done" })]
    [InlineData("for (const item of items) {}", new[] { "item" })]
    [InlineData("// var a\n/* let b */ var s = 'const c'; var $d_1;", new[] { "s", "$d_1" })]
    [InlineData("variable = 1; letter(); x.var", new string[0])]
    public void Declared_finds_the_names_a_script_declares(string script, string[] expected)
    {
        Assert.Equal(expected, Declared(script));
    }

    [Fact]
    public void Declared_says_where_each_name_is_written()
    {
        Assert.Equal([("b", 16)], ScriptSyntax.Declared("/* let a */ let b"));
    }

    [Fact]
    public void Declared_stays_fast_on_a_long_unfinished_pattern()
    {
        var script = "const { " + new string('a', 5000) + " " + new string('b', 5000);

        Assert.Equal(2, Declared(script).Length);
    }
}
