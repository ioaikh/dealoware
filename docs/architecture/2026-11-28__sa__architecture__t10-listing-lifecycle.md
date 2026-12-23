# T10 — Architecture step: listing lifecycle

| Field | Value |
|-------|-------|
| Task | T10 of the General Plan, version 8 (Stage 1): the listing lifecycle (section 1) |
| Date | 2026-11-28 |
| Checked against | General architecture, version 9: the labelling rule, §2, §3 (C3), §5 (who can act; Flows A, B and D), §6 (listings and search, negotiation, keys, events, knowledge, ratings), §9, §11, §12 and §13. High Level Specification, version 9: items E1.1 to E1.4, E1.7, A1, A6 (the listing-limit setting only) and E7.1, "How to read the items", rule 2, and §6. |
| Result | **Fits the General architecture, version 9, with no change.** Everything T10 adds is labelled Added and reuses a pattern already in the engine. Nothing that is built changes its behaviour, apart from the new refusals listed in section 7. |
| Followed by | The [T10 specification](../specs/2026-11-28__spec__spec__t10-listing-lifecycle.md), then the [T10 implementation plan](../plans/2026-11-28__devplan__plan__t10-listing-lifecycle.md) |
| Where it is kept | In the public engine repository. General Plan rule 6 makes engine task documents public. These are the first public task documents since 5 October 2026. The plan documents above them are private, so they are cited here by name, version and item or section number only. |

Short names used below: **GA** is the General architecture, version 9. **HLS** is the High Level Specification, version 9. **GP** is the General Plan, version 8. A **listing** is what the code calls an *artifact* (`src/Dealoware.Domain/Artifacts/Artifact.cs:3-7`). The routes keep the name `/artifacts`.

## 1. What T10 delivers

- **Status, kind, category and location (HLS E1.1).** A listing gets four new properties: its status; its kind, which is single item (the default) or repeatable; its category, chosen from a fixed list; and an optional United States location in three parts: state, city and ZIP. The free-text locations the listing already has stay as they are.
- **Statuses and moves (E1.4).** Six statuses: Active, Paused, Held, Reserved, Completed and Removed. The allowed moves between them are one table in the domain. In T10 only the owner's moves can happen: pause, resume and remove. Search returns only Active listings.
- **The owner's edit (E1.2).** The owner can rewrite a listing. If the listing has changed since the owner read it, the edit is refused. Changing what the listing offers ends the offers still open on it. Each new offer notes the content version it answered: a counter of the owner's changes to what the listing offers.
- **Pause, resume and remove (E1.3).** While paused, a listing is out of search and nobody can start a negotiation on it, but negotiations that were already open carry on. Removal ends the open negotiations and cancels the offers still open in them.
- **The listing limit (E1.7, a *Should* item).** A cap on how many listings one participant may hold. It is an engine setting, 100 by default, that the operator edits in the admin console. The operator can also set a different cap for one participant. Every change is recorded in the audit log (A6, for this one setting).

HLS version 9 splits E1's finish line in two (E1, "Done when"). T10's half is met when the owner's five calls work: create, edit, pause, resume and remove.

## 2. The GA sections T10 relies on

