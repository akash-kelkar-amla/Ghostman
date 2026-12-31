# Self-hosting the sharing and sync server

Ghostman has a hosted service built in (ADRs 0033 and 0070), so **Sign in** in the **Account** menu works without any setup. Follow this page only if you want to run your own `Ghostman.Server`. To deploy it on Azure, see the [Azure runbook](deploy/azure.md).

You need:

- an OpenID Connect sign-in service, such as Microsoft Entra ID or Auth0
- an HTTPS address for the server
- PostgreSQL 16 or later (optional: without it, the server keeps its data in a JSON file)

The server also serves `/legal/terms` and `/legal/privacy`, which the sign-in flow links to.

## 1. Register the apps with your sign-in service

### Microsoft Entra ID

1. **API app registration** (single tenant): expose an API with a scope such as `access_as_user`, set `accessTokenAcceptedVersion` to `2` in its manifest, and make sure tokens carry `preferred_username` (default) or an `email` claim.
2. **Desktop app registration**: add the "Mobile and desktop" platform with redirect URI `http://localhost`, and permission to the API's scope.

### Any other OpenID Connect issuer

Register a public client with PKCE and these callback addresses:

- `http://127.0.0.1:17823/callback`
- `http://127.0.0.1:27823/callback`
- `http://127.0.0.1:37823/callback`

## 2. Configure and run the server

Settings are environment variables. For one Entra tenant, set these two and start the server behind HTTPS:

```bash
Auth__Authority=https://login.microsoftonline.com/<tenant-id>/v2.0
Auth__Audience=<API application id URI or client id>
```

```bash
dotnet run --project src/Ghostman.Server
```

The shipped `appsettings.json` trusts no issuer, so outside Development the server refuses to start until one is set. `dotnet run` uses the Development environment (`launchSettings.json`), whose `appsettings.Development.json` trusts the development Auth0 tenant and is left out of published builds.

### Sign-in settings

| Setting | Meaning |
|---|---|
| `Auth__Authority`, `Auth__Audience` | A single Entra tenant and the audience its tokens must carry |
| `Auth__Scope` | Optional, e.g. `access_as_user`: tokens without it are refused |

To trust other or several issuers (ADR 0033), use a numbered list in place of `Auth__Authority`: `Auth__Issuers__0__…`, `Auth__Issuers__1__…` and so on.

| Setting | Default | Meaning |
|---|---|---|
| `Auth__Issuers__<n>__Issuer` | required | The issuer, exactly as tokens name it |
| `Auth__Issuers__<n>__Audience` | required | The audience its tokens must carry |
| `Auth__Issuers__<n>__SubjectClaim` | `sub` | The claim that identifies the user |
| `Auth__Issuers__<n>__EmailClaim` | `email` | Several names may be given, separated by spaces: the first present wins |
| `Auth__Issuers__<n>__EmailVerifiedClaim` | `email_verified` | Empty trusts the issuer's addresses |

Tokens from any other issuer are refused. A user is the issuer plus the subject, so the same person through two issuers is two users.

**Moving from `Auth__Authority` to the list:** keep the Entra tenant as `Auth__Issuers__0` with `SubjectClaim` `oid`, `EmailClaim` `email preferred_username` and an empty `EmailVerifiedClaim`. Members who had already signed in are bound to that first issuer when the store loads.

### Storage settings

| Setting | Default | Meaning |
|---|---|---|
| `Data__ConnectionString` | none | PostgreSQL connection string (ADR 0046). The server creates and upgrades its tables at startup |
| `Data__Path` | `data/shared.json` | The JSON file, used when there is no connection string |
| `Data__MaxRequestBytes` | 5 MB | Largest request, with its saved responses |
| `Data__MaxCollectionBytes` | 50 MB | Largest collection |
| `Data__MaxStoreBytes` | 1 GB | Largest store in all |

A push over a cap is refused with a message saying which one; deletes always go through. The JSON store (`src/Ghostman.Server/data/`) is git-ignored, and `backup` files are written owner-only (0600) on Linux and macOS.

### Invite emails (optional)

Set at least `Email__SmtpHost` and `Email__FromAddress` to send team invites by email.

| Setting | Default |
|---|---|
| `Email__SmtpHost`, `Email__FromAddress` | none |
| `Email__SmtpPort` | `587` |
| `Email__UseSsl` | `true` |
| `Email__Username`, `Email__Password` | none |
| `Email__FromName` | `Ghostman` |

An invite goes to an address. The signed-in user whose verified address matches accepts it, which binds the seat to that user: from then on only that user has it, even if their address changes. Members who had signed in before keep their seats; invites nobody had used yet need accepting.

## 3. Point the app at your server

Create `%APPDATA%\Ghostman\sharing.json`, or point `GHOSTMAN_SHARING` at a file. `server` must be `https://` (plain `http://` only for `localhost`), otherwise sharing stays off.

With Entra ID:

```json
{
  "server": "https://ghostman.example.com",
  "tenantId": "<tenant-id>",
  "clientId": "<desktop app client id>",
  "scope": "api://<api-client-id>/access_as_user"
}
```

With any other issuer (`audience` only if the issuer needs one):

```json
{
  "server": "https://ghostman.example.com",
  "issuer": "https://login.example.com/",
  "clientId": "<desktop app client id>",
  "scope": "<api scope>",
  "audience": "<api identifier>"
}
```

Then open the **Account** menu in the top bar and click **Sign in** once. The sign-in is remembered in `session.json` next to `data.json`, encrypted for this OS user (ADRs 0034 and 0063), and renewed silently until the sign-in service ends it.
