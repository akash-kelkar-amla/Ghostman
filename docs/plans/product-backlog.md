# Product backlog after v1.3.0

Prepared 2026-12-23 from the open GitHub issues, `remaining-requirements.md`, `handover.md`, the QA charter and reports,
the ADRs and the code at `e500c62`. It continues the `BL-` ids of `remaining-requirements.md` §12; items done there are
not repeated.

**Priority:** P0 = fix or finish before more people use it. P1 = next release. P2 = after that. P3 = when there is demand.
**Effort (rough, not estimated with the team):** S = small, M = medium, L = large.
**Source:** *Tracked* = already in an issue, plan or ADR. *Found* = seen in the code during this review.
*Proposed* = a new idea that needs the owner's agreement.

## P0: before widening use

| # | Id | Item | Why now | Done when | Effort | Source |
|---|---|---|---|---|---|---|
| 1 | BL-24 ([#279](https://github.com/akash-kelkar-amla/Ghostman/issues/279)) | View-only teammates break their own sync | The app offers a "viewer" role and the server refuses a viewer's push (403), but the app does not stop a viewer editing. `SharingViewModel.SyncAsync` handles only "too large" per collection, so the refusal ends the whole round and collections later in the list do not sync. | One refused collection never stops the others; a viewer sees the collection is read-only and can copy it or discard their edits; tests with two accounts | M | Found (read in code, not reproduced) |
| 2 | BL-25 ([#280](https://github.com/akash-kelkar-amla/Ghostman/issues/280)) | Collection runner sends gRPC requests as HTTP | `CollectionRunner.CollectRequests` takes every request and sends it through the HTTP path. gRPC shipped in 1.3.0, so mixed collections give misleading failures. | gRPC requests are shown as skipped with a reason (running them is BL-31); test | S | Found (read in code, not reproduced) |
| 3 | BL-02 ([#281](https://github.com/akash-kelkar-amla/Ghostman/issues/281)) | Finish the personal sync dogfood (`RQ-4.5`) | The two weeks that started 2026-12-09 end today, but no signed-in sync against the hosted server is recorded, including after the 1.3.0 deploy. | A signed-in sync is checked and logged; findings filed; go / no-go for the opt-in beta recorded | S | Tracked |
| 4 | BL-26 ([#282](https://github.com/akash-kelkar-amla/Ghostman/issues/282)) | Sign the installers | The repository has no signing secrets, so the 1.3.0 Windows and macOS packages went out unsigned and users can get OS security warnings. The release workflow already supports signing. | Windows installer signed; macOS app signed and notarised; both checked on a clean machine | S, plus buying certificates | Tracked (ADR 0066) |
| 5 | BL-10 | Initial vs current variable values (#243) | Keeps session tokens set by scripts out of exports and sync, so it should land before the beta. | Acceptance criteria of #243 | M | Tracked, **merged into `dev`** (2026-12-23), not released |

## P1: next release

| # | Id | Item | Why | Done when | Effort | Source |
|---|---|---|---|---|---|---|
| 6 | BL-28 ([#283](https://github.com/akash-kelkar-amla/Ghostman/issues/283)) | Full QA pass on Teams, sync, gRPC and menus | The last full report (2026-12-08) predates Teams and gRPC, and could not test sharing, sync, context menus or file dialogs. | Charter areas 7, 13, 17, 19 and gRPC run with two real accounts; findings filed | M | Tracked (charter) |
| 7 | BL-33 ([#284](https://github.com/akash-kelkar-amla/Ghostman/issues/284)) | Trust prompt for scripts from other people | A teammate's pre-request script can still redirect a request so that a secret is sent elsewhere. ADR 0084 left this as a follow-up; Teams makes it more likely to matter. | New or changed scripts from others need approval before they run; ADR; tests | M | Tracked (ADR 0084) |
| 8 | BL-39 ([#297](https://github.com/akash-kelkar-amla/Ghostman/issues/297)) | Keep items from a newer version instead of failing on them | One unknown request kind makes an older app's whole pull fail, and an unknown auth type is silently read as None. Must ship one release before WebSocket (BL-15b). | Unknown values survive pull, save, push and the server; other items unaffected; tests | M | Found (confirmed against the built Core) |
| 9 | BL-30 ([#285](https://github.com/akash-kelkar-amla/Ghostman/issues/285)) | Finish hosted-service hardening | Two "before real users" boxes are still open in `docs/deploy/azure.md`. | Connection string is a Key Vault reference; own domain and certificate live, or consciously declined | S | Tracked |
| 10 | BL-29 ([#286](https://github.com/akash-kelkar-amla/Ghostman/issues/286)) | Hands-on check on macOS and Linux | CI passes there, but the charter says the Keychain and Secret Service key stores are untested on real machines. | Secrets survive a restart on macOS 13+ and Ubuntu LTS; charter updated | S–M | Tracked |
| 11 | BL-15a | Server-Sent Events (#247) | Common in LLM APIs; today nothing shows until the stream closes. Design is written (ADR 0078) and GraphQL already has SSE code to reuse. | Acceptance criteria of #247. It settles the reconnect conflict with ADR 0078: a manual Reconnect, never automatic | M | Tracked |
| 12 | BL-27 ([#287](https://github.com/akash-kelkar-amla/Ghostman/issues/287)) | Import OpenAPI 3 | There is no OpenAPI import today, only Postman files and cURL. It is the quickest way to bring an existing API in. | JSON and YAML files become a collection with folders, parameters, auth and example bodies; ADR | M–L | Proposed |
| 13 | BL-15b | WebSocket requests (#248) | Largest remaining protocol gap. Request kinds now exist because of gRPC, so less groundwork is left than ADR 0079 assumed. | Acceptance criteria of #248; BL-39 released first | L | Tracked |

## P2: after that

| # | Id | Item | Notes | Effort | Source |
|---|---|---|---|---|---|
| 14 | BL-32 ([#288](https://github.com/akash-kelkar-amla/Ghostman/issues/288)) | Command-line runner with JUnit report | Runs a collection in CI and returns a failing exit code. The run logic is already in Core; needs an ADR for the new project. | M | Proposed |
| 15 | BL-12 | Visualizer, image and PDF preview (#245) | HTML preview is done. Images are the cheap first slice. | M | Tracked |
| 16 | BL-31 ([#289](https://github.com/akash-kelkar-amla/Ghostman/issues/289)) | gRPC follow-ups | Run gRPC in the collection runner, `.proto` text import, saved responses. | M–L | Tracked, except the runner part (Found) |
| 17 | BL-20 ([#290](https://github.com/akash-kelkar-amla/Ghostman/issues/290)) | Sign out everywhere, device list | Lost-device story; needs Auth0 management credentials on the server. Move to P1 if the beta goes beyond the team. | M | Tracked |
| 18 | BL-34 ([#291](https://github.com/akash-kelkar-amla/Ghostman/issues/291)) | Version history and restore for shared collections | Part of R4. Protects teams from a bad edit or delete. | L | Tracked |

## P3: when there is demand

| Id | Item | Effort | Source |
|---|---|---|---|
| BL-35 ([#292](https://github.com/akash-kelkar-amla/Ghostman/issues/292)) | Postman's random-data names (`$randomFirstName`, …) | S | Tracked |
| BL-36 ([#293](https://github.com/akash-kelkar-amla/Ghostman/issues/293)) | More per-request settings: max redirects, HTTP version, cookie jar off | S | Tracked |
| BL-37 ([#294](https://github.com/akash-kelkar-amla/Ghostman/issues/294)) | Hosted mock server with a shared URL | L | Tracked (ADR 0081) |
| BL-38 ([#295](https://github.com/akash-kelkar-amla/Ghostman/issues/295)) | GraphQL: remaining spec rules, AWS AppSync subscriptions | M | Tracked |
| BL-22 ([#296](https://github.com/akash-kelkar-amla/Ghostman/issues/296)) | Rest of the sync ideas: encrypted secret sync (R1), push instead of polling (R2), field-level merge (R3), SQLite store (R5) | L each | Tracked; decide on dogfood data |

## Suggested releases

| Release | Contents |
|---|---|
| 1.3.1 | BL-24, BL-25, and BL-26 if the certificates are ready |
| 1.4.0 | BL-10, BL-33, BL-39, BL-15a, with BL-28 as the release check; then open the sync beta (BL-02, BL-30) |
| 1.5.0 | BL-27, BL-15b, BL-29 |

## Housekeeping

- Close #244: persistent and hand-added cookies shipped (ADR 0077), but the issue is still open.
- `qa/CHARTER.md` says collection variables are not shared; ADR 0072 and the code sync the non-secret ones.
- Full requirements for each item are in its GitHub issue (#279 to #297). BL-10, BL-12 and BL-15 use the older issues #243, #245, #247 and #248.

## Decisions for the owner

1. Buy the Windows certificate and Apple developer membership for BL-26?
2. Agree to the two proposed items, BL-27 (OpenAPI import) and BL-32 (command-line runner)?
3. Who joins the sync beta after the team? This decides whether BL-20 moves up.
