# ADR 0076: Proxy, client certificates and custom CA

Status: accepted (2026-12-09; product gaps #60; extends ADR 0023)

## Context
ADR 0023 gave Ghostman one global `RequestSettings` with `TimeoutSeconds`, `FollowRedirects` and `VerifyTls`, and an
executor that keeps one `HttpClient` per handler-option combination (`HttpClientPool.PoolKey`). What is still missing
compared with Postman:
- **Proxy.** `SocketsHttpHandler` uses the system proxy by default (`UseProxy = true`, `HttpClient.DefaultProxy`),
  but the user cannot choose a different proxy, add a bypass list, give proxy credentials, or turn the proxy off.
  Corporate users and people debugging through Fiddler / mitmproxy need this.
- **Client certificates (mTLS).** No way to present a certificate to a server that asks for one.
- **Custom CA.** The only answer to an internal CA today is `VerifyTls = false`, which turns off all checking for all
  hosts.
- **Timeout** already exists globally (ADR 0023). Postman also has it only as a global setting; no change here.

## Options considered
- **Global proxy setting + per-host certificate list in `RequestSettings`** (chosen). Matches Postman's model and
  fits the pool: each new option becomes part of the pool key.
- Per-request proxy / certificate overrides: more model and UI surface than any reported need. Rejected for now.
- Environment-variable proxy only (`HTTPS_PROXY`): .NET already honours it through `DefaultProxy`; no UI, no
  credentials storage, no bypass on Windows. Kept as the "System" behaviour, not the only one.
- Install the custom CA in the OS store: works, but needs admin rights and affects every app. Left to the user; the
  in-app CA list does not need it.

## Decision
- **Model (`Ghostman.Core.Models`):**
  - `ProxySettings { Mode: System | None | Manual, Url, Bypass (list of host patterns), User, Password }` in
    `RequestSettings.Proxy`. `Password` is a secret, encrypted at rest with `Secrets.Transform` (ADR 0031) like
    `GeminiApiKey`. Default `System`, so existing users see no change.
  - `ClientCertificate { Host (exact name or `*.domain`), PfxPath | CrtPath + KeyPath, Passphrase }` list in
    `RequestSettings.ClientCertificates`. The files stay where the user keeps them; Ghostman stores paths, and
    `Passphrase` is a secret. `CaCertificatePaths` (PEM files) in `RequestSettings`.
  - New properties are null / empty when unused, so older `data.json` files load with today's behaviour.
- **Executor (`Ghostman.Core.Http.RequestExecutor`):**
  - `PoolKey` gains a settings fingerprint for proxy, certificates and CA (a hash of the values, not the secrets in
    clear). Changing any of them makes a new client for later requests; requests in flight keep theirs (ADR 0023's
    reason for the pool).
  - Proxy: `System` leaves `UseProxy = true` with the default proxy; `None` sets `UseProxy = false`; `Manual` sets
    `Proxy = new WebProxy(url) { BypassList, Credentials }`.
  - Client certificates: `SslOptions.LocalCertificateSelectionCallback` picks the certificate whose host pattern
    matches the target host; certificates are loaded once per client with `X509CertificateLoader` (PFX) or
    `X509Certificate2.CreateFromPemFile` (PEM). A file that cannot be read fails the request with a plain message
    naming the file, not a TLS error.
  - Custom CA: with `VerifyTls = true` and CA files set, `RemoteCertificateValidationCallback` rebuilds the chain with
    `X509ChainPolicy.CustomTrustStore` holding the system roots plus the user's CAs
    (`TrustMode = CustomRootTrust`). `VerifyTls = false` keeps its current meaning and wins over everything.
  - The browser-engine path (ADR 0043 / 0064) does not use these settings; a request that needs a client certificate
    or manual proxy is never resent through it, and the response says why.
- **Presentation / Desktop:** a "Proxy" and a "Certificates" category in Settings (ADR 0026), with file pickers via
  the existing delegate pattern. The sharing client and `GeminiClient` keep their own clients and are not affected.
- **Code generation:** cURL output adds `--proxy`, `--cert` / `--key`, `--cacert` when the matching setting applies;
  other targets get a comment.

- **As built:** the host pattern has no port, because the TLS selection callback is given only the host name. A
  request whose bot check cannot be retried because it must go directly gets the usual bot-check notice, which now
  says so. cURL gets `--noproxy '*'` for None, `--cert-type P12` for a PFX, and only the first CA file (curl takes
  one `--cacert`). The saved shape is schema version 19 (ADR 0028).

## Invariants
1. Defaults behave exactly as today (system proxy, no client certificate, system roots).
2. Secrets (proxy password, passphrases) are never written in clear text and never synced.
3. A settings change never breaks a request already in flight.

## Consequences
- No new package; everything is in `System.Net.Http` and `System.Security.Cryptography.X509Certificates`.
- More pool entries when users switch settings often; bounded by how often they change them.
- Certificate paths are per device and are not synced (settings are local).
- Tests (Core.Tests): pool key changes with each setting; proxy mode → handler options; certificate selection by host;
  custom-CA validation against a test chain built with `CertificateRequest`; a local proxy stand-in sees the request.
