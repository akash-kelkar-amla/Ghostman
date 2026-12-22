# Third-Party Notices

Ghostman incorporates third-party open-source software under the following licenses.

---

## Chai

- **Project:** Chai Assertion Library
- **License:** MIT License
- **Version:** 5.3.3
- **Source:** https://github.com/chaijs/chai
- **Vendored at:** `src/Ghostman.Core/Scripting/Vendor/chai.js`

```
MIT License

Copyright (c) 2017 Chai.js Assertion Library

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## Bundled Script Modules (`require`)

The following MIT-licensed JavaScript libraries are bundled in `src/Ghostman.Core/Scripting/Vendor/` for use inside the sandboxed script engine via `require(...)` (ADR 0091):

- **lodash** 4.18.1 — MIT License — https://lodash.com/ (`lodash.js`)
- **moment** 2.31.0 — MIT License — https://github.com/moment/moment (`moment.js`)
- **crypto-js** 4.2.0 — MIT License — https://github.com/brix/crypto-js (`crypto-js.js`)
- **uuid** 14.0.3 — MIT License — https://github.com/uuidjs/uuid (`uuid.js`)
- **cheerio** 1.2.0 (`cheerio/slim`) — MIT License — https://github.com/cheeriojs/cheerio (`cheerio.js`)

All five are distributed under the MIT License (same terms as above): permission is granted to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the software subject to inclusion of the copyright notice and license disclaimer, provided "AS IS" without warranty.
