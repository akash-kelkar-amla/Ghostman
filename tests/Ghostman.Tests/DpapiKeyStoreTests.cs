using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>The Windows device key (ADR 0031): a file next to the data that only this Windows user can read.</summary>
public class DpapiKeyStoreTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-key-{Guid.NewGuid():N}");
    readonly string data, keyPath;

    public DpapiKeyStoreTests()
    {
        Directory.CreateDirectory(dir);
        data = Path.Combine(dir, "data.json");
        keyPath = data + ".key";
    }

    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    [Fact]
    public void Key_FirstUse_CreatesAKeyFileThatDoesNotHoldTheKeyItself()
    {
        var key = new DpapiKeyStore(keyPath).Key();

        Assert.Equal(32, key!.Length);
        var file = File.ReadAllBytes(keyPath);
        Assert.True(file.Length > 32);
        Assert.Equal(-1, file.AsSpan().IndexOf(key));
    }

    [Fact]
    public void Key_LaterUse_GivesTheSameKey()
    {
        var first = new DpapiKeyStore(keyPath).Key();

        Assert.Equal(first, new DpapiKeyStore(keyPath).Key());
    }

    [Fact]
    public void Key_FileThatCannotBeUnprotected_GivesNoKeyAndIsLeftAlone()
    {
        var foreign = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }; // as a key file copied from another user or machine would be
        File.WriteAllBytes(keyPath, foreign);

        Assert.Null(new DpapiKeyStore(keyPath).Key());
        Assert.Equal(foreign, File.ReadAllBytes(keyPath));
    }

    [Fact]
    public void Key_WhereTheFileCannotBeCreated_GivesNoKey()
    {
        Directory.CreateDirectory(keyPath); // a folder sits where the key file must go

        Assert.Null(new DpapiKeyStore(keyPath).Key());
    }

    [Fact]
    public void Store_WithTheWindowsKey_KeepsASecretAcrossARestartWithoutWritingIt()
    {
        var saved = new AppData { Globals = { new Variable { Key = "k", Value = "windows-secret", Secret = true } } };
        new JsonAppDataStore(data, new DpapiKeyStore(keyPath)).Save(saved);

        var store = new JsonAppDataStore(data, new DpapiKeyStore(keyPath));
        var back = store.Load();

        Assert.Equal("windows-secret", back.Globals[0].Value);
        Assert.Null(store.Warning);
        Assert.DoesNotContain("windows-secret", File.ReadAllText(data));
    }

    [Fact]
    public void StartupWarning_AfterUpgradingAFileWithSecrets_NamesTheBackupThatStillHoldsThem()
    {
        File.WriteAllText(data, """{"SchemaVersion":3,"Globals":[{"Key":"g","Value":"old-plain","Secret":true}]}""");

        var vm = new MainViewModel(new JsonAppDataStore(data, new DpapiKeyStore(keyPath)), new RequestExecutor(new HttpClient()));

        Assert.Contains("now saved encrypted", vm.StartupWarning);
        Assert.Contains("data.json.v3.", vm.StartupWarning);
    }

    [Fact]
    public void StartupWarning_OnAnOrdinaryStart_IsNothing()
    {
        new JsonAppDataStore(data, new DpapiKeyStore(keyPath)).Save(new AppData { Globals = { new Variable { Key = "k", Value = "s", Secret = true } } });

        var vm = new MainViewModel(new JsonAppDataStore(data, new DpapiKeyStore(keyPath)), new RequestExecutor(new HttpClient()));

        Assert.Null(vm.StartupWarning);
    }
}
