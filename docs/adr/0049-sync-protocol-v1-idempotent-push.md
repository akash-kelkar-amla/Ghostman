# ADR 0049: Sync protocol v1: versioned routes, idempotent pushes, unknown fields kept

Status: accepted (2026-11-18; plan step 3.2, which reserved ADR 0038 for this before numbers moved on)

## Context
Two sync invariants fail today and their tests are skipped (plan section 9):

- **I4, sending a request again equals sending it once.** When a push reaches the server but its answer is lost,
  the device still thinks its change is unsent. The next sync pushes it again on the old base revision, and the
  server answers with a conflict against the device's own change. Worse, the simulator (seed 58) shows that
  deleting such an item locally tells the server nothing: the item looks never-synced, so no delete is queued, and
  it stays on the server for everyone else.
- **I14, an older client never destroys fields written by a newer one.** Requests and folders are read into the
  client's model, so a field this version does not know is dropped and the next push writes the item back without it.

The routes are also unversioned (`/collections/...`), so the first incompatible change would break every client in
the field at once.

## Decision
1. **Routes are versioned in the path: `/v1/...`.** The client calls `/v1`. The unversioned routes stayed as
   aliases of v1 for clients already installed, and were removed on 2026-12-24: every release calls `/v1`. A future
   incompatible protocol is `/v2` served beside `/v1`. Nothing else is negotiated: with one protocol version there is
   nothing to choose, and a header-based minimum client is added with the first change that needs one (plan
   step 3.4's kill switch is the other half of that).
2. **Every push carries an idempotency key** (`Idempotency-Key` header, a GUID the client makes per push). The
   server keeps a **receipt** per collection and key: the push's answer. A push whose key it has seen changes nothing
   and returns that answer again. Receipts are kept for the last 200 pushes of a collection (the JSON store) or
   7 days (`push_receipts` in the PostgreSQL store, ADR 0046), long enough for any retry a device makes.
3. **The client remembers an unanswered push.** Before sending, the collection records the key and, per item, the
   content hash it sent (`Collection.PendingPush`, saved with the data). At the start of the next sync, a pending
   push is settled first: `GET /v1/collections/{id}/receipts/{key}`.
   - Found: the client applies that answer as if it had arrived. An accepted item takes its revision; if it was
     edited again since, it stays dirty on top of that revision (so the next push is a plain edit, not a conflict).
     An item deleted here in the meantime gets its delete queued against that revision.
   - Not found (the push never arrived): nothing was applied; the changes are simply still unsent.
   - Either way the pending push is cleared and the sync goes on as usual.
4. **Content that is already equal is never a conflict.** If a pull brings an item whose content is exactly what a
   dirty local item holds, the local item takes the server's revision and is clean. The same holds for a push answer
   whose conflict carries the content that was sent, and for a delete whose conflict is a tombstone. This covers a
   push sent twice below the client, and a device that crashed back to a save made before it learned of its push
   (its receipt key is gone with the crash).
   When the content differs instead, the item cannot simply look never-synced any more: a pull has moved the cursor past
   the server's version, and a delete here would tell the server nothing (#301). The item's revision becomes
   `ISyncItem.Unacknowledged` (-1): it matches no server revision, so the conflict is still reported, and a delete is
   sent and answered with the conflict "deleted here, changed there". *Added 2026-12-31.*
   "Keep mine" takes the server's content hash together with its revision, so editing the item back to what was last
   synced is still sent. *Added 2026-12-31.*
5. **Unknown fields survive.** Requests and folders keep JSON properties this version does not know
   (`[JsonExtensionData]`), in `data.json` and on the wire, and send them back unchanged. They count toward the content
   hash like any other field.

## Options considered
- **Receipts only.** Closes a lost answer and a duplicate delivery, but not a crash between the push and the next
  save: the key is gone. Point 4 is needed anyway and costs a few lines.
- **Content equality only, no receipts.** Smaller, and enough for a push sent twice. But when a teammate edits an item
  after our lost push arrived, the next pull brings their content, which matches nothing we hold: the user sees a
  conflict with a version that was already built on ours. With a receipt the client knows its push landed and
  takes the teammate's edit cleanly, which is what sending once would have done (I4).
- **Re-sending the whole pending push under the same key.** The server would answer from the receipt or apply it
  fresh. It means storing every pushed body locally until answered (saved responses can be megabytes). Asking for
  the receipt sends nothing that may be stale.
- **Queue every delete of a never-synced item.** Closes seed 58 without receipts, at the cost of a tombstone on the
  server for every request created and deleted offline. Receipts plus point 4 close it without that.
- **Header versioning or content negotiation.** Hides the version from logs and proxies; the path is simplest to route
  and to retire.
- **A schema version per item and refusing newer items.** Needed only when a field changes meaning, not when one is
  added (point 5 covers that). Deferred to the first such change.

## Trade-offs
- The server stores up to 200 answers per collection; each lists ids and revisions only (accepted items carry no body).
- A conflict whose two sides are byte-for-byte equal is no longer shown. That is a feature: there is nothing to decide.
- `data.json` gains `PendingPush` on shared collections, local only, never synced.
- An item from a newer client is stored and re-sent with fields this version shows nothing of; editing the item here
  keeps them.

## How it is verified
- `SyncInvariantsTests` I04 and I14 run (not skipped): a lost answer then a retry gives no conflict and one server
  item; a field from a newer client survives the round trip.
- The simulator's former known-gap seeds (58, 62, 532, 972, 1142) run, and the script deletes items whose push was never acknowledged
  like any other.
- Store tests: a repeated key returns the first answer and changes nothing; receipts are kept per collection and
  pruned; a receipt is visible only to members.
- Route tests: `/v1` answers and the unversioned routes are gone (404).
