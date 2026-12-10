using Ghostman.Server;

// Settings (appsettings.json or environment, e.g. Auth__Issuers__0__Issuer):
//   Auth:Issuers:<n>:Issuer              an issuer the server trusts, exactly as tokens name it (ADR 0033)
//   Auth:Issuers:<n>:Audience            the audience its tokens must carry
//   Auth:Issuers:<n>:SubjectClaim        user id claim, default sub
//   Auth:Issuers:<n>:EmailClaim          address claim(s), space separated, first present wins; default email
//   Auth:Issuers:<n>:EmailVerifiedClaim  must be "true" for the address to claim an invite, default email_verified;
//                                        empty = trust the issuer's addresses (an Entra tenant)
//   Auth:Authority + Auth:Audience       the shape before ADR 0033: one Entra tenant, read as the only issuer with
//                                        subject oid, address email or preferred_username, addresses trusted
//   Auth:Scope      optional scope name every token must carry (e.g. access_as_user)
//   Data:ConnectionString  PostgreSQL (ADR 0046); when set, shared data lives there and Data:Path is not used
//   Data:Path       shared data file, default data/shared.json (development and self-hosting)
//   Data:MaxRequestBytes / Data:MaxCollectionBytes / Data:MaxStoreBytes   size caps, default 5 MB / 50 MB / 1 GB
//   Data:MaxOwnerBytes      bytes of all the collections one user owns, default 200 MB
//   Data:MaxOwnedCollections / Data:MaxSeatsPerCollection / Data:MaxOpenInvitesPerAddress   count caps, default 50 / 50 / 20
//   RateLimit:PermitLimit / WindowSeconds / IpPermitLimit   per caller and per IP limits, default 100 and 600 per 60 s
//   ForwardedHeaders:KnownProxies / KnownNetworks / TrustAllProxies   who may set X-Forwarded-*; default loopback only,
//                                        trust-all (right-most entry) on Azure App Service (#233, ADR 0070)
//   Https:Enforce   HSTS plus http->https redirect for self-hosting without a TLS front end (#233)
// Members saved before ADR 0033 are bound to the first issuer listed, so a server moving to the list keeps its Entra
// tenant as Auth:Issuers:0 with SubjectClaim oid.
// The shipped appsettings.json trusts no issuer: a deployment names its own, and the development Auth0 tenant is only in
// appsettings.Development.json (dotnet run uses Development through launchSettings.json; issue #232).
var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                  ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production";
var cfg = ServerApp.LoadConfig(environment);
var issuers = ServerApp.ReadIssuers(cfg);

var caps = StoreLimits.Default;
caps = new(Cap("MaxRequestBytes", caps.MaxRequestBytes), Cap("MaxCollectionBytes", caps.MaxCollectionBytes), Cap("MaxStoreBytes", caps.MaxStoreBytes),
    Cap("MaxOwnerBytes", caps.MaxOwnerBytes), (int)Cap("MaxOwnedCollections", caps.MaxOwnedCollections),
    (int)Cap("MaxSeatsPerCollection", caps.MaxSeatsPerCollection), (int)Cap("MaxOpenInvitesPerAddress", caps.MaxOpenInvitesPerAddress));
var legacyIssuer = issuers.FirstOrDefault()?.Issuer ?? "https://login.microsoftonline.com/common/v2.0";
ISharedStore store = cfg["Data:ConnectionString"] is { Length: > 0 } pg
    ? new PgSharedStore(pg, caps)
    : new SharedStore(cfg["Data:Path"] ?? "data/shared.json", caps, legacyIssuer: legacyIssuer);

if (args.Length >= 1 && string.Equals(args[0], "backup", StringComparison.OrdinalIgnoreCase))
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: Ghostman.Server backup <filePath>");
        return 1;
    }
    var file = args[1];
    Console.WriteLine($"Backing up store to {file}...");
    await store.Backup(file);
    Console.WriteLine("Backup completed successfully.");
    return 0;
}

