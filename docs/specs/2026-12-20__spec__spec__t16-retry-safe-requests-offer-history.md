# T16 — Task document: request keys, the offer history

| Field | Value |
|-------|-------|
| Step | T16 of the General Plan, version 13 (Stage 1) |
| Implements | High Level Specification, version 14, items **E3.4** and **E3.7**, and nothing else |
| General Plan row | General Plan, version 13, row T16 |
| Depends on | T13, T14 and T15, all on `main` (`aeec599`, T15 merged as pull requests #125 and #126) |
| Form | One short document in place of the architecture step, the specification and the plan, by the owner's answer of 20 December 2026 |
| Source | The T16 part of the 13 December build (commit `2e21a4f`, migration `20261213151914_T16OfferHistory`), rebuilt on `main` to the owner's decisions of 20 December 2026 |
| Status | Built on branch `claude/t16-retry-history`. Section 2 is the design as built; section 5 records the review findings and the owner's decisions; section 6 the actions left without a key |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 14. **The 13 Dec code** is commit `2e21a4f`. **Key** is the value of the `Idempotency-Key` request header. **Receipt** is a row of the new table `RequestReceipts`. **Entry** is a row of the new table `OfferHistory`. **Sub** is a participant's public ID, as the negotiation's party fields show it.

The 13 Dec commit holds T14 to T24, T47, T49, T53 and T61 together. T16 takes only its own part of it; where the 13 Dec T16 code is interleaved with a later step (events, the signed deal, field checks, the assistant's moves, speed limits, the verified-email rule), the later part is left out and named in section 7.

## 1. Scope

| HLS item | In short | Section |
|----------|----------|---------|
| E3.4 | A key on each deal action; a repeat with the same key from the same caller returns the first result and changes nothing more | 2.1 |
| E3.7 | An offer history that cannot be altered: every offer and decision added, nothing changed or removed, held by the database as the admin audit log is; the operator's corrections and removals added as new entries; readable by both parties and the operator | 2.2, 2.3, 2.4 |

## 2. What is built

### 2.1 Request keys (E3.4)

Code: `DealIdempotency` and `DealKey` (`src/Dealoware.Api/Endpoints/DealIdempotency.cs`), `RequestReceipt`, `IRequestReceiptRepository`, `RequestReceiptRepository`.

- **How it is sent.** An optional request header, `Idempotency-Key`. The value is trimmed; empty or blank counts as no key. No key: the action runs as before and nothing is stored.
- **Which actions read it** (decision 1): the seven deal actions.

| Action | Route | Route name |
|--------|-------|------------|
| Start a negotiation | `POST /negotiations` | `CreateNegotiation` |
| Place an offer | `POST /negotiations/{id}/offers` | `PlaceOffer` |
| Counter | `POST /offers/{id}/counter` | `CounterOffer` |
| Accept | `POST /offers/{id}/accept` | `AcceptOffer` |
| Decline | `POST /offers/{id}/decline` | `DeclineOffer` |
| Withdraw | `POST /offers/{id}/withdraw` | `WithdrawOffer` |
| Close a negotiation | `POST /negotiations/{id}/close` | `CloseNegotiation` |

  Every other changing action takes no key: section 6.
- **Order of checks.** The sign-in check (401); then the key: longer than 200 characters is 400, `{"error":"Idempotency-Key must be at most 200 characters."}`. Then the action's own checks of who may see what it names (404: not a party, no such negotiation or offer, not the offer's receiver for accept, decline and counter, not its maker for withdraw). Then the stored receipt, if any (review S4: access before a replay). Then the action's other checks.
- **The request a key names** (decision 2, review N1): the route name, the route values (sorted by name; a GUID in one lower-case form, however the caller wrote it) and the SHA-256 of the body as bound, written again as JSON, so spacing and member order do not count. The same caller and key with another route, other route values or another body: 409, `{"error":"This Idempotency-Key was already used for another request. Send a new key for a new request."}`. Another caller's key of the same value is another key: receipts are unique on (caller, key).
- **A repeat of the same request.** The caller must still see what the stored answer names: its negotiation (not soft-deleted, the caller a party) and its offer (not soft-deleted); otherwise 404, no body. Then the stored status, body and `Location` are sent again, with the content type of the engine's JSON answers, `application/json; charset=utf-8` (review N4), and nothing runs.
- **The receipt is written inside the action's transaction** (decision 1, review S1, B1). Its claim (caller, key, route name, route values, body hash, time) is the first statement of the action's transaction, so a twin request with the same caller and key waits on the unique index `IX_RequestReceipts_Caller_Key` until the first ends. The answer (status, body, `Location`, the negotiation and offer it names) is filled in before the commit. The claim commits or rolls back with the action.
- **Refusals are not stored** (decision 3). A refused or failed action rolls back with its claim, so a repeat of a refused request is judged again, by the rules as they stand then.
- **Two twins at once.** The second either waits on the claim and then breaks the unique index, or runs its checks after the first committed and is refused by them (the open-offer rule, a conditional write that matches nothing, the engine's write conflict). In each case `DealIdempotency.RunAsync` looks for the first one's receipt and answers with it. Only if the index is broken and no receipt can be read is the answer 409, `{"error":"This request is already in progress."}`.
- **The accept's receipt holds neither the other party's contact email nor its display name** (decision 4; the display name by the review of pull request #127, as it is a person's name). The stored copy of an accept's answer has `counterpartyContactEmail` and `counterpartyDisplayName` empty. A repeated accept fills both again: the contact by T14's rule (`ContactRelease.ForAcceptedOfferAsync`: the accept grant and the field policy, as `GET /offers/{id}` reads it): released, the current contact email; not released, the answer sealed (`identitySealed` true, `includesContactEmail` false, no email). The display name by the field policy, as the first answer read it; the other party deleted, none.
- **The receipts table may change** (decision 5): it is on the API's may-change list (the claim is filled in), and its rows are kept without a time limit for now. No clean-up job.
- **Answers built without saving the read copies** (review B1). The accept, decline, withdraw and close answers are built from the read copies with the new status written into the answer only; the tracked rows are not changed, so the unit of work's save before the commit never writes them a second time (the 13 Dec code's second save tripped the offer's concurrency token and answered a committed accept with 409).

### 2.2 The offer history (E3.7)

Code: `OfferHistoryEntry`, `IOfferRepository` (`MoveOpenOfferAsync`, `CancelOpenOffersOfListingAsync`, `CancelOpenOffersOfNegotiationsAsync`, `RecordHistory`, `ListHistoryAsync`), `OfferRepository`, `ExpiryOnRead`, the admin edit and delete endpoints.

Each entry holds: `Id`, `NegotiationId`, `OfferId`, `Action`, `Actor` (a sub, `engine` or `operator`), `Amount`, `Currency`, `Terms` (a copy of the offer's values at the time of the entry), `CreatedAt` (the time of the move). The repository's change methods take the actor as a required parameter.

Every path that adds, ends or removes an offer writes its entries in the same transaction as the change (decision 6):

| Path | Action | Actor |
|------|--------|-------|
| Place | `placed` | the maker |
| Counter | `superseded` for the offer countered, `countered` for the new one | the counterer |
| Accept | `accepted` | the acceptor |
| Accept: the negotiation's other open offers; on a single listing, the open offers of the lapsed negotiations it expires | `cancelled` | `engine` |
| Decline | `declined` | the decliner |
| Withdraw | `withdrawn` | the maker |
| A party's close | `cancelled`, for each open offer | the closer |
| The end-time task (T15, `NegotiationExpiryPass`) | `cancelled` | `engine` |
| The expiry on read (`ExpiryOnRead`): `GET /negotiations/{id}`, the party moves that find the end time passed, the inbound connector routes | `cancelled` | `engine` |
| T13's pause-limit task (`NegotiationPauseLimitPass`) | `cancelled` | `engine` |
| T13's complete and reopen, for the paused negotiations they end | `cancelled` | the listing's owner |
| A material listing edit; the listing's removal | `cancelled` | the listing's owner |
| The operator's close or expiry of a negotiation | `cancelled`, for each open offer | `operator` |
| The operator's cancel of one offer | `operator-correction` | `operator` |
| The operator's delete of an offer, a negotiation or a participant (Spec §11.2's cascade); a listing's delete removes no offer itself, as it is refused while any of its negotiations is not deleted: the delete of its last negotiation, which comes first, removes them | `removed`, for each live offer it removes | `operator` |

- **Which offers a bulk cancel changed** (review N2). The two cancel methods first hold the open offers they will cancel (a conditional update that changes nothing but takes the row locks), then read those offers' IDs, then cancel exactly those IDs and write one entry for each. No offer is matched by its time of change.
- **The expiry on read writes once** (review of pull request #127). The expiry on read moves the version (the concurrency token) and the time of change of the negotiation and of each offer it cancels, as the end-time task's write does, and saves them with the entries in one save. The save is therefore a conditional write: of two readers that loaded the same lapsed negotiation, the second's save matches nothing and rolls back with its entries, and the entries are written once. What the losing caller gets depends on the path. A plain read (`GET /negotiations/{id}` and the three inbound connector routes, `ExpiryOnRead.ApplyOnReadAsync`) is never refused for it: it drops its copy, reads the negotiation again, applies the expiry to that copy if still due, and answers 200 with what is stored, as both readers did before T16. The same holds when the write that got in ahead was not another reader's but a party's accept, the operator's write or the listing's removal: before T16 such a read answered the engine's 409; now it answers 200 with the new state (no such negotiation for the caller any more: 404). A party move (place, counter, accept, decline, withdraw, close) that loses keeps the engine's 409, as any write that lost to another. Before, the expiry moved no version, so both readers saved and each offer got two `cancelled` entries. The fix keeps the read's own save (rather than the task's separate statements), so the existing race tests that stop the read at its save still reach that save; three of them now pin the 200 of a plain read (section 4).
- **Saved before the commit** (review S7). The end-time task and the pause-limit task save their entries before they commit, as the actions' unit of work does.
- **Order.** Entries are read oldest first: by `CreatedAt`, then by the order of the moves at one time (`placed`, `superseded`, `countered`, the party's decision, then `cancelled` and `operator-correction`, then `removed`), then by `Id`.

### 2.3 Reading the history

- **Parties:** `GET /negotiations/{id}/history` (route name `GetNegotiationHistory`). No valid sign-in: 401, no body. Not a party, no such negotiation, or the negotiation soft-deleted: 404, no body. Otherwise 200, a JSON array of every entry of the negotiation: `id`, `offerId`, `action`, `actor`, `amount`, `currency`, `terms`, `termsWithheld`, `createdAt`. No paging. For an offer the operator has removed, every entry stays, with `terms` null and `termsWithheld` true (decision 8).
- **Operator:** `GET /admin/api/negotiations/{id}/history` (route name `AdminGetNegotiationHistory`), behind the admin session gate, the CoreOwner only (otherwise the admin read's 401). It follows the admin read rules (review N3): no such negotiation, or a soft-deleted one with the "Show deleted" toggle (`includeDeleted=true`) off, is the admin 404; each value passes the field policy under the class of the offer's own field (`action` under the offer status, `amount`, `currency` and `terms` under theirs, `createdAt` under the entity times, `offerDeleted` under the soft-delete time). The answer is `{"items":[...]}`: every entry with its terms, those of removed offers too (decision 8), and `offerDeleted: true` for a removed offer. A read: no audit row. No console page.

### 2.4 The database change

Migration `20261213151914_T16OfferHistory` (the 13 Dec ID, in `main`'s style), additions only:

| Table | Columns | Indexes |
|-------|---------|---------|
| `OfferHistory` | `Id` Guid key; `NegotiationId`, `OfferId` Guid; `Action` text ≤ 40; `Actor` text ≤ 200; `Amount` decimal(18,2) null; `Currency` text ≤ 3 null; `Terms` text ≤ 2000 null; `CreatedAt` required | `IX_OfferHistory_NegotiationId`, `IX_OfferHistory_OfferId` |
| `RequestReceipts` | `Id` Guid key; `CallerSub` text ≤ 200; `Key` text ≤ 200; `RouteName` text ≤ 100; `RouteValues` text ≤ 300; `BodyHash` text 64; `NegotiationId`, `OfferId` Guid null; `StatusCode` int; `Body` text; `Location` text ≤ 300 null; `CreatedAt` required | `IX_RequestReceipts_Caller_Key`, unique on (`CallerSub`, `Key`) |

No foreign keys. On PostgreSQL only, the migration adds the function `dealoware_offer_history_append_only`, which raises `OfferHistory is append-only`, and two triggers on `OfferHistory`: `offer_history_append_only_row` (before an update or delete of each row) and `offer_history_append_only_truncate` (before an emptying of the table), as migration `20261006000380` does for the audit log (decision 7). The lists that follow the schema gain both tables: `DatabaseTableGrants` (`OfferHistory` read and add, beside the audit log; `RequestReceipts` may change), `DatabaseCheck.CreatedColumns`, `SqliteDateTimeOffsetRewrite`.

**What holds the history, by login** (review S5). The API's login may only read and add (its grants), and `RuntimeLoginPrivilegeGuard` keeps it a plain login (no superuser, no row-security bypass). The table's owner, the migrate login, is stopped by the trigger. Only a login that may disable the trigger (the owner or a superuser, by `ALTER TABLE ... DISABLE TRIGGER` first) could change a row. SQLite: nothing, as for the audit log; the engine refuses SQLite outside development.

**The release check** (decision 7). `ReleaseMigrationRules` refuses raw SQL naming `DELETE` or `TRUNCATE`. One narrow rule lets the append-only guard through: a trigger `BEFORE UPDATE OR DELETE ... FOR EACH ROW` or `BEFORE TRUNCATE ... FOR EACH STATEMENT`, on a table created in the same release, running a function defined in the same SQL whose whole body is one `RAISE EXCEPTION`. A guard on an older table, a function that does anything else or is defined elsewhere, and every other statement are judged as before.

## 3. Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| An optional header named `Idempotency-Key` | The common name; callers that send none keep working | A required key, which breaks every caller |
| The request matched by route name, route values and body hash | A changed repeat under an old key is told, not silently answered with the first result (decision 2); the route's name, not its raw path, so a GUID's case does not count (review N1) | The path only, as in the 13 Dec code |
| The claim first in the action's transaction, the answer filled before the commit | The receipt and the change commit together; a twin waits on the index and gets the first answer (decision 1, review S1) | A second save after the commit, as in the 13 Dec code |
| Only successes stored | A refused call changed nothing, so judging its repeat again changes nothing twice (decision 3) | Storing refusals |
| The accept's contact read again on a repeat | No contact email kept in a table of copies; the repeat follows T14's rule as it stands (decision 4) | The email stored in the receipt |
| Entries written by the offer repository and, for the operator, by the admin endpoints, in each move's transaction | One write per move, committed or rolled back with it | Entries written after the fact |
| A copy of amount, currency and terms in each entry | The entry stands alone, whatever later happens to the offer row | Joining the offer at read time |
| The audit log's trigger | An error on any change, removal or emptying, for every login that has not disabled it (decision 7) | Forced row security, as in the 13 Dec code, which let the owner's changes match nothing in silence and did not cover `TRUNCATE` |
| No foreign keys | The rows are written only beside their offer; a new add-only table | Restricting foreign keys |
| The operator reads by an API route | The smallest form that lets the operator read it | A console page |

**Release and rollback.** The migration adds two tables new in this release; its raw SQL is the append-only guard of the new table only, which the narrow rule of 2.4 allows; `ReleaseMigrationRulesTests` holds it. The previous release maps neither table, so its API runs on the new schema as before. Its migrate step refuses a database holding a table in neither of its lists, as with T13's and T15's tables; a rollback skips that step (T13 specification, section 16.2, and the upgrade rehearsal). During a deploy overlap or after a rollback, the previous release places, counters, accepts, declines, withdraws, closes and ends offers without any entry, and ignores `Idempotency-Key`: a repeat it handles runs again, and only the action's own rules stop a second change. What it leaves behind: offers with no `placed` entry, or with a `placed` entry and no entry for their end; nothing fills these holes later. Receipts stored before a rollback stay and are replayed after the roll-forward. The history is complete only for moves made by this release or later.

## 4. Tests

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T16-01 | No key, or a blank one: the action runs; nothing stored. Spaces around a key do not make another key | `DealRetryKeyTests.Place_Keyed_TheKeyIsRead_TrimmedBlankAndTooLong` |
| T16-02 | A key over 200 characters: 400 with its sentence; nothing done | the same |
| T16-03 | Each of the seven actions repeated with the same key: the same status, body, content type and `Location`; nothing done twice | `DealRetryKeyTests`: `Start_…`, `Place_…`, `Counter_…`, `Accept_…`, `Decline_…`, `Withdraw_…`, `Close_Keyed_RepeatGetsTheSameAnswer_…` |
| T16-04 | The same key on another request (body, route values or route): 409 with its sentence; nothing done | `Start_…AnotherBodyRefused`, `Place_…AnotherAmountRefused`, `Counter_…AnotherBodyRefused` (also another route), `Close_…AnotherNegotiationRefused` |
| T16-05 | A refused first call is not stored; its repeat is judged again | `Place_Keyed_ARefusedFirstCall_…`, `Accept_Keyed_ARefusedFirstCall_…`; `Withdraw_Keyed_…` (a 404 stores nothing) |
| T16-06 | A repeated accept: the contact and display name read again; the receipt holds neither; a deleted other party seals the answer | `Accept_Keyed_RepeatGetsTheSameAnswer_TheContactReadAgain_TheReceiptHoldsNone` |
| T16-07 | Access before a replay: a repeat naming a negotiation or offer the caller no longer sees is 404 | `Start_Keyed_ARepeatAfterTheNegotiationWasRemoved_Is404`, `Decline_Keyed_ARepeatByOneWhoNoLongerSeesTheOffer_Is404` |
| T16-08 | The same key from another caller is another key; a GUID in another case is the same request | `Place_Keyed_…` (the buyer's own offer), `Decline_Keyed_…TheIdInAnyCase_…` |
| T16-09 | Two twins at once: one change, the same answer twice (PostgreSQL) | `Place_TwoKeyedTwinsAtOnce_…`, `Accept_TwoKeyedTwinsAtOnce_…` |
| T16-10 | Place, counter, accept with the other offers cancelled: their entries, in order, with actor and values | `OfferHistoryLogTests.PlaceCounterAccept_EachMoveHasItsEntry_InOrder_WithItsActorAndValues` |
| T16-11 | Accept on a single listing: the lapsed negotiations' offers | `Accept_OnASingleListing_ExpiredOthers_GetEngineEntries` |
| T16-12 | Decline, withdraw, a party's close | `DeclineWithdrawClose_EachHasItsEntry_ByThePartyThatMoved` |
| T16-13 | The expiry on read (a read and an action); overlapping readers write one set of entries, a plain read that loses answers 200 Expired, a party move that loses gets 409; a plain read whose expiry another write got ahead of answers what that write stored | `ExpiryOnRead_TheReadThatExpiresTheNegotiation_WritesTheEntries`, `ExpiryOnRead_TwoOverlappingReaders_WriteOneSetOfEntries`; PostgreSQL: `ExpiryOnRead_TwoReadersAtOnce_BothGet200Expired_OneSetOfEntries`, `ExpiryOnRead_TwoScopesAtOnce_OneExpires_TheOtherReadsAgain_OneSetOfEntries`; `NegotiationDealRaceTests.T13_17_AnAcceptInsideTheReadBeforeItsSave_TheReadAnswersAgreed_NeverExpiredOverAgreed`, `ListingRaceRemoveTests.ARemovalInsideAnExpiringRead_TheReadAnswersTheRemovalsEnd`, `AdminEditApiTests.EngineNegotiationRead_WhoseExpiryAnAdminWriteGotInAheadOf_AnswersWhatTheAdminWrote` (each pinned the read's 409 before); the admin's token after it, `AdminEditApiTests.E12_APartysReadCancelsTheOfferByExpiry_MovesItsVersion_AdminCancel409` |
| T16-14 | The end-time task, once each | `ExpiryPass_WritesTheEntries_OnceEach` |
| T16-15 | The pause-limit task | `PauseLimitPass_WritesTheEntries` |
| T16-16 | Complete and reopen | `CompleteAndReopen_WriteTheEntries_ByTheOwner` |
| T16-17 | A material listing edit and the listing's removal | `ListingMaterialEditAndRemove_WriteTheEntries_ByTheOwner` |
| T16-18 | The operator's close, expiry, cancel and deletes (offer, open and closed negotiation, participant, listing): one entry per offer ended or removed; a refused action writes none | `AdminOfferHistoryTests.T16_AnOperatorAction_WritesOneEntryForEachOfferItEndsOrRemoves` (theory), `T16_ARefusedOperatorAction_WritesNoEntry` |
| T16-19 | Parties read the history; a stranger 404, no sign-in 401; removed offers' terms withheld, the entries kept | `PlaceCounterAccept_…`, `PartyRead_WithholdsTheTermsOfARemovedOffer_TheEntryStays` |
| T16-20 | The operator reads every entry, removed offers' terms too; the "Show deleted" rule; unknown 404 | `AdminOfferHistoryTests.T16_TheOperatorsRead_ShowsEveryEntry_TheTermsOfARemovedOfferToo` |
| T16-21 | PostgreSQL: the API's login may add but not change, remove or empty; the owner login is stopped by the trigger | `DatabaseRolesPostgresTests.OfferHistory_TheAppLoginAndTheOwnerLogin_MayAddButNotChangeOrRemove`; the rights by `Migrate_GivesTheAppExactlyTheListedRights_…` |
| T16-22 | PostgreSQL: the trigger raises on update, delete and truncate for the server's own login | `OfferHistoryPostgresAppendOnlyTests.OfferHistory_AddWorks_UpdateDeleteTruncateRaise` |
| T16-23 | The release check: the T16 migration passes; the guard rule allows a guard on a new table only, and nothing else | `ReleaseMigrationRulesTests.TheT16Migration_WithItsAppendOnlyGuard_Passes`, `AnAppendOnlyGuard_OnATableOfThisRelease_Passes`, `AnythingButTheGuard_IsStillRefused` (four cases), `WithoutAppendOnlyGuards_TakesOutOnlyTheGuardsOfNewTables`; and `TheMigrationsSinceTheLastRelease_OnlyAdd` in CI |
| T16-24 | The migration is last in every pinned list; no pending model change; the routes pinned | The migration-pin tests (count 20), `DatabasePendingModelChangesTests`, `NegotiationStartPrivacyTests.T12_17_…`, `AdminRouteTable` |

CI's PostgreSQL job runs `DealRetryKeyTests`, `OfferHistoryLogTests` and `OfferHistoryPostgresAppendOnlyTests` (added to its filter), and `AdminOfferHistoryTests` and `DatabaseRolesPostgresTests` (already in it).

## 5. Review findings and the owner's decisions

### 5.1 The review of this document's first version

| Finding | What it said | How it is met |
|---------|--------------|---------------|
| B1 | A keyed accept or withdraw committed, then answered 409: the second save hit the offer's concurrency token | The receipt is written inside the transaction; the answers are built without changing the tracked rows (2.1) |
| S1 | The receipt's claim must be the first statement of the transaction | It is (2.1) |
| S2 | List every changing action left without a key, as a recorded deviation | Section 6 |
| S4 | Check access before replaying a stored answer | The action's own 404 checks first; then the receipt's negotiation and offer are checked again before a replay (2.1) |
| S5 | Name which login the append-only protection holds | 2.4, "What holds the history, by login" |
| S6 | The `pg_dump` note on forced row security | Closed: there is no `pg_dump` in the repository, and the history uses no row security now |
| S7 | The admin delete of a participant or a listing also removes offers; the tasks need a save before the commit | `removed` entries on every admin delete; both tasks save before they commit (2.2) |
| N1 | Match the key's request by route name and route values, not the raw path | 2.1 |
| N2 | Cancels that find offers by their time of change need a PostgreSQL test, or the IDs collected | The IDs are collected (2.2); no time matching is left |
| N3 | The admin history route follows the admin read rules | Field policy projection and `includeDeleted` (2.3) |
| N4 | A replayed answer has the content type of a normal one | 2.1 |

The review of pull request #127 (merge after fixes) found that two overlapping expiries on read wrote each offer's `cancelled` entry twice; that the accept's receipt kept the other party's display name; and that no test covered the listing's delete. All three are met (2.1, 2.2, section 4); a plain read that loses the overlapping expiry answers 200 as before, not 409 (2.2); its three notes on receipts' terms, the body fingerprint and the operator's clock are in 5.3.

### 5.2 The owner's decisions of 20 December 2026

| No. | Question | Answer | Built |
|-----|----------|--------|-------|
| 1 (Q1) | Which actions take a key in T16? | The seven deal actions (recommended) | 2.1; the others in section 6 |
| 6 (Q2) | Write a history entry on every path that ends or removes an offer? | Every path (recommended) | 2.2 |
| 7 (Q3) | How should the database stop changes to history rows? | The trigger, as the audit log (recommended) | 2.4 |
| 5 (Q4) | How should receipts be kept? | Changeable, kept for now (recommended) | 2.1 |
| 2 | A repeat with the same key and a different body? | Refuse it (recommended) | 2.1 |
| 3 | A refused first request: replay the refusal or judge again? | Judge again (recommended) | 2.1 |
| 8 | A removed offer's terms in the parties' history? | Hide removed terms (recommended) | 2.3 |
| 4 | Keep the contact email in the accept's receipt? | Don't store it (recommended) | 2.1 |
| 9 | The two read routes | `GET /negotiations/{id}/history` and `/admin/api/negotiations/{id}/history` | 2.3 |

### 5.3 Deviations from the 13 Dec code, and limits as built

- The receipt holds route name, route values, body hash and the negotiation and offer it names, in place of the 13 Dec path.
- The listing paths and T13's complete and reopen record the listing's owner as the actor (the 13 Dec code recorded `engine` for the owner's own action).
- The operator's removal is a new action, `removed`.
- Entries at one time are ordered by the order of the moves (2.2), not by their random IDs.
- The parties' read adds `termsWithheld`; the operator's read answers `{"items":[...]}`.
- The history holds offers only. A negotiation's start, a close or an expiry with no open offer, a pause and the agreement itself (beside the `accepted` entry) are not entries.
- No paging on either read; no console page. The Postman collection now sends the header and reads the parties' history route (`13-Request-Keys-and-History`, added after T17); the operator's route stays out of it, as every admin route.
- `DatabaseRoles.VerifyAsync` does not check the history's trigger by name; the read-and-add rights are checked as for every table of its list.
- Receipts keep the stored answers, offer amounts, currencies and terms included, with no time limit (decision 5); only the other party's contact email and display name are left out.
- The body fingerprint is taken over the request as bound and written again as JSON, so numbers keep their written scale: an amount sent as `500` and one sent as `500.00` are two requests, and the second is refused under the first's key. A retry must send the same JSON numbers.
- The operator's entries take their time from the admin clock (`IAdminClock`, cut to the millisecond, as the admin edits' times are); the parties' and the engine's entries from the engine's clock.
- During a deploy overlap or after a rollback, the previous release's expiry on read still moves no version (2.2); its writes carry no entries at all (section 3).

## 6. Changing actions without a key (deviation, decision 1)

E3.4 asks a key on each changing action; the owner chose the seven deal actions for T16. These stay without one:

| Actions | Routes | What a repeat does today |
|---------|--------|--------------------------|
| Register, sign-in token, revoke, rotate the API key | `POST /auth/register`, `/auth/token`, `/auth/revoke`, `/auth/rotate-key` | A repeated register makes a second participant; a repeated rotate makes another new key, so the first new key stops working; a token or a revoke ends in the same state |
| The assistant | `POST /assistant/invoke` | Runs again |
| The inbound connectors | `POST /connectors/grok/initiate`, `/connectors/muse/call`, `/connectors/dot/plugin` | Runs again |
| Listings: create, edit, pause, resume, complete, reopen, remove | `POST /artifacts`, `PUT /artifacts/{id}`, `POST /artifacts/{id}/pause`, `/resume`, `/complete`, `/reopen`, `DELETE /artifacts/{id}` | A repeated create makes a second listing; the edit is stopped by its `If-Match` version; the moves are refused by the listing's new status |
| The profile | `PATCH /profile` | Ends in the same state |
| Strategies | `POST /strategies`, `PUT`, `PATCH`, `DELETE /strategies/{id}` | A repeated create makes a second strategy |
| The operator's console | `/admin/api/...` writes | Edits are guarded by `If-Match`, deletes by a one-time confirm token |

## 7. What T16 does not include

| Left out | Step |
|----------|------|
| Events beside the entries (offer placed, accepted, withdrawn, offers cancelled), the signed deal record | T17 |
| Speed limits | T18 |
| The verified-email rule in the accept's answer, and so in its replay | T20 |
| The assistant's doorway moves, which add `placed` and `countered` entries | T22 |
| The per-field check on terms | T61 |
| A retention rule for receipts; a console page for the history | Not planned here |
