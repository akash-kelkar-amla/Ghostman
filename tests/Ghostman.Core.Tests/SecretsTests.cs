using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>Secret values are encrypted in data.json with the device key (ADR 0031, plan step 1.6, the storage half of #58).</summary>
public class SecretsTests : IDisposable
{
    const string Canary = "CANARY-7f3e-secret";

    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-secrets-{Guid.NewGuid():N}");
    readonly string path;
    DateTime clock = new(2026, 11, 11, 9, 0, 0);

    public SecretsTests()
    {
        Directory.CreateDirectory(dir);
        path = Path.Combine(dir, "data.json");
    }

    public void Dispose() { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    JsonAppDataStore Store(IDeviceKeyStore? keys = null) => new(path, keys ?? TestKeys.Fixed, () => clock);
    string[] Backups() => Directory.GetFiles(dir, "*.bak").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    /// <summary>One of each kind of secret, and non-secret neighbours that must stay readable.</summary>
    static AppData WithSecrets()
    {
        var data = new AppData();
        data.Collections.Add(new Collection
        {
            Name = "c",
            Variables = { new Variable { Key = "collection-secret", Value = "cs", Secret = true }, new Variable { Key = "collection-plain", Value = "cp" } },
            Requests = { new RequestDef { Name = "r", Url = "http://plain-url", Auth = new AuthDef { Type = AuthType.Basic, User = "plain-user", Pass = "pw", Token = "tok", KeyValue = "key", KeyName = "X-Plain" } } },
        });
        data.Envs.Add(new EnvironmentSet { Name = "dev", Vars = { new Variable { Key = "env-secret", Value = "es", Secret = true }, new Variable { Key = "env-plain", Value = "ep" } } });
        data.Globals.Add(new Variable { Key = "global-secret", Value = "gs", Secret = true });
        data.History.Add(new RequestDef { Name = "h", Auth = new AuthDef { Token = "history-tok" } });
        data.Ui.Tabs.Add(new TabState { Request = new RequestDef { Name = "t", Auth = new AuthDef { Pass = "tab-pw" } } });
        return data;
    }

    static readonly string[] SecretValues = { "cs", "pw", "tok", "key", "es", "gs", "history-tok", "tab-pw" };

    static string[] SecretsOf(AppData d) =>
    [
        d.Collections[0].Variables[0].Value, d.Collections[0].Requests[0].Auth.Pass, d.Collections[0].Requests[0].Auth.Token,
        d.Collections[0].Requests[0].Auth.KeyValue, d.Envs[0].Vars[0].Value, d.Globals[0].Value, d.History[0].Auth.Token, d.Ui.Tabs[0].Request.Auth.Pass,
    ];

    /// <summary>Every object of type <typeparamref name="T"/> reachable from <paramref name="root"/> through its saved properties.</summary>
    static List<T> All<T>(object root)
    {
        var found = new List<T>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Walk(object? o)
        {
            if (o == null || o is string || o.GetType().IsPrimitive || o.GetType().IsEnum || !seen.Add(o)) return;
            if (o is T match) found.Add(match);
            if (o is IEnumerable items) { foreach (var item in items) Walk(item); return; }
            if (o.GetType().Namespace?.StartsWith("Ghostman") != true) return;
            foreach (var p in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (p.GetIndexParameters().Length == 0 && p.CanWrite) Walk(p.GetValue(o));
        }
        Walk(root);
        return found;
    }

    // ---- cipher ----

    [Fact]
    public void Protect_ThenUnprotect_GivesTheValueBack()
    {
        var cipher = new SecretCipher(TestKeys.Fixed.Key()!);

        Assert.Equal("p@ss wörd ☃ {{token}}", cipher.Unprotect(cipher.Protect("p@ss wörd ☃ {{token}}")));
    }

    [Fact]
    public void Protect_SameValueTwice_GivesDifferentText()
    {
        var cipher = new SecretCipher(TestKeys.Fixed.Key()!);

        Assert.NotEqual(cipher.Protect("same"), cipher.Protect("same"));
    }

    [Fact]
    public void Unprotect_WithAnotherKey_IsRefused()
    {
        var stored = new SecretCipher(TestKeys.Fixed.Key()!).Protect("secret");

        Assert.Null(new SecretCipher(TestKeys.Other.Key()!).Unprotect(stored));
    }

    [Fact]
    public void Unprotect_AlteredText_IsRefusedNotTurnedIntoGarbage()
    {
        var cipher = new SecretCipher(TestKeys.Fixed.Key()!);
        var stored = cipher.Protect("secret");
        var at = stored.Length / 2; // well inside the data, away from base64 padding
        var altered = stored[..at] + (stored[at] == 'A' ? 'B' : 'A') + stored[(at + 1)..];

        Assert.Null(cipher.Unprotect(altered));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain text")]
    [InlineData("v1:")]
    [InlineData("v1:not base64 !!")]
    [InlineData("v1:AAAA")]
    [InlineData("v2:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void Unprotect_TextThatIsNotCipherText_IsRefused(string stored)
    {
        Assert.Null(new SecretCipher(TestKeys.Fixed.Key()!).Unprotect(stored));
    }

    // ---- what is written ----

    [Fact]
    public void Save_EverySecretField_LeavesNoSecretInTheFileAndRestoresThemAll()
    {
        // Filled by reflection, so a request or variable saved in a new place is covered without touching this test:
        // if Secrets.Transform does not know the new place, the canary shows up in the file.
        var data = (AppData)CorpusFiller.Fill(typeof(AppData));
        data.SchemaVersion = DataMigrations.Current;
        var auths = All<AuthDef>(data);
        var variables = All<Variable>(data);
        foreach (var a in auths) a.Pass = a.Token = a.KeyValue = Canary;
        foreach (var v in variables) { v.Secret = true; v.Value = Canary; }
        Assert.True(auths.Count >= 3 && variables.Count >= 3, "expected requests and variables in collections, history, tabs, environments and globals");

        Store().Save(data);
        var back = Store().Load();

        Assert.DoesNotContain(Canary, File.ReadAllText(path));
        Assert.Equal(auths.Count, All<AuthDef>(back).Count);
        Assert.All(All<AuthDef>(back), a => Assert.Equal((Canary, Canary, Canary), (a.Pass, a.Token, a.KeyValue)));
        Assert.Equal(variables.Count, All<Variable>(back).Count);
        Assert.All(All<Variable>(back), v => Assert.Equal(Canary, v.Value));
    }

    [Fact]
    public void Save_KeepsWhatIsNotSecretReadable()
    {
        Store().Save(WithSecrets());

        var text = File.ReadAllText(path);
        Assert.All(new[] { "http://plain-url", "plain-user", "X-Plain", "collection-secret", "\"cp\"", "\"ep\"" }, plain => Assert.Contains(plain, text));
        var saved = JsonNode.Parse(text)!;
        Assert.StartsWith("v1:", saved["Collections"]![0]!["Requests"]![0]!["Auth"]!["Pass"]!.GetValue<string>());
    }

    [Fact]
    public void Save_EmptySecret_StaysEmpty()
    {
        var data = new AppData { Collections = { new Collection { Requests = { new RequestDef() } } }, Globals = { new Variable { Key = "k", Secret = true } } };

        Store().Save(data);

        var saved = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("", saved["Collections"]![0]!["Requests"]![0]!["Auth"]!["Token"]!.GetValue<string>());
        Assert.Equal("", saved["Globals"]![0]!["Value"]!.GetValue<string>());
    }

    [Fact]
    public void Save_TwiceWithoutAChange_WritesTheFileOnce()
    {
        var store = Store();
        var data = WithSecrets();
        store.Save(data);
        var first = File.ReadAllText(path);

        store.Save(data);

        Assert.Equal(first, File.ReadAllText(path)); // a second write would carry new cipher text
    }

    [Fact]
    public void Load_AfterSave_HasEverySecretAndNoMessage()
    {
        Store().Save(WithSecrets());
        var store = Store();

        var back = store.Load();

        Assert.Equal(SecretValues, SecretsOf(back));
        Assert.Null(store.Warning);
        Assert.Null(store.Notice);
        Assert.Empty(Backups());
    }

    // ---- upgrade from plain text ----

    const string Version3 = """
        {"SchemaVersion":3,
         "Collections":[{"Id":"c","Name":"c","Requests":[{"Id":"r","Name":"r","Auth":{"Type":"Bearer","Token":"old-plain-token"}}]}],
         "Globals":[{"Key":"g","Value":"old-plain-global","Secret":true},{"Key":"p","Value":"not secret"}]}
        """;

    [Fact]
    public void Load_Version3File_ReadsItsPlainSecretsAndSaysWhereTheyAreStillInPlainText()
    {
        File.WriteAllText(path, Version3);
        var store = Store();

        var data = store.Load();
        store.Save(data);

        Assert.Equal("old-plain-token", data.Collections[0].Requests[0].Auth.Token);
        Assert.Equal("old-plain-global", data.Globals[0].Value);
        Assert.Null(store.Warning);
        Assert.Contains("data.json.v3.20261111-090000.bak", store.Notice);
        Assert.Contains("leaves them out", store.Notice);
        Assert.DoesNotContain("old-plain", File.ReadAllText(path));
        Assert.Contains("not secret", File.ReadAllText(path));
        var backup = File.ReadAllText(Path.Combine(dir, Backups().Single()));
        Assert.DoesNotContain("old-plain", backup); // ADR 0083: a backup never holds a secret in plain text
        Assert.Contains("not secret", backup);
        Assert.Equal(3, JsonNode.Parse(backup)!["SchemaVersion"]!.GetValue<int>());
    }

    [Fact]
    public void Load_Version3FileWithoutSecrets_SaysNothing()
    {
        File.WriteAllText(path, """{"SchemaVersion":3,"Collections":[{"Id":"c","Name":"c","Requests":[{"Id":"r","Name":"r"}]}],"Globals":[{"Key":"p","Value":"not secret"}]}""");
        var store = Store();

        store.Load();

        Assert.Null(store.Warning);
        Assert.Null(store.Notice);
    }

    [Fact]
    public void Load_Version3FileWhoseSecretLooksLikeCipherText_KeepsItAsTyped()
    {
        File.WriteAllText(path, """{"SchemaVersion":3,"Globals":[{"Key":"g","Value":"v1:typed by the user","Secret":true}]}""");
        var store = Store();

        store.Save(store.Load());

        Assert.Equal("v1:typed by the user", Store().Load().Globals[0].Value);
    }

    // ---- no key, wrong key ----

    [Fact]
    public void Save_WithoutAKeyStore_NeverWritesASecretAndSaysSo()
    {
        var store = Store(DeviceKeys.None);
        store.Load();

        store.Save(WithSecrets());

        var text = File.ReadAllText(path);
        Assert.Contains("not saved", store.Warning);
        Assert.All(SecretValues, secret => Assert.DoesNotContain($"\"{secret}\"", text));
        Assert.DoesNotContain("v1:", text);
        Assert.Contains("http://plain-url", text);
        Assert.All(SecretsOf(Store().Load()), value => Assert.Equal("", value));
    }

    [Fact]
    public void Load_Version3FileWithoutAKeyStore_KeepsTheSecretsForTheSessionOnly()
    {
        File.WriteAllText(path, Version3);
        var store = Store(DeviceKeys.None);

        var data = store.Load();
        store.Save(data);

        Assert.Equal("old-plain-token", data.Collections[0].Requests[0].Auth.Token); // usable until the app closes
        Assert.Contains("not saved", store.Warning);
        Assert.Null(store.Notice);
        Assert.DoesNotContain("old-plain", File.ReadAllText(path));
        Assert.DoesNotContain("old-plain", File.ReadAllText(Path.Combine(dir, Backups().Single())));
    }

    [Fact]
    public void Load_WithAnotherKey_ShowsSecretsAsEmptyAndKeepsTheFileAsItWas()
    {
        Store().Save(WithSecrets());
        var original = File.ReadAllBytes(path);
        var store = Store(TestKeys.Other);

        var data = store.Load();
        store.Save(data);

        Assert.All(SecretsOf(data), value => Assert.Equal("", value));
        Assert.Equal("plain-user", data.Collections[0].Requests[0].Auth.User);
        Assert.Contains("8 secret value(s)", store.Warning);
        Assert.Contains($"data.json.v{DataMigrations.Current}.20261111-090000.bak", store.Warning);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(dir, Backups().Single())));
    }

    [Fact]
    public void Load_BackupOfUnreadableSecrets_OpensAgainOnceTheKeyIsBack()
    {
        Store().Save(WithSecrets());
        var lost = Store(TestKeys.Other);
        lost.Save(lost.Load()); // the secrets are now gone from data.json

        File.Copy(Path.Combine(dir, Backups().Single()), path, overwrite: true);

        Assert.Equal(SecretValues, SecretsOf(Store().Load()));
    }

    [Fact]
    public void Load_WithAnotherKeyWhenTheBackupCannotBeWritten_ShowsTheDataButNeverSaves()
    {
        Store().Save(WithSecrets());
        var original = File.ReadAllBytes(path);
        Directory.CreateDirectory(Path.Combine(dir, $"data.json.v{DataMigrations.Current}.20261111-090000.bak")); // a folder sits where the backup must go
        var store = Store(TestKeys.Other);

        var data = store.Load();

        Assert.Equal("plain-user", data.Collections[0].Requests[0].Auth.User);
        Assert.True(store.ReadOnly);
        Assert.Contains("could not be backed up", store.Warning);
        Assert.Throws<IOException>(() => store.Save(data));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void Load_WithoutAKeyStore_ShowsSavedSecretsAsEmptyAndKeepsTheFileAsItWas()
    {
        Store().Save(WithSecrets());
        var original = File.ReadAllBytes(path);
        var store = Store(DeviceKeys.None);

        var data = store.Load();

        Assert.All(SecretsOf(data), value => Assert.Equal("", value));
        Assert.Contains("not saved", store.Warning);
        Assert.Contains("8 secret value(s)", store.Warning);
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(dir, Backups().Single())));
    }

    [Fact]
    public void Load_KeyOfTheWrongLength_CountsAsNoKey()
    {
        var store = Store(new TestKeys(new byte[16]));

        store.Load();

        Assert.Contains("not saved", store.Warning);
    }

    [Theory]
    [InlineData("""{"SchemaVersion":4,"Collections":[{"Variables":7,"Requests":[{"Auth":"x"},{"Auth":{"Pass":5,"Token":null}},3]}],"Envs":[{"Vars":[null,{"Secret":"yes","Value":"v"}]}],"Globals":{}}""")]
    [InlineData("""{"SchemaVersion":4,"History":[{"Auth":[]}],"Ui":{"Tabs":[{"Request":{"Auth":{"KeyValue":{}}}}]}}""")]
    public void Load_UnexpectedShapesWhereSecretsLive_NeverThrows(string json)
    {
        File.WriteAllText(path, json);

        Store().Load();
    }

    // ---- credential headers (ADR 0083) ----

    static AppData WithHeaders(string auth = "Bearer header-token") => new()
    {
        Collections =
        {
            new Collection
            {
                Name = "c",
                Requests =
                {
                    new RequestDef
                    {
                        Name = "r",
                        Headers =
                        {
                            new KeyValue { Key = "Authorization", Value = auth, Enabled = true },
                            new KeyValue { Key = " x-api-key ", Value = "header-api-key", Enabled = true },
                            new KeyValue { Key = "Cookie", Value = "sid=header-cookie", Enabled = true },
                            new KeyValue { Key = "Proxy-Authorization", Value = "Basic header-proxy", Enabled = true },
                            new KeyValue { Key = "Accept", Value = "application/json", Enabled = true },
                        },
                    },
                },
            },
        },
    };

    [Fact]
    public void Save_CredentialHeaders_AreEncryptedAndComeBack()
    {
        Store().Save(WithHeaders());

        var text = File.ReadAllText(path);
        var back = Store().Load().Collections[0].Requests[0].Headers;

        Assert.All(new[] { "header-token", "header-api-key", "header-cookie", "header-proxy" }, secret => Assert.DoesNotContain(secret, text));
        Assert.Contains("application/json", text);
        Assert.StartsWith("v1:", JsonNode.Parse(text)!["Collections"]![0]!["Requests"]![0]!["Headers"]![0]!["Value"]!.GetValue<string>());
        Assert.Equal(new[] { "Bearer header-token", "header-api-key", "sid=header-cookie", "Basic header-proxy", "application/json" }, back.Select(h => h.Value));
    }

    [Fact]
    public void Save_HistoryAndTabCredentialHeaders_AreEncryptedToo()
    {
        var data = new AppData();
        data.History.Add(new RequestDef { Headers = { new KeyValue { Key = "Authorization", Value = "history-header" } } });
        data.Ui.Tabs.Add(new TabState { Request = new RequestDef { Headers = { new KeyValue { Key = "Authorization", Value = "tab-header" } } } });

        Store().Save(data);

        Assert.DoesNotContain("history-header", File.ReadAllText(path));
        Assert.DoesNotContain("tab-header", File.ReadAllText(path));
    }

    const string Version18 = """
        {"SchemaVersion":18,
         "Collections":[{"Id":"c","Name":"c","Requests":[{"Id":"r","Name":"r",
           "Headers":[{"Key":"Authorization","Value":"Bearer v18-plain-header","Enabled":true},{"Key":"Accept","Value":"text/plain","Enabled":true}],
           "Auth":{"Type":"Bearer","Token":"TOKEN_CIPHER"}}]}]}
        """;

    string WriteVersion18()
    {
        var json = Version18.Replace("TOKEN_CIPHER", new SecretCipher(TestKeys.Fixed.Key()!).Protect("v18-auth-token"));
        File.WriteAllText(path, json);
        return json;
    }

    [Fact]
    public void Load_Version18FileWithPlainCredentialHeader_ReadsItAndSavesItEncrypted()
    {
        WriteVersion18();
        var store = Store();

        var data = store.Load();
        store.Save(data);

        var request = data.Collections[0].Requests[0];
        Assert.Null(store.Warning);
        Assert.Equal("Bearer v18-plain-header", request.Headers[0].Value);
        Assert.Equal("v18-auth-token", request.Auth.Token);
        Assert.DoesNotContain("v18-plain-header", File.ReadAllText(path));
        Assert.Equal("Bearer v18-plain-header", Store().Load().Collections[0].Requests[0].Headers[0].Value);
    }

    [Fact]
    public void Load_Version18File_BackupLeavesThePlainHeaderOutAndKeepsCipherText()
    {
        WriteVersion18();

        Store().Load();

        var backup = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, Backups().Single())))!;
        var request = backup["Collections"]![0]!["Requests"]![0]!;
        Assert.Equal("", request["Headers"]![0]!["Value"]!.GetValue<string>());
        Assert.Equal("text/plain", request["Headers"]![1]!["Value"]!.GetValue<string>());
        Assert.Equal("v18-auth-token", new SecretCipher(TestKeys.Fixed.Key()!).Unprotect(request["Auth"]!["Token"]!.GetValue<string>()));
    }

    [Fact]
    public void Save_FirstSave_BlanksPlainSecretsInBackupsLeftByOlderBuilds()
    {
        Store().Save(WithSecrets());
        var oldV3 = Path.Combine(dir, "data.json.v3.20250101-000000.bak");
        File.WriteAllText(oldV3, Version3);
        var oldV18 = Path.Combine(dir, "data.json.v18.20250101-000000.bak");
        var cipherText = new SecretCipher(TestKeys.Fixed.Key()!).Protect("v18-auth-token");
        File.WriteAllText(oldV18, Version18.Replace("TOKEN_CIPHER", cipherText));
        var store = Store();

        store.Save(store.Load());

        Assert.DoesNotContain("old-plain", File.ReadAllText(oldV3));
        Assert.Contains("not secret", File.ReadAllText(oldV3));
        Assert.DoesNotContain("v18-plain-header", File.ReadAllText(oldV18));
        Assert.Equal(cipherText, JsonNode.Parse(File.ReadAllText(oldV18))!["Collections"]![0]!["Requests"]![0]!["Auth"]!["Token"]!.GetValue<string>());
    }

    [Fact]
    public void Save_BackupThatIsNotJson_IsLeftAsItIs()
    {
        Store().Save(WithSecrets());
        var broken = Path.Combine(dir, "data.json.v3.20250101-000000.bak");
        File.WriteAllText(broken, "not json");
        var store = Store();

        store.Save(store.Load());

        Assert.Equal("not json", File.ReadAllText(broken));
    }

    // ---- every historical file ----

    [Theory]
    [MemberData(nameof(DataCorpusTests.Files), MemberType = typeof(DataCorpusTests))]
    public void Load_AnyHistoricalFile_KeepsEverySecretValueThroughTheUpgrade(string name)
    {
        File.Copy(Path.Combine(DataCorpusTests.CorpusDir, name), path);
        var first = Store();
        var loaded = first.Load();
        var before = All<AuthDef>(loaded).SelectMany(a => new[] { a.Pass, a.Token, a.KeyValue }).Concat(All<Variable>(loaded).Select(v => v.Value)).ToList();
        first.Save(loaded);

        var again = Store();
        var back = again.Load();

        var after = All<AuthDef>(back).SelectMany(a => new[] { a.Pass, a.Token, a.KeyValue }).Concat(All<Variable>(back).Select(v => v.Value)).ToList();
        Assert.Null(again.Warning);
        Assert.Equal(before, after);
        Assert.Equal(DataMigrations.Current, JsonNode.Parse(File.ReadAllText(path))!["SchemaVersion"]!.GetValue<int>());
    }
}