if (args.Length >= 1 && string.Equals(args[0], "restore", StringComparison.OrdinalIgnoreCase))
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: Ghostman.Server restore <filePath>");
        return 1;
    }
    var file = args[1];
    Console.WriteLine($"Restoring store from {file}...");
    await store.Restore(file);
    Console.WriteLine("Restore completed successfully.");
    return 0;
}

// One-off move from the JSON store to PostgreSQL (ADR 0046, point 9): the file is only read, the database must be empty.
if (args.Length >= 1 && string.Equals(args[0], "import", StringComparison.OrdinalIgnoreCase))
{
    if (args.Length < 2 || store is not PgSharedStore pgStore)
    {
        Console.Error.WriteLine("Usage: Ghostman.Server import <store.json>, with Data:ConnectionString set to the PostgreSQL database.");
        return 1;
    }
    if (!File.Exists(args[1]))
    {
        Console.Error.WriteLine($"No such file: {args[1]}");
        return 1;
    }
    try
    {
        var data = new SharedStore(args[1], caps, legacyIssuer: legacyIssuer).Snapshot();
        await pgStore.Import(data);
        Console.WriteLine($"Imported {data.Users.Count} users, {data.Scopes.Count} collections and " +
                          $"{data.Scopes.Sum(s => s.Items.Count)} items from {args[1]}.");
        return 0;
    }
    catch (InvalidOperationException e)
    {
        Console.Error.WriteLine(e.Message);
        return 1;
    }
}

if (args.Length >= 1 && string.Equals(args[0], "compact-tombstones", StringComparison.OrdinalIgnoreCase))
{
    var days = 90;
    for (var i = 1; i < args.Length; i++)
    {
        if (string.Equals(args[i], "--days", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && int.TryParse(args[i + 1], out var d))
        {
            days = d;
            i++;
        }
        else if (args[i].StartsWith("--days=", StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i]["--days=".Length..], out var d2))
        {
            days = d2;
        }
    }

    Console.WriteLine($"Compacting tombstones older than {days} days...");
    var pruned = await store.CompactTombstones(TimeSpan.FromDays(days));
    Console.WriteLine($"Compacted {pruned} tombstones successfully.");
    return 0;
}

// Audit retention (#230): the trail is append-only for the server, so it is pruned by this maintenance command.
if (args.Length >= 1 && string.Equals(args[0], "prune-audit", StringComparison.OrdinalIgnoreCase))
{
    if (store is not PgSharedStore pgAudit)
    {
        Console.Error.WriteLine("prune-audit needs Data:ConnectionString: only the PostgreSQL store keeps an audit trail.");
        return 1;
    }
    var keepDays = args.Length >= 3 && args[1] == "--days" && int.TryParse(args[2], out var kd) && kd > 0 ? kd : 365;
    Console.WriteLine($"Pruned {await pgAudit.PruneAudit(TimeSpan.FromDays(keepDays))} audit rows older than {keepDays} days.");
    return 0;
}

if (issuers.Count == 0 || issuers.Any(i => i.Issuer == "" || i.Audience == ""))
{
    Console.Error.WriteLine($"No trusted sign-in issuer is configured (environment {environment}). Set Auth__Issuers__0__Issuer and " +
                            "Auth__Issuers__0__Audience, and every Auth__Issuers__<n> listed needs both (see README, 'Sharing collections'). " +
                            "The shipped appsettings.json trusts none; the development tenant is only in appsettings.Development.json.");
    return 1;
}
var scope = cfg["Auth:Scope"]; // optional: e.g. access_as_user; tokens without it are refused

ServerApp.Build(args, store, issuers, auth => ServerApp.AddIssuers(auth, issuers), scope, limits: caps).Run();
return 0;

long Cap(string name, long fallback) => long.TryParse(cfg[$"Data:{name}"], out var v) && v > 0 ? v : fallback;
