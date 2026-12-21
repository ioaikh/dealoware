# T15 — Task document: withdraw, the one-open-offer rule, the end-time task, lists in pages, checks on terms

| Field | Value |
|-------|-------|
| Step | T15 of the General Plan, version 13 (Stage 1) |
| Implements | High Level Specification, version 14, items **E3.3**, **E3.8**, **E3.9**, **E3.10** and **E3.12**, and nothing else. It keeps **E3.11** and T13's rules as built. |
| General Plan row | General Plan, version 13, row T15. The [T13 architecture step, section 5](../architecture/2026-12-03__sa__architecture__t13-agreed-state.md#5-boundaries) lists the same items for T15. |
| Depends on | T12, T13 and T14, all on `main` (`c423a11`) |
| Form | One short document in place of the architecture step, the specification and the plan, by the owner's answer of 20 December 2026 |
| Source | The T15 part of the 13 December build: branch `claude/t15-lists-expiry-terms`, commit `2e21a4f`, migration `20261213144343_T15OfferOpenSlots` |
| Status | Written from the 13 Dec code, then built on `claude/t15-lists-offers` with the owner's answers of 20 December 2026 to section 5; the changes the answers and the review made are in sections 2 to 5 |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 14. **GP** is the General Plan, version 13. **The 13 Dec code** is commit `2e21a4f`. **Slot** is a row of the new table `OfferOpenSlots`. **Holding slot** is a slot whose `ReleasedAt` is null.

The 13 Dec commit holds T14 to T24, T47, T49, T53 and T61 together. This document describes only what is T15's. Where a T15 piece of that code calls a later step (history, events, request keys, field checks), the later part is left out here and named in section 6.

## 1. Scope

| HLS item | In short | Section |
|----------|----------|---------|
| E3.3 | The maker withdraws their own open offer, only while it is open | 2.1 |
| E3.8 | One open offer per party per negotiation, held by the database; two moves on one offer at once: one wins, the other is told | 2.2 |
| E3.9 | A background task ends negotiations past their end time; reading a list changes nothing | 2.3 |
| E3.10 | The caller's negotiations and offers, in pages, filtered by status | 2.4 |
| E3.12 | Offer terms: a length limit, and no contact details | 2.5 |
| E3.11 and T13 | Statuses Open, Paused, Agreed, Closed, Expired; Agreed is final; a Paused negotiation allows only a close | 2.7 |

## 2. What is built

### 2.1 Withdraw (E3.3)

`POST /offers/{id}/withdraw`, no body. Code: `OfferEndpoints.WithdrawOffer`.

| Case, in the order checked | Status | Body |
|----------------------------|--------|------|
| No valid sign-in | 401 | none |
| No such offer, the caller is not a party to it, or the caller is not its maker | 404 | none |
| The negotiation is Expired, or its end time has passed (this read then saves it as Expired) | 409 | `{"error":"Negotiation has expired"}` |
| The negotiation is Paused | 409 | T13's paused text: `This negotiation is paused: the item was agreed in another negotiation. It can only be closed, until the owner reopens the listing.` |
| The negotiation is Agreed | 409 | T13's agreed text: `This negotiation is Agreed: the deal is made. Nothing more can be offered, accepted, declined, countered or closed in it.` |
| The negotiation is Closed | 409 | `Negotiation is Closed, cannot withdraw offer` |
| The offer is not Open | 409 | `Offer is {status}, cannot withdraw` (for example `Offer is Withdrawn, cannot withdraw`) |
| The write matches nothing (another move got there first) | 409 | The paused or agreed text above when the negotiation is now Paused or Agreed; otherwise the engine's conflict answer, `The record was changed by another request. Read it again and retry.` |
| Done | 200 | `OfferResponse`, `status` `Withdrawn` |

The write is T13's conditional pattern, in one transaction: claim the negotiation while Open, not soft-deleted and not past its end time; then move the offer from Open to Withdrawn at the version read (`MoveOpenOfferAsync`, which now accepts `Withdrawn`). The same call releases the offer's slot (2.2). A receiver gets 404, not 403, so the answer does not say the offer exists.

### 2.2 One open offer per party, held by the database (E3.8)

New table `OfferOpenSlots`:

| Column | Type | Rule |
|--------|------|------|
| `Id` | Guid | primary key |
| `NegotiationId` | Guid | required |
| `FromParticipantId` | text, at most 100 | required |
| `OfferId` | Guid | required |
| `CreatedAt` | date and time | required |
| `ReleasedAt` | date and time | null while the slot holds |

Indexes: `IX_OfferOpenSlots_Negotiation_From_Open`, unique on (`NegotiationId`, `FromParticipantId`) with the filter `"ReleasedAt" IS NULL`; and `IX_OfferOpenSlots_OfferId`. No foreign keys.

- **Hold.** Placing an offer (`POST /negotiations/{id}/offers`) and countering (`POST /offers/{id}/counter`) add a slot for the new offer in the same transaction as the offer.
- **Release.** `ReleasedAt` is set to the time of the move, in the same transaction, wherever the repository moves an offer out of Open: `MoveOpenOfferAsync` (accept, decline, the countered offer, withdraw); `CancelOpenOffersOfNegotiationsAsync` (a party's close, the other offers at an accept, T13's pause-limit task, the end-time task, the listing moves that end negotiations); `CancelOpenOffersOfListingAsync` (a material listing edit and the listing's removal); the operator's delete of offers (`AdminDeleteEndpoints`); and the operator's cancel of one offer (`AdminEditEndpoints`, question Q1). Released rows stay.
- **Repair.** The previous release writes offers without their slots, so during a deploy, or after a roll back, an offer can leave Open while its slot stays held. In the place and counter transactions, just before the new slot is added, `ReleaseStaleOpenSlotAsync` releases the party's holding slot in the negotiation whose offer is not Open, is soft-deleted or is missing. The slot of an Open offer is never released there, so the race below still breaks the index.
- **Refusal.** The checks that were already built still answer the ordinary case before the transaction: `Negotiation.HasOpenOfferFrom` on a place, a query of the party's Open offers on a counter. When two requests pass it at once, the second insert breaks the unique index; the engine catches that and answers 400 with the same text as the check: on a place, `You already have an open offer in this negotiation`; on a counter, `You already have an open offer. Cancel or have it declined/countered first.` Both are `ValidationProblem` bodies, the text under `errors.errors`.
- **Two moves on one offer.** Accept, decline, counter and withdraw each move the offer only from Open at the version read. One matches; the other matches nothing, rolls back and gets 409 (2.1, last row). No new code was needed for this beyond adding withdraw to the pattern.

### 2.3 The end-time task (E3.9)

- `NegotiationExpiryService`, a hosted service registered in `Program.cs`. One pass at start, then the next 60 seconds after the previous pass ends (`Interval`, a `static readonly` field). Setting `DEALOWARE_EXPIRY_DISABLED` to `true` turns it off, with a warning in the log at start; the .NET tests do, and call the pass themselves, and so does the browser test harness (`e2e/signed-out/harness.sh`), whose seeded rows have fixed end times.
- `NegotiationExpiryPass.RunAsync(db, now)`: reads, 100 at a time in order of ID, the negotiations that are Open or Paused, not soft-deleted, with `EndsAt` at or before now. For each, in its own transaction: one conditional `UPDATE` to Expired (same conditions again, `Version + 1`, `UpdatedAt` = now); if it changed one row, the negotiation's open offers are cancelled and their slots released, then commit; if not, roll back. It returns the number ended.
- A fault in one negotiation rolls that negotiation back, clears the change tracker, goes to the caller's handler and the pass goes on with the next, as T13's pause-limit pass does; the next pass tries it again. The service logs the first fault as `Expiry pass failed: {FaultType}` and, at the end of a pass with faults, `Expiry: {Failed} negotiations failed ({FaultTypes})`, type names only. A fault in a read ends the pass with the same first line, and the next pass runs a minute later. A pass that ended any logs `Expiry: {Ended} negotiations ended`. When the setting turns it off, it logs `The end-time task is off: DEALOWARE_EXPIRY_DISABLED is true` once at start, at Warning.
- `GET /negotiations` no longer calls `CheckAndApplyExpiration` and saves nothing.

### 2.4 Lists in pages (E3.10)

`GET /negotiations` and `GET /offers`. Code: `PartyList.TryRead`, `NegotiationRepository.PageForPartyAsync`, `OfferRepository.PageForPartyAsync`.

| Query | Rule | Refusal (400, `{"error": ...}`) |
|-------|------|---------------------------------|
| `limit` | 1 to 100; default 50 | `limit must be from 1 to 100.` |
| `status` | a status name, any case and padding; a defined status number (`0` to `4` for negotiations, `0` to `5` for offers) is also accepted, as `Enum.TryParse` reads it. A comma list, and a repeated `status=`, are refused: they would parse as the OR of two values and name a third status. Negotiations: Open, Closed, Expired, Paused, Agreed. Offers: Open, Accepted, Declined, Superseded, Cancelled, Withdrawn | `status is not a negotiation status.` / `status is not an offer status.` |
| `cursor` | the `nextCursor` of the page before | `The cursor is not valid.` |

- Answer: `{"items": [...], "nextCursor": "..."}`. `nextCursor` is always present, null on the last page. Negotiation items carry no offers, as before.
- Order: newest first, by `CreatedAt`, then `Id`, both descending. The cursor is T11's `PageCursor` (question Q2) with one order, `n`: the last item's `CreatedAt` as 100-nanosecond steps since year 1 (UTC), and its `Id`, coded as base64url. Its ten refusals apply; a cursor of another format, the search's best-match order among them, is refused. The next page is the rows strictly after that place. One extra row is read to know whether a next page exists.
- Who sees what, unchanged: negotiations where the caller is party A or B, not soft-deleted; offers in those negotiations, sent or received, not soft-deleted.
- **Change for callers:** both answers were a bare JSON array and are now this object (question Q4). The routes declare `PartyListResponse<...>` and the 400. The Postman collection's two list tests and the basic web page (`wwwroot/app.js`) read the new shape.

### 2.5 Checks on offer terms (E3.12)

`OfferTerms.Refusal`, called from `Offer.Create`, the one factory of offers:

- Empty or blank terms: no check.
- Terms longer than 2000 characters after trimming: `Terms must be at most 2000 characters.` The column was already 2000.
- Terms with contact details: `Terms cannot contain contact details.` Contact details are any of: an email address shape (a name, the at sign, a domain with a dot and a 2-letter or longer ending); `http://`, `https://` or `www.`; a run of digits, spaces, brackets, dots and hyphens holding 10 or more digits.
- The refusal is a 400 `ValidationProblem` with the sentence in `errors.errors`, with any other offer errors. Accepted terms are stored trimmed, as before.
- It covers the place and the counter, the only two paths on `main` that make an offer, whoever calls them.

### 2.6 The database change

Migration `20261213144343_T15OfferOpenSlots`: creates `OfferOpenSlots` and its two indexes (2.2); nothing else. The table is new, so its unique index narrows nothing the previous release writes and the release check allows it. The lists that follow the schema gain the table: `DatabaseCheck` (`CreatedAt` as its time column, `ReleasedAt` as a column that may change), `DatabaseTableGrants` (read and write), `SqliteDateTimeOffsetRewrite` (`CreatedAt`, `ReleasedAt`).

### 2.7 Statuses and T13's rules (E3.11)

Kept as built. Withdraw is refused in Paused and Agreed, as T13's architecture step, section 6, asked. The end-time task never touches an Agreed negotiation. A Paused negotiation past its end time becomes Expired, the end time winning as in T13. Offers frozen in a Paused negotiation stay Open, so they keep their slots; a close or the end time releases them with the offers.

## 3. Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| A new slot table with a filtered unique index | A unique index on `Offers` is refused by the release check, because the previous release writes that table (T13 architecture step, section 6). A new table is the new code's alone. The same form as T13's `ListingReservations`. | A filtered unique index on `Offers`; a lock read (`SELECT ... FOR UPDATE`), which SQLite does not have and which is not a rule the database keeps. |
| One filter text on both databases | `"ReleasedAt" IS NULL` is valid on SQLite and PostgreSQL, so one migration serves both. The broken index is recognised by its name on PostgreSQL and by `OfferOpenSlots.NegotiationId, OfferOpenSlots.FromParticipantId` in SQLite's message (`DatabaseErrors.IsUniqueViolationOfIndex`), as T13 does. | Separate migrations per database. |
| Keep the check before the transaction | It answers the ordinary case at no cost; the index only settles races. | Index only, which would turn every ordinary refusal into a rolled-back insert. |
| No foreign keys on the slot table | The rows are written only beside their offer; the owner's answer to Q5. | Restricting foreign keys, as T13's reservations have. |
| Keyset pages, not offset | A page stays correct while new rows arrive, and a deep page is read in order without counting skipped rows. Only single-column party indexes exist, so a party with very many rows pays for a sort; a (party, `CreatedAt`, `Id`) index is left to the growth steps. | `offset`, which skips or repeats rows under inserts. |
| T11's `PageCursor` | It was written for T15's lists and refuses malformed cursors in ten ways (question Q2). | The 13 Dec code's own cursor type, `PartyListCursor`. |
| Each instance runs the task; no lock | Each negotiation is one conditional write in its own transaction. A second instance's write matches nothing and rolls back, so nothing is ended twice and no offer is cancelled twice. | A lease row or a leader. More parts, for no gain at this volume. |
| Its own task, beside T13's pause-limit task | As built. Both end rows with the same "end time wins" rule, so they cannot disagree. | Merging the two, which T13's architecture step allowed. |
| The contact check in the domain (`OfferTerms.HasContactDetails`) | `main` has no listing check yet: E1.6 is T23's, the per-field check E1.8 is T61's. A domain rule can be called by both later. In the 13 Dec build, T61's field check and T23's image check do call it. | Waiting for T23. |
| The check inside `Offer.Create` | Every path that makes an offer, by hand or by an assistant, goes through it. | A check in each endpoint. |
| Lists read only | E3.9. Status on a list can show Open for up to about a minute past the end time; any write in that minute is refused anyway, because T13's claim refuses a negotiation past its end time. | Expiring on read, as before. |

## 4. Tests

Tests named here are in `tests/Dealoware.Api.Tests/PartyListTermsWithdrawTests.cs`: **Terms** (`Terms_OverTheLengthOrWithContact_AreRefused_AndOrdinaryTermsAreKept`, which checks each refusal's sentence), **Withdraw** (`Withdraw_IsTheMakers_AndFreesThePlaceForAnotherOffer`), **Lists** (`Lists_ArePages_FilteredByStatus_AndAReadDoesNotExpire`), and the three that come with a fix: **Cancel** (`OperatorsCancelOfAnOffer_ReleasesItsSlot_AndTheMakerMayPlaceAgain`), **Repair** (`ASlotLeftHeldForAnOfferNoLongerOpen_DoesNotBlockThePartysNextOffer`), **Fault** (`ExpiryPass_ANegotiationThatFaults_TheNextOneStillExpires`). Four tests in `StageAFailClosedTests`, one in `NegotiationDealAcceptTests` and one in `NegotiationStartPrivacyTests` read the new list shape. None of these runs on PostgreSQL in CI. By the owner's answer to Q6, the other missing tests are not added.

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T15-01 | The maker withdraws their open offer: 200, status Withdrawn | Withdraw |
| T15-02 | The receiver cannot withdraw it: 404 | Withdraw |
| T15-03 | A second withdraw of the same offer: 409 | Withdraw |
| T15-04 | Withdraw is refused in Paused and Agreed (T13 texts), in Closed and Expired | **No test** |
| T15-05 | Withdraw frees the place: the maker's next offer is 201 | Withdraw |
| T15-06 | Two offers by one party in one negotiation at once: one 201, one 400, one holding slot | **No test.** The Terms test's second offer is refused by the check before the transaction, not by the index. |
| T15-07 | Two moves on one offer at once, withdraw among them: one wins, the other 409 | **No test** for withdraw. T13's race tests (`NegotiationDealRaceTests`) cover accept, decline and counter. |
| T15-08 | Every path out of Open releases the slot | Withdraw (T15-05) and the operator's cancel: Cancel. **No test** for accept, decline, counter, close, the tasks, the listing paths or the operator's delete. |
| T15-09 | The pass ends an Open negotiation past its end time | Lists (status Expired). That its open offers are cancelled: **no test**. |
| T15-10 | The pass ends a Paused one past its end time; leaves Agreed and not-yet-due ones | **No test** |
| T15-11 | The service runs at start and every 60 seconds, so within 5 minutes | **No test** (off in tests) |
| T15-12 | Two passes at once end each negotiation once | **No test** |
| T15-13 | Reading a list changes nothing | Lists (`Version` unchanged after the read) |
| T15-14 | Lists show only the caller's rows | The four changed `StageAFailClosedTests` |
| T15-15 | Status filter; an unknown status is 400 | Lists, negotiations only. **No test** for `GET /offers?status=`. |
| T15-16 | Pages: limit, order, `nextCursor`, the next page | Lists checks only a one-page answer with a null `nextCursor`. **No test** across pages, of order, or of a bad `limit`. A bad cursor is 400: Lists. |
| T15-17 | Terms over 2000 characters refused; 2000 kept | Over: Terms. The boundary: **no test**. |
| T15-18 | Terms with an email address, a link or a phone number refused | Terms |
| T15-19 | Ordinary terms kept as sent | Terms |
| T15-20 | A counter's terms are checked too | **No test** |
| T15-21 | The migration passes the release check and leaves no pending model change | The existing `ReleaseMigrationRulesTests` and `DatabasePendingModelChangesTests`. The tests that pin the migration list (`DatabaseMigrationBaselineTests`, `ListingSearchSchemaTests`, `ListingSearchWordStatisticsTests`, `DatabaseCheckPostgresTests`, and T13's `NegotiationDealMigrationTests`) now name it last. |
| T15-22 | The operator's cancel of one offer releases its slot; its maker can place again | Cancel |
| T15-23 | A slot left held for an offer no longer Open does not block the party's next offer; an Open offer's slot is kept | Repair |
| T15-24 | A negotiation whose write faults does not stop the pass; the next one is ended, and the next pass ends the first | Fault |

## 5. Known limits and open questions

**Gaps found against the HLS items, in the 13 Dec code:**

1. **Fixed (Q1).** The operator's cancel of one offer kept its slot (E3.8): `AdminEditEndpoints` cancelled the offer through the domain without releasing the slot, so the party's every new offer in that still-Open negotiation was refused with `You already have an open offer in this negotiation`. The cancel now releases it.
2. **"The same check used on listings"** (E3.12, E1.6). No listing check exists on `main`. Until T23 and T61 call `OfferTerms.HasContactDetails`, the rule is shared in code but used on offers only.
3. **Races and PostgreSQL are untested** (E3.8): T15-06, T15-07, T15-12, and nothing of T15 in the PostgreSQL run.
4. **Pages are barely tested** (E3.10): T15-15, T15-16.

**Limits, as built:**

- The single read `GET /negotiations/{id}`, the party writes, and the inbound connector's reads (`InboundConnectorEndpoints.cs`, including its `list_offers` operation) still expire a negotiation on read (`CheckAndApplyExpiration`) and save it. HLS E3.9 names lists only. Offers cancelled that way, and by the operator's negotiation edit, keep their slots; harmless, as the negotiation is then final, and the repair of 2.2 frees such a slot at the party's next place or counter.
- Offers open before this release have no slot. The check before the transaction still refuses a second offer, so the rule holds; the index covers only offers made after.
- The contact rules are simple. The phone rule counts digits across any run of numbers separated by spaces, dots, hyphens or brackets, so it refuses some honest terms: a date with a time (`2026-12-20 10:30`), amounts of 10 digits or more, sizes such as `10 12 14 16 18`, two ZIP codes in a row (`10001 10002`), a model number such as `12345 67890`. They miss spelled-out addresses, bare domains (`example.com`) and handles.
- The 60-second interval, the page limits and the 2000-character limit are constants, not engine settings.
- T13's paused and agreed texts do not name withdraw among the refused moves.
- The phone rule also refuses a long hexadecimal ID that holds a run of ten digits or more: about one GUID in twelve. The test seeds that built terms from a raw GUID were refused at random and now use letters-only ids (`TestIds`).
- A maker cannot withdraw an offer frozen in a Paused negotiation; it comes back to life if the owner reopens the listing. This is T13's decision, kept; noted for the owner.
- Once T61 lands, contact details in terms meet two checks: T61's field check (`{"error":"This field cannot contain contact details."}`) runs before `Offer.Create`, so its answer wins over T15's validation answer. The 13 Dec Terms test passed on T61's check; this port's Terms test checks T15's own sentences. Which answer callers get is settled when T61 is ported.

**Questions for the owner** (each with the recommended answer). The owner's answers of 20 December 2026: Q1 yes; Q2 yes; Q3 yes, for now; Q4 yes; Q5 no; Q6 no, only the tests that come with a fix. The independent review of this document then found two defects in the 13 Dec code; the owner decided on 20 December 2026 to fix both in T15: the self-repairing slot hold (a slot left held by the previous release, or after a rollback, is released before a new hold) and the end-time task's fault handling (each negotiation on its own, as T13's pause-limit task).

- **Q1.** Gap 1: release the slot in the operator's offer cancel, as part of T15? *Recommended: yes.* **Answer: yes.**
- **Q2.** Use T11's `PageCursor` for the lists instead of the 13 Dec cursor? The answer shape stays the same. *Recommended: yes.* **Answer: yes.**
- **Q3.** Accept the simple contact rules now, knowing their misses and false refusals, and leave the wider check to T61? *Recommended: yes.* **Answer: yes, for now.**
- **Q4.** Accept that `GET /negotiations` and `GET /offers` change from an array to `{items, nextCursor}`, with no old form kept? Today's callers are the Postman collection, the tests and the basic web page; the Platform is not built. A caller that only adapts to the new shape sees the first 50 rows. *Recommended: yes; the Postman collection is updated with it.* **Answer: yes.**
- **Q5.** Add restricting foreign keys from the slot table to `Negotiations` and `Offers`, as T13's reservations have? *Recommended: yes.* **Answer: no.**
- **Q6.** Add the missing tests of section 4 before T15 is closed: at least T15-04, T15-06 (also on PostgreSQL), T15-08, T15-10 and T15-16? *Recommended: yes.* **Answer: no, only the tests that come with a fix.**

## 6. What T15 does not include

| Left out | Step |
|----------|------|
| Request keys (`Idempotency-Key`) on withdraw, place and the other deal writes | T16 |
| The offer history and `GET /negotiations/{id}/history`; the `actor` passed to the offer moves | T16 |
| Events (offer placed, withdrawn, negotiation expired), the 24-hour warning in the end-time pass, the signed deal | T17 |
| Speed limits | T18 |
| The verified-email rule; refusing an assistant key | T20 |
| Strategy guardrails | T21 |
| The assistant's doorway moves, which must hold and release slots the same way | T22 |
| Listing checks and photos | T23 |
| Reports and blocks | T24 |
| Public knowledge | T47 |
| Standings | T49 |
| The per-field check (`IFieldCheck`) on terms, intent and the listing fields | T61 |
