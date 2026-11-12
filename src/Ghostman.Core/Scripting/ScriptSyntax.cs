using System.Text.RegularExpressions;
using Ghostman.Core.Http;

namespace Ghostman.Core.Scripting;

/// <summary>
/// Reads a script just far enough for the editor (ADR 0035, point 11): colour tokens, and the names the script
/// declares, which <see cref="ScriptCompletion"/> offers. It is a scanner, not a parser.
/// </summary>
public static partial class ScriptSyntax
{
    // Above this the editor skips colouring, like a raw body: the coloured copy is rebuilt on every keystroke.
    public const int MaxLength = BodyHighlighter.MaxLength;

    static readonly HashSet<string> Keywords =
    [
        "var", "let", "const", "function", "return", "if", "else", "for", "while", "do", "break", "continue", "switch", "case",
        "default", "new", "typeof", "instanceof", "in", "of", "throw", "try", "catch", "finally", "delete", "void", "this",
        "class", "extends", "async", "await", "yield", "true", "false", "null", "undefined",
    ];

    // What the runner provides at the top level (gm, console, ...), and pm, its alias of gm.
    static readonly HashSet<string> Api = [.. ScriptCompletion.Members[""].Select(m => m.Text), "pm"];

    /// <summary>
    /// Comments (Punctuation), strings, numbers, keywords (Literal), the API objects (Key) and the names the script
    /// declares (Variable). Everything else, member names included, stays in the text colour.
    /// </summary>
    public static IReadOnlyList<JsonToken> Tokenize(string script)
    {
        if (script.Length is 0 or > MaxLength) return [];
        var declared = Declared(script).Select(d => d.Name).ToHashSet();
        var tokens = new List<JsonToken>();
        foreach (Match m in Part().Matches(script))
        {
            JsonTokenKind? kind =
                m.Groups["comment"].Success ? JsonTokenKind.Punctuation
                : m.Groups["string"].Success ? JsonTokenKind.String
                : m.Groups["number"].Success ? JsonTokenKind.Number
                : !m.Groups["word"].Success ? null
                : Keywords.Contains(m.Value) ? JsonTokenKind.Literal
                : declared.Contains(m.Value) ? JsonTokenKind.Variable
                : Api.Contains(m.Value) ? JsonTokenKind.Key
                : null;
            if (kind is { } k) tokens.Add(new(m.Index, m.Length, k));
        }
        return tokens;
    }

    /// <summary>
    /// The names the script declares and where each is written: <c>var</c>/<c>let</c>/<c>const</c> (a destructuring
    /// pattern too), function names and <c>function (...)</c> parameters. Comments and strings are not read.
    /// </summary>
    // ponytail: no scopes, and no arrow or catch parameters or second declarators (let a, b); a parser when scripts outgrow this.
    public static IReadOnlyList<(string Name, int Index)> Declared(string script)
    {
        if (script.Length is 0 or > MaxLength) return [];
        var code = Part().Replace(script, m => m.Groups["comment"].Success || m.Groups["string"].Success ? new string(' ', m.Length) : m.Value);
        return [.. Declaration().Matches(code).SelectMany(m => m.Groups["name"].Captures).Select(c => (c.Value, c.Index))];
    }

    // A one-line token ends before the line's \r as well as its \n: the coloured copy shows a run ending in \r and
    // the next one starting with \n as two line breaks.
    // ponytail: a regex literal is not recognised, so a quote inside one colours the rest of its line as a string.
    [GeneratedRegex("""
        (?<comment>//[^\r\n]*|/\*.*?(?:\*/|\z))
        |(?<string>'(?:\\[^\r\n]|[^'\\\r\n])*'?|"(?:\\[^\r\n]|[^"\\\r\n])*"?|`(?:\\.|[^`\\])*`?)
        |(?<member>\.\s*[A-Za-z_$][\w$]*)
        |(?<word>[A-Za-z_$][\w$]*)
        |(?<number>\d[\w.]*)
        """, RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Part();

    // The names are atomic groups, so a long name is never retried as several short ones.
    [GeneratedRegex("""
        \b(?:var|let|const)\s+
            (?:(?<name>(?>[A-Za-z_$][\w$]*))
              |[{\[](?:\s*(?:(?>[A-Za-z_$][\w$]*)\s*:\s*)?(?<name>(?>[A-Za-z_$][\w$]*))\s*(?:=[^,}\]]*)?,?)*)
        |\bfunction\b\s*(?<name>(?>[A-Za-z_$][\w$]*))?\s*\((?:\s*(?<name>(?>[A-Za-z_$][\w$]*))\s*,?)*
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Declaration();
}
