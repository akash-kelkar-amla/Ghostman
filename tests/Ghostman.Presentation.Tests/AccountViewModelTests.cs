using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>A sign-in moves to its account's own profile (ADR 0034, points 1, 7 and 8, and the 2.3 amendment).</summary>
public class AccountViewModelTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"ghostman-account-{Guid.NewGuid():N}");
    readonly Profiles profiles;
    readonly FakeSignIn signIn = new();
    int restarts;

    public AccountViewModelTests()
    {
        profiles = new(root);
        Directory.CreateDirectory(root);
        File.WriteAllText(profiles.DataPath(null), "{}");
    }

    public void Dispose() => Directory.Delete(root, true);

    readonly FakeSignIn fresh = new() { SubjectOnSignIn = "auth0|2" };
    int unsynced;
    bool? keep = true;
    bool confirmRemove;
    bool confirmRemoveAccount;
    string? removedAccountName;
    string? message;

    string AnnKey => Profiles.Key(signIn.Issuer, "auth0|1");
    string BobKey => Profiles.Key(signIn.Issuer, "auth0|2");

    AccountViewModel Account(string? current = null, Func<bool?>? ask = null) =>
        new(profiles, current, signIn, () => fresh, _ => TestKeys.Fixed)
        {
            AskCopyLocal = () => Task.FromResult((ask ?? (() => true))()),
            AskKeep = () => Task.FromResult(keep),
            ConfirmRemove = _ => Task.FromResult(confirmRemove),
            ConfirmRemoveAccount = name => { removedAccountName = name; return Task.FromResult(confirmRemoveAccount); },
            CountUnsynced = () => unsynced,
            ShowMessage = m => message = m,
            Restart = () => restarts++,
        };

    // An account that is on this device and signed in, as a sign-in earlier would have left it.
    string SignedInAccount(string subject)
    {
        var key = Profiles.Key(signIn.Issuer, subject);
        profiles.Enter(new(key, signIn.Issuer, subject), copyLocal: false);
        File.WriteAllText(profiles.SessionPath(key), subject);
        return key;
    }

    // ---- sign out (ADR 0034, point 9) ----

    [Theory]   // ADR 0077: the account's cookies go with the sign-out, before the restart saves the jar
    [InlineData(true, 1)]
    [InlineData(null, 0)]
    public async Task SignOut_ForgetsTheSession_OnlyWhenItGoesAhead(bool? answer, int expected)
    {
        var ann = SignedInAccount("auth0|1");
        keep = answer;
        var events = new List<string>();
        var account = Account(current: ann);
        account.ForgetSession = () => events.Add("forget");
        account.Restart = () => events.Add("restart");

        await account.SignOutCommand.ExecuteAsync(null);

        Assert.Equal(expected, events.Count(e => e == "forget"));
        if (expected > 0) Assert.Equal(["forget", "restart"], events);
    }

    [Fact]
    public async Task SignOut_Keep_RevokesAndRestartsOnLocalWithTheFolderKept()
    {
        var ann = SignedInAccount("auth0|1");
        var account = Account(current: ann);

        await account.SignOutCommand.ExecuteAsync(null);

        Assert.True(signIn.Revoked);
        Assert.Null(profiles.Open);
        Assert.True(profiles.Exists(ann));
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task SignOut_Remove_NothingUnsynced_MarksTheFolderWithoutAsking()
    {
        var ann = SignedInAccount("auth0|1");
        keep = false;
        var account = Account(current: ann);

        await account.SignOutCommand.ExecuteAsync(null);

        Assert.False(profiles.Exists(ann));
        Assert.Empty(profiles.Accounts);
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task SignOut_Remove_UnsyncedChangesAndNotConfirmed_ChangesNothing()
    {
        var ann = SignedInAccount("auth0|1");
        (keep, unsynced, confirmRemove) = (false, 2, false);
        var account = Account(current: ann);

        await account.SignOutCommand.ExecuteAsync(null);

        Assert.False(signIn.Revoked);
        Assert.Equal(ann, profiles.Open);
        Assert.Equal(0, restarts);
    }

    [Fact]
    public async Task SignOut_Remove_UnsyncedChangesConfirmed_Removes()
    {
        var ann = SignedInAccount("auth0|1");
        (keep, unsynced, confirmRemove) = (false, 2, true);
        var account = Account(current: ann);

        await account.SignOutCommand.ExecuteAsync(null);

        Assert.False(profiles.Exists(ann));
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task SignOut_Cancelled_ChangesNothing()
    {
        var ann = SignedInAccount("auth0|1");
        keep = null;
        var account = Account(current: ann);

        await account.SignOutCommand.ExecuteAsync(null);

        Assert.False(signIn.Revoked);
        Assert.Equal(0, restarts);
    }

    [Fact]
    public void SignOut_LocalProfile_IsNotOffered()
    {
        Assert.False(Account().SignOutCommand.CanExecute(null));
    }

    // ---- switch account and add account (ADR 0034, points 7 and 10) ----

    [Fact]
    public void Choices_ListOtherProfilesAndSayWhichAreSignedOut()
    {
        var ann = SignedInAccount("auth0|1");
        var bob = SignedInAccount("auth0|2");
        File.Delete(profiles.SessionPath(bob));

        var choices = Account(current: ann).Choices;

        Assert.Equal([new AccountChoice(null, "Local only"), new AccountChoice(bob, "auth0|2 (signed out)")], choices);
        Assert.Equal("auth0|1", Account(current: ann).Current);
        Assert.Equal("Local only", Account().Current);
    }

    [Fact]
    public async Task Switch_ToLocal_SelectsItAndRestarts()
    {
        var ann = SignedInAccount("auth0|1");
        var account = Account(current: ann);

        await account.SwitchCommand.ExecuteAsync(new AccountChoice(null, "Local only"));

        Assert.Null(profiles.Open);
        Assert.Equal(1, restarts);
        Assert.Equal("auth0|1", File.ReadAllText(profiles.SessionPath(ann))); // switching is not signing out
    }

    [Fact]
    public async Task Switch_ToSignedInAccount_SelectsItWithoutABrowser()
    {
        var ann = SignedInAccount("auth0|1");
        profiles.Select(null);
        var account = Account();

        await account.SwitchCommand.ExecuteAsync(new AccountChoice(ann, "auth0|1"));

        Assert.Equal(ann, profiles.Open);
        Assert.Null(fresh.Account); // no sign-in was needed
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task Switch_ToSignedOutAccount_SignsInToItWithoutTouchingThisProfilesSession()
    {
        var ann = SignedInAccount("auth0|1");
        var bob = SignedInAccount("auth0|2");
        File.Delete(profiles.SessionPath(bob));
        signIn.Subject = "auth0|1";
        signIn.Account = "ann";
        var account = Account(current: ann);

        await account.SwitchCommand.ExecuteAsync(new AccountChoice(bob, "auth0|2 (signed out)"));

        Assert.Equal(bob, profiles.Open);
        Assert.True(profiles.IsSignedIn(bob));
        Assert.Equal("auth0|1", File.ReadAllText(profiles.SessionPath(ann)));
        Assert.Equal("ann", signIn.Account);
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task AddAccount_NewAccount_AsksAndMovesToIt()
    {
        var asked = 0;
        var account = Account(ask: () => { asked++; return false; });

        await account.AddAccountCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        Assert.Equal(BobKey, profiles.Open);
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task AddAccount_SignInFails_ShowsWhyAndStays()
    {
        fresh.SubjectOnSignIn = null;
        var account = Account();

        await account.AddAccountCommand.ExecuteAsync(null);

        Assert.Contains("did not say which account", message);
        Assert.Null(profiles.Open);
        Assert.Equal(0, restarts);
    }

    // ---- invariant 11 ----

    // Each "start" is what a new process does: open the profile accounts.json names, with the sign-in its folder remembers.
    (MainViewModel Vm, AccountViewModel Account) Start()
    {
        var key = profiles.Open;
        var session = key == null ? null : profiles.SessionPath(key);
        var remembered = session != null && File.Exists(session) ? File.ReadAllText(session) : null;
        var who = new FakeSignIn(remembered) { Subject = remembered };
        var account = new AccountViewModel(profiles, key, who, () => fresh, _ => TestKeys.Fixed)
        {
            AskCopyLocal = () => Task.FromResult<bool?>(false), AskKeep = () => Task.FromResult(keep), Restart = () => restarts++,
        };
        return (new MainViewModel(new JsonAppDataStore(profiles.DataPath(key), TestKeys.Fixed), new RequestExecutor(new HttpClient()), null, who, account), account);
    }

    static string[] Names(MainViewModel vm) => vm.Collections.Items.Select(c => c.Name).Order().ToArray();

    static void Add(MainViewModel vm, string name)
    {
        vm.Collections.Items.Add(new Collection { Name = name });
        vm.Persist();
    }

    [Fact]
    public async Task I11_AfterSignOutAndSwitch_NothingOfOneProfileIsVisibleInAnother()
    {
        File.Delete(profiles.DataPath(null));
        var local = Start();
        Add(local.Vm, "local");

        // Sign in as Ann from the local profile, starting empty.
        fresh.SubjectOnSignIn = "auth0|ann";
        await local.Account.AddAccountCommand.ExecuteAsync(null);
        var ann = Start();
        Assert.Empty(Names(ann.Vm));
        Add(ann.Vm, "ann");

        // Ann signs out and keeps her data: the local profile has none of it.
        keep = true;
        await ann.Account.SignOutCommand.ExecuteAsync(null);
        Assert.Equal(["local"], Names(Start().Vm));

        // Bob signs in from the local profile: none of Ann's data and none of the local data.
        fresh.SubjectOnSignIn = "auth0|bob";
        await Start().Account.AddAccountCommand.ExecuteAsync(null);
        var bob = Start();
        Assert.Empty(Names(bob.Vm));
        Add(bob.Vm, "bob");

        // Bob switches to Ann, who is signed out: it takes her sign-in, and she sees only her own data.
        fresh.SubjectOnSignIn = "auth0|ann";
        await bob.Account.SwitchCommand.ExecuteAsync(bob.Account.Choices.Single(c => c.Key == Profiles.Key(signIn.Issuer, "auth0|ann")));
        var annAgain = Start();
        Assert.Equal(["ann"], Names(annAgain.Vm));
        Assert.True(annAgain.Vm.Sharing.Membership.IsSignedIn);

        // Back to Bob: still signed in, his data only.
        await annAgain.Account.SwitchCommand.ExecuteAsync(annAgain.Account.Choices.Single(c => c.Key == Profiles.Key(signIn.Issuer, "auth0|bob")));
        var bobAgain = Start();
        Assert.Equal(["bob"], Names(bobAgain.Vm));
        Assert.True(bobAgain.Vm.Sharing.Membership.IsSignedIn);
        Assert.Equal(["local"], LocalNames());
    }

    string[] LocalNames()
    {
        profiles.Select(null);
        return Names(Start().Vm);
    }

    [Fact]
    public async Task SignedIn_FromLocalProfile_MovesToTheAccountAndRestarts()
    {
        var account = Account(ask: () => true);
        await signIn.SignInAsync();

        Assert.True(await account.SignedIn());

        Assert.Equal(AnnKey, profiles.Open);
        Assert.Equal("{}", File.ReadAllText(profiles.DataPath(AnnKey))); // copied
        Assert.Equal([profiles.SessionPath(AnnKey)], signIn.Remembered);
        Assert.Null(signIn.Account); // the local profile keeps nothing of the account
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task SignedIn_StartEmpty_CreatesAnEmptyAccount()
    {
        var account = Account(ask: () => false);
        await signIn.SignInAsync();

        await account.SignedIn();

        Assert.False(File.Exists(profiles.DataPath(AnnKey)));
        Assert.True(profiles.Exists(AnnKey));
    }

    [Fact]
    public async Task SignedIn_Cancelled_StaysLocalAndSignedOut()
    {
        var account = Account(ask: () => null);
        await signIn.SignInAsync();

        Assert.True(await account.SignedIn());

        Assert.False(profiles.Exists(AnnKey));
        Assert.Null(profiles.Open);
        Assert.Null(signIn.Account);
        Assert.Empty(signIn.Remembered);
        Assert.Equal(0, restarts);
    }

    [Fact]
    public async Task SignedIn_AccountAlreadyOnThisDevice_DoesNotAsk()
    {
        profiles.Enter(new(AnnKey, signIn.Issuer, "ann"), copyLocal: false);
        File.WriteAllText(profiles.DataPath(AnnKey), "ann's own");
        var account = Account(ask: () => throw new InvalidOperationException("asked"));
        await signIn.SignInAsync();

        Assert.True(await account.SignedIn());

        Assert.Equal("ann's own", File.ReadAllText(profiles.DataPath(AnnKey)));
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task SignedIn_SameAccountAgain_StaysHere()
    {
        var account = Account(current: AnnKey);
        await signIn.SignInAsync();

        Assert.False(await account.SignedIn());

        Assert.Equal("someone@x.com", signIn.Account);
        Assert.Equal(0, restarts);
    }

    [Fact]
    public async Task SignedIn_AnotherAccountFromAnAccountProfile_MovesToThatAccount()
    {
        var account = Account(current: Profiles.Key(signIn.Issuer, "auth0|2"));
        await signIn.SignInAsync();

        Assert.True(await account.SignedIn());

        Assert.Equal(AnnKey, profiles.Open);
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task SignedIn_IssuerNamesNoSubject_FailsAndSignsOut()
    {
        signIn.SubjectOnSignIn = null;
        var account = Account();
        await signIn.SignInAsync();

        await Assert.ThrowsAsync<SignInFailedException>(() => account.SignedIn());

        Assert.Null(signIn.Account);
        Assert.Null(profiles.Open);
    }

    [Fact]
    public void Constructor_RememberedSessionOfAnotherAccount_IsNotUsed()
    {
        signIn.Subject = "auth0|1";

        Account(current: Profiles.Key(signIn.Issuer, "auth0|2"));

        Assert.Null(signIn.Subject);
    }

    [Fact]
    public async Task SignInCommand_MovingAway_DoesNotSyncHere()
    {
        var client = new CountingClient();
        var vm = new MainViewModel(new MemStore(new AppData()), new RequestExecutor(new HttpClient()), client, signIn, Account());

        await vm.Sharing.Membership.SignInCommand.ExecuteAsync(null);

        Assert.Equal(1, restarts);
        Assert.Equal(0, client.Calls);
    }

    // The window's 5 s sync timer keeps ticking while the copy question is open; the local profile must not sync with the account's token.
    [Fact]
    public async Task SignInCommand_SyncTicksWhileAskingCopy_DoesNotSyncHere()
    {
        var client = new CountingClient();
        var account = Account();
        var vm = new MainViewModel(new MemStore(new AppData()), new RequestExecutor(new HttpClient()), client, signIn, account);
        account.AskCopyLocal = async () => { await vm.Sharing.SyncAsync(); return true; };

        await vm.Sharing.Membership.SignInCommand.ExecuteAsync(null);

        Assert.Equal(0, client.Calls);
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task TeamsSignInCommand_MovingAway_DoesNotSyncHere()
    {
        var client = new CountingClient();
        var account = Account(ask: () => false);
        var vm = new MainViewModel(new MemStore(new AppData()), new RequestExecutor(new HttpClient()), client, signIn, account);

        await vm.Sharing.Teams.SignInCommand.ExecuteAsync(null);

        Assert.Equal(1, restarts);
        Assert.Equal(0, client.Calls);
        Assert.False(File.Exists(profiles.DataPath(AnnKey)));
    }

    [Fact]
    public async Task TeamsSignInCommand_SyncTicksWhileAskingCopy_DoesNotSyncHere()
    {
        var client = new CountingClient();
        var account = Account();
        var vm = new MainViewModel(new MemStore(new AppData()), new RequestExecutor(new HttpClient()), client, signIn, account);
        account.AskCopyLocal = async () => { await vm.Sharing.SyncAsync(); return false; };

        await vm.Sharing.Teams.SignInCommand.ExecuteAsync(null);

        Assert.Equal(0, client.Calls);
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task TeamsSignInCommand_Cancelled_StaysLocalAndDoesNotSync()
    {
        var client = new CountingClient();
        var account = Account(ask: () => null);
        var vm = new MainViewModel(new MemStore(new AppData()), new RequestExecutor(new HttpClient()), client, signIn, account);

        await vm.Sharing.Teams.SignInCommand.ExecuteAsync(null);

        Assert.Equal(0, restarts);
        Assert.Equal(0, client.Calls);
        Assert.False(vm.Sharing.Teams.IsSignedIn);
        Assert.Empty(profiles.Accounts);
    }

    [Fact]
    public async Task ExportAccount_when_cancelled_does_not_call_client_or_write_file()
    {
        var client = new CountingClient();
        var who = new FakeSignIn("user@x.com") { Subject = "s1" };
        var account = new AccountViewModel(profiles, "k1", who, () => fresh, _ => TestKeys.Fixed, client)
        {
            AskExportAccountPath = () => Task.FromResult<string?>(null),
        };

        await account.ExportAccountCommand.ExecuteAsync(null);

        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task ExportAccount_when_path_provided_exports_and_writes_file()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"ghostman-export-{Guid.NewGuid():N}.json");
        try
        {
            var client = new CountingClient();
            var who = new FakeSignIn("user@x.com") { Subject = "s1" };
            var account = new AccountViewModel(profiles, "k1", who, () => fresh, _ => TestKeys.Fixed, client)
            {
                AskExportAccountPath = () => Task.FromResult<string?>(tempFile),
            };

            await account.ExportAccountCommand.ExecuteAsync(null);

            Assert.Equal(1, client.Calls);
            Assert.True(File.Exists(tempFile));
            Assert.Equal("{\"collections\":[]}", File.ReadAllText(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task DeleteAccount_when_cancelled_does_not_delete_or_sign_out()
    {
        var client = new CountingClient();
        var who = new FakeSignIn("user@x.com") { Subject = "s1" };
        var account = new AccountViewModel(profiles, "k1", who, () => fresh, _ => TestKeys.Fixed, client)
        {
            ConfirmDeleteAccount = () => Task.FromResult(false),
            Restart = () => restarts++,
        };

        await account.DeleteAccountCommand.ExecuteAsync(null);

        Assert.Equal(0, client.Calls);
        Assert.False(who.Revoked);
        Assert.Equal(0, restarts);
    }

    [Fact]
    public async Task DeleteAccount_when_confirmed_calls_delete_and_cleans_up_profile()
    {
        var client = new CountingClient();
        var who = new FakeSignIn("user@x.com") { Subject = "s1" };
        profiles.Enter(new("k1", who.Issuer, "user@x.com"), false);
        Assert.True(profiles.Exists("k1"));

        var account = new AccountViewModel(profiles, "k1", who, () => fresh, _ => TestKeys.Fixed, client)
        {
            ConfirmDeleteAccount = () => Task.FromResult(true),
            Restart = () => restarts++,
        };

        await account.DeleteAccountCommand.ExecuteAsync(null);

        Assert.Equal(1, client.Calls);
        Assert.True(who.Revoked);
        Assert.False(profiles.Exists("k1"));
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task AddAccount_SameAccount_DoesNotRestart()
    {
        var key = Profiles.Key(signIn.Issuer, "auth0|ann");
        profiles.Enter(new(key, signIn.Issuer, "ann@example.com"), false);
        var account = new AccountViewModel(profiles, key, signIn, () => fresh, _ => TestKeys.Fixed)
        {
            Restart = () => restarts++,
        };
        fresh.SubjectOnSignIn = "auth0|ann";

        await account.AddAccountCommand.ExecuteAsync(null);

        Assert.Equal(0, restarts);
        Assert.Null(fresh.Account);
    }

    [Fact]
    public async Task RemoveAccount_Confirmed_RemovesAccountWithoutRestartingOrAffectingCurrent()
    {
        var ann = SignedInAccount("auth0|1");
        var bob = SignedInAccount("auth0|2");
        profiles.Select(ann);
        confirmRemoveAccount = true;
        var account = Account(current: ann);

        await account.RemoveAccountCommand.ExecuteAsync(new AccountChoice(bob, "auth0|2"));

        Assert.Equal("auth0|2", removedAccountName);
        Assert.False(profiles.Exists(bob));
        Assert.DoesNotContain(account.Choices, c => c.Key == bob);
        Assert.Equal(ann, profiles.Open);
        Assert.True(profiles.Exists(ann));
        Assert.Equal(0, restarts);
    }

    [Fact]
    public async Task RemoveAccount_Cancelled_LeavesAccountListedAndIntact()
    {
        var ann = SignedInAccount("auth0|1");
        var bob = SignedInAccount("auth0|2");
        profiles.Select(ann);
        confirmRemoveAccount = false;
        var account = Account(current: ann);

        await account.RemoveAccountCommand.ExecuteAsync(new AccountChoice(bob, "auth0|2 (signed out)"));

        Assert.Equal("auth0|2", removedAccountName);
        Assert.True(profiles.Exists(bob));
        Assert.Contains(account.Choices, c => c.Key == bob);
        Assert.Equal(0, restarts);
    }

    [Fact]
    public void RemoveAccount_LocalOrCurrent_CannotExecute()
    {
        var ann = SignedInAccount("auth0|1");
        var account = Account(current: ann);

        Assert.False(account.RemoveAccountCommand.CanExecute(new AccountChoice(null, "Local only")));
        Assert.False(account.RemoveAccountCommand.CanExecute(new AccountChoice(ann, "auth0|1")));
    }

    sealed class CountingClient : ISharingClient
    {
        public int Calls;
        Task<T> Count<T>() { Calls++; return Task.FromException<T>(new InvalidOperationException("no server in this test")); }
        public Task<string> CreateAsync(string name) => Count<string>();
        public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() => Count<IReadOnlyList<SharedCollectionInfo>>();
        public Task InviteAsync(string collectionId, string email) => Count<int>();
        public Task<IReadOnlyList<Member>> MembersAsync(string collectionId) => Count<IReadOnlyList<Member>>();
        public Task RemoveMemberAsync(string collectionId, string email) => Count<int>();
        public Task DeleteAsync(string collectionId) => Count<int>();
        public Task<IReadOnlyList<Invitation>> InvitationsAsync() => Count<IReadOnlyList<Invitation>>();
        public Task AcceptAsync(string collectionId) => Count<int>();
        public Task DeclineAsync(string collectionId) => Count<int>();
        public Task<ChangeSet> PullAsync(string collectionId, long since) => Count<ChangeSet>();
        public Task<PushResult> PushAsync(string collectionId, IReadOnlyList<ItemChange> changes, string key) => Count<PushResult>();
        public Task<PushResult?> ReceiptAsync(string collectionId, string key) => Count<PushResult?>();
        public Task<string> ExportAccountAsync() { Calls++; return Task.FromResult("{\"collections\":[]}"); }
        public Task DeleteAccountAsync() { Calls++; return Task.CompletedTask; }
    }
}
