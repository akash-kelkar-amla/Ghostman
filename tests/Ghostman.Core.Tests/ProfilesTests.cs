using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>Profiles (ADR 0030 point 5, ADR 0034 points 4, 5 and 8 and the 2.3 amendment) on a temporary root folder.</summary>
public class ProfilesTests : IDisposable
{
    const string Issuer = "https://login.example/";
    readonly string root = Path.Combine(Path.GetTempPath(), $"ghostman-profiles-{Guid.NewGuid():N}");
    readonly Profiles profiles;

    public ProfilesTests() => profiles = new(root);

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    Profiles.Entry Ann => new(Profiles.Key(Issuer, "auth0|123"), Issuer, "ann@example.com");
    Profiles.Entry Bob => new(Profiles.Key(Issuer, "auth0|456"), Issuer, "bob@example.com");

    void WriteLocal(string data = "{\"local\":true}")
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "data.json"), data);
        File.WriteAllText(Path.Combine(root, "data.json.key"), "key");
        File.WriteAllText(Path.Combine(root, "session.json"), "token");
    }

    [Fact]
    public void Key_IsPinned()
    {
        Assert.Equal("333ed754d5b9cd28b942595ead0e1c2d", Profiles.Key(Issuer, "auth0|123"));
    }

    [Theory]
    [InlineData("https://login.example/", "auth0|124")]
    [InlineData("https://login.example", "auth0|123")]
    [InlineData("https://other.example/", "auth0|123")]
    public void Key_DiffersWhenIssuerOrSubjectDiffers(string issuer, string subject)
    {
        Assert.NotEqual(Profiles.Key(Issuer, "auth0|123"), Profiles.Key(issuer, subject));
    }

    [Fact]
    public void DataPath_LocalIsTheRootAndAnAccountHasItsOwnFolder()
    {
        Assert.Equal(Path.Combine(root, "data.json"), profiles.DataPath(null));
        Assert.Equal(Path.Combine(root, "accounts", Ann.Key, "data.json"), profiles.DataPath(Ann.Key));
        Assert.Equal(Path.Combine(root, "accounts", Ann.Key, "session.json"), profiles.SessionPath(Ann.Key));
    }

    [Fact]
    public void Open_NoAccountsFile_IsTheLocalProfile()
    {
        Assert.Null(profiles.Open);
    }

    [Fact]
    public void Open_DamagedAccountsFile_IsTheLocalProfile()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "accounts.json"), "{ not json");

        Assert.Null(profiles.Open);
        Assert.Empty(profiles.Accounts);
    }

    [Fact]
    public void Enter_ListsTheAccountAndOpensItNextTime()
    {
        profiles.Enter(Ann, copyLocal: false);

        var reread = new Profiles(root);
        Assert.Equal(Ann.Key, reread.Open);
        Assert.Equal([Ann], reread.Accounts);
    }

    [Fact]
    public void Open_AccountFolderGone_IsTheLocalProfile()
    {
        profiles.Enter(Ann, copyLocal: false);
        Directory.Delete(Path.Combine(root, "accounts", Ann.Key), true);

        Assert.Null(profiles.Open);
    }

    [Fact]
    public void Enter_CopyLocal_CopiesDataAndKeyButNeverTheSession()
    {
        WriteLocal();

        profiles.Enter(Ann, copyLocal: true);

        var folder = Path.Combine(root, "accounts", Ann.Key);
        Assert.Equal("{\"local\":true}", File.ReadAllText(Path.Combine(folder, "data.json")));
        Assert.Equal("key", File.ReadAllText(Path.Combine(folder, "data.json.key")));
        Assert.False(File.Exists(Path.Combine(folder, "session.json")));
    }

    [Fact]
    public void Enter_LeavesTheLocalProfileUnchanged()
    {
        WriteLocal();
        var before = Directory.GetFiles(root).ToDictionary(f => f, File.ReadAllBytes);

        profiles.Enter(Ann, copyLocal: true);

        foreach (var (file, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void Enter_StartEmpty_CreatesAnEmptyFolder()
    {
        WriteLocal();

        profiles.Enter(Ann, copyLocal: false);

        Assert.True(profiles.Exists(Ann.Key));
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "accounts", Ann.Key)));
    }

    [Fact]
    public void Enter_ExistingFolder_KeepsItsData()
    {
        profiles.Enter(Ann, copyLocal: false);
        File.WriteAllText(profiles.DataPath(Ann.Key), "ann's own");
        WriteLocal();

        profiles.Enter(Ann, copyLocal: true);

        Assert.Equal("ann's own", File.ReadAllText(profiles.DataPath(Ann.Key)));
    }

    [Fact]
    public void Enter_HalfBuiltFolderFromACrash_IsReplaced()
    {
        Directory.CreateDirectory(Path.Combine(root, "accounts", Ann.Key + ".new"));
        File.WriteAllText(Path.Combine(root, "accounts", Ann.Key + ".new", "data.json"), "half");

        profiles.Enter(Ann, copyLocal: false);

        Assert.False(File.Exists(profiles.DataPath(Ann.Key)));
        Assert.False(Directory.Exists(Path.Combine(root, "accounts", Ann.Key + ".new")));
    }

    // Invariant 11, the part this step can prove: two accounts never share a file. Sign-out and switch complete it.
    [Fact]
    public void I11_TwoAccounts_HaveDisjointFoldersAndTheSecondSeesNothingOfTheFirst()
    {
        profiles.Enter(Ann, copyLocal: false);
        File.WriteAllText(profiles.DataPath(Ann.Key), "ann");
        File.WriteAllText(profiles.SessionPath(Ann.Key), "ann's session");

        profiles.Enter(Bob, copyLocal: false);

        Assert.Equal(Bob.Key, profiles.Open);
        Assert.NotEqual(Path.GetDirectoryName(profiles.DataPath(Ann.Key)), Path.GetDirectoryName(profiles.DataPath(Bob.Key)));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(profiles.DataPath(Bob.Key))!));
        Assert.Equal([Ann, Bob], profiles.Accounts);
    }

    // ---- switching and signing out (slice b) ----

    [Fact]
    public void Select_NamesTheProfileToOpenNext()
    {
        profiles.Enter(Ann, copyLocal: false);
        profiles.Enter(Bob, copyLocal: false);

        profiles.Select(Ann.Key);
        Assert.Equal(Ann.Key, profiles.Open);

        profiles.Select(null);
        Assert.Null(profiles.Open);
    }

    [Fact]
    public void IsSignedIn_FollowsTheSessionFile()
    {
        profiles.Enter(Ann, copyLocal: false);
        Assert.False(profiles.IsSignedIn(Ann.Key));

        File.WriteAllText(profiles.SessionPath(Ann.Key), "s");

        Assert.True(profiles.IsSignedIn(Ann.Key));
    }

    [Fact]
    public void Leave_Keep_OpensLocalAndKeepsTheFolderListed()
    {
        profiles.Enter(Ann, copyLocal: false);
        File.WriteAllText(profiles.DataPath(Ann.Key), "ann");

        profiles.Leave(Ann.Key, remove: false);
        profiles.RemoveMarked();

        Assert.Null(profiles.Open);
        Assert.Equal([Ann], profiles.Accounts);
        Assert.Equal("ann", File.ReadAllText(profiles.DataPath(Ann.Key)));
    }

    [Fact]
    public void Leave_Remove_IsDeletedByTheNextStart()
    {
        profiles.Enter(Ann, copyLocal: false);
        File.WriteAllText(profiles.DataPath(Ann.Key), "ann");

        profiles.Leave(Ann.Key, remove: true);

        Assert.Empty(profiles.Accounts);
        Assert.False(profiles.Exists(Ann.Key)); // marked: no longer an account here, even before it is gone
        Assert.True(Directory.Exists(Path.Combine(root, "accounts", Ann.Key)));

        new Profiles(root).RemoveMarked();

        Assert.False(Directory.Exists(Path.Combine(root, "accounts", Ann.Key)));
    }

    // Found in the real window: a root spelled with 8.3 short names (C:\Users\AKASH~1.KEL\...) left the folder behind.
    [Fact]
    public void RemoveMarked_RootSpelledWithShortNames_StillRemoves()
    {
        var shortRoot = ShortPath(root);
        if (shortRoot == null) return; // this volume has no 8.3 short names
        var viaShort = new Profiles(shortRoot!);
        viaShort.Enter(Ann, copyLocal: false);
        File.WriteAllText(viaShort.DataPath(Ann.Key), "ann");
        viaShort.Leave(Ann.Key, remove: true);

        viaShort.RemoveMarked();

        Assert.False(Directory.Exists(Path.Combine(root, "accounts", Ann.Key)));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern uint GetShortPathName(string longPath, System.Text.StringBuilder shortPath, uint size);

    static string? ShortPath(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        Directory.CreateDirectory(path);
        var buffer = new System.Text.StringBuilder(1024);
        var shortened = GetShortPathName(path, buffer, (uint)buffer.Capacity) > 0 ? buffer.ToString() : null;
        return shortened != null && shortened.Contains('~') ? shortened : null;
    }

    [Fact]
    public void RemoveMarked_FolderStillOpenInAnotherProcess_StaysMarkedAndGoesNextTime()
    {
        profiles.Enter(Ann, copyLocal: false);
        File.WriteAllText(profiles.DataPath(Ann.Key), "ann");
        profiles.Leave(Ann.Key, remove: true);

        using (DataLock.TryAcquire(profiles.DataPath(Ann.Key)))
        {
            profiles.RemoveMarked();
            Assert.Equal("ann", File.ReadAllText(profiles.DataPath(Ann.Key)));
        }

        profiles.RemoveMarked();
        Assert.False(Directory.Exists(Path.Combine(root, "accounts", Ann.Key)));
    }

    [Fact]
    public void Enter_AccountMarkedForRemoval_StartsFromNothingOfTheOldData()
    {
        profiles.Enter(Ann, copyLocal: false);
        File.WriteAllText(profiles.DataPath(Ann.Key), "old");
        profiles.Leave(Ann.Key, remove: true);

        profiles.Enter(Ann, copyLocal: false);

        Assert.False(File.Exists(profiles.DataPath(Ann.Key)));
        Assert.Equal(Ann.Key, profiles.Open);
        new Profiles(root).RemoveMarked(); // no longer marked: nothing more is deleted
        Assert.True(profiles.Exists(Ann.Key));
    }

    [Fact]
    public void Remove_OtherAccount_DeletesItsFolderAndKeepsOpenProfile()
    {
        profiles.Enter(Ann, copyLocal: false);
        File.WriteAllText(profiles.DataPath(Ann.Key), "ann");
        profiles.Enter(Bob, copyLocal: false);
        File.WriteAllText(profiles.DataPath(Bob.Key), "bob");

        profiles.Remove(Ann.Key);

        Assert.Equal(Bob.Key, profiles.Open);
        Assert.Equal([Bob], profiles.Accounts);
        Assert.False(profiles.Exists(Ann.Key));
        Assert.False(Directory.Exists(Path.Combine(root, "accounts", Ann.Key)));
        Assert.Equal("bob", File.ReadAllText(profiles.DataPath(Bob.Key)));
    }

    [Fact]
    public void Remove_LockedFolder_RemovesFromListAndDeletesNextStart()
    {
        profiles.Enter(Ann, copyLocal: false);
        File.WriteAllText(profiles.DataPath(Ann.Key), "ann");
        profiles.Enter(Bob, copyLocal: false);

        using (DataLock.TryAcquire(profiles.DataPath(Ann.Key)))
        {
            profiles.Remove(Ann.Key);
            Assert.Equal([Bob], profiles.Accounts);
            Assert.False(profiles.Exists(Ann.Key));
            Assert.Equal(Bob.Key, profiles.Open);
            Assert.Equal("ann", File.ReadAllText(profiles.DataPath(Ann.Key)));
        }

        profiles.RemoveMarked();
        Assert.False(Directory.Exists(Path.Combine(root, "accounts", Ann.Key)));
    }
}
