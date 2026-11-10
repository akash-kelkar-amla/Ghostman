using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ghostman.Core.Storage;

/// <summary>
/// Brings an older data.json up to today's shape (ADR 0028). Steps work on the JSON, not on the model, so they keep
/// working after the model moves on. <c>Steps[n]</c> turns version n into n + 1. A released step is never edited: a
/// mistake is fixed by a new step. Any change to what is saved adds a step here (often an empty one) and a file to
/// tests/Ghostman.Core.Tests/Corpus.
/// </summary>
public static class DataMigrations
{
    static readonly Action<JsonObject>[] Steps =
    {
        _ => { }, // 0 -> 1: files written before versions existed; nothing to change but the stamp
    };

    /// <summary>The version this build reads and writes.</summary>
    public const int Current = 1;

    /// <summary>The version a file says it is; a file without one predates versions and is 0.</summary>
    public static int VersionOf(JsonObject root) => root["SchemaVersion"] switch
    {
        null => 0,
        JsonValue v when v.TryGetValue<int>(out var n) && n >= 0 => n,
        _ => throw new JsonException("SchemaVersion is not a whole number."),
    };

    /// <summary>Runs every step from <paramref name="from"/> up to <see cref="Current"/> on <paramref name="root"/>.</summary>
    public static void Run(JsonObject root, int from)
    {
        if (Steps.Length != Current) throw new InvalidOperationException("DataMigrations needs exactly one step per version.");
        for (var v = from; v < Current; v++)
        {
            Steps[v](root);
            root["SchemaVersion"] = v + 1;
        }
    }
}
