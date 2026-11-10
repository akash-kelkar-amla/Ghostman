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
        AddIds,   // 1 -> 2: ids on collections, environments and saved responses (ADR 0029)
    };

    /// <summary>The version this build reads and writes.</summary>
    public const int Current = 2;

    /// <summary>
    /// Gives an id to every collection, environment, saved response, request and folder that has none. Requests and
    /// folders are included because the oldest files predate their ids. An id that is there is left alone.
    /// </summary>
    static void AddIds(JsonObject root)
    {
        foreach (var collection in Objects(root["Collections"]))
        {
            AddId(collection);
            foreach (var folder in Objects(collection["Folders"])) AddId(folder);
            foreach (var request in Objects(collection["Requests"])) AddRequestIds(request);
        }
        foreach (var env in Objects(root["Envs"])) AddId(env);
        foreach (var request in Objects(root["History"])) AddRequestIds(request);
        foreach (var tab in Objects((root["Ui"] as JsonObject)?["Tabs"]))
            if (tab["Request"] is JsonObject request) AddRequestIds(request);
    }

    static void AddRequestIds(JsonObject request)
    {
        AddId(request);
        foreach (var saved in Objects(request["SavedResponses"])) AddId(saved);
    }

    static void AddId(JsonObject item) => item["Id"] ??= Guid.NewGuid().ToString("N");

    /// <summary>The objects in a JSON list; nothing when it is not a list, and entries that are not objects are skipped.</summary>
    static IEnumerable<JsonObject> Objects(JsonNode? list) => (list as JsonArray)?.OfType<JsonObject>() ?? [];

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
