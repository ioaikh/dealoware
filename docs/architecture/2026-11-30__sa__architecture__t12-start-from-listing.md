# T12 — Architecture step: starting a negotiation from a listing

| Field | Value |
|-------|-------|
| Task | T12 of the General Plan, version 10 (Stage 1): starting a negotiation from a listing, and retiring the call that names the other participant |
| Date | 2026-11-30 |
| Checked against | General architecture, version 11: the labelling rule, §2, §3.8 (C16), §5 (who can act; Flow B), §6 (negotiation; strategies and the assistant doorway; keys, callers and limits; events), §9, §11, §12, §13 and §14 (O14, O15). High Level Specification, version 11: items E3.1 and E3.2, E3's finish line (T12's bullet), E5.3, E6.5, rules 1 to 4, and §6. Product requirements, version 12: NEG-1, NEG-2, NEG-9, CON-1, CON-5 and decisions 79 to 85. General Plan, version 10: the T12 row, rules 1 to 6, and "When a task is closed". |
| Result | **Fits the General architecture, version 11.** GA §3.8 lists the change to what is built as C16, with the project owner's approval; this step labels its six parts Changed (section 4.2). Everything else T12 needs is Kept or Added. One Added item was not foreseen by the groundwork: the negotiation's column for the owner's intent holds 50 characters, and a listing's intent holds 256, so that column, `PartyBIntent`, is widened to 256 characters (section 4.3). One question went to the project owner; he answered it on 2 December 2026 (section 8.2). Two known limits went to him at T12's close; he accepted both on 3 December 2026 (section 8.3). |
| Followed by | The [T12 specification](../specs/2026-11-30__spec__spec__t12-start-from-listing.md), then the [T12 implementation plan](../plans/2026-11-30__devplan__plan__t12-start-from-listing.md). The three documents are merged together, as T10's and T11's were. |
| Where it is kept | In the public engine repository. General Plan rule 6 makes engine task documents public. The plan documents above them are private, so they are cited here by name, version and item or section number only. |

Short names used below: **GA** is the General architecture, version 11. **HLS** is the High Level Specification, version 11. **GP** is the General Plan, version 10. **PRD** is the Product requirements, version 12. A **listing** is what the code calls an *artifact*. **The start** is `POST /negotiations`. **The caller** is the signed-in participant who sends it. **The owner** is the participant who owns the listing. **The table** is the engine's fixed table of intents that pair (`src/Dealoware.Domain/Negotiations/IntentComplement.cs`). **Live** is said of a negotiation that is Open, not removed by the operator, and not past its end time.

## 1. What T12 delivers

- **The start from a listing (HLS E3.1; PRD NEG-1, NEG-2).** The caller sends the listing and their own intent. The engine makes the owner the other party, and takes the owner's intent from the listing.
- **The refusals of E3.1 that T12 owns.** The listing is not Active. The caller owns it. The intents do not pair. The caller already has a live negotiation on it. The owner is inactive, which stands in for suspended until T24.
- **The intent rule (PRD decisions 80 and 84).** When the listing's intent is in the table, the caller's intent must be one of its partners. The table keeps its 20 built pairs. Rent in and lease in become further partners of rent out and lease out. Exchange and swap each pair with themselves. When the listing's intent is not in the table, the caller's own intent is taken as given.
- **The retired call (HLS E3.2; PRD decision 79).** A request that names the other participant or the other intent is refused with 400, and the message says what to send. Every caller of the old shape in the engine repository moves to the new one.

HLS version 11 splits E3's finish line by task. T12's part, in short: starting from a search result works with neither side needing the other's ID first, and the old request shape is refused. It covers E3.1 except the verified-email refusal (T20) and the suspension refusal (T24), and E3.2.

## 2. The GA sections T12 relies on

