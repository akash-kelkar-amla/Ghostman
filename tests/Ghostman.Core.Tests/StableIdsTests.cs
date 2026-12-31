using System.Text.Json.Nodes;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>Ids on collections, environments and saved responses (ADR 0029, plan step 1.2).</summary>
public class StableIdsTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-ids-{Guid.NewGuid():N}");
    readonly string path;

    public StableIdsTests()
    {
        Directory.CreateDirectory(dir);
        path = Path.Combine(dir, "data.json");
    }

    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    static RequestDef WithSavedResponse() => new()
    {
        Id = "0123456789abcdef0123456789abcdef",
        Name = "get user",
        Method = "GET",
        Url = "https://example.test/users/1",
        Auth = new(),   // No Auth, as a request stored before ADR 0036 has it; a new one starts as Inherit
        SavedResponses = { new SavedResponse { Name = "ok", Status = 200, Reason = "OK", Body = "{}", SavedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc) } },
    };

    /// <summary>The "Id" of every object that sits in a list called <paramref name="list"/>, anywhere under <paramref name="node"/>.</summary>
    static List<string?> IdsIn(JsonNode? node, string list)
    {
        var found = new List<string?>();
        void Walk(JsonNode? n, string? parent)
        {
            if (n is JsonObject o)
            {
                if (parent == list) found.Add(o["Id"]?.GetValue<string>());
                foreach (var p in o.ToList()) Walk(p.Value, p.Key);
            }
            else if (n is JsonArray a) foreach (var item in a) Walk(item, parent);
        }
        Walk(node, null);
        return found;
    }

    static readonly string[] ListsWithIds = { "Collections", "Envs", "Requests", "Folders", "SavedResponses", "History" };

    [Fact]
    public void ContentHash_RequestWithASavedResponse_HashesAsTheSameRequestWithoutIt()
    {
        // Saved responses are not synced (ADR 0082, #228), so they are not part of what the sync hash covers.
        var without = WithSavedResponse();
        without.SavedResponses.Clear();

        Assert.Equal(without.ContentHash(), WithSavedResponse().ContentHash());
    }

    [Fact]
    public void ContentHash_ChangeInsideASavedResponse_IsNotASyncChange()
    {
        var request = WithSavedResponse();
        var before = request.ContentHash();

        request.SavedResponses[0].Body = "{\"changed\":true}";

        Assert.Equal(before, request.ContentHash());
    }

    [Fact]
    public void New_CollectionEnvironmentAndSavedResponse_EachGetTheirOwnId()
    {
        var ids = new[] { new Collection().Id, new Collection().Id, new EnvironmentSet().Id, new EnvironmentSet().Id, new SavedResponse().Id, new SavedResponse().Id };

        Assert.All(ids, id => Assert.Matches("^[0-9a-f]{32}$", id));
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    public void Duplicate_Collection_GivesTheCopyNewIdsThroughout()
    {
        var original = new Collection { Name = "c", Revision = 7, SyncedHash = "h", Requests = { WithSavedResponse() } };

        var copy = original.Duplicate();

        Assert.NotEqual(original.Id, copy.Id);
        Assert.Equal((0, ""), (copy.Revision, copy.SyncedHash));   // new to the server
        Assert.NotEqual(original.Requests[0].Id, copy.Requests[0].Id);
        Assert.NotEqual(original.Requests[0].SavedResponses[0].Id, copy.Requests[0].SavedResponses[0].Id);
    }

    [Fact]
    public void Duplicate_Request_GivesTheCopiedSavedResponsesNewIds()
    {
        var original = WithSavedResponse();

        var copy = original.Duplicate();

        Assert.NotEqual(original.SavedResponses[0].Id, copy.SavedResponses[0].Id);
    }

    [Fact]
    public void DuplicateFolder_GivesTheCopiedSavedResponsesNewIds()
    {
        var collection = new Collection();
        var folder = collection.AddFolder("f");
        var original = WithSavedResponse();
        original.FolderId = folder.Id;
        collection.Requests.Add(original);

        collection.DuplicateFolder(folder, "f (copy)");

        Assert.Equal(2, collection.Requests.Select(r => r.SavedResponses[0].Id).Distinct().Count());
    }

    [Fact]
    public void Unshare_KeepsTheCollectionId()
    {
        var collection = new Collection { SharedId = "server-id" };
        var id = collection.Id;

        collection.Unshare();

        Assert.Equal(id, collection.Id);
    }

    [Fact]
    public void Load_Version1File_GivesAnIdToEverythingWithoutOneAndKeepsTheIdsThatAreThere()
    {
        File.WriteAllText(path, """
            {"SchemaVersion":1,
             "Collections":[{"Name":"c","Requests":[{"Id":"keep-request","Name":"r","SavedResponses":[{"Name":"s"}]},{"Name":"old, no id"}],"Folders":[{"Id":"keep-folder","Name":"f"}]}],
             "Envs":[{"Name":"dev"},{"Name":"prod"}],
             "History":[{"Name":"h","SavedResponses":[{"Name":"hs"}]}],
             "Ui":{"Tabs":[{"Request":{"Name":"t"}}]}}
            """);
        var store = new JsonAppDataStore(path, TestKeys.Fixed);

        store.Save(store.Load());

        var saved = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(DataMigrations.Current, saved["SchemaVersion"]!.GetValue<int>());
        Assert.Contains("keep-request", IdsIn(saved, "Requests"));
        Assert.Equal(new[] { "keep-folder" }, IdsIn(saved, "Folders"));
        var all = ListsWithIds.SelectMany(list => IdsIn(saved, list)).Append(saved["Ui"]!["Tabs"]![0]!["Request"]!["Id"]!.GetValue<string>()).ToList();
        Assert.Equal(10, all.Count); // 1 collection, 2 requests, 1 folder, 2 saved responses, 2 environments, 1 history entry, 1 tab
        Assert.All(all, id => Assert.False(string.IsNullOrEmpty(id)));
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void Load_Version1File_KeepsTheSameIdsOnEveryLaterLoad()
    {
        File.WriteAllText(path, """{"SchemaVersion":1,"Collections":[{"Name":"c","Requests":[]}],"Envs":[{"Name":"dev"}]}""");
        var first = new JsonAppDataStore(path, TestKeys.Fixed);
        var migrated = first.Load();
        first.Save(migrated);

        var again = new JsonAppDataStore(path, TestKeys.Fixed).Load();

        Assert.Equal(migrated.Collections[0].Id, again.Collections[0].Id);
        Assert.Equal(migrated.Envs[0].Id, again.Envs[0].Id);
    }

    [Theory]
    [InlineData("""{"SchemaVersion":1,"Collections":5,"Envs":"x","History":{},"Ui":[]}""")]
    [InlineData("""{"SchemaVersion":1,"Collections":[1,"x",null,[]],"Envs":[null],"Ui":{"Tabs":[null,{"Request":3}]}}""")]
    [InlineData("""{"SchemaVersion":1,"Collections":[{"Requests":{},"Folders":7},{"Requests":[{"SavedResponses":"x"}]}]}""")]
    public void Load_Version1FileWithUnexpectedShapes_NeverThrows(string json)
    {
        File.WriteAllText(path, json);

        new JsonAppDataStore(path, TestKeys.Fixed).Load();
    }

    [Theory]
    [MemberData(nameof(DataCorpusTests.Files), MemberType = typeof(DataCorpusTests))]
    public void Load_AnyHistoricalFile_EndsWithAnIdOnEverythingAndNoIdTwice(string name)
    {
        File.Copy(Path.Combine(DataCorpusTests.CorpusDir, name), path);
        var before = JsonNode.Parse(File.ReadAllText(path))!;
        var store = new JsonAppDataStore(path, TestKeys.Fixed);

        store.Save(store.Load());

        var saved = JsonNode.Parse(File.ReadAllText(path))!;
        foreach (var list in ListsWithIds)
        {
            var ids = IdsIn(saved, list);
            Assert.All(ids, id => Assert.False(string.IsNullOrEmpty(id), $"{name}: an item in {list} has no id"));
            Assert.True(ids.Count == ids.Distinct().Count(), $"{name}: an id appears twice in {list}");
            var kept = IdsIn(before, list).Where(id => id != null).ToList();
            Assert.True(kept.All(ids.Contains), $"{name}: an id in {list} was changed");
        }
    }
}
