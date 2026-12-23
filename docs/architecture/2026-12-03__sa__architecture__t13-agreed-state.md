# T13 — Architecture step: the Agreed state, the after-deal rule, one agreed deal at a time

| Field | Value |
|-------|-------|
| Task | T13 of the General Plan, version 13 (Stage 1): the Agreed state, the after-deal rule, and a single item agreed only once, which now means one agreed deal at a time |
| Date | 2026-12-03 |
| Checked against | General architecture, version 14: the labelling rule, §2 (the row for the negotiation rules), §3.10 (C18), §5 (who can act; Flow D), §6 (Listings and search; Negotiation; Strategies and the assistant doorway; Keys, callers and limits; Events; Admin console), §9, §11, §12 and §14 (O14, closed). High Level Specification, version 14: items E1.3, E1.4, E3.5, E3.6, E3.11, E3.13, A1 and A6, the finish lines of E1 and E3 (T13's parts), rules 1 to 4, and §6. Product requirements, version 15: NEG-7, NEG-8, NEG-14 and decisions 30, 61, 81 and 91 to 96. General Plan, version 13: the T13 row, rules 1 to 6, and "When a task is closed". |
| Result | **Fits the General architecture, version 14.** GA §3.10 lists the nine changes to built behaviour as C18, with the project owner's approval; this step labels them Changed (section 4.2). Everything else T13 needs is Kept or Added. Two things the groundwork did not foresee are settled here as design inside the decisions: placing and countering must also check the negotiation inside their transaction (section 4.4), and the accept's check on the owner refuses only when the owner is not a party at all (section 4.5). No question is left for the project owner (section 8). |
| Followed by | The [T13 specification](../specs/2026-12-03__spec__spec__t13-agreed-state.md), then the [T13 implementation plan](../plans/2026-12-03__devplan__plan__t13-agreed-state.md). The three documents are merged together, as T12's were. |
| Where it is kept | In the public engine repository. General Plan rule 6 makes engine task documents public. The plan documents above them are private, so they are cited here by name, version and item, section or decision number only. |

Short names used below: **GA** is the General architecture, version 14. **HLS** is the High Level Specification, version 14. **GP** is the General Plan, version 13. **PRD** is the Product requirements, version 15. A **listing** is what the code calls an *artifact*. **The accept** is `POST /offers/{id}/accept`. **The owner** is the participant who owns the listing. **Single** means a listing whose kind is single, or one a strategy treats as single for this deal. **Live** is said of a negotiation that is Open or Paused, not removed by the operator, and not past its end time. **R6** is the lock order T10 set: the listing row, then negotiations, then offers.

## 1. What T13 delivers

- **The Agreed state (HLS E3.5; PRD NEG-7).** An accept ends the negotiation in Agreed. Nothing more can be offered, accepted, declined, countered or closed in it.
- **The after-deal rule (HLS E3.6; PRD NEG-8).** On a single item the accept reserves the listing and pauses every other live negotiation on it. The owner then completes the listing, which closes the paused negotiations, or reopens it, which resumes them. The agreed negotiation stays Agreed either way. Open offers in a paused negotiation are kept, frozen. On a repeatable listing nothing else changes.
- **The pause limit (HLS E3.6, A6; decision 95).** A negotiation left paused is closed after 7 days, an engine setting the operator can change. Its own end time keeps running while it is paused.
- **The strategy hook (HLS E3.6; decisions 30 and 61).** The one place where a strategy's answer "treat this repeatable listing as single" is read. Nothing can give that answer until T21.
- **The statuses (HLS E3.11).** Open, Paused, Agreed, Closed, Expired. In a paused negotiation only closing is possible, by a party or by the operator.
- **One agreed deal at a time (HLS E3.13; PRD NEG-14; decision 93).** On a single item the accept, the Agreed state and the reservation are one database step, and the database allows only one reservation holding the item. Two accepts at once: one succeeds, the other is told.
- **The T13 parts of E1.3 and E1.4.** An accept on a single item the owner has paused reserves it (Paused → Reserved, decision 92). The owner's removal also ends Paused negotiations and leaves an Agreed one as it is.
- **The T13 parts of A1.** The operator can close a Paused negotiation. The console refuses to move a listing to another owner while it is Reserved or has an Open or Paused negotiation, and says how many (decision 91).
- **The race found in T10.** Accept, decline, counter and a party's close become all-or-nothing against each other (C18, item 5). It is recorded as a follow-up due before T13 closes.

HLS version 14 splits E3's finish line by task. T13's bullet, in short: the two participants go on to an accepted deal, and a second negotiation on the same single-item listing pauses and later resumes or closes.

## 2. The GA sections T13 relies on

| GA section | What it says, in short | What it means for T13 |
|------------|------------------------|-----------------------|
| The labelling rule | Each item is Kept, Added or Changed. A Changed item needs the owner's approval and a line in §3. | The nine items of C18 are Changed and approved (section 4.2). The rest is Kept or Added. |
| §2, the row for the negotiation rules | Kept, except the intent rule (C16) and the rules around a deal (C18). | T13 changes only what happens at and after an accept, and the party moves' safety against each other. |
| §2, PostgreSQL and schema changes | PostgreSQL is the only production database; schema changes run as their own step. | One migration, which only adds (section 4.3). |
| §3.10, C18 | The nine changes, approved by the project owner on 3 December 2026 at 09:26 ET, with the owner move and the paused single item chosen by 09:17 ET. | T13's core. Section 4.2 checks each against the code. |
| §5, who can act | A visitor reads only. An account holder and a full key act as their owner. An assistant key works only at the doorway. | Only a party accepts; only the owner completes or reopens. Refusing an assistant key there is T20's (section 5). |
| §5, Flow D | The engine marks the negotiation Agreed and records that each side may see the other's contact. For a single item it marks the listing Reserved and pauses the other negotiations, in one step, so a single item is held by one agreed deal at a time. A paused single item is reserved too. | The accept does exactly this (section 4.4). Reading contact at any time is T14's; the signed deal is T17's. |
| §6, Listings and search | The removal closes Open and Paused negotiations, or expires those past their end time, and leaves an Agreed one as it is (C18). | Section 4.2, item 6. |
| §6, Negotiation | Agreed is final. An accept reserves a single item that is Active or Paused. Complete and reopen; the agreed negotiation stays Agreed. Only closing in a paused negotiation; its offers kept, frozen. All-or-nothing party moves (C18). The pause limit: 7 days, an engine setting, the end time still running. One agreed deal at a time, tested with two accepts at once. | All of it is T13's. The other points of the section (request keys, the offer history, the database's open-offer rule, the expiry task, paged lists, checks on offer terms) are not (section 5). |
| §6, Strategies and the assistant doorway | Attaching a strategy (AST-4); real doorway actions calling the same code as the public API (C7). | T13 builds only the hook a strategy's answer passes through (section 4.3). T21 attaches strategies; T22's doorway accept calls T13's accept. |
| §6, Keys, callers and limits | Speed limits on every endpoint. | T18. Complete and reopen are two new endpoints for it (section 6). |
| §6, Events | Changes people need to hear of are written as events in the same step. | "Told" in E3.6 is T17's events, inside T13's transactions. T13 writes no event (section 6). |
| §6, Admin console | Paused and Agreed in the lists; the operator's close of a Paused negotiation; the refused owner move; the pause limit as an engine setting (C18; decisions 91 and 95). | Sections 4.2 and 4.3. |
| §9, Data | Negotiations and offers live in the engine database. | One new table of reservations and one new column; no personal data (section 4.3). |
| §11, Security | "One item agreed twice": the accept and the reservation are one database step, and the database allows one agreed deal at a time. Identity before accept. | Section 4.5. |
| §12, Running it | A schema change leaves the previous release able to run. Production releases wait for the owner's OK. Each change has a builder and a different reviewer. | The migration only adds; the previous release's API runs on it. Its migrate step is checked by a new rehearsal step (section 7; specification §15.2, §16.2). |
| §14, O14 | Closed by decision 91. | The refused owner move (section 4.2, item 7). |

