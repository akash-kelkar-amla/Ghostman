using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Core.Postman;

/// <summary>Reads and writes a Postman environment file ({ name, values: [{ key, value, enabled }] }).</summary>
public static class PostmanEnvironment
{
    public static EnvironmentSet Import(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException e) { throw PostmanFormatException.NotJson(e); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array)
                throw new PostmanFormatException("Not a Postman environment (no \"values\" list).");

            var name = PostmanImporter.Str(root, "name");
            var env = new EnvironmentSet { Name = name == "" ? "Imported environment" : name };
            foreach (var v in values.EnumerateArray())
                if (PostmanImporter.Str(v, "key") is { Length: > 0 } key)
                    env.Vars.Add(new Variable
                    {
                        Key = key,
                        Value = PostmanImporter.VariableValue(v),
                        Initial = PostmanImporter.VariableValue(v),
                        Description = PostmanImporter.Description(v),
                        Enabled = PostmanImporter.Prop(v, "enabled") is not { ValueKind: JsonValueKind.False },
                        Secret = PostmanImporter.IsSecret(v),
                    });
            return env;
        }
    }

    public static string Export(EnvironmentSet env)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("name", env.Name);
            w.WriteStartArray("values");
            foreach (var v in env.Vars.Where(v => v.Key != ""))
            {
                w.WriteStartObject();
                WriteVariable(w, v);
                w.WriteBoolean("enabled", v.Enabled);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteString("_postman_variable_scope", "environment");
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>key, initial value (ADR 0095) and type; a secret keeps its type but not its value, so an exported file carries no secret (ADR 0024).</summary>
    internal static void WriteVariable(Utf8JsonWriter w, Variable v)
    {
        w.WriteString("key", v.Key);
        w.WriteString("value", v.Secret ? "" : v.Initial);
        w.WriteString("type", v.Secret ? "secret" : "default");
        if (!string.IsNullOrEmpty(v.Description)) w.WriteString("description", v.Description);
    }
}
