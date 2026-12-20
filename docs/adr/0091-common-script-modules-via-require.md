# ADR 0091: Common script modules via `require`

Status: accepted

Amends: ADR 0035, point 6 (extends ADR 0047's vendored ESM module pattern)

## Context
Ghostman previously stubbed `require` in `ScriptContextBridge.cs` to throw `"require is not supported by Ghostman yet."`.
Postman scripts commonly call `require('lodash')`, `require('moment')`, `require('crypto-js')`, `require('uuid')`, and
`require('cheerio')`. Tracked as BL-14 (#246).

## Decision
1. **Bundle five common MIT-licensed libraries as self-contained ESM embedded resources in `Ghostman.Core`:**
   Following ADR 0047's pattern for Chai, each library is bundled with `esbuild --bundle --format=esm --platform=browser --target=es2020 --minify`
   and placed under `src/Ghostman.Core/Scripting/Vendor/` as an `<EmbeddedResource>` (no new NuGet packages in `src`):

   | Module | Version | License | File | Size | SHA-256 |
   |---|---|---|---|---|---|
   | `lodash` | 4.18.1 | MIT | `lodash.js` | 71.7 kB | `6c2f943a92676fe0c3aaf404e6aa04f017728c62dcd75f275ad54b8d313fd2fc` |
   | `moment` | 2.31.0 | MIT | `moment.js` | 62.2 kB | `eeeaa3848be3219240642f1702829bf4896856ec8e3170c4889189d50be1630f` |
   | `crypto-js` | 4.2.0 | MIT | `crypto-js.js` | 69.9 kB | `ade6426c577e032a5480ae4f2359d9eb376e3dacdce789fe398402f494992635` |
   | `uuid` | 14.0.3 | MIT | `uuid.js` | 10.5 kB | `279a29d189a1bef224fb2e1800d3178cfbc76b656675307f1911f424a6212d08` |
   | `cheerio` | 1.2.0 (`cheerio/slim`) | MIT | `cheerio.js` | 193.6 kB | `ef7b82db226786f5e6d32068dcbf2ad1e30e30f69b7f5d7e8ecb4e61b3002583` |

   - `cheerio` uses the `cheerio/slim` entry point (full CSS selector / DOM query API without Node HTTP/encoding dependencies).
   - The existing `globalThis.CryptoJS` lookalike remains untouched for backwards compatibility; `require('crypto-js')` returns the full CryptoJS library.

2. **Parse once per process, load lazily per run:**
   - Each module AST is prepared once via `Lazy<Prepared<Acornima.Ast.Module>>` (`Engine.PrepareModule`).
   - Unlike Chai, these modules are **not** imported when creating the Jint engine; they are registered and imported only when a script calls `require(name)`.
   - A per-run `Object.create(null)` cache inside the prelude ensures repeated `require('lodash')` calls in one script return the same object while keeping runs completely isolated (nothing leaks across runs).

3. **Private CSPRNG module for `uuid` and `crypto-js`:**
   - Jint has no `globalThis.crypto`. Rather than exposing a global `crypto` object on `globalThis`, `uuid.js` and `crypto-js.js` import `randomHex` from a private virtual Jint module `ghostman:rng` (registered only when either module is required).
   - `randomHex(count)` validates that `count` is a finite number in `[0, 65536]`, enforces a per-run budget of 1 MB (`MaxRandomBytesPerRun`), and returns a hex string from .NET `RandomNumberGenerator.GetBytes(count)`—throwing a JS `Error` on invalid input or budget exhaustion. Only strings, numbers, and booleans cross the host boundary (ADR 0035).

4. **Strict allow-list and clear errors:**
   - Only `lodash`, `moment`, `crypto-js`, `uuid`, and `cheerio` can be loaded. No filesystem, path, or network resolution exists.
   - Cache lookup uses `name in moduleCache` on an `Object.create(null)` map so mutating `Object.prototype.hasOwnProperty` cannot bypass the allow-list; the .NET loader also guards against duplicate registration per engine.
   - Unknown modules throw `"Module '<name>' is not supported by Ghostman yet. Supported modules: lodash, moment, crypto-js, uuid, cheerio."` with the caller's `(line N)`.
   - Non-string or empty names throw `"require expects a non-empty module name."`.

## Security notes
- `ScriptRunner.DepthLimit` was lowered from `256` to `64` because deeply nested `css-what` selector recursion inside `cheerio` (`GHSA-2xp8-p559-r942`, `GHSA-9j36-46c5-8qff`) consumes many .NET interpreter frames per JS call and previously overflowed the OS thread stack before hitting `256`. At `64`, Jint stops it cleanly with `"Script stopped: calls nested deeper than 64."`.
- `cheerio@1.2.0`'s `css-what` dependency also has a moderate advisory for raw CSS structural delimiter re-emission (`GHSA-4x64-245j-54h4`); Ghostman scripts have no browser/DOM.
- `crypto-js@4.2.0` is deprecated upstream but has no `npm audit` vulnerabilities and is retained for compatibility with existing Postman scripts.

## Consequences
- Common Postman scripts using `lodash`, `moment`, `crypto-js`, `uuid`, and `cheerio` work out of the box inside the Jint sandbox.
- Zero runtime overhead for scripts that do not call `require`.
- `Ghostman.Core.dll` embeds ~408 kB of additional minified JavaScript resources.