| GA section | What it says, in short | What it means for T12 |
|------------|------------------------|-----------------------|
| The labelling rule | Each item is Kept, Added or Changed. A Changed item needs the owner's approval and a line in §3. | The six parts of C16 are Changed and approved (section 4.2). The rest is Kept or Added. |
| §2, the row for the negotiation rules | Two parties, complementary intents, one open offer per side, only the recipient acts, close and expiry: Kept, except the intent rule (C16). | T12 changes only how a negotiation starts. Offers, close and expiry are untouched. |
| §2, PostgreSQL and schema changes | PostgreSQL is the only production database; schema changes run as their own step. | The one widened column is changed in that step, and only on PostgreSQL (section 4.3). |
| §3.8, C16 | The start from a listing; the old call retired at once; any listing intent allowed; the direction pairs; the six changes to what is built. Approved by the owner on 29 November 2026. | This is T12's core. Section 4.2 checks each of the six against the code. |
| §5, who can act | A visitor reads only. An account holder, and a bot with a full key, act as their owner. An assistant key works only at the doorway. | Only a signed-in caller may start. Refusing an assistant key at the start is T20's (HLS S6). |
| §5, Flow B, step 2 | The engine finds the owner from the listing and the owner's intent from it; it checks the user's intent against the table when the listing's intent is in it, and takes it as given when not. The user never learns who the owner is. | The start does exactly this. The owner's opaque ID is in the answer *after* the start, as it is today (section 4.5). |
| §5, Flow B, step 3 | The engine records an event, and the owner is told. | T17 (events) and T29 (notices). T12 writes no event. |
| §6, Negotiation, first point | The start from a listing is **Changed** (C16); the retired call; the built pairs stay; the direction pairs. | Sections 4.2 and 4.4. |
| §6, Negotiation, the other points | The Agreed state and reservation; request keys; the history; the open-offer rule in the database; the expiry task; paged lists; checks on offer terms. | Not T12's (section 5). T12 keeps the claim on the listing row first in the start, which T13's single-step accept relies on. |
| §6, Strategies and the assistant doorway | Real actions behind the gateway, calling the same code as the public API. | The doorway has no action that starts a negotiation, and HLS E5.3 lists none. T12 adds none (section 3). |
| §6, Keys, callers and limits | Speed limits; a daily limit on how many negotiations each participant starts, built with the speed limits (PRD decision 82). | T18 builds both. T12 builds no limit. |
| §6, Events | Changes people need to hear of are written as events in the same step. | T17 adds "negotiation started" inside T12's transaction. |
| §9, Data | Negotiations live in the engine database. | No new data is held. The owner's intent is a copy of the listing's own text. |
| §11, Security, identity before accept | Enforced by the engine. What users write themselves (listings, photos, offer terms, public knowledge) is checked for contact details. | The caller's own intent, typed when the listing's intent is not in the table, is new text a user writes and the other side reads before accept. It is not in the GA's list. The owner's answer to question 1 (section 8.2): any text in T12, unchecked; the new field-check step that the owner placed beside T23 (T61 of the General Plan, from version 11) checks it, with every other field. |
| §12, Running it | A schema change leaves the previous release able to run. Production releases wait for the owner's OK. Each change has a builder and a different reviewer. | The widened column only grows. The previous release runs on it (section 7). |
| §13, who handles what | The engine handles negotiation. | Nothing in T12 is built outside the engine. |
| §14, O14 | Open negotiations when the operator moves a listing to another owner: T13's architecture step, then the project owner (PRD decision 81). | T12 leaves it as built (section 6). |
| §14, O15 | The AI cost of suggested counter-intents: T60's architecture step, then the owner. | Not T12's. T12's table is the fixed rule that the suggestions never change (HLS P5.12). |

## 3. Existing engine parts T12 reuses

