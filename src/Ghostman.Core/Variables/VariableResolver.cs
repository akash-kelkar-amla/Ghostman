using System.Text.RegularExpressions;
using Ghostman.Core.Models;

namespace Ghostman.Core.Variables;

public static partial class VariableResolver
{
    /// <summary>Replaces {{name}} from the environment. Unknown variables are left as-is so the mistake is visible.</summary>
    public static string Resolve(string text, EnvironmentSet? env)
    {
        if (env == null || string.IsNullOrEmpty(text) || !text.Contains("{{"))
            return text;

        if (env.Vars.Count == 0)
            return text;

        var lookup = new Dictionary<string, string>(env.Vars.Count);
        foreach (var v in env.Vars)
        {
            if (v.Enabled)
                lookup.TryAdd(v.Key, v.Value);
        }

        return VariableRegex().Replace(text, m =>
            lookup.TryGetValue(m.Groups[1].Value, out var val) ? val : m.Value);
    }

    [GeneratedRegex(@"\{\{\s*([^}\s]+)\s*\}\}")]
    private static partial Regex VariableRegex();
}
