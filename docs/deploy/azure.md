# Deploying Ghostman.Server to Azure

Runbook for the hosted service decided in ADR 0070: Azure App Service (Linux, B1) and Azure Database for PostgreSQL
Flexible Server (Burstable). Any change to the Azure resources is a change to this file in the same PR.

Commands are PowerShell with the Azure CLI (`az`). Values in `<angle brackets>` are yours to choose; keep them in
a password manager, not in this repository.

## 0. Before you start
- Azure CLI installed and signed in: `az login`, then `az account set --subscription "<subscription>"`.
- .NET 10 SDK.
- Region chosen (it goes into `docs/legal/privacy.md`). Check the monthly cost of a B1 plan and a Burstable B1ms
  database for that region on the Azure pricing calculator.
- The Auth0 tenant set up as in ADR 0033 (API with identifier `https://api.ghostman.dev`, post-login Action adding
  the email claims).

```powershell
$rg       = "rg-ghostman"
$region   = "<region>"              # e.g. centralindia, westeurope
$app      = "<app-name>"            # globally unique; becomes https://<app-name>.azurewebsites.net
$pg       = "<pg-server-name>"      # globally unique; becomes <pg-server-name>.postgres.database.azure.com
$pgAdmin  = "ghostadmin"
$pgAdminPw = "<long random password>"
$appPw     = "<another long random password>"
```

## 1. Resource group
```powershell
az group create --name $rg --location $region
```

## 2. PostgreSQL
```powershell
az postgres flexible-server create --resource-group $rg --name $pg --location $region `
  --tier Burstable --sku-name Standard_B1ms --storage-size 32 --version 16 `
  --admin-user $pgAdmin --admin-password $pgAdminPw `
  --public-access 0.0.0.0 --backup-retention 35
az postgres flexible-server db create --resource-group $rg --server-name $pg --database-name ghostman
```
`--public-access 0.0.0.0` allows connections from Azure services only. TLS is required by default; leave it on.

Create the app's own role (it owns the database, so the server can create its tables on first start). Run once,
from a machine with `psql`, after temporarily allowing your own address:
```powershell
az postgres flexible-server firewall-rule create --resource-group $rg --name $pg --rule-name owner-setup `
  --start-ip-address <your-ip> --end-ip-address <your-ip>
psql "host=$pg.postgres.database.azure.com dbname=postgres user=$pgAdmin sslmode=require" `
  -c "CREATE ROLE ghostman_app LOGIN PASSWORD '$appPw';" `
  -c "ALTER DATABASE ghostman OWNER TO ghostman_app;"
psql "host=$pg.postgres.database.azure.com dbname=ghostman user=$pgAdmin sslmode=require" `
  -c "ALTER SCHEMA public OWNER TO ghostman_app;" `
  -c "GRANT ALL ON SCHEMA public TO ghostman_app;"
az postgres flexible-server firewall-rule delete --resource-group $rg --name $pg --rule-name owner-setup --yes
```

## 3. App Service
```powershell
az webapp list-runtimes --os linux | Select-String DOTNETCORE   # confirm DOTNETCORE:10.0 is offered
az appservice plan create --resource-group $rg --name plan-ghostman --location $region --is-linux --sku B1
az webapp create --resource-group $rg --plan plan-ghostman --name $app --runtime "DOTNETCORE:10.0"

az webapp update --resource-group $rg --name $app --https-only true
az webapp config set --resource-group $rg --name $app `
  --always-on true --min-tls-version 1.2 --ftps-state Disabled --http20-enabled true `
  --generic-configurations '{\"healthCheckPath\": \"/health\"}'
az webapp log config --resource-group $rg --name $app --application-logging filesystem --level information
```
If `DOTNETCORE:10.0` is not listed in the region, publish self-contained instead (step 5, add
`--self-contained -r linux-x64`) and set the startup command to `./Ghostman.Server`.