| GA section | What it says, in short | What it means for T10 |
|------------|------------------------|-----------------------|
| The labelling rule | Each item is Kept, Added or Changed. A Changed item needs the owner's approval. | Everything in T10 is Added. There is no Changed item, so no approval round is needed. |
| §2, the listing model | The listing's subject, intent, value, location and time stay as built. | The new fields sit beside these. The free-text locations stay. The value's unit is its currency field in the code. |
| §2, PostgreSQL and schema changes | Production runs on PostgreSQL alone; migrations are a separate step with a login of their own. | T10's migrations run in that step. The one new table is added to the table grants list, as the migrate step requires. |
| §2, one privacy rulebook | One field policy rules on every read and write of a field. | The two new operator fields are two new field classes in the same policy. |
| §2, the admin console | The console is served by the engine service itself, at its own address. | The listing-limit screen lives there and follows the console's edit pattern. |
| §5, who can act, and as whom | Owners act on their own data; assistant keys are limited to the assistant doorway; what the operator does is recorded. | The new actions are the owner's. Denying them to an assistant key waits for key scopes in T20. The operator's setting changes are recorded. |
| §5, Flow A, step 4 | A listing that passes the checks is Active; one in doubt is Held for the operator. | T10 creates every listing Active. Held comes with the listing checks in T23. |
| §5, Flow B, step 2 | A negotiation starts from a listing. | T10 adds only one rule to today's start call: the listing must be Active. T12 builds the start from a listing. |
| §5, Flow D, step 3 | A single-item deal reserves the listing. | T13 builds it, on T10's move table and T10's lock on the listing row. |
| §6, Listings and search, first two points | Owner edit, pause and removal; a status, the single-or-repeatable choice, a category and a US location in parts. The soft-delete marker and the version checks from the admin console work are there to reuse. | This is T10's core. T10 reuses the soft-delete marker and the version number. |
| §6, Negotiation, last point | Changing what a listing offers ends its open offers; offers keep a record of the listing version behind them. | T10 builds it, with a separate counter for content changes (section 4). |
| §6, Negotiation, the single-item point | For a single item, accepting, reaching Agreed and reserving happen in one database step. | Built in T13. T10's lock point, the listing row, is the one T13 will use. |
| §6, Keys, callers and limits | Keys get a scope; the safety limit on bot actions is kept. | T10 adds no scope check. The listing limit is not the safety limit (GA §3, C3). |
| §6, the settings named under Keys, Knowledge and Ratings | Open sign-up, private suggestions and rating consequences are each behind a setting. | The listing limit is one more engine setting, kept in one small settings table. It is separate from the limits by rating level (GA §6, Ratings). |
| §6, Events | Changes that people need to learn of become events, written together with the change. | T10 writes no events. T17 adds them inside T10's transactions. |
| §9, Data | Listings live in the engine database. | The new columns are part of the listing. They go wherever the listing goes in a data request or a deletion. |
| §11, Security | Open offers do not outlive an edit of the listing they answer, and the deal keeps its own copy of the listing. A cached public page goes when its listing is no longer Active. | T10 cancels the offers. The row is read as the owner's change, as the Product requirements, version 10, LST-10, put it. The operator's correction in the admin console is Kept as T05 built it, because HLS A1 keeps the console's pieces as their own specification set them. The project owner is asked to confirm this reading (section 8.2). The copy is T17's. Removing cached pages is T39's; T10's pause and removal are two of the moves that trigger it. |
| §12, Running it | Schema changes must leave the previous release able to run. Production releases wait for the owner's OK. Each change has a builder and a different reviewer. | T10's migrations only add. T10 is released in one step after its pieces merge, with the owner's OK. Each piece has its own reviewer. |
| §13, who handles what | The engine handles all of Listings. | Nothing in T10 is built outside the engine. |

## 3. Existing engine parts T10 reuses

