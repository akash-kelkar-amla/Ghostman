using Ghostman.Server;

// Settings (appsettings.json or environment, e.g. Auth__Authority):
//   Auth:Authority  https://login.microsoftonline.com/<tenant-id>/v2.0   (a specific tenant, never "common")
//   Auth:Audience   the API's application id URI or client id
//   Auth:Scope      optional scope name every token must carry (e.g. access_as_user)
//   Data:Path       shared data file, default data/shared.json
//   Data:MaxRequestBytes / Data:MaxCollectionBytes / Data:MaxStoreBytes   size caps, default 5 MB / 50 MB / 1 GB
var cfg = new ConfigurationBuilder().AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables().Build();
var authority = cfg["Auth:Authority"];
var audience = cfg["Auth:Audience"];
var scope = cfg["Auth:Scope"]; // optional: e.g. access_as_user; tokens without it are refused
if (string.IsNullOrEmpty(authority) || string.IsNullOrEmpty(audience))
{
    Console.Error.WriteLine("Set Auth:Authority and Auth:Audience (see README, 'Sharing collections').");
    return 1;
}

var caps = StoreLimits.Default;
caps = new(Cap("MaxRequestBytes", caps.MaxRequestBytes), Cap("MaxCollectionBytes", caps.MaxCollectionBytes), Cap("MaxStoreBytes", caps.MaxStoreBytes));
var store = new SharedStore(cfg["Data:Path"] ?? "data/shared.json", caps);
ServerApp.Build(args, store, auth => auth.AddJwtBearer(o =>
{
    o.Authority = authority;
    o.Audience = audience;
    o.MapInboundClaims = false; // keep Entra's own claim names (oid, email)
}), scope).Run();
return 0;

long Cap(string name, long fallback) => long.TryParse(cfg[$"Data:{name}"], out var v) && v > 0 ? v : fallback;
