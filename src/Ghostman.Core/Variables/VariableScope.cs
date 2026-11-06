using System.Collections.ObjectModel;
using Ghostman.Core.Models;

namespace Ghostman.Core.Variables;

/// <summary>Postman's lookup order for {{variables}} (ADR 0024): environment, then collection, then globals.</summary>
public static class VariableScope
{
    /// <summary>
    /// One set holding every list in precedence order, for <see cref="VariableResolver"/>, which takes the first enabled match.
    /// Null when there are no variables at all, so text is left as typed.
    /// </summary>
    public static EnvironmentSet? Merge(EnvironmentSet? environment, IEnumerable<Variable>? collection, IEnumerable<Variable>? globals)
    {
        var all = (environment?.Vars ?? []).Concat(collection ?? []).Concat(globals ?? []).ToList();
        return all.Count == 0 && environment == null ? null : new EnvironmentSet { Name = environment?.Name ?? "", Vars = new ObservableCollection<Variable>(all) };
    }

    public static bool IsKnown(EnvironmentSet? scope, string name) => scope?.Vars.Any(v => v.Enabled && v.Key == name) == true;

    /// <summary>Enabled names starting with <paramref name="prefix"/> (any case), each once, sorted.</summary>
    public static IReadOnlyList<string> Names(EnvironmentSet? scope, string prefix) =>
        [.. (scope?.Vars ?? []).Where(v => v.Enabled && v.Key != "" && v.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(v => v.Key).Distinct().Order()];
}