| Part | Where | How T10 uses it |
|------|-------|-----------------|
| The soft-delete marker on a listing | `src/Dealoware.Domain/Artifacts/Artifact.cs:56-59`, `:117-133` | Removed is this marker. It is shown as the status Removed. |
| The filters that hide removed listings | `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:27`, `:38`, `:49`, `:79` | A removed listing stays unreadable and out of search, as today. |
| The listing's version number, a concurrency token | `src/Dealoware.Domain/Artifacts/Artifact.cs:61-64`, `:108-115`; `src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:63-65` | The owner's edit sends it back in `If-Match`. Every owner write moves it. |
| The admin edit's replies to `If-Match` | `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:33-40` | The owner's edit uses the same rule: 428 without `If-Match`, 409 when stale. |
| The "claim" pattern | `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:47-56`, `:974-978` | An update that changes nothing, matches only while a row is as expected, and holds the row until the transaction ends. T10 uses it on the listing row. |
| The admin edit token | `src/Dealoware.Api/Admin/AdminEditToken.cs:14-21`, `:47-59` | It covers the listing's version and time of last change. Because owner writes move both, an admin edit page left open goes stale, as it should. |
| The engine's 409 for a lost race | `src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:7-31`, `:51-61` | A party action that loses to a T10 write is answered 409, with nothing of it stored. |
| PostgreSQL deadlock and serialization failures | `src/Dealoware.Infrastructure/Persistence/DatabaseErrors.cs:43-64` | They are answered 409, like any other lost race. |
| One transaction for a write and its audit rows | `src/Dealoware.Infrastructure/Admin/AdminAuditUnitOfWork.cs:28-55` | The setting edit and its audit row. It is also the model for the engine's own transaction. |
| Closing a negotiation cancels its open offers | `src/Dealoware.Domain/Negotiations/Negotiation.cs:200-214`, `:300-310` | The rule a removal applies to each open negotiation. |
| An offer is cancelled only from Open | `src/Dealoware.Domain/Negotiations/Offer.cs:176-187` | The rule every T10 cancellation applies. |
| The create validator | `src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:16-92` | The edit reuses it whole. |
| The free-text locations | `src/Dealoware.Domain/Artifacts/Artifact.cs:36-40`; `src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:49-57` | Kept as they are, beside the new structured location. |
| The index on a negotiation's listing | `src/Dealoware.Infrastructure/Persistence/NegotiationEntityConfiguration.cs:50` | Finds a listing's negotiations for the cancel and close steps. |
| The field policy | `src/Dealoware.Domain/FieldAcl/FieldPolicy.cs:23-46`, `:80-127` | Two new field classes, readable and writable by the Core owner only. |
| The admin participant edit | `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:108-112`, `:147-245` | The per-participant override is one more field of this edit. |
| The audit recorder | `src/Dealoware.Infrastructure/Admin/AdminAuditRecorder.cs:18-27` | An `entity_edit` row for each setting change. |
| The table grants list | `src/Dealoware.Infrastructure/Persistence/DatabaseTableGrants.cs:3-17`, `:27-59` | The new settings table is added to it. |
| The database check behind the restore test (`dbcheck`) | `src/Dealoware.Infrastructure/Persistence/DatabaseCheck.cs:39-147` | Its lists name every table, its change-time columns and the tables that lose rows. It assumes a listing's content rows are written only at create (`:129-135`). The owner's edit breaks that assumption, so T10b changes the check (spec §10.1). The new settings table joins its lists. |
| The SQLite time-column list | `src/Dealoware.Infrastructure/Persistence/SqliteDateTimeOffsetRewrite.cs:23-89` | The new table's time column is added to it. |
| The frozen baseline | `src/Dealoware.Infrastructure/Persistence/BaselineSchema.cs:43-47`; `src/Dealoware.Infrastructure/Persistence/Migrations/20261126000600_AdminDeleteConfirmTokens.cs:8-17` | Not edited. New columns and the new table come in new migrations. |
| Adding a column with a default | `src/Dealoware.Infrastructure/Persistence/Migrations/20261006000100_AddAdminTablesAndSoftDelete.cs:34-38` | The pattern for every new required column. |
| Owner-only listing reads | `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:104-109` | What a visitor sees does not change in T10. |
| Search needs a signed-in caller | `src/Dealoware.Api/Endpoints/SearchEndpoints.cs:60-66`, `:75-76` | T10 adds only the Active filter. |

Two checks outside `src/` guard the migrations: the release migration check (its rules are listed at `tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:11-36`) and the upgrade rehearsal from the last release (`scripts/upgrade-rehearsal/run.sh`).

## 4. What T10 adds

All of it is **Added**.

