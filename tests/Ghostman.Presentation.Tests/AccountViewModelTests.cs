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

    string AnnKey => Profiles.Key(signIn.Issuer, "auth0|1");

    AccountViewModel Account(string? current = null, Func<bool?>? ask = null) =>
        new(profiles, current, signIn, _ => TestKeys.Fixed) { AskCopyLocal = ask ?? (() => true), Restart = () => restarts++ };

    [Fact]
    public async Task SignedIn_FromLocalProfile_MovesToTheAccountAndRestarts()
    {
        var account = Account(ask: () => true);
        await signIn.SignInAsync();

        Assert.True(account.SignedIn());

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

        account.SignedIn();

        Assert.False(File.Exists(profiles.DataPath(AnnKey)));
        Assert.True(profiles.Exists(AnnKey));
    }

    [Fact]
    public async Task SignedIn_Cancelled_StaysLocalAndSignedOut()
    {
        var account = Account(ask: () => null);
        await signIn.SignInAsync();

        Assert.True(account.SignedIn());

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

        Assert.True(account.SignedIn());

        Assert.Equal("ann's own", File.ReadAllText(profiles.DataPath(AnnKey)));
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task SignedIn_SameAccountAgain_StaysHere()
    {
        var account = Account(current: AnnKey);
        await signIn.SignInAsync();

        Assert.False(account.SignedIn());

        Assert.Equal("someone@x.com", signIn.Account);
        Assert.Equal(0, restarts);
    }

    [Fact]
    public async Task SignedIn_AnotherAccountFromAnAccountProfile_MovesToThatAccount()
    {
        var account = Account(current: Profiles.Key(signIn.Issuer, "auth0|2"));
        await signIn.SignInAsync();

        Assert.True(account.SignedIn());

        Assert.Equal(AnnKey, profiles.Open);
        Assert.Equal(1, restarts);
    }

    [Fact]
    public async Task SignedIn_IssuerNamesNoSubject_FailsAndSignsOut()
    {
        signIn.SubjectOnSignIn = null;
        var account = Account();
        await signIn.SignInAsync();

        Assert.Throws<SignInFailedException>(() => account.SignedIn());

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

        await vm.Sharing.SignInCommand.ExecuteAsync(null);

        Assert.Equal(1, restarts);
        Assert.Equal(0, client.Calls);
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
        public Task<PushResult> PushAsync(string collectionId, IReadOnlyList<ItemChange> changes) => Count<PushResult>();
    }
}
