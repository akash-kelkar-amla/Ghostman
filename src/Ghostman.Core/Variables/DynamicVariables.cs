using System.Globalization;

namespace Ghostman.Core.Variables;

/// <summary>
/// Postman's built-in {{$name}} generators (issue #242). Each occurrence gets a fresh value at send time; a stored
/// variable with the same name wins (<see cref="VariableResolver"/>), and an unknown $name is left as typed.
/// </summary>
public static class DynamicVariables
{
    const string AlphaNumeric = "abcdefghijklmnopqrstuvwxyz0123456789";

    static readonly Dictionary<string, Func<string>> Generators = new(StringComparer.Ordinal)
    {
        ["$guid"] = () => Guid.NewGuid().ToString(),
        ["$randomUUID"] = () => Guid.NewGuid().ToString(),
        ["$timestamp"] = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
        ["$isoTimestamp"] = () => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        ["$randomInt"] = () => Random.Shared.Next(0, 1001).ToString(CultureInfo.InvariantCulture),
        ["$randomBoolean"] = () => Random.Shared.Next(2) == 0 ? "false" : "true",
        ["$randomAlphaNumeric"] = () => AlphaNumeric[Random.Shared.Next(AlphaNumeric.Length)].ToString(),
    };

    /// <summary>Every supported name, sorted, for completion.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Generators.Keys.Order(StringComparer.Ordinal)];

    public static bool IsDynamic(string name) => Generators.ContainsKey(name);

    public static bool TryGenerate(string name, out string value)
    {
        if (Generators.TryGetValue(name, out var generate))
        {
            value = generate();
            return true;
        }
        value = "";
        return false;
    }
}
