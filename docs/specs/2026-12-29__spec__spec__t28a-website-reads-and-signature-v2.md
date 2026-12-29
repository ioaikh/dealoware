# T28a — Task document: the reads a website's pages need, and version 2 of the Platform's signature

| Field | Value |
|-------|-------|
| Step | T28 of the General Plan (Stage 3), its engine part, first pull request |
| Implements | High Level Specification: **E2.1** (one listing of somebody else; the owner's short list), **E3.10** (a negotiation names its listing and where it stands), **P1.2** (what a signed call protects), and the engine's side of **X13** (the contract). Constraints it keeps: **E7.3** and **S7** (no identity before an accept), **S6** (an assistant key works only at the doorway) |
| Depends on | T11, T15, T20, T23, T25e, T61. Written at `main` `4061ecf4` |
| Status | Written and built on 29 December 2026 on `claude/t28a-reads`. The contact email of a negotiation is this part's second pull request: `2026-12-29__spec__spec__t28-negotiation-contact-email.md` |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only |

## 1. Scope

Four things: two reads, two members on the reads of a negotiation, version 2 of the signature with the nonces of accepted calls, and two lines of the database check. No migration. The routes and their answers are in the README ("Read Somebody Else's Listing (T28)", "List Own Artifacts", "List Negotiations and Offers (T15)", "The signature").

Not here: who a listing's owner is, its status or the reason it is not on offer; its category, kind and structured place, which T11 keeps out of the answers; any change to the assistant doorway, the start or the close.

## 2. The reads

1. **One rule** decides who sees a listing in all of them (`IArtifactRepository.GetSightsAsync`): never a removed one; its owner; whoever T11's search rule shows it to (`ListingSearchStore.WhoIsShown`, the search's own expression, so the two cannot differ); and a party of a negotiation on it, in any state, while it has no open hold (T61: a `Paused` listing can have one).
2. **`GET /search/artifacts/{id}`** answers everything else with one 404 without a body. The caller's own listing is among it: its owner has `GET /artifacts/{id}`. The route is not marked as a search, so it uses up none of the caller's searches.
3. **Photos** keep T23's stricter rule: a party who is not the owner gets them only while a search would show the listing.
4. **The photo store may be down.** Then `cover` is null and `photos` is null, with `photoCount` above zero, and the rest is answered.
5. **A listing's name** is its part's; of several, the first by `StringComparer.OrdinalIgnoreCase`, then `Ordinal`.
6. **Cost.** A page of negotiations takes a fixed number of statements, whatever its size.
7. An assistant key is 403 at all of them, by T20's gate.

## 3. The signature

1. **Version 2.** The header gains `v=2`; the text starts with `v2` and ends with `Content-Type` and `If-Match`, as sent. Version 1 stays byte for byte, but not with an `If-Match`, and neither version may have either header twice. Every refusal is T20's 401.
2. **Nonces** (`PlatformNonces`). Each copy keeps the nonce of every accepted call, of both versions and under its key ID, while the call's time would be accepted: up to two minutes. In memory only, as 16-byte hashes; the database is not written. The nonce is taken last, when the call is through every speed limit, so a call that got a 429 can be sent again and the copy holds no more than the Platform's limit lets in.
3. **Full.** 60,000 are two minutes at the limit of 30,000 calls a minute. None is dropped early: a version 2 call is then 503 with nothing done, with at most one Warning line a minute, and version 1 goes on as before.
4. **What changes for a version 1 caller.** The same signed call sent twice to one copy is 401 the second time. Before, only a power's was, and only when the power's row was written: a power whose transaction failed could be sent again unchanged. Now every retry is signed again.
5. **Several copies.** The memory is each copy's own. A copied call can still reach another copy once within its minute; a power's cannot (`PlatformUses`).

## 4. The database check

`DeliveryDestinations` lists `LastTriedAt` as the column that says a row changed, and the hash of `EventDeliveryLease` leaves out `Holder`, `LapsesAt` and `PlatformSeenAt`, which the delivery task writes all the time. `PlatformDeliveriesFrom`, set once, is still compared. So a delivery during a restore test is no difference.

## 5. Tests

| Test | What | Where |
|------|------|-------|
| T28-19 | Who may read one listing, for each status, hold, removal, a suspended owner, party, stranger and owner; the same 404; the photos; the short list in pages; `listing` and `standing` for both sides; no owner in any answer; an assistant key; the database check's two lines | `ListingReadTests`, `DatabaseCheckPostgresTests`, `StrategyStartMigrationTests` |
| T28-20 | Examples 31 to 33 of `contracts/platform/v1/`, byte for byte and through the real pipeline | `PlatformContractTests` |
| T28-21 | Both versions; each header changed, dropped, added or twice; the same call twice and at the same time; a full copy; the time a nonce is kept | `PlatformSignatureV2Tests` |

CI runs them on SQLite and on PostgreSQL. The Postman collection's `24-Website-Reads` shows the reads.

## 6. Release and rollback

Nothing to set and nothing to migrate. An engine from before T28 refuses version 2, so before such a rollback the Platform goes back to version 1 first.
