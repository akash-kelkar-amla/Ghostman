using Ghostman.Core.Sharing;
using Microsoft.Identity.Client;

namespace Ghostman.Sharing;

/// <summary>
/// Entra sign-in through the system browser (MSAL). The token cache lives in memory, so the user signs in
/// once per launch. ponytail: persist the cache (Microsoft.Identity.Client.Extensions.Msal) if that gets tedious.
/// </summary>
public class EntraSignIn : ISignIn
{
    readonly IPublicClientApplication app;
    readonly string[] scopes;
    IAccount? account;

    public EntraSignIn(SharingConfig config)
    {
        scopes = [config.Scope];
        app = PublicClientApplicationBuilder.Create(config.ClientId)
            .WithAuthority($"https://login.microsoftonline.com/{config.TenantId}")
            .WithRedirectUri("http://localhost")
            .Build();
    }

    public string? Account => account?.Username;

    public async Task SignInAsync() => account = (await app.AcquireTokenInteractive(scopes).ExecuteAsync()).Account;

    public async Task<string> TokenAsync()
    {
        if (account == null) throw new NotSignedInException();
        try { return (await app.AcquireTokenSilent(scopes, account).ExecuteAsync()).AccessToken; }
        catch (MsalUiRequiredException) { account = null; throw new NotSignedInException(); }
    }
}
