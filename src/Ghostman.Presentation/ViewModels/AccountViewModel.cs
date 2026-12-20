using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;

namespace Ghostman.ViewModels;

/// <summary>A profile the account menu can switch to; <see cref="Key"/> null is the local profile.</summary>
public record AccountChoice(string? Key, string Label)
{
    public override string ToString() => Label; // what a menu item and a screen reader show
}

/// <summary>
/// Which profile this window works on and how to move between profiles (ADR 0034): the local profile is never
/// signed in, an account's data lives in its own folder, and every move (sign in, sign out, switch) is a restart.
/// </summary>
public class AccountViewModel
{
    readonly Profiles profiles;
    readonly string? current;
    readonly ISignIn signIn;
    readonly Func<ISignIn> freshSignIn;
    readonly Func<string, IDeviceKeyStore> keysFor;
    readonly ISharingClient? client;
    readonly IFileSystem fileSystem;

    /// <param name="current">The open account's folder key; null for the local profile.</param>
    /// <param name="signIn">This profile's sign-in.</param>
    /// <param name="freshSignIn">A new sign-in remembered nowhere, for adding or switching to another account without touching this profile's session.</param>
    /// <param name="keysFor">The device key store for a key file path.</param>
    /// <param name="client">The sync client for account-level actions (export, delete).</param>
    /// <param name="fileSystem">Filesystem boundary for writing exported account data.</param>
    public AccountViewModel(Profiles profiles, string? current, ISignIn signIn, Func<ISignIn> freshSignIn, Func<string, IDeviceKeyStore> keysFor, ISharingClient? client = null, IFileSystem? fileSystem = null)
    {
        (this.profiles, this.current, this.signIn, this.freshSignIn, this.keysFor, this.client) = (profiles, current, signIn, freshSignIn, keysFor, client);
        this.fileSystem = fileSystem ?? PhysicalFileSystem.Instance;
        // A remembered sign-in that is not this profile's account (a crash while moving) is not used here.
        if (signIn.Subject is { } subject && Profiles.Key(signIn.Issuer, subject) != current) signIn.SignOut();
        SwitchCommand = new(o => o is AccountChoice c ? Switch(c) : Task.CompletedTask, o => o is AccountChoice);
        RemoveAccountCommand = new(o => o is AccountChoice c ? RemoveAccount(c) : Task.CompletedTask, o => o is AccountChoice { Key: not null } c && c.Key != current);
        AddAccountCommand = new(() => SignInElsewhere());
        SignOutCommand = new(SignOut, () => current != null);
        ExportAccountCommand = new(ExportAccount, () => current != null);
        DeleteAccountCommand = new(DeleteAccount, () => current != null);
    }

    // The questions are async (ADR 0059, amendment 2): they come in the middle of a sign-in or sign-out, which a front end
    // whose dialogs do not block (Avalonia) cannot answer by running the command again.

    /// <summary>On an account's first sign-in on this device: start with a copy of the local data (true), empty (false), or cancel (null). Set by the view.</summary>
    public Func<Task<bool?>> AskCopyLocal { get; set; } = () => Task.FromResult<bool?>(false);

    /// <summary>Signing out: keep this account's data on this device (true), remove it (false), or cancel (null). Set by the view.</summary>
    public Func<Task<bool?>> AskKeep { get; set; } = () => Task.FromResult<bool?>(null);

    /// <summary>Removing an account's data with this many changes not yet synced: go ahead (true) or not. Set by the view.</summary>
    public Func<int, Task<bool>> ConfirmRemove { get; set; } = _ => Task.FromResult(false);

    /// <summary>Removing another account added on this device: go ahead (true) or not. Set by the view.</summary>
    public Func<string, Task<bool>> ConfirmRemoveAccount { get; set; } = _ => Task.FromResult(false);

    /// <summary>Picks a file path to save the exported account data. Null/empty cancels. Set by the view.</summary>
    public Func<Task<string?>> AskExportAccountPath { get; set; } = () => Task.FromResult<string?>(null);

    /// <summary>Confirms deleting the account permanently from the server and this computer. Set by the view.</summary>
    public Func<Task<bool>> ConfirmDeleteAccount { get; set; } = () => Task.FromResult(false);

    /// <summary>Changes made here that the server does not have yet. Set by <see cref="MainViewModel"/>.</summary>
    public Func<int> CountUnsynced { get; set; } = () => 0;

    /// <summary>Shows a message (a failed sign-in). Set by the view.</summary>
    public Action<string> ShowMessage { get; set; } = _ => { };

    /// <summary>Closes the window and starts the app again on the profile <c>accounts.json</c> names. Set by the front end.</summary>
    public Action Restart { get; set; } = () => { };

    /// <summary>Forgets what the session left on this device (the cookie jar, ADR 0077) before signing out. Set by <see cref="MainViewModel"/>.</summary>
    public Action ForgetSession { get; set; } = () => { };