| Part | Where | How T12 uses it, or what is built today |
|------|-------|------------------------------------------|
| The one start | `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:102-180` | Kept as the only place a negotiation starts, at the same route (`:46-52`). Its body changes (section 4.4). |
| Sign-in first | `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:113-117`; `src/Dealoware.Api/Auth/AuthHelper.cs:28-60` | Kept: 401 with no body. An inactive or removed caller is refused at sign-in (`src/Dealoware.Api/Auth/AuthHelper.cs:88-90`, `:110-111`). |
| Whether the listing is there | `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:120-121`, `:173-175`; `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:68-69`; `src/Dealoware.Domain/Artifacts/IArtifactRepository.cs:14` | Kept: the cheap check from the listing-read fix, which loads none of the listing's content. 404 when gone. |
| The claim on the listing row | `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:154-167`; `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:127-130`; `src/Dealoware.Domain/Artifacts/IArtifactRepository.cs:28-37` | Kept, still the first statement of the start's transaction, as the T10 architecture step (section 6) asked. It is what makes the new checks safe against races (section 4.5). |
| The engine's transaction | `src/Dealoware.Infrastructure/Persistence/EngineUnitOfWork.cs:21-27`, `:36-50` | Kept: read committed on PostgreSQL. A claim holds the row to the commit. |
| The refusal for a listing not taking negotiations | `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:35`, `:169-176` | Kept, word for word. An inactive owner gets the same refusal (section 4.2, item 5). |
| The claims of every other writer of the listing row | `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:140-158` (owner's edit and removal); `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:405-412` (the operator's edit, which can move the owner, `:386`) | Kept. Because each of them claims the same row first, the start reads an owner and an intent that cannot change under it. |
| The negotiation and its factory | `src/Dealoware.Domain/Negotiations/Negotiation.cs:100-158` | Kept. It still refuses intents that do not pair (`:131-134`), and about 30 test seeds in the admin tests call it. T12 adds a second factory for the start from a listing beside it. Intents are still trimmed and lower-cased (`:148-149`). |
| What "past its end time" means | `src/Dealoware.Domain/Negotiations/Negotiation.cs:185-198`, `:237-238`; `src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs:58-72` | Kept: an Open negotiation whose end time is now or before is expired. The live check uses the same test. |
| The table of pairs | `src/Dealoware.Domain/Negotiations/IntentComplement.cs:19-74` (pairs), `:79-134` (a second copy, one partner per word), `:142-151`, `:157-165`, `:170` | The 20 built pairs are Kept. Four entries are Added. The second copy cannot hold two partners for one word, and nothing outside the file calls it, so it is replaced by one list from which both lookups are made (section 4.4). |
| The answer | `src/Dealoware.Application/Negotiations/Dtos/NegotiationResponse.cs:13-43`; `src/Dealoware.Application/Negotiations/Mapping/NegotiationMapper.cs` | Kept, field for field. Party A is now always the caller and party B the owner. |
| The request | `src/Dealoware.Application/Negotiations/Dtos/CreateNegotiationRequest.cs:12-39` | `ArtifactId`, `CallerIntent`, `StartsAt` and `EndsAt` are Kept. `CounterpartyParticipantId` (`:17`) and `CounterpartyIntent` (`:29`) stay only so that a request that sends them can be refused (section 4.4). |
| Unknown JSON fields are ignored | No `UnmappedMemberHandling` or JSON option is set anywhere in `src/` for the API | Kept. That is why the retired fields must stay on the request to be seen and refused. |
| The listing's owner and intent | `src/Dealoware.Domain/Artifacts/Artifact.cs:17`, `:28`, `:217`; `src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:25-27`; `src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:18`, `:51-57` | Read from the claimed row. The intent is free text of up to 256 characters, stored as sent. |
| The negotiation's intent columns | `src/Dealoware.Infrastructure/Persistence/NegotiationEntityConfiguration.cs:26-32` | 50 characters each. Today both intents must be words of the table, the longest of which has 11 characters, so the limit never bites. After T12 the owner's intent is the listing's, up to 256. Section 4.3. |
| The indexes on a negotiation's listing and parties | `src/Dealoware.Infrastructure/Persistence/NegotiationEntityConfiguration.cs:48-51` | Serve the live check. No index is added. |
| Participant lookups | `src/Dealoware.Infrastructure/Persistence/ParticipantRepository.cs:26-30` | The owner is looked up by ID, without the removed ones, and checked active. |
| The 409 for a lost race | `src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:47`, `:74` | Kept, for a deadlock or a serialization failure in the start. |
| The assistant doorway | `src/Dealoware.Domain/AgentGateway/ToolAllowlist.cs:27-71`; `src/Dealoware.Infrastructure/AgentGateway/StubToolExecutor.cs:18-30`; `src/Dealoware.Api/Endpoints/AssistantEndpoints.cs:29-42` | Kept, untouched. Its seven tools read, offer and accept, with sample data; none starts a negotiation. |
| The inbound connectors | `src/Dealoware.Api/Endpoints/InboundConnectorEndpoints.cs:88`, `:142`, `:213` | Kept, untouched. They only read negotiations the caller is party to. |
| The admin console's negotiation views | `src/Dealoware.Api/Admin/AdminReadProjection.cs:234-243`; `src/Dealoware.Api/Admin/AdminListPages.cs:1116-1117`; `src/Dealoware.Api/Admin/AdminConsoleCopy.cs:177-178`; `src/Dealoware.Domain/FieldAcl/FieldClass.cs:62-66` | Kept. "Participant A" and "Participant B" stay, and the parties stay read-only to the operator. The console shows no intent. |
| The engine's simple web page | `src/Dealoware.Api/wwwroot/app.js:288-340` | Kept, untouched. It never starts a negotiation. Its detail view reads two fields the API never returns (`:327-328`); that fault predates T12, and the page is C6's to switch off. |
| A migration that runs on PostgreSQL only | `src/Dealoware.Infrastructure/Persistence/Migrations/20261006000380_AdminAuditLogAppendOnly.cs:19-22` | The pattern for the widened column (section 4.3). |
| The release migration check | `tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:11-36`, `:57-58`, `:205-232` | A longer column passes: the check refuses a type change, a shorter length and raw SQL with `ALTER ... TYPE`, not a longer length set through EF's own operation. |
| The upgrade rehearsal | `scripts/upgrade-rehearsal/run.sh:10-16`, `:143-162`; `scripts/upgrade-rehearsal/records.mjs:50-53`, `:85-88` | The script of this commit runs against the *previous* release. Today the seller starts and names the buyer. Section 7. |
| The speed-proof tool's write timings | `tools/Dealoware.SearchProof/WriteTimer.cs:88-94`, `:122-123`, `:216-226` | It sends the old body, and a failed start is dropped without an error, so after T12 its offer timings would silently lose their negotiations. Section 7. |
| The PostgreSQL CI job's list of test classes | `.github/workflows/ci.yml:137`, `:141` | New race tests are named so the job runs them. |
| Documents and collections that show the old body | `README.md:251-266`, `:372-382`, `:410-421`; `postman/Dealoware-PoC-Negotiations.postman_collection.json:535`, `:538`, `:1046`, `:1199`, `:1362`, `:1465`, `:1555`, `:1709`, `:1904`, `:2059`, `:2111`; `postman/Dealoware-Inbound-Connectors.postman_collection.json:269`; `docs/product/2026-09-20__product__guide__poc-negotiation-scenarios.md:33-108`, `:193-224`, `:375`, `:478`, `:502-528` | Brought to the new body. The dated September plans and specifications stay as records. |