## 3. Existing engine parts T13 reuses

| Part | Where | How T13 uses it, or what is built today |
|------|-------|------------------------------------------|
| The accept | `src/Dealoware.Api/Endpoints/OfferEndpoints.cs:118-194` | Kept at its route, with its answer and contact grants (`:170-193`). Its write is rebuilt as one transaction in R6 order (section 4.4). Today it saves tracked copies once (`:178`), never reads the listing, and leaves the negotiation Open. |
| Decline and counter | `src/Dealoware.Api/Endpoints/OfferEndpoints.cs:196-243`, `:245-336` | Kept at their routes and answers. Their writes become conditional. The counter's supersede moves inside its transaction (today `:316-319`, outside it). |
| Place and close | `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:367-443`, `:445-485` | Kept. Place gains a check of the negotiation inside its transaction; close becomes conditional and accepts Paused. |
| The claim on a listing row | `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:127-130`, `:140-158`, `:174-177`; `src/Dealoware.Api/Endpoints/ListingClaims.cs:23-54` | Kept. The accept gains a claim of its own, for any status but removed. Placing and countering keep their claim on the content version. |
| The engine's transaction | `src/Dealoware.Infrastructure/Persistence/EngineUnitOfWork.cs:36-74` | Kept: read committed on PostgreSQL; returning false rolls back; the tracked changes left at the end of the write are saved just before the commit (`:46`), so the accept saves its reservation itself where its order needs it. |
| The 409 for a lost race | `src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:47`, `:64-75`; `src/Dealoware.Infrastructure/Persistence/DatabaseErrors.cs:20`, `:49` | Kept, for a concurrency fault, a deadlock and a serialization failure. A unique-index violation is not among them, so the accept catches its own (section 4.4). |
| The negotiation and its statuses | `src/Dealoware.Domain/Negotiations/Negotiation.cs:255-308`; `src/Dealoware.Domain/Negotiations/NegotiationStatus.cs:11-23` | Open, Closed and Expired are Kept with their numbers. Paused (3) and Agreed (4) are Added. Close and the expiry test learn Paused. |
| The offer statuses | `src/Dealoware.Domain/Negotiations/OfferStatus.cs` | Kept, unchanged. |
| The listing's moves | `src/Dealoware.Domain/Artifacts/ListingMoves.cs:11-32`; `src/Dealoware.Domain/Artifacts/Artifact.cs:327-339` | Active → Reserved, Reserved → Completed and Reserved → Active are Kept (`:22-25`), unused until now. Paused → Reserved is Added (decision 92). `MoveTo` moves the version and the search mark together, as T11 requires of every status move (`Artifact.cs:245-251`). |
| The listing's kind | `src/Dealoware.Domain/Artifacts/Artifact.cs:108`, `:154`; `src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:95-97` | Read from the claimed row. Single by default. |
| Edits and search for Reserved and Completed | `src/Dealoware.Domain/Artifacts/Artifact.cs:127-134`; `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:127-130`, `:132-135` | Kept: a Reserved or Completed listing cannot be edited, is out of search, refuses a start, and a Completed one does not count toward the listing limit. |
| The owner's removal | `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:415-457`; `src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs:58-84`; `src/Dealoware.Infrastructure/Persistence/OfferRepository.cs:69-82` | Kept in shape. Its negotiation step also ends Paused ones and skips Agreed (C18, item 6). |
| The owner's pause and resume | `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:87-99`, `:353-396` | Kept. The pattern for complete and reopen. A pause still touches no negotiation (E1.3). |
| The live check | `src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs:92-106` | Gains Paused, as T12 recorded for T13. |
| The engine settings | `src/Dealoware.Domain/Settings/EngineSetting.cs:16-32`; `src/Dealoware.Api/Admin/AdminEngineSettingsEndpoints.cs:36-55`; `src/Dealoware.Infrastructure/Persistence/Migrations/20261128000400_EngineSettingsAndListingLimit.cs` | The pause limit is a second row, read and changed the way the listing limit is (screen S-E1). |
| The background task | `src/Dealoware.Api/Search/SearchTextRefillService.cs`; `tests/Dealoware.Api.Tests/TestCollection.cs:40` | The pattern for the pause-limit task: switched off for the test run by a setting, a fault logged by type only, at most two Error lines a run. |
| The admin console's negotiation edit | `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:443-637`; `src/Dealoware.Api/Admin/AdminEditPage.cs:108-117` | Kept. Close learns Paused. Expire stays Open only. |
| The admin console's owner move | `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:354-434` | Kept. Gains the refusal of decision 91, inside its claim. |
| The status lists of the console | `src/Dealoware.Api/Admin/AdminReadEndpoints.cs:65`, `:338`, `:362`; `src/Dealoware.Api/Admin/AdminReturnQuery.cs:74` | Kept. They take the enum's names, so Paused and Agreed appear without code. |
| Strategies | `src/Dealoware.Domain/Strategies/Strategy.cs`; `src/Dealoware.Infrastructure/Persistence/StrategyEntityConfiguration.cs:38-43` | Kept, untouched. A strategy has only an owner today; nothing links it to a listing or a negotiation. |
| The assistant doorway's accept | `src/Dealoware.Infrastructure/AgentGateway/StubToolExecutor.cs:28`, `:95` | Kept, a stub with sample data. T22 makes it call T13's accept. |
| The inbound connectors | `src/Dealoware.Api/Endpoints/InboundConnectorEndpoints.cs:217`, `:224`, `:233` | Kept. Their "can place an offer" is Open only, which stays right. |
| The release migration check | `tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:11-36`, `:180-196` | A new table is the new code's alone, so its unique index and foreign keys pass; a nullable column passes. |
| The PostgreSQL CI job's list | `.github/workflows/ci.yml:137`, `:141` | New classes are named `NegotiationDeal...`, and one term is added. |

