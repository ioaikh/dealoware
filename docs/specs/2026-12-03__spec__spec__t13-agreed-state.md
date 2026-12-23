# T13 — Specification: the Agreed state, the after-deal rule, one agreed deal at a time

| Field | Value |
|-------|-------|
| Task | T13 of the General Plan, version 13 (Stage 1): the Agreed state, the after-deal rule, and a single item agreed only once, which now means one agreed deal at a time |
| Date | 2026-12-03 |
| Implements | High Level Specification, version 14, items **E3.5**, **E3.6**, **E3.11** and **E3.13**, and the T13 parts of **E1.3**, **E1.4**, **A1** and **A6**, and nothing else |
| Follows | The [T13 architecture step](../architecture/2026-12-03__sa__architecture__t13-agreed-state.md): fits the General architecture, version 14, whose section 3.10 lists the changes to what is built as C18 |
| Followed by | The [T13 implementation plan](../plans/2026-12-03__devplan__plan__t13-agreed-state.md) |
| The owner's answers | The six groundwork questions were answered on 3 December 2026, questions 1 to 4 by 09:17 ET and 5 and 6 at 09:26 ET, and are PRD version 15, decisions 91 to 96 (section 1.3). No question is open. |
| Corrected at T13's close | Two places where the build showed this text wrong, as T13a's review found (T13a's record, "Spec errata"). Each is marked "Corrected at T13's close": section 13, the row "Accept and the owner's removal", and test T13-11. No other rule changed. |
| Where it is kept | In the public engine repository, by General Plan rule 6. The private plan documents are cited by name, version and item, section or decision number only. |

Short names: **HLS** is the High Level Specification, version 14. **GA** is the General architecture, version 14. **GP** is the General Plan, version 13. **PRD** is the Product requirements, version 15. "Architecture step" means the T13 architecture step. **PG** marks a test that must also run on PostgreSQL. Code is cited as `file:line`, at `main` `29cfc49`.

## 1. Scope

### 1.1 What T13 builds

| HLS item | In short | Sections |
|----------|----------|----------|
| E3.11 | The statuses Open, Paused, Agreed, Closed, Expired, and what each allows | 3 |
| E3.5 | An accept ends the negotiation in Agreed; nothing more can be done in it | 3, 4 |
| E3.6 | On a single item: reserve the listing, pause the other live negotiations, keep their offers frozen | 4, 5 |
| E3.6 | Complete and reopen | 7 |
| E3.6 | The pause limit, its setting and its task | 9 |
| E3.6 | Repeatable listings, and the strategy hook | 4.4, 10 |
| E3.13 | The accept, Agreed and the reservation in one database step; one reservation holding an item at a time | 4, 5 |
| C18, item 5 | Accept, decline, counter, place and a party's close all-or-nothing against each other (the race found in T10) | 6 |
| E1.3, E1.4 | Paused → Reserved; the removal ends Paused negotiations and leaves Agreed ones | 4.3, 8 |
| A1 | The operator closes a Paused negotiation; the owner move is refused (decision 91); the lists show the new statuses | 11 |
| A6 | The pause-limit setting in the console | 9.1, 11.4 |

HLS version 14 splits E3's finish line by task. T13's bullet: the two participants go on to an accepted deal, and a second negotiation on the same single-item listing pauses and later resumes or closes. Section 17 maps every rule to its tests.

### 1.2 What T13 does not build

The [architecture step, section 5](../architecture/2026-12-03__sa__architecture__t13-agreed-state.md#5-boundaries) lists each item left out and its task. In short: contact at any time (T14); the end-time task, lists in pages, withdraw, the database's open-offer rule and checks on terms (T15); request keys and the unalterable history (T16); events, telling participants, the signed deal (T17); speed limits (T18); refusing an assistant key (T20); attaching strategies (T21); the doorway's real accept (T22); Held moves (T23); suspension (T24); a visitor's view of a Reserved listing (T39).

### 1.3 The owner's answers

PRD version 15, GA version 14, HLS version 14 and GP version 13 were independently reviewed and accepted by the owner on 3 December 2026 by 10:26 ET. A rule that rests on an answer is marked **(decision n)**.

| Question | Answer, and time (ET) | PRD decision | Rules here that rest on it |
|----------|-----------------------|--------------|----------------------------|
| 1. The owner move | Refused while Reserved or with an Open or Paused negotiation, saying how many; by 09:17 | 91 | §11.3 |
| 2. A paused single item | An accept reserves it; Paused → Reserved; a reopen goes to Active; by 09:17 | 92 | §4.3, §7.3 |
| 3. The deal at a reopen | Stays Agreed, offer Accepted; the reservation ends; one deal at a time; by 09:17 | 93 | §5, §7.3 |
| 4. Offers in a paused negotiation | Kept, frozen, usable after a resume; by 09:17 | 94 | §3.3, §7.3, §11.2 |
| 5. The pause limit | 7 days, an engine setting; the end time keeps running; 09:26 | 95 | §3.4, §9 |
| 6. The nine changes and the document updates | Approved (GA C18); 09:26 | 96 | §3, §4, §6, §8, §11 |

## 2. Words used here

- **Single.** The accept treats the deal as single when the listing's kind is single, or when the strategy hook says so for a repeatable listing (section 10).
- **Live.** A negotiation that is Open or Paused, not soft-deleted, and not past its end time (`EndsAt` null or later than now).
- **Lapsed.** Open or Paused, with `EndsAt` now or earlier. A lapsed negotiation is Expired the next time anything touches it.
- **Holding reservation.** A row of `ListingReservations` whose `ReleasedAt` is null.
- **Conditional write.** One `UPDATE` that matches only the state that was read (its ID, status and version, and the further conditions named), and sets the new status, `Version = Version + 1` and `UpdatedAt` = now. When it matches no row, the transaction is rolled back, unless the section says the row is skipped.
- **Not soft-deleted.** Every statement of T13 on negotiations or offers, by ID or by set, matches only rows whose `DeletedAt` is null, as the built statements do (`src/Dealoware.Infrastructure/Persistence/OfferRepository.cs:59`, `:69-82`). A soft-deleted row is never written by a party move, complete, reopen, the removal or the task.
- **Claim.** An `UPDATE` that sets `Version` to itself, as built (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:127-130`). It changes nothing and holds the row to the commit.
- **R6.** The lock order: the listing row, then negotiations, then offers.
- **The engine's 409.** `The record was changed by another request. Read it again and retry.` (`src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:47`).

## 3. Statuses and their moves

### 3.1 Numbers

`NegotiationStatus` (`src/Dealoware.Domain/Negotiations/NegotiationStatus.cs`): Open = 0, Closed = 1, Expired = 2 (kept), **Paused = 3**, **Agreed = 4** (added). Nothing is renumbered. Answers show the names, as the mapping does today (`Status.ToString()`).

### 3.2 The negotiation's moves

A new domain table, `NegotiationMoves`, beside `ListingMoves`. Exactly these moves:

| From | To | By |
|------|----|----|
| Open | Agreed | The accept (section 4) |
| Open | Paused | An accept in another negotiation of the same single item (section 4.3) |
| Paused | Open | The owner's reopen (section 7.3) |
| Open, Paused | Closed | A party's close; the operator's close; the owner's complete (Paused only); the pause-limit task (Paused only); the owner's removal |
| Open, Paused | Expired | Its end time, applied by a touch, the accept (section 4.3), complete, reopen, the task or the removal; the operator's expire (Open only) |

Agreed, Closed and Expired are final. `Negotiation` gains `Agree`, `Pause` and `Resume`, each through the table. `Close` accepts Open, or Paused when not lapsed. `Expire` stays Open only, as the operator's E8 uses it; the engine's own expiry of a Paused negotiation goes through `CheckAndApplyExpiration`. `CheckAndApplyExpiration` and `HasLapsed` (`src/Dealoware.Domain/Negotiations/Negotiation.cs:255-268`, `:307-308`) cover Open and Paused. Agreed never lapses: its end time no longer matters.

### 3.3 What each status allows

| Action | Open | Paused | Agreed | Closed, Expired |
|--------|------|--------|--------|-----------------|
| Read (party) | yes | yes | yes | yes |
| Place, counter, accept, decline | yes | 409, paused | 409, agreed | 409, as built |
| A party's close | yes | yes; its open offers are cancelled | 409, agreed | 409, as built |
| The operator's close | yes, unless lapsed | yes, unless lapsed | refused | refused |
| The operator's expire, or new end time | yes | refused | refused | refused |
| The operator's cancel of an offer in it | yes | refused (decision 94) | none open | none open |
| The operator's soft delete of it, or of an offer in it | as built | as built (moderation) | as built | as built |

Open offers in a Paused negotiation are kept, frozen: nothing changes them while it is paused, except a close, a complete, the task or a removal, which cancel them (decision 94).

### 3.4 The end time while paused

It keeps running (decision 95). A Paused negotiation whose end time passes is Expired when it is next touched, at complete or reopen, or by the pause-limit task, whichever comes first. **The end time wins:** a Paused negotiation past both its end time and the pause limit becomes Expired.

### 3.5 `PausedAt`

A new nullable column on `Negotiations`. Set to the accept's time when the negotiation pauses. Cleared when it resumes. Kept when it ends. Null on every other row. Not in any answer: a party reads the status only.

## 4. The accept

### 4.1 Route, body and answer

`POST /offers/{id}/accept`, no body, as built (`src/Dealoware.Api/Endpoints/OfferEndpoints.cs:49-69`). The answer is unchanged, field for field, including the counterparty's contact (`:180-193`).

### 4.2 Pre-checks, on the read copies, in this order

1. Sign-in: 401.
2. The offer, for its recipient; the negotiation, for a party: 404, as built (`:136-145`).
3. Lapsed (Open or Paused past its end time): it is expired and saved, as built, and the answer is 409 `Negotiation has expired` (`:147-151`).
4. Paused: 409, row 3 of section 12.
5. Agreed: 409, row 4.
6. Any other status but Open: 409 `Negotiation is {Status}, cannot accept offer` (kept).
7. The offer not Open: 409 `Offer is {Status}, cannot accept` (kept).

### 4.3 The transaction, in this order

One `EngineUnitOfWork` transaction (`src/Dealoware.Infrastructure/Persistence/EngineUnitOfWork.cs:36-74`), read committed on PostgreSQL. The unit of work saves the tracked changes left at the end of the write and then commits (`:46`); the accept saves its listing move and its reservation itself, at step 5.3, so the statements run in the order below.

1. **Claim the listing row** while it is not removed, any status. A new claim beside the built ones. No match: roll back; answer by section 4.5.
2. **Read the claimed row:** status, kind, owner. No content table is read.
3. **The negotiation to Agreed**, by a conditional write on: its ID, `Status = Open`, the version read, not soft-deleted, and `EndsAt` null or later than now. No match: roll back; section 4.5.
4. **Single?** Yes when the kind is single. For a repeatable listing, the strategy hook is asked (section 10).
5. **If single:**
   1. The listing's status must be Active or Paused, and the owner must be party A or party B of this negotiation. Otherwise: Reserved → 409 row 5; Held, Completed, or the owner not a party → 409 row 6. Roll back.
   2. `Artifact.Reserve` on a tracked copy of the claimed row: Active → Reserved or Paused → Reserved, through `MoveTo`, which moves `Version`, `UpdatedAt` and the search mark (`src/Dealoware.Domain/Artifacts/Artifact.cs:245-251`, `:327-339`).
   3. Add the reservation row (section 5), reason 0 for the kind, 1 for the hook, and **save at once**, inside the transaction: the listing's `UPDATE` (with its version check) and the reservation's `INSERT` run here. The listing row is already held by step 1.
   4. **Pause** every other negotiation on the listing that is Open, not soft-deleted and not lapsed: one conditional statement sets `Status = Paused`, `PausedAt` = now, `Version + 1`, `UpdatedAt`. Their offers are not touched.
   5. **Expire** every other Open, not soft-deleted, lapsed negotiation on the listing the same way (`Status = Expired`), and cancel their open, not soft-deleted offers (`Status = Cancelled`, `Version + 1`, `UpdatedAt`).
6. **The offer to Accepted**, by a conditional write on its ID, `Status = Open`, the version read and not soft-deleted, also setting the fields `Offer.Accept` sets today. No match: roll back; section 4.5.
7. **Cancel the negotiation's other open offers**, one conditional statement on `NegotiationId`, `Status = Open`, not soft-deleted.
8. **Add the two contact grants** (`:170-176`). The unit of work saves them (their `INSERT`) and commits.

**The unique violation.** The accept catches only a unique violation of `IX_ListingReservations_ArtifactId_Holding`: on PostgreSQL matched by the constraint's name; on SQLite, which does not name the index, by the table and column its message names (`ListingReservations.ArtifactId`). It rolls back and answers 409 row 5. Every other unique violation, the contact grants' own unique index among them, and every other database fault, goes to the built handling, unchanged: the middleware's 409 for concurrency faults and collisions (`src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:64-75`), and 500 for the rest (`DatabaseErrors.IsUniqueViolation`, `src/Dealoware.Infrastructure/Persistence/DatabaseErrors.cs:20`, is not used to widen it; `AdminDeleteApiTests.Races.cs:238-245` keeps its 500).

### 4.4 Repeatable

Steps 1 to 4 and 6 to 8. The listing row is claimed but not changed; no reservation; no other negotiation is touched. The listing's status is not checked: an Agreed deal on a repeatable listing does not depend on it.

### 4.5 When a write matches nothing

The negotiation is read again, outside the rolled-back transaction. Paused → 409 row 5 (the item was just agreed in another negotiation). Agreed → 409 row 4. Anything else → the engine's 409. This keeps the answers T10's tests pin (section 15).

## 5. The reservations table

| Column | Type | Rule |
|--------|------|------|
| `Id` | uuid | Key |
| `ArtifactId` | uuid | Foreign key to `Artifacts`, delete restricted |
| `NegotiationId` | uuid | Foreign key to `Negotiations`, delete restricted: the agreed negotiation |
| `OfferId` | uuid | Foreign key to `Offers`, delete restricted: the accepted offer |
| `Reason` | integer | 0 the listing's kind is single; 1 the strategy hook said so |
| `ReservedAt` | timestamp with time zone | The accept's time |
| `ReleasedAt` | timestamp with time zone, null | Set by a reopen; null while it holds |

- **The rule:** a unique index on `ArtifactId` filtered on `"ReleasedAt" IS NULL`, named `IX_ListingReservations_ArtifactId_Holding`. Any number of released rows; one holding row per listing.
- A plain index on `NegotiationId`. EF's own indexes for the foreign keys.
- **Lifecycle.** Inserted by the accept. Released by a reopen. Kept by complete, by the owner's removal and by the operator's soft delete of the negotiation, which stays as built; a Completed or removed listing can never be reserved again, because no move leads out of either but to Removed.
- No row is ever deleted. Nothing deletes a listing, a negotiation or an offer row: every delete is soft.
- No answer shows the table. The console does not list it in T13.

## 6. The other party moves

### 6.1 Order inside each transaction

| Move | 1. Listing | 2. Negotiation | 3. Offers |
|------|------------|----------------|-----------|
| Decline | not claimed | claim: `Status = Open`, not soft-deleted, not lapsed | the offer to Declined, conditional, not soft-deleted |
| Counter | the content-version claim, as built (`src/Dealoware.Api/Endpoints/ListingClaims.cs:43-54`) | claim, as decline | the original to Superseded, conditional, not soft-deleted (moved inside the transaction from `OfferEndpoints.cs:316-319`); then the counter inserted |
| Place | the content-version claim, as built | claim, as decline | the offer inserted |
| A party's close | not claimed | conditional write to Closed: `Status` Open or Paused as read, the version read, not soft-deleted, not lapsed | its open, not soft-deleted offers to Cancelled, conditional |

**Why decline and close do not claim the listing.** They change neither the listing nor any other negotiation. Their order, negotiation then offers, is a part of R6, so they cannot deadlock with a writer that takes the listing first.

**Why place and counter claim the negotiation.** A reservation, a pause and an accept do not move the listing's content version, so the built content claim alone would let an offer into a negotiation that has just become Agreed or Paused.

### 6.2 Pre-checks and lost races

The pre-checks stay as built (`OfferEndpoints.cs:196-336`; `NegotiationEndpoints.cs:367-485`), with the Paused and Agreed rows of section 12 placed after the expiry check, as in section 4.2. Close refuses Agreed with row 4; it accepts Paused. When a statement matches nothing: read again; Paused → row 3 (for close: the engine's 409, and a retry closes it); Agreed → row 4; anything else → the engine's 409.

### 6.3 What this fixes

A counter and an accept on the same offer both claim the listing row first, so the second sees the first's result: if the accept won, the counter gets row 4; if the counter won, the accept's offer write matches nothing (Superseded), and it gets the engine's 409. Decline against accept and close against accept each meet on the negotiation or the offer row, and one loses. No order can leave an Accepted offer beside a Superseded or Cancelled one of the same move, an Open offer in an Agreed negotiation, or a Closed negotiation with an Accepted offer.

A read that applies expiry keeps its built, version-checked save. The accept now moves the negotiation's version, so that save fails with the engine's 409 instead of writing Expired over Agreed.

## 7. Complete and reopen

### 7.1 Routes

| Route | Name | Body | Answer |
|-------|------|------|--------|
| `POST /artifacts/{id}/complete` | `CompleteArtifact` | none | 200, `ArtifactResponse` with `status` `Completed`, and its `ETag` |
| `POST /artifacts/{id}/reopen` | `ReopenArtifact` | none | 200, `ArtifactResponse` with `status` `Active`, and its `ETag` |

Owner only, as pause and resume (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:87-99`). No `If-Match`, as pause and resume. Refusals: 401; 404 when the listing is not the caller's or is removed; 409 rows 7 and 8 when it is not Reserved; the engine's 409 for a lost race.

### 7.2 Complete, in one transaction

1. Read the listing for its owner; not Reserved → row 7.
2. Claim the listing row at the version read and `Status = Reserved`. No match → the engine's 409.
3. Each Paused negotiation on the listing, not soft-deleted: lapsed → Expired; otherwise → Closed. One statement per outcome, each on `Status = Paused`, moving `Version` and `UpdatedAt`; `PausedAt` is kept. A negotiation ended meanwhile (by a party, the operator or the task) is not matched and is left as it is; that is not a failure.
4. Their open, not soft-deleted offers → Cancelled, conditional.

Only the listing claim of step 2 failing gives the engine's 409.
5. `Artifact.Complete` (Reserved → Completed, through `MoveTo`). The reservation row is kept. The Agreed negotiation is not touched.

A Completed listing no longer counts toward the listing limit, as built (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:132-135`).

### 7.3 Reopen, in one transaction

1. Read; not Reserved → row 8. Claim at the version read and `Status = Reserved`.
2. Release the holding reservation: `ReleasedAt` = now.
3. Each Paused negotiation on the listing, not soft-deleted, with the pause limit read once (section 9.1), one statement per outcome, each on `Status = Paused`; a negotiation ended meanwhile is not matched and is left as it is:
   - lapsed → Expired, `PausedAt` kept, its open, not soft-deleted offers Cancelled;
   - otherwise `PausedAt` at or before now minus the limit, or null → Closed, `PausedAt` kept, its open, not soft-deleted offers Cancelled;
   - otherwise → Open, `PausedAt` cleared, `Version + 1`, `UpdatedAt`; its frozen offers stay Open, unchanged (decision 94).
4. `Artifact.Reopen` (Reserved → Active, through `MoveTo`), whatever its status before the accept (decision 92).

Only the listing claim of step 1 failing gives the engine's 409.

The Agreed negotiation stays Agreed and its offer Accepted; the contact grants stay (decision 93). The listing is back in search and can be reserved again by a new accept, which inserts a new reservation row.

## 8. The owner's removal

The removal keeps its order (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:415-457`). `EndOpenNegotiationsOfListingAsync` (`src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs:58-84`) also ends Paused negotiations, with the same rule: lapsed → Expired, otherwise Closed, each with `Version + 1` and `UpdatedAt`, `PausedAt` kept. Agreed negotiations are not touched. `CancelOpenOffersOfListingAsync` (`src/Dealoware.Infrastructure/Persistence/OfferRepository.cs:69-82`) is unchanged: an Agreed negotiation has no open offer. A holding reservation is kept. The method's name becomes `EndLiveNegotiationsOfListingAsync`.

## 9. The pause limit

### 9.1 The setting

A second row of `EngineSettings`: key `negotiation-pause-limit-days`, fixed ID `5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100200`, value `7`, seeded by the migration. Whole days, 1 to 90. A missing row, or a value that is not a whole number in range, gives 7. `EngineSetting` gains the key, the ID, the default and the range, beside the listing limit's (`src/Dealoware.Domain/Settings/EngineSetting.cs:16-32`).

### 9.2 The task

`NegotiationPauseLimitService`, a background service registered beside the search refill (`Program.cs`).

1. A pass right after the engine starts, then every 60 seconds. A negotiation is ended within about a minute of its limit or end time while the engine runs.
2. **Off** when `DEALOWARE_PAUSE_LIMIT_DISABLED` is `true`, read as the refill's setting is. The test project sets it for its whole run (`tests/Dealoware.Api.Tests/TestCollection.cs:40`); tests call the pass directly, with the time they choose.
3. Each pass reads the setting, then reads the due negotiations in order of ID, up to 100 at a time, each read starting after the last ID seen: Paused, not soft-deleted, and lapsed, or `PausedAt` at or before now minus the limit, or `PausedAt` null. **Each due row is tried at most once per pass**, and the pass ends when a read returns none. A row that faults is left for the next pass. A soft-deleted Paused negotiation is never read: it stays Paused in its row, hidden from its parties as every soft-deleted row is, and is not live.
4. **Each is ended in its own transaction:** one conditional write on its ID, `Status = Paused`, not soft-deleted and still due; lapsed → Expired, otherwise Closed; `Version + 1`, `UpdatedAt`; `PausedAt` kept. Then its open, not soft-deleted offers → Cancelled, conditional. A write that matches nothing (a reopen, a complete, a close or another pass got there first) is skipped, without a log line.
5. **Logs.** One Information line when a pass ended any: `Pause limit: {n} negotiations ended`. A fault is logged at Error with its type only, never its message; a pass writes at most two Error lines, its first fault and a summary; the next pass tries again. It never stops the engine.
6. It never takes the listing row.

## 10. Repeatable listings and the strategy hook

- **Interface:** `IAfterDealRule` in the domain, with `Task<bool> TreatAsSingleAsync(AfterDealQuestion question, CancellationToken)`. The question carries the listing's ID, its owner, the negotiation's ID and the offer's ID.
- **Asked only for a repeatable listing**, inside the accept's transaction, after the negotiation's write (section 4.3, step 4). For a single listing it is never asked, so no answer can make a single item repeatable (decisions 30 and 61).
- **The engine's own answer** is always false, with no database statement. It is registered by default. T21 replaces it.
- **Yes** gives the single path of section 4.3, step 5, with reason 1 on the reservation.

## 11. The admin console

### 11.1 Lists

The negotiation status filters and their pinned lists take the enum's names (`src/Dealoware.Api/Admin/AdminReadEndpoints.cs:65`, `:338`, `:362`; `src/Dealoware.Api/Admin/AdminReturnQuery.cs:74`), so they become Open, Closed, Expired, Paused, Agreed, in that order. The totals stay as they are (`AdminReadEndpoints.cs:712`, `:714`).

### 11.2 Negotiation edit

- **Close (E7)** accepts Open or Paused, not lapsed (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:457-470`, `:508-512`). It cancels the open offers, the frozen ones included. Its claim adds nothing: it already holds the status, version, end time and time of last change (`:598-606`).
- **Expire (E8)** and **a new end time (E6)** stay Open only.
- **Agreed:** every status and every end time refused with the generic refusal, as for Closed and Expired.
- **The page** (`src/Dealoware.Api/Admin/AdminEditPage.cs:108-117`): Close is offered on Open or Paused, not lapsed. Expire and the end time on Open only. Nothing on Agreed.
- **Soft delete** of a Paused negotiation, or of a frozen offer, stays as built: it is moderation, not a party move. A soft-deleted Paused negotiation is skipped by complete, reopen, the removal and the task (section 9.2).
- **The delete screen's counts** (`src/Dealoware.Api/Admin/AdminDeleteEndpoints.cs:643`, `:668`) count Open only today. As an addition for the new status, they count Open and Paused as live: `isOpen` is true for Paused, and `openNegotiations` counts both; the confirm's wording is brought in line where it names only open ones.
- **Cancel an offer (E12)** in a Paused negotiation is refused with the console's state refusal (`Refuse`, `AdminEditEndpoints.cs:890`), and the page does not offer it. Its transaction first claims the negotiation while `Status = Open`, then the offer, in R6 order, so a pause that lands between the read and the write makes it lose.

### 11.3 The owner move (decision 91)

Inside the move's transaction, after its claim on the listing row (`AdminEditEndpoints.cs:405-412`) and before the new owner's check (`:430-434`):

1. The listing is Reserved → 400 with a `fields` map, under `ownerParticipantId`: `This listing is reserved by a deal. It cannot be moved to another owner until its owner completes or reopens it.`
2. It has stored negotiations that are Open or Paused and not soft-deleted → the same shape: `This listing has 1 open or paused negotiation. Close it first, then move the listing.` or `This listing has {n} open or paused negotiations. Close them first, then move the listing.` A lapsed Open one counts until something expires it.

Nothing is written, no audit row. Agreed, Closed and Expired negotiations do not count and stay with the old owner. Every start, accept and removal claims the same listing row, so the count cannot go stale before the commit.

### 11.4 The pause-limit setting (A6)

`GET` and `PATCH /admin/api/settings/engine/pause-limit`, named `AdminGetPauseLimit` and `AdminPatchPauseLimit`, built exactly as the listing limit's (`src/Dealoware.Api/Admin/AdminEngineSettingsEndpoints.cs`): the Core owner only, `If-Match`, 428 without it, 409 when stale, the claim inside the transaction, one `entity_edit` audit row of type `EngineSetting`. A value that is not a whole number from 1 to 90 → 400 with a `fields` map under `value`: `The pause limit must be a whole number of days from 1 to 90.` Screen S-E1 gains a second row, the pause limit, with a one-line hint: `How many days a negotiation may stay paused after another negotiation agreed the item, before it is closed. A whole number from 1 to 90.` The audit viewer links its entries to S-E1, as the listing limit's.

## 12. Refusals

All use `{ "error": "..." }` unless said. Built messages are kept word for word.

| # | Case | Code | Message |
|---|------|------|---------|
| 1 | Built refusals of sign-in, not found, expiry, other statuses and offers | as built | as built |
| 2 | A lost race | 409 | The engine's 409 |
| 3 | Place, counter, accept or decline in a Paused negotiation | 409 | `This negotiation is paused: the item was agreed in another negotiation. It can only be closed, until the owner reopens the listing.` |
| 4 | Place, counter, accept, decline or close in an Agreed negotiation | 409 | `This negotiation is Agreed: the deal is made. Nothing more can be offered, accepted, declined, countered or closed in it.` |
| 5 | The accept finds the listing Reserved, the unique index refuses its reservation, or its read again finds its negotiation Paused | 409 | `This item has just been agreed in another negotiation.` |
| 6 | The accept, on a single deal, finds the listing Held or Completed, or the owner not a party | 409 | `This listing cannot be reserved now, so the offer cannot be accepted.` |
| 7 | Complete, the listing not Reserved | 409 | `Only a Reserved listing can be completed. This listing is {status}.` |
| 8 | Reopen, the listing not Reserved | 409 | `Only a Reserved listing can be reopened. This listing is {status}.` |
| 9 | Console: the owner move | 400, `fields` | Section 11.3 |
| 10 | Console: the pause limit out of range | 400, `fields` | Section 11.4 |
| 11 | Console: a status or end time not allowed in section 11.2 | 400 | The console's generic refusal |

**What no refusal holds.** No refusal names a participant, says who made the deal, or gives a reservation's ID. Rows 7 and 8 are said only to the owner. Row 5 tells a paused buyer that a deal happened, as E3.6 intends.

## 13. Race safety

| Race | Which goes first | Result |
|------|------------------|--------|
| Two accepts in two negotiations of one single item | Either | The second waits on the listing row, then its negotiation is Paused: row 5. One reservation, one Agreed. |
| Two accepts of one offer | Either | The second: row 4, or its offer write matches nothing: the engine's 409. |
| Two accepts of two different offers in one negotiation (one from each side) | Either | The second's negotiation write matches nothing (Agreed): row 4. The first's accept cancelled the second's offer. |
| Place or counter in negotiation B, and an accept in A that pauses B (single item) | The place or counter | Both claim the listing row; the offer is stored in B, then B is paused with it frozen. |
| | The accept | The place or counter waits on the listing row, then its claim on B matches nothing: row 3. |
| Decline in B, and an accept in A that pauses B | The decline | It holds B; the accept's pause waits, then pauses B with the offer Declined. |
| | The accept | The decline's claim on B matches nothing: row 3. |
| Accept and counter, decline, or a party's close on the same offer or negotiation | Either | One succeeds; section 6.3. |
| Accept and place in the same negotiation | The place | The accept cancels the new offer as another open offer. |
| | The accept | The place: row 4. |
| Accept and the owner's edit | The accept | Single: the listing is Reserved, the edit is refused (`NotEditable`, `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:50`) or loses its claim (the engine's 409). Repeatable: the edit waits, then cancels only open offers. |
| | The edit | The offer is Cancelled; the accept's offer write matches nothing: the engine's 409; nothing of it is saved. |
| Accept and the owner's pause | The pause | The accept waits, then reserves from Paused (decision 92). |
| | The accept | The pause: `NotPausable` with `Reserved`, or the engine's 409. |
| Accept and the owner's removal | The removal | The accept: `Negotiation is Closed, cannot accept offer` if it read the negotiation after the removal; otherwise its claim matches nothing: the engine's 409. Nothing of it is saved. |
| | The accept | Single: a removal that read the listing before the accept gets the engine's 409, because the accept moved the listing's version and section 8 keeps the removal's claim at the version it read; a retry removes the listing, leaves the Agreed negotiation and its holding reservation, and ends the paused ones. A removal that reads the listing after the accept, or one on a repeatable listing that the after-deal rule does not treat as single, waits, then removes it, leaving the Agreed negotiation and ending the paused ones. *(Corrected at T13's close: this said the removal always waits; T13a's record, departure 6.)* |
| Accept and the operator's owner move | Either | Both claim the listing row. Before the accept the negotiation is Open, so the move is refused; after it, a single listing is Reserved, so the move is refused. On a repeatable listing after the accept, the Agreed negotiation does not count: the move succeeds, and the deal stays with the old owner. |
| Accept and the operator's close of the same negotiation | Either | One wins; the other: the console's 409, or the engine's 409. |
| Accept, and the operator's close of a negotiation it would pause | Either | The pause skips a Closed one; or the close loses its claim (409) and the operator sees Paused. |
| Complete, reopen, a party's close, the operator's close, and the task on one Paused negotiation | Any | Each writes only from `Status = Paused` (or Paused at the version read), so the first ends or resumes it. Complete and reopen leave a negotiation ended meanwhile as it is and still succeed for the listing; a party's or the operator's close that loses gets a 409; the task skips it. |
| Two completes, or a complete and a reopen | Either | Both claim the listing at the version read while Reserved: the second gets row 7 or 8 if it read after the first, otherwise the engine's 409. |
| Reopen, and an accept in a negotiation it resumes | The reopen commits | The accept proceeds and may reserve again. |
| Two passes of the task | Either | Each negotiation is ended once. |

On SQLite the test store runs write transactions one at a time; the overlaps run on PG, with the built wait detection, which sees any request waiting on a row lock (`tests/Dealoware.Api.Tests/ListingTestHarness.cs:138-145`), not which row.

## 14. Other doors

- **The live check** (`src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs:92-106`): Open or Paused, not soft-deleted, not past its end time. It does not read the pause limit: Paused negotiations exist only on Reserved listings, which refuse every start at the claim.
- **Reads that apply expiry** (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:131-135`, `:360-361`; `src/Dealoware.Api/Endpoints/InboundConnectorEndpoints.cs:217`) cover Paused through `CheckAndApplyExpiration`.
- **The inbound connectors** show the new statuses; their "can place an offer" stays Open only (`InboundConnectorEndpoints.cs:233`).
- **The assistant doorway's accept** stays a stub (`src/Dealoware.Infrastructure/AgentGateway/StubToolExecutor.cs:28`, `:95`). T22 calls section 4.
- **The admin console's deletes** stay as built, apart from the counts of section 11.2: a listing delete is blocked while it has negotiations (`src/Dealoware.Api/Admin/AdminDeleteEndpoints.cs:461-467`); a soft-deleted Agreed negotiation leaves its reservation holding, and the owner can still complete or reopen; a soft-deleted Paused negotiation stays Paused in its row and is skipped by every T13 writer.

## 15. Database change

### 15.1 The migration

One migration, `<n>_NegotiationDealAndReservations`, where `<n>` is the next free number after the newest on `main` when T13a is built (`20261203000100` if none is added before):

- **Up:** create `ListingReservations` (section 5) with its indexes and foreign keys; add the nullable `Negotiations.PausedAt`; insert the pause-limit setting row by raw SQL `INSERT`, as `20261128000400_EngineSettingsAndListingLimit` inserts the listing limit's.
- **Down:** the reverse.
- No other change. Old rows are not touched. The statuses need no schema change: they are stored as numbers.

### 15.2 Rules

1. The release check passes without being loosened: the table is new, so its unique index and foreign keys are the new code's alone (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:31-32`, `:180-196`); the column is nullable; the raw SQL holds none of the refused words.
2. `BaselineSchema` is frozen and not edited. The SQLite model shows no pending change.
3. **The previous release's API runs on it**, as the rehearsal's steps 5 and 6 prove for every release (`scripts/upgrade-rehearsal/run.sh:150` on): it never reads the new table, never names the column, and reads the settings by key. **Its migrate step is not proven.** That step gives the API's login its rights after the migrations, and refuses a database that holds a table in neither of its lists (`src/Dealoware.Infrastructure/Persistence/DatabaseRoles.cs:166`, `:552-557`; `src/Dealoware.Api/DatabaseMigrateCommand.cs:86-91`). `ListingReservations` is in neither of the previous release's lists, so, read from the code, the previous release's migrate run on the new schema exits 1. The rehearsal does not run it after this commit's migrate today (`run.sh:140`, `:150`). The plan adds that run, and the rollback path follows from it (section 16.2).

### 15.3 Lists that follow the schema

`src/Dealoware.Infrastructure/Persistence/DatabaseCheck.cs` (`CreatedColumns`, `:50-84`; `ChangedColumns`, `:103-118`), `src/Dealoware.Infrastructure/Persistence/DatabaseTableGrants.cs` (`MayChange`, `:27-41`: `ListingReservations`), and `src/Dealoware.Infrastructure/Persistence/SqliteDateTimeOffsetRewrite.cs` (about `:55-80`: `ReservedAt`, `ReleasedAt`, `PausedAt`). The tests that pin the newest migration or these lists change with them: `DatabaseMigrationBaselineTests.cs:26-45`, `:745-746`; `DatabaseCheckPostgresTests.cs:97`; `ListingSearchSchemaTests.cs:338`; `ListingSearchWordStatisticsTests.cs:35`; `NegotiationStartMigrationTests`; `DatabaseCheckCommandTests.cs:143`; `DatabaseRolesPostgresTests.cs:158-159`.

## 16. Compatibility

### 16.1 What callers see change

The nine items of C18 (architecture step, section 4.2). In short: an accept ends the negotiation in Agreed; on a single item it reserves the listing and pauses the others; new 409s (rows 3 to 6); closing after a deal is refused; two moves that meet give one 409; the removal leaves Agreed; two new owner calls (complete, reopen); new statuses in every answer that shows one.

### 16.2 The previous release

A rollback redeploys it on the new schema (GP, "When a task is closed", item 4). **Its migrate step** is expected to refuse the new table (section 15.2, rule 3). T13a's rehearsal step settles it: if the previous release's migrate passes, the rollback is as before; if it fails, the rollback path is settled before T13's release and brought to the owner with the release note. Recommended: a rollback skips the previous release's migrate, because the schema is ahead of it and its API needs nothing from it; whether the release procedure's rollback runs that step is confirmed in the private release note. **Its API**, inferred from its code: Paused and Agreed show as `3` and `4`; every action on them is refused, because it acts only on Open; Reserved listings stay Reserved and cannot be completed or reopened; the pause-limit task does not run; its accept and removal work as before on Open negotiations. No data is lost. Deals freeze until the roll-forward.

### 16.3 Callers inside the repository

| Caller | Change | Piece |
|--------|--------|-------|
| The engine's tests | Section 17.2 | T13a, T13b |
| The console's browser tests (`e2e/console/lists.spec.ts:53`, `seed_entities.py:40`, `:193-212`, `engine-settings.spec.ts`, `edit.spec.ts`) | Seed a Reserved listing with its Agreed negotiation, its holding reservation and one Paused negotiation (a Paused one only on a Reserved listing), with `ListingReservations` added first to the tables the seed empties (`seed_entities.py:36`); every other spec that counts listings, negotiations or offers checked against the new rows; the five statuses in the list's filter (T13a, because the enum's names reach the filter there); the pause-limit row; close on a Paused negotiation (T13b) | T13a, T13b |
| `postman/Dealoware-PoC-Negotiations.postman_collection.json` | The seller's listing (`Create Sell Artifact (Seller)`, about `:332`) is made `"kind": "repeatable"`, so the later folders can start on it again after the deal. `View Final Negotiation State` (`:972`) asserts `Agreed`. `Decline setup: Close the Deal Negotiation` (`:1018-1060`) becomes a check that closing an agreed negotiation is refused with 409 and row 4. A new folder `12-Single-Item-Deal`: a single listing, two buyers, an accept that reserves it, the other negotiation Paused, its accept refused, then complete, with the second buyer's negotiation Closed. The description says what T13 changed. | T13c |
| `README.md` | The accept (`:248`, `:316`, `:319-324`), close (`:361`), expiry (`:368-372`), walk-through (`:436-437`), folder order (`:455`) and 409 list (`:462`): Agreed, Paused, reservation, complete and reopen | T13c |
| `docs/product/2026-09-20__product__guide__poc-negotiation-scenarios.md` | S6 (`:318-335`): the negotiation becomes Agreed (`:332` says it stays Open); a dated note at its head. It changes with `PocNegotiationScenarioTests`, which follows it. | T13a |
| `scripts/upgrade-rehearsal/` | `run.sh`: the previous release's migrate run again after this commit's (section 16.4). `records.mjs`: none; it places, declines and reads, and never accepts or closes (`:87-143`) | T13a |

### 16.4 The upgrade rehearsal

CI's rehearsal from the last release runs the migration on PostgreSQL 16 and the previous release's API on the result. T13a adds one step: after this commit's migrate, the previous release's migrate runs again, and its exit code is checked (plan, section 3). Its records script needs no change.

## 17. Tests

### 17.1 Each rule and its tests

New test classes are named `NegotiationDeal...`; the plan adds `FullyQualifiedName~NegotiationDeal` to CI's PostgreSQL filter. No existing name holds "negotiationdeal".

| Item | Rule, in short | Tests |
|------|----------------|-------|
| E3.11 | Five statuses with fixed numbers; the moves table | T13-01 |
| E3.11 | In a paused negotiation only closing, by a party or the operator | T13-08, T13-32 |
| E3.5 | An accept ends the negotiation in Agreed | T13-03, T13-05 |
| E3.5 | Nothing more can be offered, accepted, declined, countered or closed; Agreed never expires | T13-04 |
| E3.6 | Single: reserve, pause the other live negotiations, expire the lapsed ones | T13-05 |
| E3.6 | Frozen offers kept, usable after a resume | T13-08, T13-23 |
| E3.6 | Complete closes the paused negotiations | T13-22 |
| E3.6 | Reopen resumes them; the agreed negotiation stays Agreed; the reservation ends | T13-23 |
| E3.6 | Repeatable: nothing else changes | T13-03 |
| E3.6 | The pause limit, 7 days, a setting; the end time keeps running | T13-25, T13-26, T13-27, T13-28 |
| E3.6 | A strategy can make it stricter, never looser | T13-29 |
| E3.6 | "Told" | T17 (events); until then the status is read: T13-08 |
| E3.13 | One database step | T13-10 |
| E3.13 | One reservation holding an item at a time | T13-09, T13-23 |
| E3.13 | Two accepts at once: one succeeds, the other is told | T13-11, T13-12 |
| E1.4 | Paused → Reserved; a reopen goes to Active | T13-02, T13-06 |
| E1.3 | The removal ends Paused, leaves Agreed | T13-31 |
| E1.3 | A pause still touches no negotiation | T13-19 and the kept T10 tests |
| A1 | The operator closes a Paused negotiation; lists show the statuses | T13-32, T13-34 |
| A1 | The owner move refused (decision 91) | T13-33 |
| A6 | The pause-limit setting, audited | T13-25, T13-34 |
| C18, item 3 | The new accept refusals | T13-07 |
| C18, item 5 | All-or-nothing party moves | T13-13 to T13-17, T13-39, T13-40 |
| C18 | Accept against the owner's and operator's writes | T13-18 to T13-21 |
| E3, finish line (T13) | An accepted deal; a second negotiation on the same single item pauses and later resumes or closes | T13-05, T13-22, T13-23 |
| GP, item 4 | Existing data survives; the previous release's API runs; its migrate step is checked | T13-35, T13-36 |

### 17.2 Existing tests that change

About 58 accept calls in 14 test files (`AdminDeleteApiTests.Engine` 4, `AdminDeleteApiTests.Races` 8, `AdminEditApiTests.Races` 10, `IdentitySealTests` 3, `ListingEditTests` 1, `ListingPauseRemoveTests` 2, `ListingRaceEditTests` 6, `ListingRaceRemoveTests` 6, `ListingTestHarness` 2, `NegotiationEndpointTests` 6, `NegotiationStartMigrationTests` 1, `PocNegotiationScenarioTests` 3, `StageAFailClosedTests` 1, `StageBContactOnAcceptTests` 5), counted on `29cfc49`. The rules:

1. **A test that passes unchanged and still proves its point is not changed.**
2. **Where the reservation is not the test's point**, and an assertion about the listing, another negotiation or a later step fails only because the accept now reserves a single item, the test's listing is made repeatable (`ListingTestHarness.Body(extra: "\"kind\": \"repeatable\"")`, or `kind` in the request). Every other assertion stays. Known: `ListingPauseRemoveTests.T10_19_*` (`ListingPauseRemoveTests.cs:331-362`); `T10_20_ARemoval_204_*` (`:367`).
3. **Steps after an accept in the same negotiation** (place, accept again, close) are now refused: the step asserts 409 with row 4, and later assertions drop the rows that step made (C18, items 1 and 4). Known: `T10_20`'s `openAfterAccept` (`ListingPauseRemoveTests.cs:393`), whose place becomes the refusal and whose offer leaves the count (`:412`, 10 becomes 9) and the lists that name it (`:410`, `:482-483`); `NegotiationStartMigrationTests.T12_20_*` (`:160-206`), whose close after the accept becomes the refusal and whose negotiation is asserted Agreed. T12-20's listing is made repeatable, because its negotiation's owner is not a party (row 6 otherwise); a new test covers that refusal on a single listing (T13-07).
4. **After an accept, a negotiation that was asserted Open or Closed by the removal is asserted Agreed** (C18, items 1 and 6). Known: `T10_20`'s `withAccept` (`:437`, `:482-483`), and `ListingRaceRemoveTests.T10_32_AnAcceptAfterTheOwnersRead_Stands_TheRemovalClosesItsNegotiation` (`:346`), renamed `..._Stands_TheRemovalLeavesItAgreed`.
5. **Hooks that watch the accept's save.** The private `BeforeSave<Offer>` and `BeforeCommit<Offer>` hooks (`AdminEditApiTests.Races.cs:912-960`; `AdminDeleteApiTests.Races.cs:663-700`; and the same in the T10 race classes) fire on a tracked, changed offer, which the accept no longer has. Where they stop an accept, they are moved to the same moments of the new accept: before its first write (after its pre-checks), and before its commit, with every write done. Each test keeps its order and its point, and is listed in the record with its old and new hook. Counted on `29cfc49`: `ListingRaceEditTests.cs:349`, `:373`; `ListingRaceRemoveTests.cs:386`, `:411`; `AdminEditApiTests.Races.cs:331`, and its helper `PartyAcceptFirstAsync` (`:806-812`), used by the tests in which the party's accept holds its rows first; `AdminDeleteApiTests.Races.cs:219`, `:245`, `:398`, `:452`. `AdminDeleteApiTests.Races.cs:242` (`EngineSave_StoppedAsATransactionCollision_409_OtherFaults500`) keeps its three outcomes: a deadlock and a serialization failure 409, a unique violation 500, because the accept catches only its own index's violation (section 4.3). The other accept races of these classes keep their hooks; their expected outcomes are checked against section 13. The wait detection (`ListingTestHarness.cs:138-145`) sees any request waiting on a row lock; in the PG tests the waiting request now waits at the listing row the accept claims first, and a test that must prove which row adds a check of the lock's relation.
6. **Pinned status lists** gain Paused and Agreed: `AdminListPageTests.cs:180`; `AdminEditApiTests.cs:390` (the loop of statuses on a final negotiation gains `Paused` and `Agreed`, both still refused).
7. **The moves.** `ListingMovesTests.cs:65`: 12 becomes 13, and its list gains Paused → Reserved. `AdminEditDomainTests` (`:120-172`): `Close` on Paused, and `Expire` refused on Paused, are added; its built assertions stay.
8. **Pins forced by the migration** (section 15.3).
9. Nothing else changes. Every other assertion of every existing class stays and passes, including those on soft-deleted rows, which no T13 statement writes: `AdminDeleteApiTests.Engine.cs:179-185` (accepting does not touch a deleted open offer) and `:188-205` (a close does not write a deleted open offer), and `ListingPauseRemoveTests.T10_20_ARemoval_LeavesSoftDeletedNegotiationsAndTheirOffers_*` (`:516`). The builder lists any further case found, with the rule it follows.

### 17.3 New tests

**Statuses and moves**

1. **T13-01** (domain) The numbers of section 3.1; `NegotiationMoves` is exactly section 3.2; `Agree`, `Pause`, `Resume`, `Close`, `Expire` refuse every other move; `HasLapsed` is true for Open and Paused past the end time and false for Agreed; `CheckAndApplyExpiration` expires Paused and never Agreed.
2. **T13-02** (domain) `ListingMoves` has 13 moves, with Paused → Reserved; `Reserve`, `Complete` and `Reopen` move the version and the search mark, and refuse every other status.

**The accept**

3. **T13-03** Repeatable listing: 200 with the built answer; the negotiation Agreed, its version and `UpdatedAt` moved; the offer Accepted, version and `UpdatedAt` moved; the other open offer Cancelled, version moved; two grants; the listing row's status, version and search mark unchanged; another Open negotiation on it unchanged; no reservation row.
4. **T13-04** In an Agreed negotiation, by either party: place, counter, accept, decline and close each 409 row 4; nothing changes. An Agreed negotiation past its end time reads as Agreed, through `GET`, the list and the inbound connector, and is not changed by the task.
5. **T13-05** Single, Active: the listing Reserved, out of search, version moved; one holding reservation with the negotiation, the offer and reason 0; two other live Open negotiations Paused with `PausedAt`, version moved, their open offers unchanged in status, version and `UpdatedAt`; a lapsed Open one Expired, its open offer Cancelled; Closed, Expired and soft-deleted ones unchanged. **PG** too.
6. **T13-06** Single, paused by the owner: Reserved (decision 92); after reopen, Active.
7. **T13-07** Single, refused, nothing stored or changed: Held and Completed (set in the database) → row 6; an old-shape negotiation (inserted with the owner not a party) → row 6, and on a repeatable listing the same accept → 200 Agreed, listing untouched. The positive branch: an old-shape negotiation with the owner as party A, on a single listing → 200, the listing Reserved; a listing Reserved by a seeded holding reservation with an Open negotiation left on it → row 5.
8. **T13-08** In a Paused negotiation: place, counter, accept, decline → 409 row 3, by either party; `GET` shows Paused; a close by either party → 200 Closed, its frozen offers Cancelled; a Paused one past its end time → `Negotiation has expired`, and it is Expired, `PausedAt` kept. The inbound connector shows the status `Paused`, and that no offer can be placed.

**One deal at a time**

9. **T13-09** A second holding reservation for one listing, inserted directly, is refused by the database on SQLite and **PG**; released rows are not limited. An accept whose reservation meets the index (a holding row inserted by a hook inside its transaction) → 409 row 5, nothing of it saved. A unique violation of another index forced in the accept (the contact grants') is not caught: 500, as built.
10. **T13-10** One step: a fault forced at the commit, after the unit of work's final save (every statement of section 4.3 run, the grants inserted), leaves everything as it was: the negotiation Open, the listing Active at its version, no reservation, the others Open, the offers and their versions as they were, no grants. The accept's statements run in the order of section 4.3 (the listing claim first; the listing's update and the reservation's insert at step 5.3; the grants last), read from the test host's statement list. **PG** too.
11. **T13-11** (**PG**) Two accepts sent together in two negotiations of one single item, 20 rounds: exactly one 200 and one 409 each round, row 5, or row 3 when the winner committed before the loser's pre-check read its negotiation, which is then already Paused (section 4.2 answers row 3 first); both say the item was agreed elsewhere *(corrected at T13's close: this said row 5 only; T13a's record, departure 7)*; one holding reservation; one Agreed, one Paused; grants for the winner only. Live: the second seen waiting on a row lock while the first holds the listing row, then row 5.
12. **T13-12** On SQLite, with hooks: the second accept passes its pre-checks, the first commits, then the second runs: 409 row 5, nothing of it saved.

**All-or-nothing (C18, item 5)**

13. **T13-13** Counter and accept on one offer, both orders, by hooks and on **PG** live: one wins; accept first → the counter 409 row 4, no counter row, the original Accepted; counter first → the accept the engine's 409, the original Superseded, the counter Open, no grants. Sent together on **PG**: never an Accepted offer beside a Superseded one of the same move.
14. **T13-14** Decline and accept on one offer, both orders and together (**PG**): one wins; never Declined with grants, never Accepted after Declined.
15. **T13-15** A party's close and an accept, both orders and together (**PG**): never Closed with an Accepted offer, never Agreed with its accepted offer Cancelled.
16. **T13-16** Place and accept in one negotiation, both orders: never an Open offer in an Agreed negotiation.
17. **T13-17** A read that expires the negotiation and an accept, both orders: never Expired over Agreed; the loser gets the engine's 409 or `Negotiation has expired`.

**The accept against other writers**

18. **T13-18** Against the owner's edit, single and repeatable, both orders, hooks and **PG** live: section 13's rows.
19. **T13-19** Against the owner's pause, both orders, **PG**: pause first → Reserved from Paused; accept first → the pause refused. A pause and a resume still change no negotiation.
20. **T13-20** Against the owner's removal, both orders, **PG**: section 13's rows.
21. **T13-21** Against the operator's owner move and the operator's close, both orders, **PG**: section 13's rows.

**Complete and reopen**

22. **T13-22** Complete: 200, `Completed`, ETag; Paused → Closed, lapsed Paused → Expired, their open offers Cancelled, versions moved, `PausedAt` kept; Agreed untouched; the reservation kept; the listing no longer counts toward the limit. Refused: Active, Paused, Completed → row 7 with the status; another participant, a removed listing → 404; no sign-in → 401.
23. **T13-23** Reopen: 200, `Active`, ETag; the reservation released; Paused → Open, `PausedAt` cleared, version moved, frozen offers Open and unchanged, and then accepted → Reserved again with a second reservation row; lapsed → Expired; past the limit → Closed; Agreed and its offer unchanged; grants kept; back in search. Refused as T13-22, row 8.
24. **T13-24** (**PG**) Two completes, and a complete and a reopen: the second gets row 7 or 8, or the engine's 409, and changes nothing. A reopen or a complete against the task, a party's close or the operator's close on one of its Paused negotiations: each negotiation ends or resumes once; complete and reopen still succeed, leaving a negotiation ended meanwhile as it is; the losing close gets a 409; no reservation is released twice.

**The pause limit**

25. **T13-25** The setting: the migration seeds 7; a missing row and a bad value give 7; the console reads and changes it with ETag, 428, 409 when stale; 0, 91, 1.5, `"7"` as text, null → 400 with the message; one `entity_edit` audit row of type `EngineSetting`; S-E1 shows both rows. **PG** for the claim.
26. **T13-26** The pass, with a chosen time: due Paused → Closed, offers Cancelled, `PausedAt` kept; lapsed → Expired (also when past the limit); not due, Open, Agreed and soft-deleted → unchanged; a changed limit takes effect at the next pass; 250 due → all ended; one Information line naming the count; a forced fault → one Error line with the type only, at most two in a pass, and the same pass ends every other due row. A row that faults every time (forced by its ID): the pass still ends, every other due row is ended in it, and the faulting row is tried once per pass.
27. **T13-27** (**PG**) The pass against a reopen, a complete, a party's close, the operator's close, and a second pass at once: each negotiation ends once, and never ends after it resumed.
28. **T13-28** The service: a host without the setting runs a pass at start; `true` turns it off; the test project's run has it set.

**Hook, live check, removal, console**

29. **T13-29** The engine's hook answers no, with no statement; it is not asked for a single listing; a test double answering yes on a repeatable listing → reserved, reason 1, others paused.
30. **T13-30** The live check: a Paused negotiation of the caller on an Active listing (seeded) → 409 with its ID; Paused past its end time → not counted; Agreed → not counted, and the buyer starts again on a repeatable listing → 201.
31. **T13-31** The removal of a Reserved listing: Agreed unchanged (version too); Paused → Closed or Expired, `PausedAt` kept, their offers Cancelled; the reservation kept. Of a repeatable listing with an Agreed negotiation: Agreed unchanged.
32. **T13-32** Console: list filters for Paused and Agreed; close of a Paused negotiation (frozen offers Cancelled, audit); Paused lapsed → close refused; expire and end time on Paused refused; Agreed → every change refused; an offer cancel in a Paused negotiation refused, and one racing a pause (**PG**) loses; the soft delete of a Paused negotiation and of a frozen offer as built; the delete screen counts a Paused negotiation as live; the edit page's actions.
33. **T13-33** The owner move: Reserved → refused; one Open → the one-negotiation message; two (Open and Paused) → "2 open or paused negotiations"; only Agreed, Closed, Expired → allowed, and they keep the old owner; no row written, no audit row when refused. Against a start and an accept, both orders (**PG**).
34. **T13-34** Browser tests (`e2e/console`): the five statuses in the filter; the pause-limit row on S-E1 saved; close offered on a Paused negotiation and not on an Agreed one.

**Database, privacy, compatibility**

35. **T13-35** (**PG** and SQLite) After the migrations: the table, its filtered unique index, the foreign keys, the column, the setting row; down and up on an empty database; no pending model change; the release check passes; the table lists of section 15.3.
36. **T13-36** Rows inserted with the previous release's columns (no `PausedAt`, no reservation) read and act as before; an old Open negotiation holding an Accepted offer is shown as it is, and can be closed. CI's upgrade rehearsal passes, with its new step: the previous release's migrate run after this commit's, and its exit code checked as the plan settles it (section 16.2).
37. **T13-37** With marker values in every participant's names and emails: no answer and no refusal of T13 holds them; rows 3 to 8 hold no participant ID.
38. **T13-38** Every existing class passes, changed only by section 17.2; the Postman collection passes its hygiene test and its sell listing is repeatable.
39. **T13-39** (**PG**, and by hooks) Two accepts of two different offers in one negotiation, one by each side, both orders and sent together: one 200, the other 409 row 4; one Accepted offer; grants for that one only.
40. **T13-40** (**PG**, and by hooks) A place, a counter and a decline in negotiation B, each against an accept in A that pauses B, both orders: section 13's rows; never an offer stored or changed in B after B is Paused, except as frozen.

## 18. Details the HLS leaves to this task (HLS §6)

| Point | T13's answer |
|-------|--------------|
| Names of statuses, fields and calls | Paused, Agreed; `PausedAt`; `ListingReservations`; `POST /artifacts/{id}/complete` and `/reopen`; `/admin/api/settings/engine/pause-limit` |
| The pause limit's range | Whole days, 1 to 90; 7 by default (decision 95) |
| How often the task runs | Every 60 seconds |
| The wording of every refusal | Section 12 |

## 19. Left to later tasks

The architecture step, [section 6](../architecture/2026-12-03__sa__architecture__t13-agreed-state.md#6-points-recorded-for-later-tasks), records what T13 leaves for T14 to T24, T39 and T49. Two bear on this specification: T17 writes its events inside the transactions of sections 4, 7, 8 and 9; T22's doorway accept calls section 4.