## 4. What T12 changes, adds and keeps

### 4.1 Kept

The route, the sign-in rule, the 404 for a missing listing, the claim on the listing row as the first statement, the 409 for a listing that is not Active and its wording, the optional start and end times and their rule (`src/Dealoware.Domain/Negotiations/Negotiation.cs:136-137`), the answer and every one of its fields, the opaque party IDs in it (PRD CON-1), the trimming and lower-casing of intents, the 20 built pairs, the negotiation's factory for seeds, and everything after a negotiation exists: offers, counters, accepts, declines, close and expiry. Negotiations made by the old call are not touched, even where the owner is not a party.

### 4.2 Changed

Each row alters what a call that works today gets back. All six are GA §3.8, C16, **approved by the owner, decision 83**, on 29 November 2026 at 21:27 ET (T12 question 5). The intent rule was chosen at 20:45 and 20:48 ET (question 2; PRD decision 80), the retirement at 20:40 ET (question 1; decision 79), and the exact pairs at about 21:36 ET (question 6; decision 84).

| # | Changed | What is built today | What it touches |
|---|---------|---------------------|-----------------|
| 1 | **A request that names the other participant or the other intent is refused**, with 400 and a message saying what to send. No grace period (decision 79, 20:40 ET). | The request must name them (`src/Dealoware.Application/Negotiations/Dtos/CreateNegotiationRequest.cs:17`, `:29`; `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:123-145`). | Every start in the repository: about 90 bodies written in 15 files (88 in 13 test files, one in each of T10's two helper files), about 58 calls through T10's test helpers in 9 more test files, the two Postman collections, the README, the PoC scenarios guide, the upgrade rehearsal script and the speed-proof tool (section 3). No caller outside the repository is known. |
| 2 | **The owner is always the other party, with the listing's intent.** | Any two participants and any pair of intents can be named on any listing (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:138-145`). PRD NEG-2 recorded that neither was checked. | Party A is now always the caller and party B the owner. Tests that assert which party is A flip their party letters (plan, section 3). |
| 3 | **The owner cannot start a negotiation on their own listing.** | They can, and most tests, both Postman collections and the rehearsal script do exactly that: the seller starts and names the buyer. | Those starts move to the buyer. A new refusal, 409. |
| 4 | **A second live negotiation between the same caller and the same listing is refused**, 409, carrying the ID of the live one. | No limit. | Any test that starts twice between the same two participants on one listing while the first is still live must use another participant or end the first (plan, section 3). |
| 5 | **The refusals change.** "Cannot negotiate with yourself" (400) and "Counterparty participant not found or inactive" (400) go (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:123-136`). The refusal for intents that do not pair now names the intent the listing wants. An inactive or removed owner gets the 409 a paused listing gets, in the same words. Checks that need no database come first. | The messages of `NegotiationEndpoints.cs:123-152` and `Negotiation.cs:111-137`. | The tests that pin those refusals move to the new ones (spec, section 12). |
| 6 | **The table gains rent in, lease in, exchange and swap, and a listing whose intent is not in it can still be negotiated**, with the caller's own intent. | 20 pairs (`src/Dealoware.Domain/Negotiations/IntentComplement.cs:19-74`). Both intents must be one of them. | Every built pair still works (decision 84: nothing that works today changes). The owner's intent can now be any listing intent, up to 256 characters (section 4.3). |

### 4.3 Added

| Added | Follows the pattern of |
|-------|------------------------|
| A second factory on the negotiation, for the start from a listing. It takes the caller, the caller's intent, the owner and the listing's intent, applies the own-listing rule and the intent rule, and returns either the negotiation or the reason it is refused. | The existing factory (`src/Dealoware.Domain/Negotiations/Negotiation.cs:100-158`), which returns errors and never throws |
| One list of pairs in the table, from which "is this word in the table" and "what are its partners" are both made, so that the two can never drift apart. Four entries added to it. | The table's own pairs (`src/Dealoware.Domain/Negotiations/IntentComplement.cs:19-74`) |
| A small read of the claimed listing row: its owner and its intent, and none of its content. | `GetContentVersionAsync` (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:160-165`) |
| A live check: does a live negotiation exist on this listing in which the caller is a party, whichever side started it. Read after the claim. | The conditions of `EndOpenNegotiationsOfListingAsync` (`src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs:58-85`) |
| **The negotiation's column for the owner's intent widened from 50 to 256 characters**, on PostgreSQL, by one migration that only lengthens it. | The PostgreSQL-only migration (`src/Dealoware.Infrastructure/Persistence/Migrations/20261006000380_AdminAuditLogAppendOnly.cs:19-22`); EF's own column operation, which the release check reads (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:205-232`) |
| New refusals: the retired fields (400), a missing or over-long intent, or one holding the null character U+0000 after trimming (400), the own listing (409), the second live negotiation (409). | The start's existing refusals (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:121`, `:124-128`, `:174`) |

**Why the column must widen.** The groundwork planned no database change. Reading the column widths showed otherwise. A listing's intent may hold 256 characters (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:18`). The negotiation's intent columns hold 50 (`src/Dealoware.Infrastructure/Persistence/NegotiationEntityConfiguration.cs:26-32`). Until now this never mattered, because both intents had to be words of the table. After T12 the owner's intent *is* the listing's, and decision 80 lets any listing intent be negotiated. A listing whose intent is longer than 50 characters would then make the start fail on PostgreSQL with a server error. Three answers were weighed. Refusing such listings would narrow decision 80. Storing a shortened copy would make the negotiation hold an intent the listing does not have. Widening the one column keeps the decision exactly, costs one migration that only lengthens a column, and lets the previous release run unchanged. The caller's own intent stays at 50 characters (spec, section 4), which the built column already holds, so only the owner's column changes. SQLite stores text with no length, so nothing changes there.

### 4.4 How the start works

One start, in this order. The specification fixes each status and message.

1. **Sign-in.** As today.
2. **The retired fields.** If the body carries `counterpartyParticipantId` or `counterpartyIntent`, with any JSON value but null, the request is refused before anything else is read. The two properties stay on the request type only for this, typed so that any JSON value reaches the engine's own refusal (a string type would let the web framework refuse a number or an object with a bare 400 before sign-in).
3. **The body.** The caller's intent is present, not too long, and free of the null character (U+0000). The start and end times are in order.
4. **The listing is there.** The cheap check, as today: 404 when it is not.
5. **One transaction.** Its first statement is the claim on the listing row, as T10 built it: it matches only while the listing is Active and not removed. When it matches nothing, the transaction rolls back and the listing is read again: 404 if it has gone, 409 otherwise, as today.
6. **Read the claimed row.** Its owner and its intent. Nothing can change them until the commit, because every writer of them claims the same row first (section 3).
7. **The checks, in this order.** The caller owns the listing: 409. The owner is inactive or removed: 409, in the words of a listing that is not taking negotiations. The intents: when the listing's intent is in the table and the caller's is not one of its partners, 400. The live check last: 409, with the ID of the live negotiation.
8. **Insert, and commit.** 201 with the negotiation, as today.

**The intent rule, exactly as decided.** Both intents are trimmed at both ends and lower-cased, the comparison the table makes today (`src/Dealoware.Domain/Negotiations/IntentComplement.cs:147-150`). Inner spaces are kept: "rent  out", with two spaces, is not "rent out". The listing's intent is then looked up in the table.

- **In the table.** The caller's intent must be one of its partners. The 20 built pairs work both ways, as today. "rent out" has two partners, "rent" and "rent in"; "lease out" has "lease" and "lease in"; "rent in" pairs only with "rent out", and "lease in" only with "lease out". "exchange" pairs with "exchange", and "swap" with "swap".
- **Not in the table.** The caller's intent is taken as given. The start is not refused for the intents.

Both intents are stored trimmed and lower-cased, as the built factory stores them. A refusal names the partners the listing's intent wants. The listing's intent is public in search, so naming it reveals nothing.

**Where T20 and T24 add their refusals.** The checks of step 7 are run by one method of the endpoint, in this order. It looks the owner up (the inactive-owner refusal) before it calls the factory, which applies the own-listing and intent rules; because a caller who owns the listing is active, the owner lookup can never hide the own-listing refusal. T20 adds the verified-email refusal there for both parties (HLS E3.1; GP, Stage 1 note). T24 adds suspension, which replaces the inactive-owner stand-in, and blocking (HLS E6.7, E6.8). Each adds one line.

### 4.5 Security

| Concern | How T12 handles it |
|---------|--------------------|
| Who can start | A signed-in caller only, 401 otherwise. Any key of a participant can start today, because a key has no scope (`src/Dealoware.Api/Auth/AuthHelper.cs:98-114`); T20 refuses an assistant key at the start (HLS S6). |
| The owner's identity before the start | The caller sends only the listing's ID and their own intent. They never need the owner's ID, which search hides (T11). This closes the gap PRD NEG-1 names. |
| The owner's identity after the start | The answer carries both parties' opaque IDs, as today (`src/Dealoware.Application/Negotiations/Dtos/NegotiationResponse.cs:19-24`). PRD CON-1 allows an opaque ID: it is not a name, an email or a contact. HLS E3's finish line and GP's Stage 1 exit test ask only that no one needs the other's ID *to start*. No answer, refusal or log line gains a name, an email or a contact. |
| What a refusal says | No refusal names the owner, the owner's state or any other participant. An inactive or removed owner gets, word for word, the refusal a paused listing gets, so a caller cannot tell an inactive owner from a paused listing by the refusal. One residue stays until T24: the inactive owner's listings stay Active and in search, so a listing that search shows but that answers "not taking new negotiations" points to an owner who is inactive or removed. T24 removes it when it leaves such owners' listings out of search (section 6). The own-listing refusal reaches only the owner. The live-negotiation refusal carries the ID of a negotiation the caller is already party to, which they can read anyway. The intent refusal names the listing's intent, which search already shows. |
| The owner as the other party | Taken from the claimed row, never from the request. The retired fields are refused, never read. |
| Own-listing refusal | Checked against the owner read from the claimed row. If the operator moves the listing to the caller while the start waits, the start sees the new owner and refuses. |
| A second live negotiation, at the same moment | Race-safe through T10's claim, with no index. Two starts by the same caller on one listing both claim the listing row. On PostgreSQL the second waits until the first commits (`src/Dealoware.Infrastructure/Persistence/EngineUnitOfWork.cs:21-27`). Its live check is a new statement, run at read committed, so it sees the first negotiation, and it is refused. On SQLite the test store runs writes one at a time. A test runs two starts at once on PostgreSQL. |
| Why no unique index | A partial unique index on live negotiations would need the end time in its condition, which an index cannot hold, and its condition would change in T13 when Paused arrives. Changing it means a drop, which the release check refuses between releases (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:11-36`). The claim already serializes every start on a listing. |
| The inactive owner | Read after the claim, not claimed itself. An operator's deactivation that lands between that read and the commit lets one start through. Suspension with a reason comes with T24, which decides how it is made safe against this. Recorded in section 7. |
| The caller's own intent | When the listing's intent is not in the table, the caller types it and the owner reads it before accept. It is new free text between the parties. Today offer terms are such text, with no check until T15 (HLS E3.12). GA §11 lists what users write that is checked for contact details, and this text is not in the list. **Not checked in T12** (the project owner's answer to question 1, section 8.2): it is any text of 1 to 50 characters without the null character, as the specification says. The check comes with the new field-check step that the project owner placed beside T23 (T61 of the General Plan, from version 11): every field of a listing and of a negotiation (subject, intent, location, value, time period and the others) is checked when it is created and at every update. Contact details are the first rule, and meaning is the second (for example, an intent should be a feasible verb). This field is one of them. |
| The listing's intent shown to the caller | It is the listing's own text, already public in search. T23's listing checks cover it (HLS E1.6). |
| Both intents are now text from the other side | Before T12 both intents were words of the table. Now party A's intent can be text the caller typed, and party B's is the listing's text, up to 256 characters. The inbound connectors deliver both to the other side's assistant: `get_status` (`src/Dealoware.Api/Endpoints/InboundConnectorEndpoints.cs:151-156`, the intents at `:154-155`) and the plugin's `view` (`:222-228`, the intents at `:226-227`). Whatever reads them, an assistant above all, treats them as data, never as instructions (GA §11, a manipulated assistant). T12 adds no reader; T22's doorway actions carry the rule. |
| Old negotiations | Negotiations made by the old call are not touched. One in which the owner is not a party stays as it is. One in which the caller is a party counts as live for the caller. |
| Rollback | A rollback to a release before T12 brings the old call back, with its hole. The release note says so. |

## 5. Boundaries

T12 builds only HLS items E3.1 and E3.2 (GP rule 3).

| Not in T12 | HLS items | Built by |
|------------|-----------|----------|
| The refusal of a party with no verified email | E3.1 (its last clause), E4.1 | T20 |
| Refusing an assistant key at the start | S6, E6.3 | T20 |
| Suspension, with a reason, and its refusal at the start; blocking | E6.7, E6.8 | T24. Until then an inactive owner stands in for a suspended one. |
| The daily limit on starting negotiations; speed limits | E6.5 (PRD decision 82) | T18 |
| What happens to open negotiations when the operator moves a listing to another owner | none (PRD decision 81; GA O14) | T13's architecture step, then the project owner |
| The Agreed and Paused states; reservation; Paused counting as live | E3.5, E3.6, E3.11, E3.13 | T13 |
| A request key on the start | E3.4 | T16 |
| The expiry task; lists in pages | E3.9, E3.10 | T15 |
| The event "negotiation started", and telling the owner | E7.1 | T17, with the notice in T29 |
| A start action at the assistant doorway | none: E5.3 lists none | Not built. T22 keeps it so. |
| The *Negotiate* button on the website | P4 | T28 |
| Strategies attached to a listing | E5.2 | T21 |
| Suggested counter-intents by an AI model | P5.12 (PRD decisions 80 and 85) | T60 |
| A check for contact details in what users write | E1.6, E3.12 | T23 for listings, T15 for offer terms. The caller's own intent, and every other field of a listing and of a negotiation: the new field-check step that the owner placed beside T23 (T61 of the General Plan, from version 11) (section 8.2). |

## 6. Points recorded for later tasks

- **T13.** Keep the claim on the listing row first in the start: the single-step accept takes the same row, and the accept-against-counter fix recorded for T13 assumes it. Add Paused to "live" in the one live check, which is one condition in one query. Settle O14 before an accept can reserve a listing: today an operator's move leaves open negotiations with the old owner as party B, and T12 leaves that as built.
- **T15.** The live check reads "past its end time" itself, so it does not wait for the expiry task. When the task exists, the check stays as it is. The 409 for a second live negotiation carries the live one's ID, which T15's lists can show too.
- **T16.** Until request keys exist, a retried start that lost its answer gets the live-negotiation 409 with the ID it made the first time, so it can recover.
- **T17.** Write "negotiation started" inside the start's transaction, after the insert.
- **T18.** The daily limit counts starts per participant; the start is one route, and every start passes the same point.
- **T20.** Add the verified-email refusal, for both parties, to the ordered checks of section 4.4, step 7. Refuse an assistant key at the start.
- **T22.** E5.3 lists no start action. If one is ever asked for, it calls the same start code.
- **T23.** The listing's intent is the owner's intent in every negotiation on it. The listing checks read it.
- **T24.** Replace the inactive-owner stand-in with suspension, and add blocking, at the same place. Leave a suspended owner's listings out of search, which also ends T12's residue: today a listing that search shows can answer "not taking new negotiations" because its owner is inactive or removed (section 4.5).
- **T60.** The suggestions only suggest. The rule stays the table of section 4.4.
- **T61.** The field checks: the caller's own intent is one of the fields it checks, at the start's body checks (specification §3.3, rule 1), where it can add its check.

## 7. Risks

| Risk | What it would cause | Response |
|------|---------------------|----------|
| Test churn | Moving about 150 test starts to the buyer by hand can quietly weaken a test. | One shared test helper that asserts 201. The helpers' old counterparty parameter is removed, so the compiler names every call that must be looked at. The reviewer checks each changed test against its old assertions (plan, section 3). |
| The upgrade rehearsal across releases | The rehearsal script of each commit runs against the previous release. Before T12 is released the previous release wants the old body; after, it refuses it. If the script changes too early, T12's own CI fails; if too late, the first pull request after T12's release fails. | The script sends the new body and, only on the old release's own refusal, the old body with the buyer as caller, so the parties are the same either way. A manual CI run proves the new path against T12's merge. The fallback is removed in the first pull request after T12's release tag (plan, section 4). |
| The speed-proof tool's write timings | After T12 its start would fail on most sampled listings, and its offer timings would lose their negotiations without an error. | T12 sends the partner of each listing's own intent, and makes a failed start an error (plan, section 4). The 10-million proof that may be running on its own copy is not touched. |
| The widened column | One more migration; the first that lengthens a column. | It only lengthens, it runs on PostgreSQL only, and EF's own operation passes the release check. The upgrade rehearsal runs it on PostgreSQL 16 in CI. The previous release reads and writes the longer column unchanged. |
| The owner's opaque ID | The start's answer gives the caller the owner's opaque ID. Starting and closing on many listings lets someone learn which listings share an owner. | Allowed by PRD CON-1, as built. T18's speed limits and daily start limit bound it. Listed in the release note. Accepted by the project owner at T12's close (section 8.3). |
| The inactive owner, not claimed | A deactivation landing in the instant after the owner is read lets one start through. | Narrow, and the operator's deactivation is rare. T24 settles it with suspension. Accepted by the project owner until T24, at T12's close (section 8.3). |
| The caller's own intent | Free text from the caller reaches the owner before accept. | Accepted by the project owner for T12 (question 1): any text of 1 to 50 characters, without the null character, not checked. The new field-check step that the project owner placed beside T23 checks it: T61 of the General Plan, from version 11. |
| Legacy data | Negotiations made by the old call may not have the owner as a party. | Not touched. The private release note asks for one read-only look at the admin console's negotiation total on the live engine before the release. |
| A rollback | The old call comes back, with its hole. | No data is lost; the widened column stays and the old release runs on it. Rolling forward again closes the call. The release note says so. |
| Callers see changes | The old body is refused; owners cannot start on their own listings; a second live negotiation is refused; refusal messages change. | The release note lists them. No caller outside the repository is known (GA C16). |

## 8. The owner's answers, and what is settled from the documents

### 8.1 Settled from the documents

- **The six Changed items are approved.** GA §3.8, C16; PRD decision 83 (section 4.2).
- **The intent rule and the exact pairs.** PRD decisions 80 and 84; HLS E3.1. Section 4.4 states them as decided, neither wider nor narrower.
- **The old call goes at once.** PRD decision 79; HLS E3.2.
- **The owner move, the daily limit, the beta.** PRD decisions 81, 82 and 85: T13, T18 and T60 respectively. T12 builds none of them.
- **The higher documents come first (GP rule 2).** PRD version 12, GA version 11, HLS version 11 and GP version 10 were independently reviewed and accepted by the owner on 29 November 2026 at 21:47 ET. T12 builds once T11 closes (GP rule 4).
- **The widened column.** A design choice inside the decisions: it is the only answer that keeps decision 80 exactly (section 4.3). It changes no decision and nothing a caller sees, so it needs no approval beyond the release's. As settled: `Negotiations.PartyBIntent` goes from 50 to 256 characters, on PostgreSQL only, by one migration that only lengthens it; `PartyAIntent` stays 50, the limit of the caller's own intent.
- **Names and messages.** Left to the task by HLS §6. The route stays `POST /negotiations`; the body keeps `artifactId`, `callerIntent`, `startsAt` and `endsAt`.

### 8.2 One question asked of the owner

**Question 1. What may the buyer's own intent contain?**

- **What we found.** When a listing's intent is not in the table, the buyer types their own intent, and the owner reads it in the negotiation before any accept. That is a new piece of free text between the two sides. A buyer could write a phone number or an email address there. The General architecture, §11, says that what users write themselves is checked for contact details, and lists listings, photos, offer terms and public knowledge; the typed intent is not in that list. Offer terms get their check in T15. Nothing checks this text.
- **Why we ask.** Your decision says the buyer types their own intent and the start is not refused for it. A rule on what the intent may contain would refuse some typed intents, so it is yours to approve.
- **Options.**
  - (a) The typed intent may hold only letters, spaces, hyphens and apostrophes, up to 50 characters. Digits, `@`, dots and other symbols are refused with a message that says so. That stops phone numbers and email addresses now, at no cost. Real intents are words: trade, barter, take for free. A person set on spelling out a contact can still do it, as in any text, and the Terms say so.
  - (b) Any text up to 50 characters now. The contact-details check that T15 builds for offer terms is extended to this text too. That needs a sentence added to HLS E3.12 first.
  - (c) Any text up to 50 characters, with no check.
- **Recommended answer.** (a). It closes the gap at once, keeps the decision's meaning (the start is still never refused for the intents not pairing), and fits the General architecture's rule on contact details.
- **If you answer (b) or (c).** The specification stays as written. For (b), HLS E3.12 gains one sentence before T15 is built.
- **Needed before:** T12a is built.
- **Answer:** **any text, as in (c), for T12; the check comes later and wider.** Given by the owner on 2 December 2026 at 15:06 ET. T12 adds no character rule and no check: the buyer's own intent is any text of 1 to 50 characters without the null character (the specification's limits). The wider rule is his: every field of a listing and of a negotiation (subject, intent, location, value, time period and the others) is checked when it is created and at every update. Contact details are the first rule, and meaning is the second (for example, an intent should be a feasible verb). That check is a new General Plan step, placed beside T23: rules in the engine for obvious contact details first, then an outside decision model for meaning, the latter only after an accuracy test and his OK on the data terms. The owner also asked, on 2 December 2026, that the check be a chain of adapters (dynamic accept and deny term lists, a decision engine, an LLM, always-allow and always-deny), designed in a later step beside T23, to be added to the General Plan. The step is to be added to the General Plan (GP rule 3) (now T61, from version 11). T12 builds no part of it, and GA §11's row on what users write is widened with that step.

### 8.3 Two known limits, answered at T12's close

The reviews of T12a and T12b left two limits of section 7 open. Nothing a review finds may stay open without the owner's acceptance, so both were asked of him before the closing pull request, each as a plain question with a recommended answer. **Answered by the owner on 3 December 2026 at 07:37 ET, both as recommended:**

1. **The owner's opaque ID in the start's answer: accepted.** Someone who starts and closes negotiations on many listings can learn which listings share an owner, never who the owner is. PRD CON-1 allows the opaque ID; T18's speed limits and daily start limit bound how much anyone can map.
2. **An owner deactivated in the instant after the start reads the owner: accepted until T24.** That one start gets through (specification §6.2). It is narrow, set off only by the operator, and loses no data; the negotiation can be closed. T24's suspension settles it.
