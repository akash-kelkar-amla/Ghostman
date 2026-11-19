using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

public class JsonAppDataStoreTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "ghostman-tests-" + Guid.NewGuid());
    string FilePath => Path.Combine(dir, "data.json");

    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    [Fact]
    public void Missing_file_loads_empty_data() =>
        Assert.Empty(new JsonAppDataStore(FilePath, TestKeys.Fixed).Load().Collections);

    [Fact]
    public void Corrupt_file_loads_empty_data()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(FilePath, "{ not json");

        Assert.Empty(new JsonAppDataStore(FilePath, TestKeys.Fixed).Load().Collections);
    }

    [Fact]
    public void Save_then_load_round_trips_everything()
    {
        var data = new AppData { ActiveEnvId = "dev" };
        var req = new RequestDef { Name = "r", Url = "http://x", Auth = new() { Type = AuthType.Bearer, Token = "t" } };
        req.Headers.Add(new() { Key = "h", Value = "v" });
        data.Collections.Add(new Collection { Name = "c", Requests = { req } });
        data.Envs.Add(new EnvironmentSet { Name = "dev", Vars = { new() { Key = "k", Value = "v" } } });

        var store = new JsonAppDataStore(FilePath, TestKeys.Fixed);
        store.Save(data);
        var back = store.Load();

        Assert.Equal("dev", back.ActiveEnvId);
        var r = back.Collections.Single().Requests.Single();
        Assert.Equal(AuthType.Bearer, r.Auth.Type);
        Assert.Equal("h", r.Headers.Single().Key);
        Assert.Equal("k", back.Envs.Single().Vars.Single().Key);
    }

    [Fact]
    public void Auth_type_is_stored_as_a_readable_string()
    {
        var data = new AppData();
        data.History.Add(new RequestDef { Auth = new() { Type = AuthType.Basic } });
        new JsonAppDataStore(FilePath, TestKeys.Fixed).Save(data);

        Assert.Contains("\"Basic\"", File.ReadAllText(FilePath));
    }

    [Fact]
    public void DefaultPath_is_appdata_unless_GHOSTMAN_DATA_names_another_file()
    {
        var before = Environment.GetEnvironmentVariable("GHOSTMAN_DATA");
        try
        {
            Environment.SetEnvironmentVariable("GHOSTMAN_DATA", null);
            Assert.EndsWith(Path.Combine("Ghostman", "data.json"), JsonAppDataStore.DefaultPath);

            Environment.SetEnvironmentVariable("GHOSTMAN_DATA", @"C:\qa	hrowaway.json");
            Assert.Equal(@"C:\qa	hrowaway.json", JsonAppDataStore.DefaultPath);
        }
        finally { Environment.SetEnvironmentVariable("GHOSTMAN_DATA", before); }
    }

    [Fact]
    public void PendingPush_and_unknown_fields_survive_data_json_round_trip()
    {
        var data = new AppData();
        var col = new Collection { Name = "SharedCol", SharedId = "col-123" };
        col.PendingPush = new("key-456", new() { ["req-1"] = "hash1", ["req-2"] = "" });

        var req = new RequestDef { Name = "r1", Id = "req-1" };
        req.Extra = new() { ["futureRequestField"] = JsonSerializer.SerializeToElement("reqExtraVal") };
        col.Requests.Add(req);

        var folder = new Folder { Name = "f1", Id = "f-1" };
        folder.Extra = new() { ["futureFolderField"] = JsonSerializer.SerializeToElement("folderExtraVal") };
        col.Folders.Add(folder);

        data.Collections.Add(col);

        var store = new JsonAppDataStore(FilePath, TestKeys.Fixed);
        store.Save(data);
        var loaded = store.Load();

        var loadedCol = Assert.Single(loaded.Collections);
        Assert.NotNull(loadedCol.PendingPush);
        Assert.Equal("key-456", loadedCol.PendingPush.Key);
        Assert.Equal("hash1", loadedCol.PendingPush.Sent["req-1"]);
        Assert.Equal("", loadedCol.PendingPush.Sent["req-2"]);

        var loadedReq = Assert.Single(loadedCol.Requests);
        Assert.NotNull(loadedReq.Extra);
        Assert.Equal("reqExtraVal", loadedReq.Extra["futureRequestField"].GetString());

        var loadedFolder = Assert.Single(loadedCol.Folders);
        Assert.NotNull(loadedFolder.Extra);
        Assert.Equal("folderExtraVal", loadedFolder.Extra["futureFolderField"].GetString());
    }
}
