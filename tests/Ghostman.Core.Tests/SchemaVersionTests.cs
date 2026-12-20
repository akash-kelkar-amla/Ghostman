using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>Schema version, migration, backup and refusal of newer files (ADR 0028).</summary>
public class SchemaVersionTests : IDisposable
{
    const string Old = """{"Collections":[{"Name":"kept","Requests":[]}],"Envs":[],"History":[],"ActiveEnv":""}""";

    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-schema-{Guid.NewGuid():N}");
    readonly string path;
    DateTime clock = new(2026, 11, 10, 9, 0, 0);

    public SchemaVersionTests()
    {
        Directory.CreateDirectory(dir);
        path = Path.Combine(dir, "data.json");
    }

    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    JsonAppDataStore Store() => new(path, TestKeys.Fixed, () => clock);
    string[] Backups() => Directory.GetFiles(dir, "*.bak").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;
    static int VersionIn(string file) => JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("SchemaVersion").GetInt32();

    [Fact]
    public void Save_NewData_WritesTheCurrentVersion()
    {
        Store().Save(new AppData());

        Assert.Equal(DataMigrations.Current, VersionIn(path));
        Assert.Empty(Backups());
    }

    [Fact]
    public void Load_FileWithoutAVersion_IsUpgradedAndTheOriginalIsBackedUpByteForByte()
    {
        File.WriteAllText(path, Old);
        var store = Store();

        var data = store.Load();
        Assert.Equal(Old, File.ReadAllText(path));               // loading alone does not rewrite the file
        store.Save(data);

        Assert.Null(store.Warning);
        Assert.Equal("kept", data.Collections[0].Name);
        Assert.Equal(DataMigrations.Current, VersionIn(path));
        Assert.Equal(new[] { "data.json.v0.20261110-090000.bak" }, Backups());
        Assert.Equal(Old, File.ReadAllText(Path.Combine(dir, Backups()[0])));
    }

    [Fact]
    public void Load_FileAtTheCurrentVersion_MakesNoBackup()
    {
        Store().Save(new AppData());

        var store = Store();
        store.Save(store.Load());

        Assert.Null(store.Warning);
        Assert.Empty(Backups());
    }

    [Fact]
    public void Load_RestoredBackup_GivesTheOriginalDataAgain()
    {
        File.WriteAllText(path, Old);
        var first = Store();
        first.Save(first.Load());

        File.Copy(Path.Combine(dir, Backups()[0]), path, overwrite: true); // going back: put the backup in place

        Assert.Equal(Old, File.ReadAllText(path));
        Assert.Equal("kept", Store().Load().Collections[0].Name);
    }

    [Fact]
    public void Save_AfterTheSixthUpgrade_KeepsTheFiveNewestBackups()
    {
        for (var day = 1; day <= 6; day++)
        {
            clock = new DateTime(2026, 11, day, 9, 0, 0);
            File.WriteAllText(path, Old);                          // an old file again, as after restoring a backup
            var store = Store();
            store.Save(store.Load());
        }

        Assert.Equal(Enumerable.Range(2, 5).Select(day => $"data.json.v0.202611{day:00}-090000.bak"), Backups());
    }

    [Fact]
    public void Load_WithoutSaving_DoesNotDeleteOlderBackups()
    {
        for (var day = 1; day <= 6; day++)
        {
            clock = new DateTime(2026, 11, day, 9, 0, 0);
            File.WriteAllText(path, Old);
            Store().Load();
        }

        Assert.Equal(6, Backups().Length);
    }

