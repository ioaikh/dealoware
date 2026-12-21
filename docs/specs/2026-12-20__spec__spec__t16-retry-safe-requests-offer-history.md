# T16 — Task document: request keys, the offer history

| Field | Value |
|-------|-------|
| Step | T16 of the General Plan, version 13 (Stage 1) |
| Implements | High Level Specification, version 14, items **E3.4** and **E3.7**, and nothing else |
| General Plan row | General Plan, version 13, row T16 |
| Depends on | T13, T14 and T15, all on `main` (`96b956b`, T15 merged as pull request #125) |
| Form | One short document in place of the architecture step, the specification and the plan, by the owner's answer of 20 December 2026 |
| Source | The T16 part of the 13 December build: commit `2e21a4f`, migration `20261213151914_T16OfferHistory` |
| Status | Written from the 13 Dec code, read against `main`; not yet built on `main`. Section 5 holds the owner's questions |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 14. **The 13 Dec code** is commit `2e21a4f`. **Key** is the value of the `Idempotency-Key` request header. **Receipt** is a row of the new table `RequestReceipts`. **Entry** is a row of the new table `OfferHistory`. **Sub** is a participant's public ID, as the negotiation's party fields show it.

The 13 Dec commit holds T14 to T24, T47, T49, T53 and T61 together. This document describes only T16's part, as it would sit on today's `main`. Where the 13 Dec T16 code is interleaved with a later step (events, the signed deal, field checks, the assistant's moves), the later part is left out here and named in section 6.

## 1. Scope

| HLS item | In short | Section |
|----------|----------|---------|
| E3.4 | A key on each changing action; a repeat with the same key from the same caller returns the first result and changes nothing more | 2.1 |
| E3.7 | An offer history that cannot be altered: every offer and decision added, nothing changed or removed, held by the database as the admin audit log is; the operator's corrections and removals added as new entries; readable by both parties and the operator | 2.2, 2.3 |

## 2. What is built

### 2.1 Request keys (E3.4)

Code: `DealIdempotency` (`src/Dealoware.Api/Endpoints/DealIdempotency.cs`), `RequestReceipt`, `RequestReceiptRepository`.

- **How it is sent.** An optional request header, `Idempotency-Key`. The value is trimmed; empty or blank counts as no key. No key: the action runs as today and nothing is stored.
- **Which actions read it, in the 13 Dec code:**

| Action | Route | Receipt stored |
|--------|-------|----------------|
| Place an offer | `POST /negotiations/{id}/offers` | Yes, in the place's own transaction, beside the offer |
| Accept | `POST /offers/{id}/accept` | Yes, after the accept's transaction has committed, in a second save |
| Withdraw | `POST /offers/{id}/withdraw` | Yes, after the withdraw's transaction has committed, in a second save |
| Close a negotiation | `POST /negotiations/{id}/close` | **Never.** It refuses a bad key and replays a stored receipt, but it stores none, so a repeat runs the close again |

  No other action reads the header: not the start of a negotiation, the counter or the decline, no listing action (create, edit, pause, resume, complete, reopen, remove), no profile, strategy or key change. See section 5.
- **Order of checks.** After the sign-in check (401) and before every other check: a key longer than 200 characters; then a stored receipt.
- **What is stored**, only when the action succeeds: the caller's sub, the key, the request path, the status code, the answer body as JSON (web defaults, camel case), the `Location` header if any, and the time. Refusals (400, 404, 409) are not stored. A receipt is kept for good: no time limit, and the table is add-only (2.4).
- **A repeat.** Same caller, same key, same path: the stored status, body and `Location` are sent again, as `application/json`, and nothing runs. A place repeat is `201` with the first offer and its `Location`; an accept repeat is `200` with the first answer, including the other party's contact email when the first answer held it (T14).
- **A key reused for a different call** (same caller and key, another path): 409, `{"error":"This idempotency key was already used."}`. The body is not compared: the same path with a different body gets the first answer.
- **Another caller's key** of the same value is a different key: receipts are unique on (caller, key).
- **Too long:** 400, `{"error":"Idempotency-Key must be at most 200 characters."}`.
- **Two repeats at once.** Both may pass the receipt check before either has stored one. Nothing is changed twice, because the action's own rules refuse the second: on a place, the second gets the first answer if its receipt insert breaks the unique index of (caller, key), or the T15 answer `You already have an open offer in this negotiation` (400) if the open-offer check or the slot's index refuses it first; on an accept or a withdraw, the second loses the conditional write and gets the T13 or T15 409. If the receipt index is broken and no receipt is found, the answer is 409, `{"error":"This request is already in progress."}`.

### 2.2 The offer history (E3.7)

Code: `OfferHistoryEntry`, `OfferRepository` (`StageHistory`, the history writes inside `MoveOpenOfferAsync` and the two cancel methods, `ListHistoryForPartyAsync`, `ListHistoryAsync`), `AdminEditEndpoints.PatchOffer`.

Each entry holds: `Id`, `NegotiationId`, `OfferId`, `Action`, `Actor` (a sub, `engine` or `operator`), `Amount`, `Currency`, `Terms` (a copy of the offer's values, read from the offer row), `CreatedAt` (the time of the move).

| Action | Written by | Actor |
|--------|------------|-------|
| `placed` | Placing an offer | the maker |
| `countered` | A counter, for the new offer | the counterer |
| `superseded` | A counter, for the offer countered | the counterer |
| `accepted` | An accept | the acceptor |
| `declined` | A decline | the decliner |
| `withdrawn` | A withdraw | the maker |
| `cancelled` | A party's close, for each open offer | the closer |
| `cancelled` | The negotiation's other open offers at an accept; the offers of lapsed negotiations on a single listing at an accept; the end-time task; a material listing edit and the listing's removal; T13's complete and reopen | `engine` |
| `operator-correction` | The operator's cancel of one offer in the admin console | `operator` |

- The moves write their entries through the offer repository, which is called inside each action's transaction; the unit of work saves them before it commits, so an entry and its change commit or roll back together. The cancel methods find the offers they cancelled by status Cancelled and the move's time.
- A counter writes two entries with the same time; an accept writes `accepted` and the `cancelled` entries with the same time.
- **Not written in the 13 Dec code:** T13's pause-limit task (its entries are added to the change tracker but never saved); the expiry on read (`CheckAndApplyExpiration` on `GET /negotiations/{id}`, on the party writes and in the inbound connector), which cancels open offers through the domain; the operator's close or expiry of a negotiation, which cancels its open offers through the domain; the operator's delete of offers or negotiations. On `main`, the end-time task saves nothing before it commits, so its entries are only written once a save is added there. See section 5.

### 2.3 Reading the history

- **Parties:** `GET /negotiations/{id}/history`. No valid sign-in: 401, no body. Not a party, no such negotiation, or the negotiation soft-deleted: 404, no body. Otherwise 200, a JSON array, oldest first (`CreatedAt`, then `Id`), every entry of the negotiation, those of soft-deleted offers included: `id`, `offerId`, `action`, `actor`, `amount`, `currency`, `terms`, `createdAt`. No paging.
- **Operator:** `GET /admin/api/negotiations/{id}/history`, behind the admin session gate, the CoreOwner only (otherwise 401, `{"error":"Unauthorized"}`). The same fields and order, for any negotiation, soft-deleted ones included; an unknown ID gives `[]`. No console page.

### 2.4 The database change

Migration `20261213151914_T16OfferHistory`, additions only:

| Table | Columns | Indexes |
|-------|---------|---------|
| `OfferHistory` | `Id` Guid key; `NegotiationId`, `OfferId` Guid; `Action` text ≤ 40; `Actor` text ≤ 200; `Amount` decimal(18,2) null; `Currency` text ≤ 3 null; `Terms` text ≤ 2000 null; `CreatedAt` required | `IX_OfferHistory_NegotiationId`, `IX_OfferHistory_OfferId` |
| `RequestReceipts` | `Id` Guid key; `CallerSub` text ≤ 200; `Key` text ≤ 200; `Path` text ≤ 300; `StatusCode` int; `Body` text; `Location` text ≤ 300 null; `CreatedAt` required | `IX_RequestReceipts_Caller_Key`, unique on (`CallerSub`, `Key`) |

No foreign keys. On PostgreSQL only, the migration turns on forced row security on both tables, with one policy to read and one to add, and none to change or remove (`offer_history_read`, `offer_history_add`, `request_receipts_read`, `request_receipts_add`). The lists that follow the schema gain both tables: `DatabaseTableGrants.ReadAndAddOnly`, beside the audit log, so `migrate` gives the API's login read and add only; `DatabaseCheck` (`CreatedAt`, no column that may change); `SqliteDateTimeOffsetRewrite` (`CreatedAt`).

**What holds it on each database.** PostgreSQL: the API's login may only read and add (as for the audit log); the table owner's changes and removals match no row under forced row security; a login with the right to skip row security is not held. SQLite: nothing, as for the audit log, whose trigger is PostgreSQL-only; the engine refuses SQLite outside development.

## 3. Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| An optional header named `Idempotency-Key` | The common name; today's callers (the Postman collection, the tests, the basic web page) send none and keep working | A required key, which breaks every caller |
| Receipts per (caller, key); the path compared, not the body | Simple and cheap; a reused key on another route is told | A hash of the body, which would also catch a changed repeat |
| The whole first answer stored | A repeat gets the first result word for word, without running anything | Reading the record again, which can differ from the first answer |
| Only successes stored | A refused call changed nothing, so judging its repeat again changes nothing twice | Storing refusals |
| Entries written by the offer repository, at each move | One place for every move, inside the move's transaction | An entry written by each endpoint |
| A copy of amount, currency and terms in each entry | The entry stands alone, whatever later happens to the offer row | Joining the offer at read time |
| Forced row security with no change or remove policy | The release check (T09, `ReleaseMigrationRules`) refuses raw SQL holding `DELETE` or `TRUNCATE`, so the audit log's trigger, which names both, cannot be written in a release migration | The audit log's trigger (question Q3) |
| No foreign keys | The rows are written only beside their offer; a new add-only table | Restricting foreign keys |
| The operator reads by an API route | The smallest form that lets the operator read it | A console page |

**Release and rollback.** The migration adds two tables new in this release, and its raw SQL holds none of the words the release check refuses, so the check passes, by reading; the tests in section 4 settle it. The previous release (`main` `96b956b`) maps neither table, so its API runs on the new schema as before. Its migrate step refuses a database holding a table in neither of its lists, as with T13's and T15's tables; a rollback skips that step (T13 specification, section 16.2, and the upgrade rehearsal). During a deploy overlap or after a rollback, the previous release places, counters, accepts, declines, withdraws, closes and ends offers without any entry, and ignores `Idempotency-Key`: a repeat it handles runs again, and only the action's own rules (the open-offer check, the conditional writes) stop a second change. What it leaves behind: offers with no `placed` entry, or with a `placed` entry and no entry for their end; nothing fills these holes later. Receipts stored before a rollback stay and are replayed after the roll-forward. The history is complete only for moves made by this release or later.

## 4. Tests

Tests named here are in `tests/Dealoware.Api.Tests/OfferHistoryRetryTests.cs` of the 13 Dec code: **Repeat** (`TheSameKey_ReturnsTheFirstOffer_AndDoesNotPlaceAnother`), **Withdraw** (`AWithdraw_IsInTheHistory_AndTheOriginalTermsStay`), **Reuse** (`TheSameKey_OnADifferentCall_IsRefused`). None runs on PostgreSQL.

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T16-01 | No key, or a blank one: the action runs as today; nothing stored | **No test** (Withdraw places without a key) |
| T16-02 | A key over 200 characters: 400 with its sentence | **No test** |
| T16-03 | A place repeated with the same key: the same 201, offer ID and `Location`; one offer only | Repeat (status, ID, one offer) |
| T16-04 | An accept repeated with the same key: the first answer; nothing more changed | **No test** |
| T16-05 | A withdraw repeated with the same key: the first answer | **No test** |
| T16-06 | A close repeated with the same key: the first answer | **No test.** Not met: close stores no receipt |
| T16-07 | A key reused on another path: 409 with its sentence | Reuse (status only) |
| T16-08 | The same key from another caller is a separate key | **No test** |
| T16-09 | Two repeats at once never change twice | **No test** |
| T16-10 | Place: a `placed` entry with amount, currency, terms and the maker | Repeat (action, amount) |
| T16-11 | Counter: `superseded` for the original, `countered` for the new | **No test** |
| T16-12 | Accept: `accepted`; the other open offers `cancelled` by `engine` | **No test** |
| T16-13 | Decline: `declined` | **No test** |
| T16-14 | Withdraw: `withdrawn`, with the terms as sent | Withdraw |
| T16-15 | A party's close: `cancelled` for each open offer, by the closer | **No test** |
| T16-16 | The end-time task, the listing paths, T13's complete and reopen: `cancelled` by `engine` | **No test** |
| T16-17 | The operator's cancel of one offer: `operator-correction` by `operator`; the offer's values unchanged | **No test** |
| T16-18 | An entry commits or rolls back with its change | **No test** |
| T16-19 | The other party reads the history; a stranger gets 404 | Repeat (the receiver reads it), Withdraw (stranger 404) |
| T16-20 | The operator reads the history; anyone else is refused | **No test** |
| T16-21 | PostgreSQL: the API's login may only read and add both tables | The existing `DatabaseRolesPostgresTests.Migrate_GivesTheAppExactlyTheListedRights_AndTheAppLoginIsNotPrivileged` and `DatabaseRolesCommandTests.EveryModelTable_IsInExactlyOneList`, once the tables are listed |
| T16-22 | PostgreSQL: the owner's change or removal of an entry changes nothing | **No test** (the audit log has `AdminAuditPostgresAppendOnlyTests`) |
| T16-23 | The migration passes the release check and leaves no pending model change | The existing `ReleaseMigrationRulesTests.TheMigrationsSinceTheLastRelease_OnlyAdd` and `DatabasePendingModelChangesTests`; the tests that pin the migration list then name it last |

## 5. Known limits and open questions

**Gaps found against the HLS items, in the 13 Dec code:**

1. **Keys on three actions and a half** (E3.4). Place, accept and withdraw store receipts; close reads the header but never stores one. The start of a negotiation, the counter, the decline, the listing actions, T13's complete and reopen, and the profile, strategy and key changes take no key.
2. **Receipts outside the action's transaction** (E3.4). Accept and withdraw store the receipt in a second save after the commit. A fault between the two, or two repeats at once, answer the repeat with a 409 instead of the first result. A place repeated at once may get the 400 open-offer answer instead of the first result.
3. **Paths that end or remove an offer without an entry** (E3.7): T13's pause-limit task, the expiry on read, the operator's close or expiry of a negotiation, the operator's delete. E3.7 names the operator's removal explicitly.
4. **Not held the same way as the audit log** (E3.7). The audit log's trigger refuses a change, a removal and an emptying of the table for every login, with an error. Forced row security lets the table owner's change or removal match nothing in silence, and does not cover emptying the table (`TRUNCATE`), which the owner may still do. Neither the audit log nor the history is held on SQLite.

**Limits, as built:**

- The receipts hold the accept's answer, including the other party's contact email when it was released, for good, in a table nobody can clean.
- Entries with the same time (a counter's two, an accept's several) are read in the order of their random IDs, not the order of the moves.
- The listing paths record the owner's own action as `engine`.
- The history holds offers only. A negotiation's start, a close or an expiry with no open offer, a pause and the agreement itself (beside the `accepted` entry) are not entries.
- No paging on either read; the operator has no console page; the Postman collection names neither the header nor the history route.
- A logical copy made with `pg_dump` as the table owner fails on a table under forced row security unless run with `--enable-row-security`. The engine's backups were not checked for this.

**Questions for the owner** (each with the recommended answer):

- **Q1.** Gaps 1 and 2: which actions take a key in T16? *Recommended: the seven negotiation and offer actions (start, place, counter, accept, decline, withdraw, close), each storing its receipt in the action's own transaction, and a repeat that loses a race to its twin answered with the first result. The listing, profile, strategy and key changes stay without a key, recorded as a known limit, as E3 is the negotiation part of the specification.*
- **Q2.** Gap 3: write an entry on every path that ends or removes an offer, the operator's removal and negotiation close or expiry included, and the expiry on read? *Recommended: yes.*
- **Q3.** Gap 4: hold the history as the audit log is, with its trigger (an error on any change, removal or emptying, for every login), beside the read-and-add grants? This needs one narrow rule in the release check: a trigger that only refuses changes, on a table new in the release. *Recommended: yes.*
- **Q4.** The receipts: keep them in an add-only table for good, as built? *Recommended: no. Make the receipts table changeable (the API's may-change list, no forced row security) and keep the rows without a time limit for now, so a later retention rule needs no schema change. Receipts are copies of answers, not a record E3.7 protects.*

## 6. What T16 does not include

| Left out | Step |
|----------|------|
| Events beside the entries (offer placed, accepted, withdrawn, offers cancelled), the signed deal record | T17 |
| Speed limits | T18 |
| The verified-email rule in the accept's answer, and so in its receipt | T20 |
| The assistant's doorway moves, which add `placed` and `countered` entries | T22 |
| The per-field check on terms | T61 |
| A retention rule for receipts; a console page for the history | Not planned here |
