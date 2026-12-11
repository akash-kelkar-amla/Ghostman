# ADR 0085: Pin Microsoft.Bcl.Cryptography to the patched 10.0.16

Status: accepted (2026-12-10)

## Context
On 2026-12-10 Microsoft published CVE-2026-128145 (GHSA-jhxf-6qff-p2jg), a .NET denial-of-service vulnerability in
the 10.0.0–10.0.15 runtime and in the `Microsoft.Bcl.Cryptography`, `System.Text.Json` and `System.Formats.Cbor`
packages; 10.0.16 is patched.

`Ghostman.Server` gets `Microsoft.Bcl.Cryptography` 10.0.2 transitively: JwtBearer (ADR 0020) →
`Microsoft.IdentityModel.Tokens`. Even the latest IdentityModel (8.25.0) still asks for 10.0.2, so bumping JwtBearer
does not help. With `TreatWarningsAsErrors`, NuGet audit (NU1903) fails restore for Server and for both test
projects, which reference it, so CI is red on every OS.

The runtime part needs no change here: `global.json` rolls forward to the latest feature band, and SDK 10.0.405 ships
the 10.0.16 runtime. The release workflow builds self-contained apps with that runtime.

## Decision
`Ghostman.Server` references `Microsoft.Bcl.Cryptography` 10.0.16 directly. It is a version pin of a package that is
already in the graph, not a new dependency, so it adds no new code and no new licence. Projects that reference
Server get the pin through the project reference.

Remove the pin once IdentityModel depends on a patched version (check `dotnet list package --include-transitive`).

## Alternatives
- **Suppress NU1903 / turn off NuGet audit**: rejected, because it would hide this advisory and future ones.
- **Wait for IdentityModel**: rejected, because CI stays red and the server ships a vulnerable package in the meantime.