## 4. What T13 changes, adds and keeps

### 4.1 Kept

The routes of accept, decline, counter, place and close, and their answers. The accept's contact grants and the contact in its answer. Sign-in and "only the recipient acts". The pre-checks and their messages, where the state is Open, Closed or Expired. The 404s. The numbers of the built statuses. The listing's moves that exist. Pause and resume, which still touch no negotiation. The start, except Paused in its live check. The admin console's audit, tokens and refusals. Old rows: no data is rewritten.

### 4.2 Changed

All nine are GA §3.10, C18, **approved by the owner, decision 96**, on 3 December 2026 at 09:26 ET (question 6). Items 7 and 9 rest on decisions 91 and 92, chosen by 09:17 ET (questions 1 and 2).

| # | Changed | What is built today | What it touches |
|---|---------|---------------------|-----------------|
| 1 | **An accept ends the negotiation in Agreed.** | The negotiation stays Open (`src/Dealoware.Api/Endpoints/OfferEndpoints.cs:118-194`); both sides can place and accept again (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:396-404`). | Every test that acts in a negotiation after its accept (specification §12). |
| 2 | **An accept on a single item reserves the listing and pauses the listing's other live negotiations.** | The listing is not read. | Every test that accepts on a single-item listing and then reads the listing or another negotiation. Test listings are single by default (`src/Dealoware.Domain/Artifacts/Artifact.cs:154`). |
| 3 | **An accept can be refused** because the item was just agreed elsewhere, or because the listing cannot be reserved. | Never, for the listing. | New refusals, 409 (specification §3.5). |
| 4 | **An agreed negotiation can no longer be closed.** | Closing after an accept works (`src/Dealoware.Domain/Negotiations/Negotiation.cs:274-284`). | The Postman collection closes after its accept (`postman/Dealoware-PoC-Negotiations.postman_collection.json:1018-1060`); T12-20 does too. |
| 5 | **Accept, decline, counter and a party's close are all-or-nothing against each other.** | They save tracked copies whose only guard is the row's version, which none of them moves (`src/Dealoware.Domain/Negotiations/Offer.cs:148-200`), so two that meet can both succeed (found in T10). | The accept race tests of T10 and of the admin console, whose hooks watch for a tracked offer save (specification §12). |
| 6 | **The owner's removal leaves an Agreed negotiation as it is, and also ends Paused ones.** | It ends every Open negotiation, including one with an accepted offer (`src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs:58-84`). | The removal tests that hold an accepted offer. |
| 7 | **The operator's move of a listing to another owner is refused** while the listing is Reserved or has an Open or Paused negotiation, and the console says how many (decision 91). | Always allowed (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:405-434`). | One new refusal in the console. |
| 8 | **The operator can close a Paused negotiation; the status lists show Paused and Agreed.** | Only Open can be closed or expired (`src/Dealoware.Api/Admin/AdminEditPage.cs:108-117`; `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:457-470`). | The pinned status lists in the console's tests. |
| 9 | **An accept on a single item that the owner has paused reserves it** (decision 92). | The moves have no Paused → Reserved (`src/Dealoware.Domain/Artifacts/ListingMoves.cs:22-25`). | `ListingMovesTests` (12 moves become 13). |

