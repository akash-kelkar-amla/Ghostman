using System.Text.RegularExpressions;
using Ghostman.Core.Models;

namespace Ghostman.Core.Variables;

public static class VariableResolver
{
    /// <summary>Replaces {{name}} from the environment. Unknown variables are left as-is so the mistake is visible.</summary>
    public static string Resolve(string text, EnvironmentSet? env) =>
        env == null ? text : Regex.Replace(text, @"\{\{\s*([^}\s]+)\s*\}\}", m =>
            env.Vars.FirstOrDefault(v => v.Enabled && v.Key == m.Groups[1].Value)?.Value ?? m.Value);
}
