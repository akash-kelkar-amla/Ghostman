# ADR 0047: Real Chai assertions in Jint

Status: accepted

Amends: ADR 0035, point 6

## Context
ADR 0035 point 6 specified a hand-written subset of Chai assertions for `gm.expect` and `pm.expect` in
`ScriptRunner.cs`. That hand-rolled prelude implemented only a minimal set of chains (`to`, `be`, `have`, `not`,
`equal`, `eql`, `include`, `ok`, `true`, `false`, `a`/`an`, `above`, `below`, `property`, `lengthOf`, and response
assertions). Any member outside this hardcoded list threw `"gm.expect().<member> is not supported by Ghostman yet"`.

In practice, users copying standard Postman test scripts frequently encountered these "not supported" errors for
idiomatic assertions such as `deep.equal`, `oneOf`, `members`, `match`, `closeTo`, `keys`, `within`, `instanceOf`,
`satisfy`, `deep.include`, `nested.property`, and compound `not` assertions. Maintaining a custom JavaScript assertion
engine inside a C# string prelude was brittle, incomplete, and did not scale to Postman's rich Chai assertion vocabulary.

Ghostman pins Jint to 4.17.0 (ADR 0035), which must not be upgraded in this change.

## Decision
1. **Adopt Chai 5 (MIT License) running directly inside Jint.**
   Replace the hand-written `expect()`, `eql()`, `includes()`, and `kind()` functions in `ScriptRunner.cs` with the
   real Chai assertion library.
2. **Library Version & Vendoring:**
   - **Version:** Chai 5.3.3 (npm `chai@5.3.3`, latest stable v5 release, dist-tag `v5-legacy`).
   - **Evaluation of Chai 6 vs 5:**
     Chai 6.x unconditionally evaluates `new EventTarget()` at top-level module load time. Jint implements ECMAScript
     specifications (ECMA-262) in a secure sandbox without browser DOM or Web platform globals. Polyfilling
     `EventTarget` on `globalThis` would needlessly enlarge the sandbox surface area and introduce foreign runtime
     concepts. Chai 4.x is legacy UMD. Chai 5.3.3 is a pure, self-contained ECMAScript module (ESM) bundled via esbuild
     (142.6 kB) that executes in Jint 4.17 without any DOM or Node.js shims.
   - **Vendored Location:**
     `src/Ghostman.Core/Scripting/Vendor/chai.js`
     `src/Ghostman.Core/Scripting/Vendor/LICENSE`
     Configured as an `<EmbeddedResource Include="Scripting\Vendor\chai.js" />` in `Ghostman.Core.csproj`.
   - **SHA-256 Hashes:**
     - `chai.js`: `80abf576796cbfedbb4c4e4294f8332fb2ac1ffdd05ab99e31e2dc65e51820c5`
     - `LICENSE`: `b181da80336ff9dd1043fc8be1a764d7382363433319aa872e4d2cb5ce2a3066`
   - **License Documentation:**
     Recorded in `THIRD-PARTY-NOTICES.md` at repository root under Chai's MIT license.
   - **How to update:**
     Run `npm pack chai@<version>`. Extract `package/index.js`, inspect it to ensure it remains a pure ESM bundle
     without DOM/Node host dependencies, copy it to `src/Ghostman.Core/Scripting/Vendor/chai.js`, update the SHA-256
     hash in this ADR and update `THIRD-PARTY-NOTICES.md`.
3. **Parse Once, Instantiate Fresh:**
   - Chai's source code is parsed once per process into an AST using Jint's `Engine.PrepareModule` stored in a static
     `Lazy<Prepared<Module>> PreparedChai`.
   - Each script run continues to construct a fresh, completely isolated Jint engine to prevent state leaking between
     runs. The prepared module is registered via `engine.Modules.Add("chai", b => b.AddModule(PreparedChai.Value))` and
     imported via `engine.Modules.Import("chai")`.
4. **Execution Limits & Resource Consumption:**
   - Chai loads under the exact same engine limits as user scripts (32 MB memory limit, recursion limit, timeout).
   - Module preparation cost: ~12 ms one-time startup cost.
   - Per-run load overhead: <3 ms execution time and <2 MB allocated memory, leaving >30 MB available for user scripts.
5. **Postman Response Assertions Plugin:**
   Postman's response assertions are implemented as a Chai plugin via `chai.use(...)`:
   - `to.be.ok`: When evaluated on a response object (`_isResponse`), asserts `code === 200` with the exact message:
     `expected response to have status code 200 but got <code>` (and negated `expected response not to have status code 200 but got <code>`).
     On non-response objects, delegates to Chai's standard `to.be.ok` truthiness check.
   - `to.have.status(number | text)`: Asserts numeric status code or textual reason string; throws
     `"status can only be checked on gm.response."` when invoked on non-response.
   - `to.have.header(name[, value])`: Asserts presence (and optional value) of a header with case-insensitive name matching;
     throws `"header can only be checked on gm.response."` when invoked on non-response.
   - `to.have.jsonBody()`: Asserts that `response.json()` parses successfully; throws
     `"jsonBody can only be checked on gm.response."` when invoked on non-response.
6. **Error Reporting & Line Number Tracking:**
   - Inside `pm.test`: Assertion failures are caught and recorded as failed test runs with Chai's assertion message
     (e.g., `expected 1 to deeply equal 2`), allowing script execution to continue.
   - Outside `pm.test`: Uncaught assertion failures report the exact line number in the user script `(line N)`.
     Because Jint's Proxy implementation drops call-site frames on property reads (getters like `.to.be.true` and typo
     checks like `.to.be.tru`), `gm.expect` and `gm.response.to` capture the caller's line via a lightweight stack probe
     (`markLine()`). `ScriptRunner.LineOf` inspects `j.Location`, falls back to searching `script:(\d+):\d+` in
     `j.JavaScriptStackTrace`, and finally falls back to the marked line.
   - Chai's native Proxy unknown-property error (`Invalid Chai property: <name>`) replaces the old "not supported by
     Ghostman yet" error for expect chains. All other unsupported members on `gm`/`pm` and `CryptoJS` keep their
     existing "not supported by Ghostman yet" errors.
7. **Script Completion:**
   - `ScriptCompletion` is updated to offer Chai's common assertion words along assertion chains (`expect(...).`,
     `pm.expect(...).to.`, `gm.response.to.have.`, etc.).
   - Common words are maintained in `ScriptCompletion.ChaiWords`, and `ScriptCompletionTests` verifies that every word
     in this list is exported by Chai.
8. **Sandbox Invariant:**
   Chai introduces no sandbox escape paths: `typeof require`, `process`, `globalThis.fetch`, and `setTimeout` remain
   `undefined` after loading Chai.

## Consequences
- Full compatibility with Postman and Chai assertion syntax.
- Scripts can use `deep.equal`, `oneOf`, `members`, `match`, `closeTo`, `keys`, `within`, `instanceOf`, `satisfy`,
  `nested.property`, and compound `not` assertions without error.
- Removed over 60 lines of brittle custom assertion code from `ScriptRunner.cs`.
- Local test suites (`Ghostman.Core.Tests`, `Ghostman.Presentation.Tests`, `Ghostman.Tests`) pass in full.
