# ADR 0027: Direction for accounts, cloud sync and cross-platform

Status: accepted (the owner's decisions; delivered through `docs/plans/cloud-sync-accounts.md`, phases 0 to 4 built by 2026-11-21, phase 5 started)

## Context
Ghostman is a Windows WPF app whose data lives in one local `data.json`. Sharing (ADR 0020) already gives it Entra
sign-in, a self-hosted sync server and per-item sync, but only for collections a user explicitly shares, and only
after hand-writing `sharing.json`. The owner wants real accounts, sync of a user's own data across devices, and
the app off Windows-only. A four-role planning session (PM, Architect, Developer, QA) was run on 2026-11-10; the
full plan is in `docs/plans/cloud-sync-accounts.md`. This ADR records the four direction decisions the owner made.
Each follow-on decision gets its own ADR before its code is written.

## Decision
1. **Hosting: one hosted public service**, operated by the Ghostman owner, that anyone can sign up to. This
   supersedes ADR 0020's "someone must host `Ghostman.Server`" as the product model.
2. **Platforms: macOS and Linux desktop through an Avalonia port that retires WPF at parity.** One UI codebase,
   never two. Accounts and sync ship first on the existing Windows app; the port follows the shared prerequisites.
   This supersedes ADR 0001's "Avalonia/MAUI: rejected, cross-platform not required". No web or mobile client.
3. **Identity: generic OpenID Connect.** Authorization code + PKCE in the system browser; the server trusts a
   configured list of issuers and keys a user on `(issuer, subject)`, never on email. Entra becomes one issuer.
   No Ghostman-owned passwords.
4. **Secrets: not synced in v1.** Secret variable values and auth secrets stay on the device. Whether and how to
   sync them (end-to-end encryption) is to be **revisited after personal sync has shipped** (plan section 12, R1).

## Options considered
- Self-hosted only (the planning session's recommendation): smallest scope, but each team needs an operator and
  an identity tenant, which blocks individual users. Rejected by the owner.
- Hosted and self-hosted both: every server decision must work in two modes. Rejected for v1.
- Port first, sync second: sync would be built once, on the new UI, but nothing ships for months. Rejected.
- Web client next to WPF: a browser cannot call localhost or internal hosts without a local agent, and there
  would be two UIs. Rejected.
- Entra only: least work, excludes anyone without a Microsoft work account. Rejected.
- Own email + password: owning password storage, reset, MFA and breach liability. Rejected.
- Secrets synced with server-side encryption only: the operator or a breach can read them. Rejected.
- Secrets end-to-end encrypted in v1: key recovery, more to test, delays v1. Deferred (R1).

## Trade-offs
- A public service brings obligations a self-hosted tool did not have: a real database, backups with tested
  restores, monitoring, abuse limits, terms of service, a privacy policy, GDPR export and delete, and a running cost.
- Because the operator can read what is on the server, "no secret reaches the server" becomes a hard, tested
  requirement, not a preference. Requests are still shared as typed, so a literal token in a URL or header is
  uploaded; the product must warn about that.
- A new device shows secret values as missing until the user re-enters them.
- The "no NuGet in src" rule will need exceptions, each with its own ADR: Avalonia, a database driver, and
  possibly an editor control. MSAL can be removed.
- Existing self-hosted Entra sharing deployments need a migration path or an end-of-support statement (open
  question Q2 in the plan).

## Follow-on ADRs (each written before its phase starts)
0028 data schema version, migrations and backup; 0029 stable ids and id-based references; 0030 single instance and
per-account data roots; 0031 local secret storage; 0032 presentation project (view models out of WPF);
0033 identity: OIDC, issuers, user key, Entra migration; 0034 device sessions and token storage;
0035 sync scopes and the personal workspace; 0036 local sync state and first-sign-in migration;
0037 conflict strategy; 0038 protocol versioning, idempotency and tombstone compaction;
0039 server storage engine and tenancy; 0040 service operations: quotas, rate limits, audit, backup, GDPR;
0041 change notifications; 0042 Avalonia UI and editor control; 0043 packaging, signing and updates per OS.
