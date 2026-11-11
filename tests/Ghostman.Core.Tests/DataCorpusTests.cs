using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>
/// Corpus/ holds a data.json as every past version of Ghostman wrote it (plan step 0.4): one file per change of
/// the saved shape, named by order and commit, each written by that commit's own code from a model filled by
/// <see cref="CorpusFiller"/> (00 is the first version, written by hand). Today's code must open all of them and
/// lose nothing; these tests are what the schema version and migrations of plan step 1.1 are built against.
/// </summary>
public class DataCorpusTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-corpus-{Guid.NewGuid():N}");

    public DataCorpusTests() => Directory.CreateDirectory(dir);
    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    public static string CorpusDir => Path.Combine(AppContext.BaseDirectory, "Corpus");

    public static IEnumerable<object[]> Files() =>
        Directory.GetFiles(CorpusDir, "*.json").Select(f => new object[] { Path.GetFileName(f) }).OrderBy(f => (string)f[0], StringComparer.Ordinal);

    /// <summary>
    /// What an old file holds that today's code does not write back, by file. Every entry is a loss a user would
    /// see after upgrading, so each needs a reason. Nothing may be added here without one.
    /// </summary>
    static readonly Dictionary<string, string[]> KnownLosses = new()
    {
        // That one commit kept a single "SavedResponse" per request; the next (becfa44, the same day) replaced it with
        // the "SavedResponses" list and did not carry the old one over. A file written in between loses its saved
        // response. Whether to migrate it is decided with the migration pipeline (plan step 1.1, ADR 0028).
        ["02-f9e285a.json"] = new[]
        {
            "property SavedResponse", "property Status", "property Reason", "property ElapsedMs", "property SizeBytes", "property SavedAt",
            "text 2026-01-02T03:04:05Z",
            "text Reason 19", "text Headers 20", "text Body 21", "text Reason 39", "text Headers 40", "text Body 41",
            "text Reason 60", "text Headers 61", "text Body 62", "text Reason 80", "text Headers 81", "text Body 82",
            "text Reason 110", "text Headers 111", "text Body 112", "text Reason 130", "text Headers 131", "text Body 132",
        },
    };

    /// <summary>
    /// What ADR 0029 replaced in every file rather than lost: a tab's positions became <c>RequestId</c> and
    /// <c>ExampleId</c>, and the active environment's name became <c>ActiveEnvId</c> (IdReferencesTests checks they
    /// point at the same things). The name the filler wrote matches no environment, so it resolves to none.
    /// </summary>
    static bool ReplacedByIds(string item) =>
        item is "property ActiveEnv" or "property Collection" or "property RequestIndex" or "property Example" || item.StartsWith("text ActiveEnv ");

    string Copy(string name)
    {
        var path = Path.Combine(dir, name);
        File.Copy(Path.Combine(CorpusDir, name), path, overwrite: true);
        return path;
    }

    /// <summary>
    /// A saved file with its secret values decrypted (ADR 0031). Cipher text differs on every save, so files are
    /// compared, and searched for what an old file held, in this form.
    /// </summary>
    static string Readable(string json)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        var cipher = new SecretCipher(TestKeys.Fixed.Key()!);
        Secrets.Transform(root, stored => cipher.Unprotect(stored) ?? stored); // an older file's plain values stay as they are
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Every property name and every piece of text in a JSON file, wherever it sits.</summary>
    static HashSet<string> Contents(string json)
    {
        var found = new HashSet<string>();
        void Walk(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject()) { found.Add($"property {p.Name}"); Walk(p.Value); }
                    break;
                case JsonValueKind.Array:
                    foreach (var item in e.EnumerateArray()) Walk(item);
                    break;
                case JsonValueKind.String:
                    found.Add($"text {e.GetString()}");
                    break;
            }
        }
        using var doc = JsonDocument.Parse(json);
        Walk(doc.RootElement);
        return found;
    }

    [Fact]
    public void The_corpus_is_there()
    {
        Assert.True(Files().Count() >= 15, $"Expected the historical data files in {CorpusDir}.");
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void A_file_from_any_past_version_opens_without_being_set_aside(string name)
    {
        var path = Copy(name);
        var store = new JsonAppDataStore(path, TestKeys.Fixed);

        var data = store.Load();

        Assert.Null(store.Warning);
        Assert.True(File.Exists(path));
        Assert.Empty(Directory.GetFiles(dir, "*.corrupt"));
        Assert.NotEmpty(data.Collections);
        Assert.NotEmpty(data.Collections[0].Requests);
        Assert.NotEmpty(data.Envs);
        Assert.NotEmpty(data.History);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Nothing_in_a_file_from_a_past_version_is_lost_by_opening_and_saving_it(string name)
    {
        var path = Copy(name);
        var before = Contents(Readable(File.ReadAllText(path)));
        var store = new JsonAppDataStore(path, TestKeys.Fixed);

        store.Save(store.Load());

        var lost = before.Except(Contents(Readable(File.ReadAllText(path)))).Except(KnownLosses.GetValueOrDefault(name, Array.Empty<string>()))
            .Where(item => !ReplacedByIds(item)).Order().ToList();
        Assert.True(lost.Count == 0, $"{name}: lost on upgrade: {string.Join(", ", lost)}");
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Opening_and_saving_twice_writes_the_same_file_as_once(string name)
    {
        var path = Copy(name);
        var first = new JsonAppDataStore(path, TestKeys.Fixed);
        first.Save(first.Load());
        var once = Readable(File.ReadAllText(path));

        var second = new JsonAppDataStore(path, TestKeys.Fixed);
        var again = Path.Combine(dir, "again.json");
        new JsonAppDataStore(again, TestKeys.Fixed).Save(second.Load());

        Assert.Equal(once, Readable(File.ReadAllText(again)));
    }

    [Fact]
    public void Todays_saved_shape_is_the_newest_file_in_the_corpus()
    {
        var path = Path.Combine(Path.GetTempPath(), "ghostman-todays-shape.json"); // outside the test folder, so it is still there after a failure
        File.Delete(path);
        var today = (AppData)CorpusFiller.Fill(typeof(AppData));
        today.SchemaVersion = DataMigrations.Current; // the filler sets every number to 0
        new JsonAppDataStore(path, TestKeys.Fixed).Save(today);
        var newest = (string)Files().Last()[0];

        static string Lines(string text) => text.Replace("\r\n", "\n");
        Assert.True(Lines(Readable(File.ReadAllText(Path.Combine(CorpusDir, newest)))) == Lines(Readable(File.ReadAllText(path))),
            $"What Ghostman saves has changed since Corpus/{newest}. Keep that file, and add what this version writes as the next one: " +
            $"copy {path} into tests/Ghostman.Core.Tests/Corpus as NN-<what changed>.json, and add a step to DataMigrations (ADR 0028).");
    }
}
