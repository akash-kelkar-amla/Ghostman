# ADR 0070: The hosted service runs on Azure App Service with Azure Database for PostgreSQL

Status: accepted (2026-11-30; plan step 3.4, answers plan question Q3 except the region); decisions 1 (plan), 2, 3 and 5
superseded by ADR 0099 (2027-01-02)

## Context
Phase 3 needs the server somewhere public. Until it has an address, step 2.4 (the app reaches the hosted service
with no `sharing.json`, ADR 0033 point 5) cannot be built, because `Server` is the one value the app cannot guess.

What the server already brings:
- One process, `Ghostman.Server`, net10.0, runs on Linux. All settings come from `appsettings.json` or environment
  variables (`Auth__Issuers__0__Issuer`, `Data__ConnectionString`, ...).
- PostgreSQL store that creates and migrates its own tables on start (ADR 0046).
- `GET /health` and `GET /v1/status` (ADR 0051), `backup` / `restore` / `compact-tombstones` commands (ADRs 0051,
  0053), kill switch and minimum client version as settings (ADR 0051), zero-body logging (ADR 0050).
- Rate limits are keyed on the token's `sub`, so a proxy in front does not merge users into one bucket.
- No HTTPS redirect in the app: TLS can end at a front end without a redirect loop.

Constraints: one owner operates it, few users at first (dogfood), tokens only over https (`SharingConfig.IsSafe`),
backups and a restore drill before real users (plan section 10), no new package in `src/` without an ADR.

## Decision
1. **Compute: Azure App Service, Linux, built-in .NET 10 stack, Basic B1 plan, one instance.**
   - Deployed as a `dotnet publish` zip (`az webapp deploy`). No container image, no Dockerfile.
   - HTTPS only, TLS 1.2 minimum, FTP off, Always On, health check on `/health`.
   - Address for now: `https://<app>.azurewebsites.net`. A domain of our own (`api.<domain>`, with an App
     Service managed certificate) comes with the issuer-domain review before public launch (ADR 0033, Q8).
2. **Database: Azure Database for PostgreSQL Flexible Server, Burstable tier, smallest SKU, one database
   `ghostman`.**
   - TLS required (the server's default). The app connects as its own role `ghostman_app`, owner of the
     database, not as the server admin.
   - Network: public endpoint limited to Azure services (firewall rule `0.0.0.0`). Private networking (VNet
     integration and a private endpoint) is the upgrade when the plan moves beyond Basic, see Trade-offs.
3. **One region, both resources in it, one resource group `rg-ghostman`.** The owner picks the region when
   creating it; the privacy policy (`docs/legal/privacy.md`) names it (Q3).
4. **Secrets live in App Service app settings** (encrypted at rest by the platform): the connection string and
   nothing else secret (the issuer, audience and claim names are public). Moving them to Key Vault references is
   part of the security review before public launch.
5. **Backups.**
   - The database's automatic backups with point-in-time restore, retention raised from the default to 35 days.
   - A logical copy with the server's own `backup` command, run by the owner before every deploy that changes the
     schema, kept outside Azure.
   - The restore drill (ADR 0051) is a point-in-time restore into a new Flexible Server, the server pointed at it
     in a staging slot or locally, and `/health` plus one signed-in sync checked.
6. **Operations use what is there.** Kill switch and minimum client version are app settings
   (`Sync__KillSwitch`, `Sync__MinClientVersion`); changing one restarts the app. Logs go to App Service
   application logging (zero-body, ADR 0050). No monitoring service is added now; the health check restarts a
   failing instance.
7. **Deployment is by hand from a clean `dev`/`main` checkout**, following `docs/deploy/azure.md`. CI deploys are
   deferred with the rest of CI (no Actions minutes until December 2026).
8. **No code change.** `Ghostman.Server` runs as it is; nothing Azure-specific enters `src/`.
   Amended by #233: the server trusts `X-Forwarded-For` / `X-Forwarded-Proto` from any sender only when
   `ForwardedHeaders__TrustAllProxies` is true, which it is by default when App Service's own `WEBSITE_SITE_NAME`
   is set. Only the App Service front end can reach the app, and with `ForwardLimit` 1 the server reads only the
   right-most `X-Forwarded-For` entry, the one the front end appended, so a client cannot spoof its address.

## Amendment (2026-12-09, #233): rate limits, `/health`, forwarded headers, HTTPS
- The limiter runs after authentication (which only reads the token) and before authorization, so refused and
  anonymous requests are throttled per IP; every request also counts against a per-IP global limit
  (`RateLimit__IpPermitLimit`, default 600 per `RateLimit__WindowSeconds`).
- `/health` reuses its answer for 5 seconds: a flood never opens a database connection per request.
- Forwarded headers: loopback only by default. Self-hosters behind a proxy name it with
  `ForwardedHeaders__KnownProxies` or `ForwardedHeaders__KnownNetworks` (comma separated); on App Service nothing
  needs setting (see point 8). Without a trusted proxy a client's `X-Forwarded-*` headers are ignored.
- HTTPS stays off in the app on App Service (the platform redirects). A self-hosted server without a TLS front end
  sets `Https__Enforce=true` (HSTS and a redirect to `https_port`) so bearer tokens never travel in clear text.

## Options considered
- **Azure Container Apps.** Scales to zero, cheaper when idle, but needs a Dockerfile and a registry, and scale
  to zero means a cold start on the first sync. Reconsider if the idle cost of B1 matters.
- **App Service Free/Shared tier.** No Always On, no custom domain certificate, daily CPU quota. Too limited for a
  service clients poll every 5 seconds.
- **PostgreSQL in a container on the same plan, or the JSON file store on `/home`.** No managed backups or
  point-in-time restore; the JSON store is for development and self-hosting (ADR 0046).
- **A VPS with Docker and Caddy.** Cheapest, but patching, TLS renewal, backups and uptime are the owner's job.
- **Fly.io / Render.** Simple, but a Dockerfile and a second vendor next to Auth0, and less familiar tooling for a
  .NET-on-Windows owner.
- **Infrastructure as code (Bicep) now.** Repeatable, but one environment created once by hand is less to maintain;
  the `az` commands in the runbook are the record. Revisit when a second environment (staging) is created.

## Trade-offs
- B1 has one instance and no deployment slots: a deploy restarts the service for a few seconds. Clients already
  retry on the next 5-second tick and keep working locally (plan principles 1 and 2).
- The database's public endpoint is reachable from any Azure tenant's address range, protected by TLS and the
  password. Private networking needs a higher plan and is cheaper to add while there is one app.
- Burstable compute runs out of CPU credits under sustained load. Fine for dogfood; move to General Purpose when
  `/health` latency or credit balance says so.
- Cost is a fixed monthly amount for the plan and the database even when nobody syncs; checked on Azure's pricing
  calculator for the chosen region before creating the resources (Q4).
- Hand deploys can drift from the runbook. The runbook is the only source; any change to the resources is a change
  to it in the same PR.

## How it is verified
- After the first deploy: `GET /health` answers 200 and `GET /v1/status` reports `"status": "ok"`.
- The app with a `sharing.json` naming the App Service address signs in through Auth0, shares a collection,
  invites a second account, and both sync (real window).
- `http://<app>.azurewebsites.net` is redirected to https by the platform.
- With `Sync__KillSwitch=true` a sync answers 503 and the app shows "Sync temporarily paused for maintenance.";
  with it removed, sync resumes.
- A restore drill as in point 5 is run once before real users and recorded in the runbook's log section.