    [Fact]
    public void Load_FileFromANewerVersion_IsRefusedAndLeftExactlyAsItIs()
    {
        var newer = $$"""{"SchemaVersion":{{DataMigrations.Current + 1}},"Collections":[{"Name":"from the future","Requests":[]}],"SomethingNew":[1]}""";
        File.WriteAllText(path, newer);
        var store = Store();

        var data = store.Load();

        Assert.Empty(data.Collections);
        Assert.True(store.IsNewerVersion);
        Assert.Contains("newer version of Ghostman", store.Warning);
        Assert.Contains("Your data is safe", store.Warning);
        Assert.DoesNotContain(path, store.Warning);
        Assert.Contains(path, store.WarningDetails);
        Assert.Contains($"data version", store.WarningDetails, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<IOException>(() => store.Save(data));
        Assert.Throws<IOException>(() => store.Save(new AppData { ActiveEnvId = "x" }));
        Assert.Equal(newer, File.ReadAllText(path));
        Assert.Equal(new[] { "data.json" }, Directory.GetFiles(dir).Select(Path.GetFileName)); // not renamed, no backup, no temp file
    }

    [Fact]
    public void Load_FileFromANewerVersion_NamesTheBackupToGoBackTo()
    {
        File.WriteAllText(path, Old);
        var upgrade = Store();
        upgrade.Save(upgrade.Load());
        File.WriteAllText(path, $$"""{"SchemaVersion":{{DataMigrations.Current + 1}}}""");
        var store = Store();

        store.Load();

        Assert.True(store.IsNewerVersion);
        Assert.Equal(Path.Combine(dir, "data.json.v0.20261110-090000.bak"), store.BackupToRestore);
        Assert.Contains("data.json.v0.20261110-090000.bak", store.WarningDetails);
        Assert.DoesNotContain("data.json.v0.20261110-090000.bak", store.Warning);
    }

    [Fact]
    public void RestoreBackup_RestoresPreviousBackupAndKeepsNewerFile()
    {
        File.WriteAllText(path, Old);
        var upgrade = Store();
        upgrade.Save(upgrade.Load());
        var newer = $$"""{"SchemaVersion":{{DataMigrations.Current + 1}},"Collections":[]}""";
        File.WriteAllText(path, newer);
        var store = Store();
        store.Load();

        store.RestoreBackup();

        Assert.False(store.ReadOnly);
        Assert.Equal(Old, File.ReadAllText(path));
        var keptNewer = Directory.GetFiles(dir, "data.json.newer.*.bak");
        Assert.Single(keptNewer);
        Assert.Equal(newer, File.ReadAllText(keptNewer[0]));
    }

    [Fact]
    public void Load_WhenTheBackupCannotBeWritten_ShowsTheDataButNeverSaves()
    {
        File.WriteAllText(path, Old);
        Directory.CreateDirectory(Path.Combine(dir, "data.json.v0.20261110-090000.bak")); // a folder sits where the backup must go
        var store = Store();

        var data = store.Load();

        Assert.Equal("kept", data.Collections[0].Name);
        Assert.Contains("could not be backed up", store.Warning);
        Assert.Throws<IOException>(() => store.Save(data));
        Assert.Equal(Old, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("\"1\"")]
    [InlineData("1.5")]
    [InlineData("-1")]
    [InlineData("{}")]
    [InlineData("true")]
    public void Load_VersionThatIsNotAWholeNumber_IsSetAsideLikeAnyUnreadableFile(string version)
    {
        File.WriteAllText(path, $$"""{"SchemaVersion":{{version}},"Collections":[]}""");
        var store = Store();

        var data = store.Load();

        Assert.Empty(data.Collections);
        Assert.Contains("could not be read", store.Warning);
        Assert.Single(Directory.GetFiles(dir, "*.corrupt"));
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"Collections\":[],\"Collections\":[]}")]
    public void Load_UnusualRoot_NeverThrows(string json)
    {
        File.WriteAllText(path, json);

        Assert.Empty(Store().Load().Collections);
    }

    [Theory]
    [MemberData(nameof(DataCorpusTests.Files), MemberType = typeof(DataCorpusTests))]
    public void Load_AnyHistoricalFile_EndsAtTheCurrentVersionWithOneBackupOfTheOriginal(string name)
    {
        var original = File.ReadAllBytes(Path.Combine(DataCorpusTests.CorpusDir, name));
        File.WriteAllBytes(path, original);
        var wasCurrent = JsonDocument.Parse(original).RootElement.TryGetProperty("SchemaVersion", out var v) && v.GetInt32() == DataMigrations.Current;
        var store = Store();

        store.Save(store.Load());

        Assert.Null(store.Warning);
        Assert.Equal(DataMigrations.Current, VersionIn(path));
        if (wasCurrent) Assert.Empty(Backups());
        else Assert.Equal(WithoutSecrets(original), WithoutSecrets(File.ReadAllBytes(Path.Combine(dir, Assert.Single(Backups())))));
    }

    /// <summary>A file with every secret value blanked: a backup leaves plain-text secrets out (ADR 0083) and keeps the rest as it was.</summary>
    static string WithoutSecrets(byte[] json)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        Secrets.Transform(root, _ => "");
        return root.ToJsonString();
    }
}