| Added | Follows the pattern of |
|-------|------------------------|
| A Status column (Active, Paused, Held, Reserved, Completed), default Active. Removed stays the soft-delete marker. | The Version and soft-delete columns added for the admin console |
| A Kind column (single, repeatable), default single; a Category column with a fixed list in code, default `other`; three plain location columns (state, city, ZIP) | The same |
| The move table in the domain, and owner calls to pause, resume and remove | The domain methods that return false when a move is not allowed (`src/Dealoware.Domain/Negotiations/Negotiation.cs:204-214`) |
| The owner's edit, `PUT /artifacts/{id}`, with `If-Match` | The admin edit (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:33-40`) |
| A content counter on the listing, and the content counter recorded on each new offer | The version counters on the four main records |
| Writes that take the listing row first, with a claim, inside one transaction | The admin edit and delete (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:47-56`; `src/Dealoware.Api/Admin/AdminDeleteEndpoints.cs:51-60`) |
| An engine settings table (key, value, version), its first row the listing limit, edited in the admin console | The admin edit pattern, with its audit row |
| A nullable listing-limit override on a participant | One more field of the admin participant edit |

**The key design point is race safety.** The negotiation and offer version numbers do not move when a party accepts, declines, counters or closes (`src/Dealoware.Domain/Negotiations/Offer.cs:135-187`; `src/Dealoware.Domain/Negotiations/Negotiation.cs:204-214`). The admin code says so and uses claims instead (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:47-56`). So T10 cannot rely on those numbers. The specification, section 11, sets the rule: every write that depends on a listing's state takes the listing row first, with a claim. Cancellations and closes are conditional updates that touch only rows still Open, and they move each changed row's version. This keeps an accepted offer from being overwritten, keeps an offer made against old content from surviving an edit, and keeps a negotiation from starting on a listing that has just been paused or removed.

## 5. Boundaries

T10 builds only HLS items E1.1 to E1.4, E1.7 and the listing-limit part of A6 (GP rule 3).

| Not in T10 | HLS items | Built by |
|------------|-----------|----------|
| Photos, up to 10 per listing | E1.5 | T23 |
| The listing checks (prohibited list, image check), on create and on edit; the held queue; the prohibited-list editor | E1.6, A2, A5 | T23 |
| Search filters, the text index, paging, leaving out the caller's own listings | E2.1, E2.3 | T11 |
| Public search and listing reads; removing cached pages | E2.2, S5 | T39 |
| Starting a negotiation from a listing; removing the start call that takes the other party's ID | E3.1, E3.2 | T12 |
| Reserved, Completed and reopen; the Agreed and Paused negotiation states; one agreed deal per single item | E3.5, E3.6, E3.11, E3.13 | T13 |
| Events, including the one for open offers that a listing change cancels; the signed deal's copy of the listing | E7.1, E4.4 | T17 |
| Key scopes | S6 | T20 |
| The other three A6 settings | A6 | T22 |
| Suspension | E6.7 | T24 |
| Limits by rating level | E10.6 | T51 |
| Showing status, kind, category or location in the admin console's lists and details | none | Not asked for by any T10 item, so not built |

## 6. Points recorded for later tasks

- **T11.** The new category and location columns are plain columns, so they can be indexed and filtered. The Active filter is already in search.
- **T12.** Keep the Active check in the start call, and its claim on the listing row.
- **T13.**
  1. E1.4 has no move from Paused to Reserved. E1.3 lets negotiations on a paused listing go on, so an accept on a paused single item could not reserve it. T13's architecture step settles this, with an HLS change under the HLS's rule 2. The owner is asked to accept this deferral (section 8.2, question 1).
  2. The reservation must take the listing row first, as T10's writes do, and move the listing's version.
  3. In T10 an accept does not take the listing row. T13's single-step accept will.
  4. A removal closes only Open negotiations. T13 decides what removing a Reserved listing does to its Agreed negotiation.
