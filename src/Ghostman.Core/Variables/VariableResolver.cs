using System.Text.RegularExpressions;
using Ghostman.Core.Models;

namespace Ghostman.Core.Variables;

public static partial class VariableResolver
{
    /// <summary>
    /// Replaces {{name}} from the environment, then {{$name}} from <see cref="DynamicVariables"/>.
    /// Unknown variables are left as-is so the mistake is visible.
    /// </summary>
    public static string Resolve(string text, EnvironmentSet? env)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{"))
            return text;

        var hasVars = env != null && env.Vars.Count > 0;
        if (!hasVars && !text.Contains('$'))
            return text;

        var lookup = new Dictionary<string, string>(env?.Vars.Count ?? 0);
        if (hasVars)
        {
            foreach (var v in env!.Vars)
            {
                if (v.Enabled)
                    lookup.TryAdd(v.Key, v.Value);
            }
        }

        return VariableRegex().Replace(text, m =>
            lookup.TryGetValue(m.Groups[1].Value, out var val) ? val
            : DynamicVariables.TryGenerate(m.Groups[1].Value, out var generated) ? generated
            : m.Value);
    }

    [GeneratedRegex(@"\{\{\s*([^}\s]+)\s*\}\}")]
    private static partial Regex VariableRegex();
}
