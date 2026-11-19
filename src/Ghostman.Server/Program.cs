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
// Members saved before ADR 0033 are bound to the first issuer listed, so a server moving to the list keeps its Entra
// tenant as Auth:Issuers:0 with SubjectClaim oid.
var cfg = new ConfigurationBuilder().AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables().Build();
var issuers = cfg.GetSection("Auth:Issuers").GetChildren()
    .Select(e => new IssuerSettings(e["Issuer"] ?? "", e["Audience"] ?? "", e["SubjectClaim"] ?? "sub", e["EmailClaim"] ?? "email", e["EmailVerifiedClaim"] ?? "email_verified"))
    .ToList();
if (issuers.Count == 0 && !string.IsNullOrEmpty(cfg["Auth:Authority"]))
    issuers.Add(IssuerSettings.Entra(cfg["Auth:Authority"]!, cfg["Auth:Audience"] ?? ""));
if (issuers.Count == 0 || issuers.Any(i => i.Issuer == "" || i.Audience == ""))
{
    Console.Error.WriteLine("Set Auth:Issuers:0:Issuer and Auth:Issuers:0:Audience (see README, 'Sharing collections').");
    return 1;
}
var scope = cfg["Auth:Scope"]; // optional: e.g. access_as_user; tokens without it are refused

var caps = StoreLimits.Default;
caps = new(Cap("MaxRequestBytes", caps.MaxRequestBytes), Cap("MaxCollectionBytes", caps.MaxCollectionBytes), Cap("MaxStoreBytes", caps.MaxStoreBytes));
ISharedStore store = cfg["Data:ConnectionString"] is { Length: > 0 } pg
    ? new PgSharedStore(pg, caps)
    : new SharedStore(cfg["Data:Path"] ?? "data/shared.json", caps, legacyIssuer: issuers[0].Issuer);
ServerApp.Build(args, store, issuers, auth => ServerApp.AddIssuers(auth, issuers), scope).Run();
return 0;

long Cap(string name, long fallback) => long.TryParse(cfg[$"Data:{name}"], out var v) && v > 0 ? v : fallback;