### 4.3 Added

| Added | Follows the pattern of |
|-------|------------------------|
| The statuses **Paused = 3** and **Agreed = 4**, and a small table of the negotiation's allowed moves in the domain. Nothing is renumbered. | `src/Dealoware.Domain/Artifacts/ListingMoves.cs` |
| **A table of reservations**, one row per reservation: the listing, the agreed negotiation, the accepted offer, why it was treated as single (its kind, or a strategy), when it was made, and when it was released. **A filtered unique index on the listing for rows not released** is the database's rule of one agreed deal at a time. A reopen releases the row; complete and removal keep it. | The filtered indexes of `src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:65-75`; a new table, so the release check allows its unique index (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:31-32`) |
| **A nullable column `PausedAt` on negotiations**: set when the negotiation pauses, cleared when it resumes, kept when it ends. | A nullable column, which the release check allows |
| **The owner's complete and reopen**, two calls beside pause and resume. | `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:87-99`, `:353-396` |
| **The pause-limit setting**, a second engine setting: 7 days by default, whole days from 1 to 90, read and changed in the console, each change audited. | The listing limit (`src/Dealoware.Domain/Settings/EngineSetting.cs:16-32`; `src/Dealoware.Api/Admin/AdminEngineSettingsEndpoints.cs`) |
| **The pause-limit task**: a background pass every minute that ends Paused negotiations past the limit, or past their end time. | `src/Dealoware.Api/Search/SearchTextRefillService.cs` |
| **The strategy hook**: one interface the accept asks, for a repeatable listing only, "treat this deal as single?". The engine's own answer is always no. | The engine's other adapters behind an interface, such as email |
| **Conditional writes** for each party move: a statement on the negotiation and on each offer that matches only the state that was read, and moves the row's version and time of last change. | The owner's edit and removal (`src/Dealoware.Infrastructure/Persistence/OfferRepository.cs:69-82`; `NegotiationRepository.cs:58-84`) |
| **New refusals**: the paused and agreed negotiation, the item agreed elsewhere, the listing that cannot be reserved, complete and reopen from a status other than Reserved, the refused owner move, a pause limit out of range. | The built refusals of each route |

