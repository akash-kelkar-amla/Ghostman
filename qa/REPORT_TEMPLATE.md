# Ghostman QA report - {{run id}}

| | |
|---|---|
| Build under test | branch `…`, commit `…` (`git status`: clean / dirty) |
| Date / tester | … / qa-engineer agent |
| Environment | Windows build …, .NET SDK …, display scale …%, theme(s) tested … |
| Test data | throw-away data file `artifacts/data.json`; echo server `qa/tools/echo-server.ps1` on port … (log `artifacts/server.jsonl`) |
| Baseline | Postman desktop (version …; docs consulted: …) |
| Automated suite | `dotnet test`: N passed / M failed (`artifacts/dotnet-test.txt`) |

## 1. Summary
- **Verdict:** ship / ship with known issues / do not ship - one sentence why.
- Findings: S1 … · S2 … · S3 … · S4 … (Defects … · Deviations … · Gaps confirmed …)
- Top issues (IDs and titles, worst first).
- What was **not** tested and why.

## 2. Coverage
| Area (charter) | Cases run | Pass | Fail | Blocked | Not run | Notes |
|---|---|---|---|---|---|---|

## 3. Issues
Number them `QA-001`, `QA-002`, … (never reuse a number). One block per issue:

### QA-001 - short, specific title (what is wrong, where)
| | |
|---|---|
| Type / Severity / Priority | Defect · S2 · P1 |
| GitHub issue | (link, filled in after filing) |
| Area | e.g. 4 Body / coloured editor |
| Found in | commit `…`, theme Dark, scale 100% |
| Frequency | always (3/3) / intermittent (2/5) |
| Postman baseline | what Postman does, with doc link or "observed in Postman v…", and confidence (certain / believed) |

**Preconditions / test data:** …

**Steps to reproduce**
1. …
2. …

**Expected result:** what should happen (and why - requirement, ADR, or Postman behaviour).

**Actual result:** what happened, factual, with exact text/values seen.

**Evidence:** `artifacts/QA-001-1-before.png`, `artifacts/QA-001-server.txt` (what the server received), `artifacts/QA-001-ui-dump.txt`, …

**Notes:** suspected cause (clearly marked as a hypothesis), workaround, related issues, regression of … (PR/commit if known).

## 4. Test log
One line per case: `ID · area · what was done · expected · result (pass/fail/blocked) · evidence`. Include the cases that **passed** - they are the proof of coverage.

## 5. Known gaps confirmed
Bulleted, each with how it showed up (e.g. "no Cancel button while a 10 s request runs").

## 6. Retest of earlier reports
Table: earlier ID · title · status now (fixed / still failing / cannot reproduce) · evidence.

## 7. Artifacts index
List every file under `artifacts/` with one line each.
