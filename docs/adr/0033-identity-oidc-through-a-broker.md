# ADR 0033: Identity is generic OpenID Connect; the hosted service signs in through one bought broker

Status: accepted (plan steps 2.1, 2.2, 2.4, 2.5; answers plan questions Q1 and Q2)

## Context
ADR 0027 decided the direction: generic OpenID Connect, a user keyed on issuer and subject, no Ghostman-owned
passwords. Two questions were left to the owner and were answered on 2026-11-12:
- **Q1, who issues the tokens of the hosted service:** a bought broker, **Auth0**, offering Microsoft, Google and
  GitHub sign-in.
- **Q2, existing self-hosted Entra deployments:** the server **stays runnable by anyone but is unsupported**.

What exists today:
- The app signs in with MSAL (`Ghostman.App/Sharing/EntraSignIn`), one Entra tenant, token cache in memory, so
  the user signs in on every launch. MSAL is the only NuGet package in `src/Ghostman.App`.
- Sharing is switched on by a hand-written `sharing.json` (`Server`, `TenantId`, `ClientId`, `Scope`).
- The server trusts one authority (`Auth:Authority`), reads Entra's `oid` and `email` claims, and finds a member
  **by email address**, pinning the `oid` the first time that address signs in (`SharedStore.Find`). A member
  whose address changes at the provider loses their seat, and an invite takes effect without the invited person
  doing anything (#65).

Constraints: `Ghostman.Core` has no packages and runs on three operating systems; local-only use makes no
network call (plan principle 1); the server must not depend on which broker stands in front of it.

## Decision
1. **The hosted service has exactly one issuer: an Auth0 tenant.** Microsoft, Google and GitHub are connections
   inside it. Ghostman code never talks to those providers and holds no client secret (the desktop app is a
   public client). Adding or removing a provider is broker configuration, not a release.
2. **The issuer is the tenant's own Auth0 host name** (`https://<tenant>.auth0.com/`), by the owner's answer
   to Q8 on 2026-11-12. Nothing to buy and usable at once. The issuer string is half of every user key, so
   moving to a domain of our own later is a migration of every user (see Trade-offs); that choice is looked at
   once more before the service is opened to the public (plan section 10, gates).
3. **The client is written once, in Core, against the standard only**: `OidcSignIn : ISignIn`.
   - Reads the issuer's discovery document; authorization code with PKCE (S256) and `state`; the system browser
     is opened through a delegate the front end sets; the answer comes back to a loopback listener on
     `127.0.0.1`.
   - It asks for `openid`, `offline_access`, the configured scope and, when configured, an `audience`. Nothing in
     it names Auth0 or Entra.
   - Standard library only (`HttpClient`, `System.Security.Cryptography`, a socket listener). MSAL is removed,
     and with it the last package in `src/Ghostman.App`.
4. **The loopback redirect uses a short fixed list of ports**, tried in order, each registered at the broker as
   `http://127.0.0.1:<port>/callback`. RFC 8252 says any port must be accepted, but Auth0 has matched the
   callback URL exactly, port included. If all listed ports are taken, sign-in fails with a message that says
   so. Step 2.1 starts by checking this against the real tenant; if any port is accepted, the list becomes an
   OS-chosen port and this point is struck.
5. **Sign-in settings are one record**, `Server`, `Issuer`, `ClientId`, `Scope` and optional `Audience`.
   - The hosted service's values are built into the app (step 2.4). A user needs no file.
   - `sharing.json` stays as an override for a self-hosted server (Q2). The old shape keeps working: a file with
     `TenantId` is read as issuer `https://login.microsoftonline.com/<TenantId>/v2.0`.
   - Building the settings in does not cause a network call: nothing is contacted until the user chooses
     Sign in.
6. **The server trusts a configured list of issuers**, each with its audience and the names of three claims:
   subject (default `sub`), email and email-verified. A token is validated against the entry whose issuer it
   names; a token from an issuer not on the list is refused. In-box ASP.NET Core JWT validation, no new package.
7. **A user is `(issuer, subject)`.** `User.Oid` becomes that pair. Membership is checked by it and by nothing
   else once a seat is taken (point 9).
8. **Email is an attribute, never a key.** It is used to address an invite and to show who someone is. It only
   counts when the issuer says it is verified. A user without a verified address can sign in and (from phase 4)
   sync their own data, but cannot be invited and sees no invites. On the hosted service the address reaches the
   access token through a broker rule; on a self-hosted server it comes from whatever claim the entry names.
9. **An invite is an offer that the invited person accepts** (step 2.5, the first half of #65).
   - Invite: owner names an address; the server stores a pending seat.
   - A signed-in user whose verified address matches sees the invite and accepts or declines it. Accepting
     binds the seat to their user key; until then they receive nothing from that collection.
   - After binding, the address on the seat is display only: a changed address neither loses the seat nor lets
     someone else claim it.
10. **Existing Entra members are carried over without anyone doing anything.**
    - The Entra entry in the issuer list names `oid` as its subject claim, which is the value already stored.
    - On first start the server store stamps every seat that already has an `oid` with the one configured
      authority as its issuer. Those seats are bound.
    - Seats invited but never used become pending invites and need the accept step.
11. **Self-hosting stays possible and is not a product mode** (Q2). The server is the same build with a
    different issuer list; the app reaches it through `sharing.json`. It is not tested beyond what CI already
    runs, features that need the broker's management API are simply absent there (ADR 0034), and the README
    says so and points to the hosted service.

## Options considered
- **No broker: the server allow-lists Microsoft and Google itself.** No third party and no cost. But two client
  registrations, Google expects a client "secret" even from a desktop app, Microsoft's multi-tenant issuer needs
  special validation, GitHub is not an OpenID provider at all, and that quirk code would live in Ghostman.
  Rejected by the owner for one issuer.
- **Entra External ID as the broker.** Same shape and stays with Microsoft; GitHub sign-in is not a standard
  option there. Rejected by the owner.
- **Run Keycloak.** Full control, and it accepts any loopback port. An identity server to patch, back up and
  keep available next to the sync service. Rejected by the owner.
- **Keep MSAL for Entra and add a second client for everything else.** Two sign-in paths, and the package
  stays. Rejected.
- **An OpenID client package (IdentityModel.OidcClient).** Well tested, but the flow is one redirect, one
  listener and two HTTP calls, and Core has no packages. Rejected.
- **The server performs the sign-in and issues its own session tokens.** The app would never see the broker and
  per-device revocation would be easy. But Ghostman would own token issuing, rotation and their mistakes.
  Rejected.
- **A private URL scheme (`ghostman://`) or a claimed https address for the redirect.** No port problem, but it
  needs per-OS registration, an installer, and a second process handing the answer to the first. Reconsider
  with packaging (ADR 0043).
- **Device code flow.** No listener, but the user copies a code and it is the weaker flow against phishing.
  Rejected.
- **An embedded browser window.** Providers block it and the app could read the password. Rejected.
- **Keep matching members by email.** Nothing to migrate, but an address can change or be reissued while the
  person does not. Rejected (ADR 0027).
- **A domain of our own as issuer** (a custom domain on the tenant, `login.<ghostman domain>`). The issuer
  would stay ours if the broker changed. Needs a registered domain and a card on file at the broker before the
  first sign-in. Rejected by the owner for now (Q8); cheapest to adopt while there are few users.
- **Link accounts with the same verified address into one user.** Convenient, but one provider's idea of
  "verified" would then open data created through another. Rejected for v1.

## Trade-offs
- A third party is in the sign-in path. If the broker is down, nobody can sign in or refresh; local use and
  queued edits are unaffected (plan principles 1 and 2).
- The subject is the broker's and names the provider behind it. The same person signing in with Google and
  later with GitHub is two users with two workspaces. The sign-in screen must show which provider the account
  on this device used.
- Every user key contains the broker's host name. Changing the issuer (to our own domain) or the broker is a
  migration of every user key: the server rewrites the issuer of each user in one step while the old issuer is
  still accepted, and each device's account folder, whose name is derived from the key (ADR 0030), has to be
  re-pointed. The cost grows with the number of users and devices, so the decision is revisited before public
  launch, not after.
- The sign-in page shows an `auth0.com` address, not a Ghostman one.
- The free-tier limit of the broker (monthly active users) was read from third-party summaries, not confirmed.
  It is checked on the broker's own pricing page before the tenant is created; cost is part of Q4.
- A fixed port list can be fully occupied, and a callback on a fixed port is easier for another local program
  to squat on than a random one. PKCE means a squatter cannot redeem what it intercepts.
- Members who were invited but never opened the collection must now accept. Members who had synced notice
  nothing.
- A GitHub user with no public or verified address can use Ghostman but cannot be invited.
- The self-hosted path works by construction, not by test. It can break without CI noticing.

## How it is verified
- `OidcSignIn` against an in-process fake issuer (discovery, authorize, token), on three operating systems:
  the happy path; wrong `state`; cancelled sign-in; browser never returns (timeout); token endpoint error;
  every listed port taken; a second sign-in after the first.
- Server: a token from each configured issuer is accepted and yields the right user key; an unlisted issuer,
  wrong audience, expired token or missing subject is refused; the same subject from two issuers is two users.
- Invites: nothing of a collection reaches an invited user before accept; accept binds; a different user with
  the same address afterwards gets nothing; an unverified address sees no invites; decline removes the seat.
- Entra carry-over: a store file from today, with bound and never-used seats, opens; bound members sync as
  before with an `oid` token; never-used seats are pending.
- An old-shape `sharing.json` signs in against a test issuer standing in for Entra.
- Local-only: a run with no sign-in opens no socket and sends no request (asserted on the injected
  `HttpClient` handler).
- Real window: sign in against the real tenant with each of the three providers; share, invite, accept, sync.
- Sync invariant 6 (a user never receives data they are not a member of) is extended with the pending-invite
  case in `SyncInvariantsTests`.

## Amendment (2026-11-18): the accept step and the "changed by" marker (plan step 2.5, #65)
- **Invites (point 9) as built.** An open seat stores the inviting owner's address. `GET /invitations` lists open
  seats for the caller's verified address in collections they are not a member of; `POST /invitations/{id}/accept`
  binds the seat; `DELETE /invitations/{id}` declines (removes it). Both answer 404 "No such invite." for anyone
  else. Members see an open seat with role `invited`. Seats that were never used before ADR 0033 load as invites
  (point 10).
- **"Changed by".** Every accepted push records the pusher's seat address on the item (`RemoteItem.UpdatedBy`;
  `items.updated_by` in ADR 0046). When a pull changes or adds a request or folder on a collection that had
  synced before, the client sets a local `ChangedBy` on it: saved in `data.json`, never pushed, not part of the
  content hash. The tree marks such items; an open request tab shows who changed it until **Dismiss**; selecting a
  folder clears its mark. Tabs still reload a teammate's change when they have no unsaved edits, as before.
- Not done here: a per-change diff, and holding back a reload of a tab that was sent or has focus (#65 ideas).

## Amendment (2026-11-26): loopback-port check against the Auth0 tenant (RQ-2.1)
- Checked `OidcSignIn.DefaultPorts` (`17823`, `27823`, `37823`, registered as `http://127.0.0.1:<port>/callback`) against the Auth0 tenant (`dev-odfsvxv3n6n4zi14.us.auth0.com`) with a real window sign-in and a local `Ghostman.Server` instance.
- Real sign-in succeeded using the registered loopback callback URL. Point 4's fixed port list stands as decided.
- Also noted during setup: Auth0 requires an `audience` (API identifier) to issue JWT access tokens rather than opaque tokens, and a `post-login` Action to include `email` and `email_verified` as namespaced claims on the access token (`Auth:Issuers:0:EmailClaim` / `EmailVerifiedClaim`).