**Why a new table, and not an index on negotiations.** The release check refuses a new unique index on a table the previous release writes (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:24-27`), and the previous release writes `Negotiations`. A new table is the new code's alone. It also holds why the deal was treated as single, so T21's strategy answer needs no new column, and it keeps a reopened deal's history: the agreed negotiation stays Agreed while its reservation row is released (decision 93).

**Why a background task.** Nothing in the engine runs on a timer for negotiations today: expiry is applied when someone touches one. A paused negotiation is touched by nobody until the owner acts, which may be never. The task ends it on time.

### 4.4 How the accept and the other party moves work

**The rule for every party move.** One transaction, in R6 order. A write that changes a row matches only the state that was read, never a soft-deleted row, and moves that row's version and time of last change. When such a write matches nothing, the transaction rolls back and the negotiation is read again, to say why: Paused gets the paused message, Agreed the agreed message, anything else the engine's 409 for a lost race.

The accept, in order. The specification fixes each status and message.

1. **Sign-in, the offer, the negotiation and the pre-checks**, as today, with two new messages for a negotiation that is Paused or Agreed.
2. **Claim the listing row**, for any status but removed, as the first statement. Every other writer of the listing waits here, another accept on it too.
3. **Read the claimed row**: its status, kind and owner, none of its content.
4. **The negotiation to Agreed**, if it is still Open, at the version read, not removed and not past its end time.
5. **Treat as single?** Yes when the kind is single. For a repeatable listing, the strategy hook is asked.
6. **If single:** the listing must be Active or Paused, and the owner one of the two parties; it moves to Reserved. A reservation row is inserted, and both are saved at once, inside the transaction. Every other Open negotiation on the listing that is not past its end time is paused; those past it are expired, and their open offers cancelled. A listing already Reserved is "agreed elsewhere"; Held or Completed, or an owner who is not a party, "cannot be reserved". A violation of the reservation's own unique index, matched by its name, is "agreed elsewhere" too; every other database fault keeps its built answer.
7. **The offer to Accepted**, if it is still Open at the version read. The negotiation's other open offers are cancelled the same way.
8. **The contact grants**, and commit. The answer is as today.

**A second accept on another negotiation of the same single item** waits at step 2. It then finds its own negotiation Paused, and is told the item was agreed elsewhere. If it got past the pre-checks before the first committed, its step 4 matches nothing, and the read again finds Paused.

**Decline and a party's close** do not change the listing, so they do not claim it. Each makes one statement on the negotiation first, then the offers. **Place and counter** keep their claim on the listing's content version, and add a statement on the negotiation. That statement is needed because a reservation, a pause and an accept do not move the listing's content version, so the content claim alone would let an offer into an Agreed or Paused negotiation. **The counter's supersede** of the original offer moves inside its transaction. This closes the T10 race: a counter and an accept on the same offer both claim the listing row first, so the second sees the first's result.

**Complete and reopen.** The owner's call claims the listing at the version read, while it is Reserved. Complete moves each Paused negotiation to Closed, or Expired if past its end time, cancels their open offers, keeps the reservation row and moves the listing to Completed. Reopen releases the reservation, and moves each Paused negotiation back to Open with its frozen offers, or to Expired if past its end time, or to Closed if past the pause limit; the listing goes to Active. A negotiation ended meanwhile by a party, the operator or the task is left as it is; only a lost claim on the listing is a 409. The Agreed negotiation is not touched by either.

**The pause-limit task** finds Paused negotiations past the limit or past their end time, in order of ID, tries each at most once per pass, and ends each in its own transaction with one conditional statement on the negotiation, then its offers; a row that faults waits for the next pass, so a pass always ends. The end time wins: past it, the negotiation is Expired; otherwise it is Closed. It never takes the listing row, so it cannot deadlock with the owner, and it is safe against a reopen, a complete, a party's close, the operator's close and a second engine copy, because each of them changes the negotiation's status first.

### 4.5 Security

| Concern | How T13 handles it |
|---------|--------------------|
| One item agreed twice (GA §11) | The reservation is inserted in the accept's transaction, after the claim on the listing row. The claim serializes accepts on one listing; the filtered unique index is the database's own rule if anything ever gets past the claim. A test runs two accepts at once on PostgreSQL. |
| Who can complete or reopen | The owner only. Another participant's call is 404, as for pause and resume. Refusing an assistant key there is T20's. |
| Who can accept | As today: a party who received the offer. The accept never reads the request for anything but the offer's ID. |
| An owner who is not a party | Negotiations made by the retired call before T12 may not have the owner as a party. An accept in one of those must not reserve the owner's listing: it is refused as "cannot be reserved", without naming anyone. On a repeatable listing it is an ordinary deal between its parties. Party B is not required to be the owner, because old negotiations often have the owner as party A. |
| What a refusal says | No refusal names a participant or says who made the deal. A paused buyer learns that the item was agreed in another negotiation; HLS E3.6 wants them told, so this is intended. |
| Contact | As today. The grants of a deal stay after a reopen; reading contact at any time is T14's. |
| Frozen offers | An offer in a paused negotiation cannot be accepted, declined or countered while paused. A Reserved listing cannot be edited (HLS E1.2), so a frozen offer still matches the listing when it resumes. |
| The operator | Can close a Paused negotiation; cannot set Agreed or Paused, cannot expire a Paused one, cannot change an Agreed one, cannot cancel a frozen offer (E3.11: only closing in a paused negotiation). The owner move is refused as decision 91 says. Every change is audited, as today. |
| Deadlocks | Every new write keeps R6 order; the built saves that apply expiry when a negotiation is touched are unchanged. A deadlock that still happens is answered 409 by the built middleware; nothing is half-written. |
| Rollback | Specification §15.2 and §16.2. The previous release's API runs on the new schema; its migrate step, read from the code, refuses the new table, and T13a's rehearsal step settles the rollback path before the release. Nothing is lost; deals freeze until the roll-forward. |

## 5. Boundaries

T13 builds only the items of its GP row (GP rule 3).

| Not in T13 | HLS items | Built by |
|------------|-----------|----------|
| Contact readable by both sides at any time after accept | E4.3 | T14 |
| The background task for end times; paged lists filtered by status; withdrawing an offer; checks on offer terms | E3.9, E3.10, E3.3, E3.12 | T15 |
| The one-open-offer rule in the database | E3.8 | T15 |
| Request keys; the history that cannot be altered | E3.4, E3.7 | T16 |
| Telling participants (paused, resumed, closed, reserved, completed, reopened, the deal); the signed deal and its copy of the listing | E7.1, E4.4 | T17, with notices in T29 |
| Speed limits | E6.5 | T18 |
| Refusing an assistant key outside the doorway | S6, E6.3 | T20 |
| Attaching a strategy; whose strategy counts | E5.2, E5.1 | T21. T13 builds only the hook. |
| The doorway's real accept and the waiting accept | E5.3, E5.5 | T22, through T13's accept |
| Held listings and their moves | E1.6, the Held part of E1.4 | T23 |
| Suspension | E6.7 | T24 |
| What a visitor sees of a Reserved listing | HLS §6 | T39 |
| Feedback after a deal | RAT-3 | T49 |
| Website buttons for complete and reopen | P4 | T28 and later |

## 6. Points recorded for later tasks

- **T14.** The contact grants of a deal stay after a reopen. The agreed negotiation stays Agreed, so "both sides can read contact after accept" still holds for it.
- **T15.** Withdraw follows T13's conditional pattern and is refused in Paused and Agreed. The end-time task can take over the pause-limit sweep; both end the same rows with the same "end time wins" rule. E3.8's natural form, a unique index on `Offers`, is refused by the release check on a table the previous release writes; T15 should use a new table or another form, as T13 does.
- **T16.** The unalterable history must record the moves to Agreed and Paused and the resume. A request key on the accept must replay the first answer, not the "agreed" refusal.
- **T17.** Write the events inside T13's transactions: paused, resumed, closed by the limit, reserved, completed, reopened, and the deal with its copy of the listing as it stood at the accept.
- **T18.** Speed limits on complete and reopen.
- **T20.** Refuse an assistant key at complete and reopen.
- **T21.** Only the owner's side should count for "treat as single", or a buyer's strategy could reserve the owner's repeatable listing. T21 brings this to the project owner. The hook's answer is read only for a repeatable listing, so no strategy can loosen the rule. A repeatable listing that a strategy reserved, and that its owner then completes, is Completed for good: no move leads out of Completed but to Removed. T21 says whether the owner should be warned before completing such a listing, or whether a reopen is the expected way out.
- **T22.** The doorway's accept and the waiting accept call T13's accept, never a copy.
- **T23.** Held → Reserved is not a move; T23 brings its own moves. An accept on a Held repeatable listing is an ordinary deal until then.
- **T24.** A suspended owner's Reserved listings: the pause limit is the safety net for the paused buyers.
- **T39.** What a visitor sees of a Reserved listing.
- **T49.** An agreed negotiation whose listing was later reopened is still a deal for feedback; the reopen is the record that it fell through.

## 7. Risks

| Risk | What it would cause | Response |
|------|---------------------|----------|
| Test churn | Test listings are single by default, so every old accept now reserves its listing and pauses others. About 58 accept calls in 14 test files. | Where the reservation is not the test's point, its listing is made repeatable, so every assertion about the listing and the other negotiations stays. The reviewer checks each changed test against its old version (specification §12). |
| Race tests change meaning | T10's accept races assumed the accept does not hold the listing; their hooks watch for a tracked offer save, which the accept no longer makes. | Each T10-31, T10-32 and admin accept race is mapped to its T13 form, with the hook moved to the same moment of the new accept (specification §12). New single-item races are added. |
| Deadlocks | A new write that took rows out of R6 order could deadlock with an edit or a removal. | R6 order everywhere; one PostgreSQL test per pair. A deadlock is still a clean 409. |
| Rollback | The previous release does not know Paused (3) and Agreed (4). Those negotiations show as "3" and "4", and every action on them is refused, because the old code acts only on Open. Reserved listings stay Reserved. The pause-limit task does not run. Its migrate step gives the API's login its rights and refuses a table it does not list, and `ListingReservations` is new to it. | Its API breaks nothing and loses nothing; deals freeze until the roll-forward. T13a adds a rehearsal step that runs the previous release's migrate after this commit's; if it fails, the rollback path (recommended: skip the previous release's migrate, because the schema is ahead) is settled and brought to the owner with the release note. |
| Old data | A negotiation from before T13 may hold an Accepted offer and still be Open; after T13 its parties could offer and accept again, which would reserve the listing. A negotiation from the retired call may not have the owner as a party. | The accept refuses to reserve when the owner is not a party (section 4.5). Before the release, one read-only look in the console at the "accepts" total and the negotiation list on the live engine, recorded in the private release note. |
| Whose strategy counts | A buyer's strategy could reserve the owner's repeatable listing. | T21 decides, with the project owner (section 6). |
| Paused buyers learn of the deal | A paused buyer learns that the item was agreed elsewhere. | Intended by E3.6. No identity is shown. |
| Two engine copies | Both run the pause-limit pass. | Conditional statements; a test runs two passes at once. |
| No copy of the listing at the accept | A repeatable listing can be edited after its deal. | T17's. No real deals happen before the invite beta, which comes after T17. |

## 8. The owner's answers, and what is settled from the documents

### 8.1 The owner's answers

Six questions of the T13 groundwork were asked in plain language, each with a recommended answer. **All six were answered as recommended on 3 December 2026: questions 1 to 4 by 09:17 ET, questions 5 and 6 at 09:26 ET.** They are PRD version 15, decisions 91 to 96.

| Question | Answer | Decision |
|----------|--------|----------|
| 1. The operator's move of a listing to another owner | Refused while the listing is Reserved or has an Open or Paused negotiation, with a message saying how many; Agreed, Closed and Expired negotiations stay with the old owner | 91 (settles 81 and GA O14) |
| 2. An accept on a single item the owner has paused | It reserves the item; E1.4 gains Paused → Reserved; a reopen goes to Active | 92 |
| 3. The agreed deal when the owner reopens | It stays Agreed and its offer Accepted; the reservation ends; E3.13 says "at a time" | 93 |
| 4. Open offers in a paused negotiation | Kept, frozen, and can be acted on again after a resume | 94 |
| 5. The pause limit, and the end time while paused | 7 days, an engine setting the operator can change; the end time keeps running | 95 |
| 6. The nine changes to built behaviour, and the document updates | Approved: C18, PRD version 15, GA version 14, HLS version 14 | 96 |

**The higher documents come first (GP rule 2).** PRD version 15, GA version 14, HLS version 14 and GP version 13 were independently reviewed and accepted by the owner on 3 December 2026 by 10:26 ET. T13 builds once these three documents merge; T12, which it depends on, closed on 3 December 2026 (GP rule 4).

### 8.2 Settled from the documents

- **Names, messages and exact limits.** Left to the task by HLS rule 4 and §6. The specification sets them: the status names Paused and Agreed, the routes `POST /artifacts/{id}/complete` and `POST /artifacts/{id}/reopen`, the setting's range of 1 to 90 days.
- **The new table and column.** Design inside the decisions. They change nothing a caller sees and pass the release check.
- **Placing and countering check the negotiation.** Needed for decision 96's "nothing more can be offered" to hold under races (section 4.4). It is not a new behaviour: it enforces E3.5 and E3.11 inside the transaction.
- **The owner check is "a party", not "party B".** Old negotiations from the retired call have the owner as either party; refusing all of them as "party B is not the owner" would refuse real deals between the right two people (section 4.5).
- **The operator cannot cancel a frozen offer.** E3.11 says closing is the only action in a paused negotiation, for the operator too; decision 94 keeps the offers frozen.
- **The live check does not read the pause limit.** A Paused negotiation exists only on a Reserved listing, which refuses every start at its claim, so the limit can never decide a start.
- **The accept expires the lapsed Open negotiations it would otherwise pause**, and the pause-limit task also expires Paused ones past their end time. Both follow decision 95: the end time keeps running.
- **No question remains for the owner.** One point may reach him with the release note, not before: the rollback path, if T13a's new rehearsal step shows that the previous release's migrate step refuses the new schema (specification §16.2).