- **T17.** E7.1 already has an event for a removed listing, and HLS version 9 adds one for open offers that a change to their listing cancels. E7.1 lists no event for pause, resume or an edit that changes nothing material. T17 writes the events inside T10's transactions. The content counter on each offer counts the owner's changes only: an operator's correction does not move it (spec §5.10). So the deal's copy of the listing (E4.4) is taken from the listing itself at the accept, not rebuilt from the counter.
- **T20.** Edit, pause, resume and remove must be denied to an assistant key (GA §5; HLS S6). Today any key of the owner can call them, because a key carries only its owner and no scope (`src/Dealoware.Api/Auth/AuthHelper.cs:98-114`).
- **T22.** Its three settings become rows of T10's settings table, on the same admin screen.
- **T23.**
  1. A new listing may need to start Held (GA §5, Flow A; E1.6). E1.4's table names no starting status.
  2. Editing a Paused listing may need a move from Paused to Held, which E1.4 does not have, because E1.6 checks again on edit.
  3. The checks go into the one path that create and edit share. The new city field is listing text, so the checks should read it.
  4. The operator's removal (A2) should reuse the owner's removal, which closes negotiations. The admin delete refuses a listing that any negotiation still refers to (`src/Dealoware.Api/Admin/AdminDeleteEndpoints.cs:44-45`).
  5. A2's reason that the owner sees needs the owner to be able to read a removed listing. Today that read is 404.
  6. T23 decides whether offers go on while a listing is Held.
  None of these changes the HLS now. Items 1 and 2 are part of the deferral the owner is asked to accept (section 8.2, question 1).
- **T39.** Public reads show only Active listings. Pausing and removing are moves away from Active, so each must remove the cached page (S5; GA §11).

## 7. Risks

| Risk | What it would cause | Response |
|------|---------------------|----------|
| Callers see new refusals | Starting a negotiation on a non-Active listing is now 409. An intent over 256 characters, a currency over 16 or an amount too large for its column is now 400. | Every new request field is optional and every new response field is added, never renamed. The length refusals replace a server error on PostgreSQL. Tests prove an old-style request still works. |
| Waiting on a busy listing | Every offer write on one listing takes its row for a short moment, so many offers at once on one listing queue up. | Acceptable at launch volumes. The load tests before the first growth step (T43) measure it. |
| A deadlock between two writes | One of them fails. | PostgreSQL ends one transaction; the engine answers 409 and the caller retries (`src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:21-27`). |
| A rollback to the previous release | The previous release ignores status: paused listings show in search and take new negotiations, and the limit is not enforced. | No data is lost. Rolling forward again restores the rules. The release note says so. |
| The few seconds while both releases run | An offer placed by the old release does not take the listing row. | Short, and only during the switch. Accepted. |
| The restore test counts a listing's content rows | An owner's edit after a backup deletes and rewrites those rows, so the live count no longer matches the restored copy. The restore test would report a mismatch that is not real. | T10b changes the database check so that such an edit can only lower the live count, which the restore test already allows for tables that lose rows (spec §10.1). |
| Race tests are skipped on SQLite | The SQLite test store runs write transactions one at a time, so an overlap test proves nothing there and is skipped. | The PostgreSQL CI job must name the new test classes. Each piece's verification record lists them as run there. |
| Two ways to remove a listing | The owner's removal closes negotiations; the admin delete refuses while any exist. | Kept as built. Recorded for T23 and T24. |
| E1.7 is a *Should* | It could slip. | T10d is the last piece. T10a to T10c do not depend on it. Holding T10d back needs the owner's recorded agreement (HLS, "How to read the items"). A6 is not a *Should* item, so its listing-limit part goes with E1.7 only inside that agreement. While T10d is held back, T10 is not closed: either T10d merges later, or E1.7 and the A6 listing-limit part move to a new General Plan task (GP rule 3) before T10 closes. |

## 8. The owner's answer on scope, HLS version 9, and two confirmations