## 4. Settings
These are required: the shipped `src/Ghostman.Server/appsettings.json` trusts no issuer, and the server refuses to
start in Production until `Auth__Issuers__0__Issuer` and `__Audience` are set (issue #232). The development tenant in
`appsettings.Development.json` is not published and is never read here (App Service runs as `Production`; do not set
`ASPNETCORE_ENVIRONMENT=Development`).
```powershell
$conn = "Host=$pg.postgres.database.azure.com;Database=ghostman;Username=ghostman_app;Password=$appPw;SSL Mode=Require"
az webapp config appsettings set --resource-group $rg --name $app --settings `
  "Data__ConnectionString=$conn" `
  "Auth__Issuers__0__Issuer=https://dev-odfsvxv3n6n4zi14.us.auth0.com/" `
  "Auth__Issuers__0__Audience=https://api.ghostman.dev" `
  "Auth__Issuers__0__EmailClaim=https://ghostman.dev/email" `
  "Auth__Issuers__0__EmailVerifiedClaim=https://ghostman.dev/email_verified" `
  "Sync__KillSwitch=false"
```
Optional, as needed: `Sync__MinClientVersion`, `Sync__PersonalSyncEnabled`, `Sync__PersonalSyncUsers`
(ADR 0068), `RateLimit__PermitLimit`, `RateLimit__WindowSeconds`, `RateLimit__IpPermitLimit` (per-IP limit on every
request, default 600 per window), `Data__MaxRequestBytes` and the other caps. Forwarded headers need nothing: App Service
sets `WEBSITE_SITE_NAME`, which makes the server trust its front end (ADR 0070, #233). Leave `Https__Enforce` unset; the
platform's HTTPS-only setting redirects.

## 5. Deploy
From a clean checkout of the branch being released:
```powershell
dotnet publish src/Ghostman.Server -c Release -o publish/server
Compress-Archive -Path publish/server/* -DestinationPath publish/server.zip -Force
az webapp deploy --resource-group $rg --name $app --src-path publish/server.zip --type zip
```
Before a deploy that changes the database schema, take a logical backup first (step 7).

## 6. Check
```powershell
Invoke-RestMethod "https://$app.azurewebsites.net/health"
Invoke-RestMethod "https://$app.azurewebsites.net/v1/status"   # status "ok", maintenance false
az webapp log tail --resource-group $rg --name $app            # start-up errors, if any
```
Plan step 2.4 now builds these values into `SharingConfig.Hosted`, so no `sharing.json` is needed to use the hosted service. To override for another deployment, create `%APPDATA%\Ghostman\sharing.json`:
```json
{
  "Server": "https://<app-name>.azurewebsites.net",
  "Issuer": "https://dev-odfsvxv3n6n4zi14.us.auth0.com/",
  "ClientId": "<Auth0 desktop client id>",
  "Scope": "<scope>",
  "Audience": "https://api.ghostman.dev"
}
```
Sign in, share a collection, invite a second account, accept, and see both sync (ADR 0070, How it is verified).

## 7. Backups and restore drill
- Automatic: point-in-time restore for 35 days (set in step 2).
- Logical copy, before schema-changing deploys, kept outside Azure. Open the SSH console
  (`az webapp ssh --resource-group $rg --name $app`) and run
  `dotnet /home/site/wwwroot/Ghostman.Server.dll backup /home/backup-<date>.json`, then download it from
  `https://<app-name>.scm.azurewebsites.net` (Kudu, file browser under `/home`) and delete it from the server.
- Restore drill (before real users, then each quarter):
  ```powershell
  az postgres flexible-server restore --resource-group $rg --name "$pg-drill" --source-server $pg `
    --restore-time "<UTC time, e.g. 2026-12-01T10:00:00Z>"
  ```
  Run the server locally against the restored database (`$env:Data__ConnectionString` naming `$pg-drill`; add a
  firewall rule for your address as in step 2), check `/health` and one signed-in sync, then delete the drill
  server: `az postgres flexible-server delete --resource-group $rg --name "$pg-drill" --yes`. Record it below.

## 8. Operations
- **Kill switch:** `az webapp config appsettings set -g $rg -n $app --settings Sync__KillSwitch=true` (the app
  restarts; sync answers 503, everything else keeps working). Set it back to `false` to resume.
- **Require a newer client:** `Sync__MinClientVersion=<version>`.
- **Tombstone compaction** (ADR 0053), from the SSH console:
  `dotnet /home/site/wwwroot/Ghostman.Server.dll compact-tombstones --days 90`.
- **Moving a self-hosted JSON store in** (ADR 0046), once, before anyone signs in to the new database: with
  `Data__ConnectionString` set, `dotnet Ghostman.Server.dll import <path to shared.json>`. It refuses a database that
  already holds users or collections, and only reads the file.
- **Logs:** `az webapp log tail -g $rg -n $app`. Bodies are never logged (ADR 0050).

## Before real users (ADR 0070, plan section 10)
- [x] Region named in `docs/legal/privacy.md`
- [x] Restore drill done and recorded below
- [ ] Connection string moved to a Key Vault reference (security review)
- [ ] Own domain and managed certificate, together with the issuer-domain review (ADR 0033, Q8)

## Log
| Date | What | By |
|---|---|---|
| 2026-12-01 | Initial deploy (`rg-ghostman`, `indiasouthcentral`, `ghostman-api`, `ghostman-pg` Standard_B1ms) | Akash |
| 2026-12-01 | Verified HTTP->HTTPS 301 redirect, `Sync__KillSwitch` toggle (`maintenance` -> `ok`), and PITR restore drill (`ghostman-pg-drill` to `2026-12-01T14:14:33Z`, `ghostman` DB verified, deleted) | Akash |
| 2026-12-17 | Deployed `main` `e164a72` (release v1.1.0, server fixes #228, #230-#233) over `5966dab`; no schema change, so no logical backup. `/health` healthy, `/v1/status` ok, signed-out `/v1/workspace/personal` 401 | Akash |
| 2026-12-20 | Deployed `main` `93e6af4` (release v1.2.0, Teams, Casbin RBAC, ownership transfer, TeamRbac enforcer cache) via OneDeploy `d95fdaff-3a8a-4778-8dc2-c7dfcc3a23a9`; startup migrations `007_teams.sql` and `008_team_invite_role.sql` applied with no errors in App Service logs. `/health` healthy, `/v1/status` ok (`teamsEnabled: true`), signed-out `/v1/teams` 401 | Akash |
| 2026-12-22 | Deployed `main` `aad60b7` (release v1.3.0) over `93e6af4` via OneDeploy `05c3940d-6e77-4cef-ab86-437f8043251a`; server change is dependency injection of the store and the content root only, no schema change, so no logical backup. Start-up log clean, `/health` healthy, `/v1/status` ok, signed-out `/v1/collections`, `/v1/teams` and `/v1/workspace/personal` 401; no signed-in sync checked | Akash |