    public bool IsAccount => current != null;

    /// <summary>The open profile as the account menu shows it.</summary>
    public string Current => current == null ? "Local only" : profiles.Accounts.FirstOrDefault(a => a.Key == current)?.Account ?? "Account";

    /// <summary>The other profiles on this device; a signed-out account opens by signing in to it again.</summary>
    public IReadOnlyList<AccountChoice> Choices =>
        (current == null ? [] : new[] { new AccountChoice(null, "Local only") })
        .Concat(profiles.Accounts.Where(a => a.Key != current)
            .Select(a => new AccountChoice(a.Key, profiles.IsSignedIn(a.Key) ? a.Account : $"{a.Account} (signed out)")))
        .ToList();

    public AsyncRelayCommand<object?> SwitchCommand { get; }
    public AsyncRelayCommand<object?> RemoveAccountCommand { get; }
    public AsyncRelayCommand AddAccountCommand { get; }
    public AsyncRelayCommand SignOutCommand { get; }
    public AsyncRelayCommand ExportAccountCommand { get; }
    public AsyncRelayCommand DeleteAccountCommand { get; }

    /// <summary>
    /// Called after this profile's sign-in. Returns true when this window is done with it: the app is restarting on the
    /// account's profile, or the user cancelled. False when the sign-in belongs here (the same account signed in again).
    /// </summary>
    public Task<bool> SignedIn() => MoveTo(signIn);

    // Switch account (ADR 0034, point 10): unsaved tab edits are saved by the close that restarts.
    Task Switch(AccountChoice choice)
    {
        if (choice.Key != null && !profiles.IsSignedIn(choice.Key)) return SignInElsewhere();
        profiles.Select(choice.Key);
        Restart();
        return Task.CompletedTask;
    }

    // Remove another account added on this device (leaves the current profile and local data untouched).
    async Task RemoveAccount(AccountChoice choice)
    {
        if (choice.Key is not { } key || key == current) return;
        var name = profiles.Accounts.FirstOrDefault(a => a.Key == key)?.Account ?? choice.Label;
        if (!await ConfirmRemoveAccount(name)) return;
        profiles.Remove(key);
    }

    // Add account, or open a signed-out one: a sign-in of its own, so this profile's session is never overwritten.
    async Task SignInElsewhere()
    {
        var other = freshSignIn();
        try
        {
            await other.SignInAsync();
            await MoveTo(other);
        }
        catch (Exception e) when (e is SignInFailedException or HttpRequestException or IOException or UnauthorizedAccessException)
        {
            other.SignOut();
            ShowMessage($"Sign-in failed: {e.Message}");
        }
    }

    async Task<bool> MoveTo(ISignIn who)
    {
        if (who.Subject is not { } subject)
        {
            who.SignOut();
            throw new SignInFailedException("The sign-in service did not say which account this is.");
        }
        var key = Profiles.Key(who.Issuer, subject);
        if (key == current)
        {
            if (who != signIn) who.SignOut();
            return false;
        }

        var copy = false;
        if (!profiles.Exists(key))
        {
            if (await AskCopyLocal() is not { } answer) { who.SignOut(); return true; }
            copy = answer;
        }
        profiles.Enter(new(key, who.Issuer, who.Account ?? subject), copy);
        who.Remember(profiles.SessionPath(key), keysFor(profiles.DataPath(key) + ".key"));
        who.SignOut(); // the profile it was made in keeps nothing of the account
        Restart();
        return true;
    }

    // Sign out (ADR 0034, point 9): keep or remove this account's data, revoke at the issuer, restart on the local profile.
    async Task SignOut()
    {
        if (await AskKeep() is not { } keep) return;
        if (!keep && CountUnsynced() is var unsynced and > 0 && !await ConfirmRemove(unsynced)) return;
        await signIn.SignOutAsync();
        profiles.Leave(current!, remove: !keep);
        ForgetSession();
        Restart();
    }

    async Task ExportAccount()
    {
        if (client == null || current == null) return;
        var path = await AskExportAccountPath();
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var json = await client.ExportAccountAsync();
            await fileSystem.WriteAllTextAsync(path, json);
            ShowMessage("Account data exported successfully.");
        }
        catch (Exception e)
        {
            ShowMessage($"Export failed: {e.Message}");
        }
    }

    async Task DeleteAccount()
    {
        if (current == null) return;
        if (!await ConfirmDeleteAccount()) return;
        try
        {
            if (client != null) await client.DeleteAccountAsync();
            await signIn.SignOutAsync();
            profiles.Leave(current, remove: true);
            ForgetSession();
            Restart();
        }
        catch (Exception e)
        {
            ShowMessage($"Delete account failed: {e.Message}");
        }
    }
}
