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
        UseIds,   // 2 -> 3: tabs and the active environment refer to ids, not to positions and a name (ADR 0029)
        _ => { }, // 3 -> 4: secret values are encrypted when saved (ADR 0031); an older file's are plain text and load as they are
        _ => { }, // 4 -> 5: Settings.BeautifyIndent; an older file has none and gets the default of 2
        _ => { }, // 5 -> 6: request scripts (ADR 0035); an older file has none
        _ => { }, // 6 -> 7: auth and scripts on collections and folders, and the Inherit auth type (ADR 0036); an older file has none
        _ => { }, // 7 -> 8: description on KeyValue (params, headers, body fields, variables); an older file has none
        _ => { }, // 8 -> 9: PaneLayout on UiState (ADR 0039); an older file has none and gets default Stacked
        _ => { }, // 9 -> 10: Settings.BrowserFallback and BrowserHosts (ADR 0043); an older file has none and gets on, no hosts
        _ => { }, // 10 -> 11: more Theme values (Midnight, Mocha, Sakura, Paper; ADR 0048); older values stay valid, and older builds must not read the new ones
        _ => { }, // 11 -> 12: Settings.EditorFont, EditorFontSize and WordWrap; an older file has none and gets Cascadia Mono, 12, wrap on
        _ => { }, // 12 -> 13: Collection.OrderKey (ADR 0054); an older file has none and gets default "a0"
        _ => { }, // 13 -> 14: EnvironmentSet.Revision and SyncedHash (ADR 0055); an older file has none and gets default 0 and ""
        _ => { }, // 14 -> 15: Settings.CheckForUpdates and SkippedUpdateVersion (ADR 0066); an older file has none and gets default true and ""
        _ => { }, // 15 -> 16: BodyType.GraphQL, GraphQLQuery, and GraphQLVariables (ADR 0067); older files have none
        _ => { }, // 16 -> 17: AuthType.OAuth1/OAuth2/Digest/Aws/Ntlm/Hawk and their AuthDef fields; older files have none
        _ => { }, // 17 -> 18: BodyType.Binary and BinaryFilePath; older files have none
        _ => { }, // 18 -> 19: Settings.Proxy, ClientCertificates and CaCertificatePaths (ADR 0076); older files have none and get the system proxy, no certificates
        _ => { }, // 19 -> 20: credential header values are encrypted when saved (ADR 0083); an older file's are plain text and load as they are
        _ => { }, // 20 -> 21: Settings.ChosenFiles (ADR 0084); an older file has none, so its file paths must be chosen again before they upload
        _ => { }, // 21 -> 22: AppData.DefaultEnvId; an older file has none and gets null
        _ => { }, // 22 -> 23: RequestDef.TimeoutSeconds, FollowRedirects and VerifyTls (ADR 0086); an older file has none and uses the global settings
        _ => { }, // 23 -> 24: RequestSettings.PersistCookies (ADR 0077); an older file has none and keeps cookies (the default)
        _ => { }, // 24 -> 25: UiState.ActiveTeamId (ADR 0089); an older file has none and gets null (All workspaces)
        _ => { }, // 25 -> 26: Settings.Ai (ADR 0093); an older file has none and gets Gemini with no providers; the AI view model copies GeminiApiKey / GeminiModel in
        _ => { }, // 26 -> 27: RequestDef.Kind, GrpcMethod, GrpcMessage and GrpcDescriptorSet (ADR 0080); an older file has none, so every request is HTTP
        _ => { }, // 27 -> 28: RequestDef.GraphQLOperation, GraphQLSchemaSource, GraphQLFiles, GraphQLPersisted, GraphQLTransport, GraphQLSubscriptionUrl and GraphQLConnectionParams (ADR 0094); an older file has none
        AddInitialValues, // 28 -> 29: Variable.Initial (ADR 0095); starts as the one value the variable had
        _ => { }, // 29 -> 30: ten more Theme values (Fjord to Apricot; ADR 0048); older values stay valid, and older builds must not read the new ones
    };

    /// <summary>The version this build reads and writes.</summary>
    public const int Current = 30;

    /// <summary>Copies every variable's value to its initial value, so what syncs and exports is unchanged. A secret's copy is the same cipher text.</summary>
    static void AddInitialValues(JsonObject root)
    {
        var lists = Objects(root["Collections"]).Select(c => c["Variables"])
            .Concat(Objects(root["Envs"]).Select(e => e["Vars"]))
            .Append(root["Globals"]);
        foreach (var variable in lists.SelectMany(Objects))
            variable["Initial"] ??= Text(variable["Value"]) ?? "";
    }

    /// <summary>
    /// Replaces a tab's collection, request and example positions by the ids of what they pointed at, and the active
    /// environment's name by its id. A position or name that points at nothing becomes no reference, as loading
    /// treated it before.
    /// </summary>
    static void UseIds(JsonObject root)
    {
        foreach (var tab in Objects((root["Ui"] as JsonObject)?["Tabs"]))
        {
            var request = At(At(root["Collections"], tab["Collection"])?["Requests"], tab["RequestIndex"]);
            tab["RequestId"] = IdOf(request);
            tab["ExampleId"] = IdOf(At(request?["SavedResponses"], tab["Example"]));
            tab.Remove("Collection");
            tab.Remove("RequestIndex");
            tab.Remove("Example");
        }

        var name = Text(root["ActiveEnv"]);
        root["ActiveEnvId"] = name == null ? null : IdOf(Objects(root["Envs"]).FirstOrDefault(env => Text(env["Name"]) == name));
        root.Remove("ActiveEnv");
    }

    /// <summary>The object at position <paramref name="index"/> of a JSON list; null when either is not what it should be.</summary>
    static JsonObject? At(JsonNode? list, JsonNode? index) =>
        list is JsonArray items && index is JsonValue v && v.TryGetValue<int>(out var i) && i >= 0 && i < items.Count ? items[i] as JsonObject : null;

    static string? IdOf(JsonObject? item) => Text(item?["Id"]);

    internal static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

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
    internal static IEnumerable<JsonObject> Objects(JsonNode? list) => (list as JsonArray)?.OfType<JsonObject>() ?? [];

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
