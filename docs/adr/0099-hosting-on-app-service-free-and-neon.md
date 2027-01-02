# ADR 0099: The hosted service runs on App Service Free with a Neon database

Status: accepted (2027-01-02). Supersedes decisions 1 (plan), 2, 3 and 5 of ADR 0070.

## Context
The Azure free trial ended and the hosted service stopped. At list prices in `indiasouthcentral` the setup of ADR 0070
costs about $35 a month (B1 plan $13, PostgreSQL B1ms with 32 GB $22). The service has one user, its owner, who needs
sync between computers but not at that price. `https://ghostman-api.azurewebsites.net` is built into released apps
(`SharingConfig.Hosted`), so a new address would need a new release.

## Options considered
1. **Keep ADR 0070.** No limits to watch, about $35 a month.
2. **App Service Free (F1) and Neon Free.** $0, same address, no code change. Daily CPU quota, cold starts, and the
   database leaves India.
3. **Render Free and Neon Free.** $0, but needs a Dockerfile, a new address and a release.
4. **A small VPS.** $4-6 a month, always on, but patching, TLS and backups are the owner's job, and the address changes.

## Decision
Option 2.
- **Compute:** the same App Service, `ghostman-api` in `indiasouthcentral`, on the Linux F1 plan. Always On is off (F1 does
  not offer it) and the platform health check is off, so its pings do not keep the database awake.
- **Database:** Neon Free, PostgreSQL 16 or later, in AWS Singapore (`ap-southeast-1`); Neon has no region in India. The
  server uses the direct host, not the `-pooler` one, with `SSL Mode=VerifyFull`.
- **Backups:** the server's own `backup` command, run by the owner and kept outside both providers. Neon Free keeps 6 hours
  of history, which is not a backup.

The rest of ADR 0070 stands: settings in App Service, kill switch, deploys by hand, no provider-specific code in `src/`.

## Trade-offs
- F1 allows 60 CPU minutes a day; past that the site stops until the quota resets. There is no SLA.
- The first request after an idle spell waits for the site and the database to start (about 30 seconds at the cutover).
- Neon Free allows 100 compute hours a month, about 400 hours awake at the smallest size. Apps poll every 5 seconds while
  signed in, so an app left open all month uses it up, and sync then pauses until the next month.
- The database accepts connections from any address, protected by TLS and the password.
- Synced data is stored in Singapore; the privacy policy says so.
- Fit for one user or a few. With more, go back to a paid plan: scale the App Service plan to B1, and move Neon to a paid
  plan or the data to another PostgreSQL with `backup` and `restore`.

## How it is verified
- 2027-01-02: users, collections, items and audit entries compared equal between a backup of the old database and one of
  Neon after the restore (1 user, 193 items). `/health` healthy, `/v1/status` ok, signed-out `/v1/collections`,
  `/v1/teams` and `/v1/workspace/personal` 401, and the owner confirmed a signed-in sync.
