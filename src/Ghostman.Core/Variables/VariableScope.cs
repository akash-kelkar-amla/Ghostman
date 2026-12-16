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
    public static EnvironmentSet? Merge(EnvironmentSet? environment, IEnumerable<Variable>? collection, IEnumerable<Variable>? globals, IReadOnlyDictionary<string, string>? iterationData = null)
    {
        var dataVars = iterationData?.Select(kv => new Variable { Key = kv.Key, Value = kv.Value }) ?? [];
        var all = dataVars.Concat(environment?.Vars ?? []).Concat(collection ?? []).Concat(globals ?? []).ToList();
        return all.Count == 0 && environment == null ? null : new EnvironmentSet { Name = environment?.Name ?? "", Vars = new ObservableCollection<Variable>(all) };
    }

    public static bool IsKnown(EnvironmentSet? scope, string name) =>
        DynamicVariables.IsDynamic(name) || scope?.Vars.Any(v => v.Enabled && v.Key == name) == true;

    /// <summary>Enabled names, then the dynamic {{$name}}s, starting with <paramref name="prefix"/> (any case), each once, sorted.</summary>
    public static IReadOnlyList<string> Names(EnvironmentSet? scope, string prefix)
    {
        var set = new SortedSet<string>();
        if (prefix.StartsWith('$'))
            foreach (var name in DynamicVariables.Names)
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    set.Add(name);
        if (scope == null || scope.Vars.Count == 0) return set.Count == 0 ? [] : [.. set];
        var vars = scope.Vars;
        for (var i = 0; i < vars.Count; i++)
        {
            var v = vars[i];
            if (v.Enabled && !string.IsNullOrEmpty(v.Key) && v.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                set.Add(v.Key);
        }
        return set.Count == 0 ? [] : [.. set];
    }
}
