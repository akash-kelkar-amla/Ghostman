using System.Text.Json.Nodes;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>Tabs and the active environment refer to ids instead of positions and a name (ADR 0029, plan step 1.3).</summary>
public class IdReferencesTests : IDisposable
{
    const string Version2 = """
        {"SchemaVersion":2,
         "Collections":[
           {"Id":"c0","Name":"first","Requests":[{"Id":"r00","Name":"a"}]},
           {"Id":"c1","Name":"second","Requests":[{"Id":"r10","Name":"b"},{"Id":"r11","Name":"c","SavedResponses":[{"Id":"s0","Name":"x"},{"Id":"s1","Name":"y"}]}]}],
         "Envs":[{"Id":"e0","Name":"dev"},{"Id":"e1","Name":"prod"},{"Id":"e2","Name":"prod"}],
         "ActiveEnv":"prod",
         "Ui":{"Tabs":[
           {"Request":{"Id":"r11","Name":"c"},"Collection":1,"RequestIndex":1,"Example":1},
           {"Request":{"Id":"r00","Name":"a"},"Collection":0,"RequestIndex":0,"Example":-1},
           {"Request":{"Id":"new","Name":"unsaved"},"Collection":-1,"RequestIndex":-1,"Example":-1},
           {"Request":{"Id":"gone","Name":"points nowhere"},"Collection":7,"RequestIndex":0,"Example":3}]}}
        """;

    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-refs-{Guid.NewGuid():N}");
    readonly string path;

    public IdReferencesTests()
    {
        Directory.CreateDirectory(dir);
        path = Path.Combine(dir, "data.json");
    }

    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    AppData LoadText(string json)
    {
        File.WriteAllText(path, json);
        return new JsonAppDataStore(path, TestKeys.Fixed).Load();
    }

    [Fact]
    public void Load_Version2File_TabsPointByIdAtWhatTheirPositionsPointedAt()
    {
        var tabs = LoadText(Version2).Ui.Tabs;

        Assert.Equal(new[] { "r11", "r00", null, null }, tabs.Select(t => t.RequestId));
        Assert.Equal(new[] { "s1", null, null, null }, tabs.Select(t => t.ExampleId));
    }

    [Fact]
    public void Load_Version2File_ActiveEnvironmentIsTheFirstWithThatName()
    {
        Assert.Equal("e1", LoadText(Version2).ActiveEnvId);
    }

    [Theory]
    [InlineData("\"ActiveEnv\":\"\"")]
    [InlineData("\"ActiveEnv\":\"no such environment\"")]
    [InlineData("\"ActiveEnv\":null")]
    [InlineData("\"ActiveEnv\":5")]
    [InlineData("\"Theme\":0")] // no ActiveEnv at all
    public void Load_Version2File_ActiveEnvironmentThatNamesNothing_IsNone(string activeEnv)
    {
        var data = LoadText($$"""{"SchemaVersion":2,"Envs":[{"Id":"e0","Name":"dev"}],{{activeEnv}}}""");

        Assert.Null(data.ActiveEnvId);
    }

    [Fact]
    public void Save_AfterUpgrade_WritesTheIdsAndNoneOfTheOldProperties()
    {
        File.WriteAllText(path, Version2);
        var store = new JsonAppDataStore(path, TestKeys.Fixed);

        store.Save(store.Load());

        var saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var tab = saved["Ui"]!["Tabs"]![0]!.AsObject();
        Assert.Equal(DataMigrations.Current, saved["SchemaVersion"]!.GetValue<int>());
        Assert.Equal("e1", saved["ActiveEnvId"]!.GetValue<string>());
        Assert.Equal("r11", tab["RequestId"]!.GetValue<string>());
        Assert.Equal("s1", tab["ExampleId"]!.GetValue<string>());
        Assert.False(saved.ContainsKey("ActiveEnv"));
        Assert.DoesNotContain(tab, p => p.Key is "Collection" or "RequestIndex" or "Example");
    }

    [Theory]
    [InlineData("""{"SchemaVersion":2,"Collections":5,"Envs":"x","ActiveEnv":"x","Ui":{"Tabs":[{"Collection":0,"RequestIndex":0,"Example":0}]}}""")]
    [InlineData("""{"SchemaVersion":2,"Collections":[{"Requests":7}],"Ui":{"Tabs":[{"Collection":"0","RequestIndex":1.5,"Example":{}},null,3]}}""")]
    [InlineData("""{"SchemaVersion":2,"Collections":[{"Requests":[5,{"Id":7,"SavedResponses":[null]}]}],"Envs":[null,{"Name":3}],"ActiveEnv":"x","Ui":{"Tabs":[{"Collection":0,"RequestIndex":1,"Example":0}]}}""")]
    [InlineData("""{"SchemaVersion":2,"Ui":[]}""")]
    public void Load_Version2FileWithUnexpectedShapes_NeverThrowsAndRefersToNothing(string json)
    {
        var data = LoadText(json);

        Assert.Null(data.ActiveEnvId);
        Assert.All(data.Ui.Tabs.Where(t => t != null), t => { Assert.Null(t.RequestId); Assert.Null(t.ExampleId); });
    }

    [Theory]
    [MemberData(nameof(DataCorpusTests.Files), MemberType = typeof(DataCorpusTests))]
    public void Load_AnyHistoricalFile_EveryTabStillPointsAtTheSameRequestAndExample(string name)
    {
        var json = File.ReadAllText(Path.Combine(DataCorpusTests.CorpusDir, name));
        var before = JsonNode.Parse(json)!;
        var oldTabs = (before["Ui"]?["Tabs"] as JsonArray)?.Select(t => t!.AsObject()).ToList() ?? new();

        var data = LoadText(json);

        Assert.Equal(oldTabs.Count, data.Ui.Tabs.Count);
        for (var i = 0; i < oldTabs.Count; i++)
        {
            if (!oldTabs[i].ContainsKey("Collection")) continue; // a file already at version 3 or later
            var request = data.Collections.ElementAtOrDefault(oldTabs[i]["Collection"]!.GetValue<int>())
                ?.Requests.ElementAtOrDefault(oldTabs[i]["RequestIndex"]!.GetValue<int>());
            var example = request?.SavedResponses.ElementAtOrDefault(oldTabs[i]["Example"]?.GetValue<int>() ?? -1);
            Assert.Equal(request?.Id, data.Ui.Tabs[i].RequestId);
            Assert.Equal(example?.Id, data.Ui.Tabs[i].ExampleId);
        }
    }
}