This step found that, as the HLS stood, T10 could not reach E1's finish line. Photos depend on the file store, which comes with T25, and the listing checks come with T23. On 28 November 2026 the owner agreed that the 10-photo cap, and the photo and prohibited-term part of E1's finish line, move from T10 to T23. HLS version 9, which the owner accepted the same day, records this:

- E1.1 no longer includes photos; the cap of 10 photos is in E1.5.
- E1's finish line has two parts. T10's part is the owner's lifecycle calls: create, edit, pause, resume and remove. T23's part is photos, and the blocking or holding of a listing with a prohibited term.
- E7.1 gains an event for open offers that a change to their listing cancels, which E1.2 needs so that the parties hear of it. T17 builds it.

The General Plan's rows did not change: T23 already had E1.5, and T17 already had E7.1.

### 8.1 Settled from the documents

The check again on edit (E1.2) is T23's, because E1.6 already says the text is checked on create and on edit. T10 leaves one shared create and edit path for it. No question is needed: the HLS already places it.

### 8.2 Two confirmations asked of the owner

Both answers were given on 29 November 2026: yes to each recommended answer, so nothing that is built changes. Each answer was needed at the point named below, and until it came the documents, and the pieces built, followed the recommended answer. Each answer is recorded here, with its date, and in the T10 row of the General Plan's private tracker.

**Question 1. The listing moves that E1.4 leaves out.**

- **What we found.** E1.4 has no move from Paused to Reserved and none from Paused to Held. It does not say whether a new listing can start Held. T10 does not use these moves: it only pauses, resumes and removes. T13 (reserving a single item) and T23 (the listing checks) will need them (section 6).
- **Why we ask.** GP rule 2 says that a gap found in the HLS is fixed before the task goes on.
- **Recommended answer.** Leave E1.4 as it is. T13 and T23 each change it under the HLS's rule 2 when they reach it, with your approval then. T10 builds the moves exactly as E1.4 lists them.
- **If you answer no.** E1.4 is changed now, and T10's move table gets the extra moves, not yet reachable.
- **Needed before:** T10 closes. T10a builds the move table on the recommended answer, because it changes nothing built and nothing in the HLS. If the answer is no, a small change adds the extra moves to the table before T10 closes.
- **Answer:** **yes, as recommended.** Given by the owner on 29 November 2026 at 05:44 ET. E1.4 stays as it is, and T10's move table stays as built. T13 and T23 each bring their moves to him when they reach them.

**Question 2. The operator's corrections in the admin console.**

- **What we found.** The operator can correct a listing's name or description in the admin console (built in T05). When the owner changes those fields, the open offers are cancelled (E1.2). The GA's security row on a changed listing (§11) does not say whose change it means. The Product requirements, version 10, LST-10, speak of the owner's change.
- **Recommended answer.** Keep the console as built. The operator's correction does not cancel offers and does not move the content counter. It stays in the audit log, with the value before and after.
- **If you answer no.** The operator's correction also cancels the open offers and moves the counter. That changes what T05 built, so it is a Changed item that needs your approval. A small change after T10b builds it, before the T10 release.
- **Needed before:** the T10 release. T10b is built and merged on the recommended answer, which keeps what T05 built. If the answer is no, a small change to the console edit goes in before the release.
- **Answer:** **yes, as recommended.** Given by the owner on 29 November 2026 at 05:44 ET. The console's correction stays as T05 built it: it does not cancel offers and does not move the content counter.

### 8.3 The new console wording

T10d adds wording to the admin console that the specification does not fix: the menu entry "Engine settings", that page's opening line, the "Listing limit" label and its hint, the line and the edit hint on a participant's page, and the line shown when no setting is stored (`src/Dealoware.Api/Admin/AdminConsoleCopy.cs`). The review of T10d asked for the owner's approval of it before the T10 release (its verification record, finding 9). **Approved by the owner on 29 November 2026 at 05:44 ET, as built.**
