using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;

namespace Ghostman.ViewModels;

/// <summary>
/// Which profile this window works on and how a sign-in moves to its account's own profile (ADR 0034): the local
/// profile is never signed in, and an account's data lives in its own folder. Moving is a restart.
/// </summary>
public class AccountViewModel
{
    readonly Profiles profiles;
    readonly string? current;
    readonly ISignIn signIn;
    readonly Func<string, IDeviceKeyStore> keysFor;

    /// <param name="current">The open account's folder key; null for the local profile.</param>
    /// <param name="keysFor">The device key store for a key file path.</param>
    public AccountViewModel(Profiles profiles, string? current, ISignIn signIn, Func<string, IDeviceKeyStore> keysFor)
    {
        (this.profiles, this.current, this.signIn, this.keysFor) = (profiles, current, signIn, keysFor);
        // A remembered sign-in that is not this profile's account (a crash while moving) is not used here.
        if (signIn.Subject is { } subject && Profiles.Key(signIn.Issuer, subject) != current) signIn.SignOut();
    }

    /// <summary>On an account's first sign-in on this device: start with a copy of the local data (true), empty (false), or cancel (null). Set by the view.</summary>
    public Func<bool?> AskCopyLocal { get; set; } = () => false;

    /// <summary>Closes the window and starts the app again on the profile <c>accounts.json</c> names. Set by the front end.</summary>
    public Action Restart { get; set; } = () => { };

    /// <summary>
    /// Called after a sign-in. Returns true when this window is done with it: the app is restarting on the account's
    /// profile, or the user cancelled. False when the sign-in belongs here (the same account signed in again).
    /// </summary>
    public bool SignedIn()
    {
        if (signIn.Subject is not { } subject)
        {
            signIn.SignOut();
            throw new SignInFailedException("The sign-in service did not say which account this is.");
        }
        var key = Profiles.Key(signIn.Issuer, subject);
        if (key == current) return false;

        var copy = false;
        if (!profiles.Exists(key))
        {
            if (AskCopyLocal() is not { } answer) { signIn.SignOut(); return true; }
            copy = answer;
        }
        profiles.Enter(new(key, signIn.Issuer, signIn.Account ?? subject), copy);
        signIn.Remember(profiles.SessionPath(key), keysFor(profiles.DataPath(key) + ".key"));
        signIn.SignOut(); // this profile keeps nothing of the account
        Restart();
        return true;
    }
}
