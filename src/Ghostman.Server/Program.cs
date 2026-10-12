using Ghostman.Server;

// Settings (appsettings.json or environment, e.g. Auth__Authority):
//   Auth:Authority  https://login.microsoftonline.com/<tenant-id>/v2.0   (a specific tenant, never "common")
//   Auth:Audience   the API's application id URI or client id
//   Data:Path       shared data file, default data/shared.json
var cfg = new ConfigurationBuilder().AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables().Build();
var authority = cfg["Auth:Authority"];
var audience = cfg["Auth:Audience"];
if (string.IsNullOrEmpty(authority) || string.IsNullOrEmpty(audience))
{
    Console.Error.WriteLine("Set Auth:Authority and Auth:Audience (see README, 'Sharing server').");
    return 1;
}

var store = new SharedStore(cfg["Data:Path"] ?? "data/shared.json");
ServerApp.Build(args, store, auth => auth.AddJwtBearer(o =>
{
    o.Authority = authority;
    o.Audience = audience;
    o.MapInboundClaims = false; // keep Entra's own claim names (oid, email)
})).Run();
return 0;
