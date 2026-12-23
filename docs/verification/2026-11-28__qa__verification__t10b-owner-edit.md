# T10b: the owner's edit, the content counter, offer versions and race-safe cancellation

| Field | Value |
|-------|-------|
| Scope | T10b of the T10 implementation plan, section 3: spec §5 (5.1 to 5.10), §9 (the edit, place and counter rows, and `contentVersion`), §10 and §10.1 (the T10b rows), and §11 (rules R1 to R6, table 11.5) |
| Branch | `claude/t10b-owner-edit` at `180f74a`, with `main` at `fc5718c` (T10a, #92) merged in (pull request #93); review fixes in `2d90389` and `7b8080c` |
| Date | 2026-11-29 |
| Review | Three independent, adversarial lenses: race safety and transactions; data integrity and the database; spec conformance, the API and the tests. A verifier then checked each finding again against the code. None of them wrote the change. |
| Result | **Merge.** No blocker. The should-fix (finding 1) and nits 2, 3, 5, 6 and 7 are fixed in this pull request, each with a test where one applies; nits 4, 8 and 9 are recorded. The owner's answer to architecture §8.2, question 2 is now needed before the T10 release, not before this merge (the architecture step, spec §5.10 and plan §1 item 0 say so); the code follows the recommended answer. |

## What was built

| Plan item | Where |
|-----------|-------|
| `ContentVersion` on the listing. The replace compares old and new content, moves `Version` and `UpdatedAt`, and moves `ContentVersion` only on a material change. The owner and the status are never written. Active, Paused and Held can be edited. | `src/Dealoware.Domain/Artifacts/Artifact.cs` |
| The comparison of spec §5.4 and §5.5 in one place: entities, properties and values as multisets in a fixed order, facts and free-text locations in order, currencies upper-cased, amounts rounded half away from zero to 4 places | `ListingContent.cs` (new) |
| `ArtifactVersion` on the offer, set when the offer is made | `Offer.cs` |
| Migration `20261128000200_ListingContentVersion`: `Artifacts.ContentVersion` (`bigint NOT NULL DEFAULT 0`) and `Offers.ArtifactVersion` (`bigint`, nullable). It only adds. | migration, model snapshot, both entity configurations |
| The claims for the edit and for placing or countering; the content replace by explicit deletes on `SubjectEntities`, `ArtifactValues` and `TimePeriods`, with `EntityProperties` by cascade | `ArtifactRepository.cs`, `IArtifactRepository.cs` |
| The cancel of a listing's open offers: one conditional update on offers still Open and not deleted, which moves each one's `Version` and `UpdatedAt` | `OfferRepository.CancelOpenOffersOfListingAsync` |
| `PUT /artifacts/{id}` with its own `If-Match` reader, the checks in the plan's order, then one transaction: claim, cancel if material, replace, save. After a failed claim it reads the listing again. | `ArtifactEndpoints.cs`, `ListingIfMatch.cs` |
| Placing and countering read the content version, then claim the listing at it as the first statement of their transaction; a claim that matches nothing is a 409 | `NegotiationEndpoints.cs`, `OfferEndpoints.cs`, `ListingClaims.cs` |
| The three validator rules of §5.9, with the spec's messages | `ArtifactValidator.cs` |
| `contentVersion` in the answer | `ArtifactResponse.cs`, `ArtifactMapper.cs` |
| The four content tables in `HardDeleteTables`; the parent cut counts a content row only while its listing is unchanged since the cutoff | `DatabaseCheck.cs` |
| The middleware's comment corrected; the code unchanged | `EngineWriteConflictMiddleware.cs` |
| The PostgreSQL job also runs `ListingEditTests` | `.github/workflows/ci.yml` |

The operator's admin edit is unchanged, as T05 built it (the recommended answer to architecture §8.2, question 2). No file under `src/Dealoware.Api/Admin/` is in the diff.

## What was checked

**Race safety and transactions.**
- Statement logging on PostgreSQL: every edit, place and counter transaction begins `READ COMMITTED` and its first statement is the claim on the listing row. A committed edit then runs the cancel, the three deletes and the listing update. A failed claim runs nothing else.
- The listing save writes only `ContentVersion`, `UpdatedAt` and `Version`, under a check that the version is unchanged. Status and owner are never written, so a Held listing stays Held.
- An Accepted offer is never cancelled. The cancel matches only offers still Open. On PostgreSQL a cancel that waited on a locked offer checks again against the committed row. Over 40 parallel rounds of an accept against a material edit, every outcome was one of the two the spec allows, and an Accepted offer was never Cancelled.
- No Open offer on old content survives, in either order. Over 25 parallel rounds of a counter against a material edit, no Open offer was left on old content. The R4 path was forced on both databases: the edit lands after the counter read the offer but before it read the content version. The counter's claim then matches, but the save of the original fails its version check: 409, original Cancelled, no counter row.
- Two edits with the same `If-Match` (20 parallel rounds): exactly one 200 each time. Owner edit against admin edit: both claim the listing first, and T10-35 passes. A status change or a removal made after the edit's read is caught by the claim.
- A deadlock raised by the cancel arrives as a `PostgresException` and is answered 409. The unit of work clears the tracker on false and on an exception, so the read after a failed claim is fresh.
- No path takes an offer or negotiation row before the listing row. The order inside the offers is the one gap (nit 4).

**Data integrity and the database.**
- The migration only adds two columns of the type of `Version`. Down drops only those two. `BaselineSchema` is unchanged. The release rules and the upgrade rehearsal from release-7 pass, and release-7's offers read back with a null `ArtifactVersion`.
- The content replace, probed on PostgreSQL across two listings: no dangling `EntityProperties` and no orphan `SubjectEntities`. The edited listing holds exactly the new rows, and the other listing's rows are byte-identical. A no-change edit writes nothing. A non-material edit keeps `ContentVersion` and cancels nothing.
- The cancel changes only status, version and time of last change on Open offers of the listing. A soft-deleted Open offer and an offer on another listing were untouched in a probe. Offers with a null `ArtifactVersion` are cancelled (T10-14).
- `dealoware_app` already has DELETE on the four content tables. No other table has a foreign key to them.
- The database check still finds a bad copy (T10-44). Its output keeps its shape. The test of content rows under a listing edited after the cutoff now expects 0 on the live side and 1 on the copy, as §10.1 says.
- The admin edit token stays sound: the owner's edit moves values the artifact and offer tokens cover.

**Spec conformance, the API and the tests.**
- §5.1 and §5.11: the edit takes the create's path from request to content. §5.2: missing or blank `If-Match` is 428; several values, `*`, no quotes, or anything but 1 to 10 ASCII digits is 400; `W/` is dropped; a number above the largest version is 400; a stale version is 409.
- The order of checks is sign-in, 428/400, body 400, owner 404, stale 409, status 409 (T10-09). A non-owner gets 404 before any 409.
- §5.3: the owner cannot be changed; Reserved and Completed get the §9.4 reason. §5.4 and §5.5: the comparison matches the spec field by field and does not depend on row order or the database. §5.9: the three rules with the exact messages. §5.10: the operator's rename cancels nothing and keeps the content version (T10-16).
- §9: every change is additive. Placing and countering may now answer 409, as §13.1 allows.
- Mutations, checked against the tests: banker's rounding, a claim without its status condition, an 11-digit `If-Match`, a place without its claim, and a cancel before the claim or saved through loaded copies each fail a named test (the last only on PostgreSQL). Two mutations were run: one survives every test and one fails a single test (findings 1 and 2).
- Public safety: no new test name contains `secr`, `secsc` or `secn8`. The diff and the pull request text hold no email address, local path or network address.

**The plan's review list.**
- An Accepted offer cannot end up Cancelled, in any order: yes.
- No Open offer with an old content version survives a material edit: yes.
- No write saves an offer or a negotiation through an earlier copy without a version check that the edit moves: yes. The counter's original offer and the accept's offers are saved through earlier copies, and each save fails its check after a cancel (R4; T10-30, T10-31). See the note on accept against counter below.
- Every cancel moves the offer's `Version`: yes.
- The comparison matches §5.4 and §5.5, and a field that is not material never cancels: yes.
- The owner cannot be changed, and Held stays Held: yes.
- 404 to anyone but the owner before any 409: yes.
- The database check finds a bad copy and keeps its shape: yes.
- The existing admin race tests pass unchanged: yes.

## Findings

| # | Severity | Where | Finding | Fix | Status |
|---|----------|-------|---------|-----|--------|
| 1 | Should-fix | `OfferRepository.cs:74`; `ListingEditTests.cs:486` | The cancel's "not deleted" condition, which plan §3 requires, is pinned by no test. No test that reaches the edit or the cancel has a soft-deleted offer. With the condition removed, the edit, race, migration, offer-history and admin delete classes all still pass: 200 of 200 in a reviewer's run, and 224 passed, 0 failed (15 PostgreSQL-only skipped) in the verifier's. A regression would set a soft-deleted Open offer to Cancelled and move its version. | In T10-12, add an Open offer on the listing, soft-delete it in the database, and add it to `untouched`, so its row must stay byte-identical. | Fixed. T10-12 has a third negotiation whose Open offer is soft-deleted in the database (`ExecuteUpdateAsync` on `DeletedAt`) and is in `untouched`. With the condition removed, T10-12 now fails: that offer comes back Cancelled, version 1. |
| 2 | Nit | `OfferRepository.cs:75` | The condition that limits the cancel to the edited listing is pinned only by the repository-level migration test, through its count. No API test has an Open offer on another listing. | In T10-12, give the owner a second listing with an Open offer, and check that its row is unchanged after the edit. | Fixed. T10-12 gives the owner a second listing with the buyer's Open offer, and checks the offer's row and the listing byte for byte after the edit. With the listing condition removed, T10-12 now fails: that offer comes back Cancelled. |
| 3 | Nit | `ListingRaceEditTests.cs:246`, `:344` | T10-37 asks for the content-version check after every race test of T10-29 to T10-32. `T10_30_ACounterOfAnOfferTheEditCancelled_Is409_NoCounterRow` and `T10_31_AnEditInsideTheAcceptBeforeItsSave...` leave it out. | Add `AssertEveryOpenOfferHasTheContentVersionAsync` at the end of each. | Fixed. Both tests end with it. |
| 4 | Nit | `OfferRepository.cs:69-83` | The cancel locks offer rows in the order of the query plan, not by id. The admin delete claims offers by id, and the accept writes in EF's order. With two or more open offers, the cancel can deadlock with an admin negotiation or participant delete, an admin edit that closes or expires a negotiation, or an accept. A psql run with the engine's own cancel statement showed it. The outcome is safe: PostgreSQL ends one side, which answers 409 with nothing stored, as R6 allows. | Record it (done here). Or, on PostgreSQL, lock the rows `ORDER BY "Id" FOR NO KEY UPDATE` just before the update. | Recorded. No code change: a deadlock ends one side as a 409 with nothing of it stored, as R6 allows. |
| 5 | Nit | `ArtifactEndpoints.cs:195`; `DatabaseCheck.cs:141` | The edit's `now` is taken before the claim, which can wait on a lock. An edit stamped just before a restore cutoff can commit just after it. The live check then counts the listing as unchanged, with its new rows, and the restore test can raise a false alarm. The comment at `:141` says an edit after the cutoff "can only lower the live count". Every stamped write has a narrow form of this window, and the admin edit takes its time the same way, so this is not a regression. | Take `now` inside the transaction, right after the claim returns 1. Soften the comment to "an edit committed after the cutoff...". | Fixed. The edit takes its time inside its transaction, right after the claim returns 1. The comment now says that an edit committed after the cutoff can only lower the live count, unless its time is just before the cutoff, a gap as narrow as for any other write that stamps a time. |
| 6 | Nit | `ArtifactRepository.cs:107` | `ReplaceContentAsync` deletes the old rows at once and relies on a transaction it does not check for. A later caller outside the unit of work would commit the deletes even if the save then failed. | Throw `InvalidOperationException` when `Database.CurrentTransaction` is null, before the first delete. | Fixed, with a test written first and seen to fail: `TheContentReplace_OutsideATransaction_IsRefused_AndDeletesNothing` (`ListingEditTests`, on SQLite and PostgreSQL). |
| 7 | Nit | `DatabaseCheck.cs:113`, `:369`; `DatabaseCheckPostgresTests.cs:231` | Three comments are out of date or garbled. The list of hard-delete reasons leaves out content rows. `DatabaseCheckTable.Rows` still says "the rows up to the cutoff". And the test comment says the rows are "counted on neither side of the live database". | Add the content rows; add "for a parent cut, only those whose artifact is unchanged since the cutoff"; reword to "the edited listing's rows are not counted on the live database". | Fixed, as suggested. |
| 8 | Nit | Spec T10-43 | T10-43 says only two existing tests change. T10b changes the one §10.1 names, and also five existing tests that any new migration or column forces. No assertion is weakened. The five: `DatabaseMigrationBaselineTests` (the list, and the count is now 13); `AdminDeleteConfirmTokenMigrationTests` (the offer is now inserted with the old columns, by SQL); `DatabaseCheckPostgresTests` (the newest migration's id); `ListingMigrationTests` (T10a's "last migration" check now checks the last two); `DatabaseCheckCommandTests` (the source scan moved into a helper, with every assertion kept). This is the same as T10a's nit 2. | No code change; recorded here. At T10's close, reword T10-43 to allow the pins of the newest migration. | Recorded |
| 9 | Nit | `ArtifactEndpoints.cs:136-141` | A body that does not bind (for example `"kind": 5`) gets the framework's 400 before the sign-in and `If-Match` checks run. The create has always done this. | None now. The order of §5.2 applies to bodies that bind. | Recorded |

**Refuted.** None. One reviewer's evidence for finding 2 named the wrong pass of the loop: with the listing condition removed, the migration test fails on the first listing (2 cancelled, not 1), not the second. The finding stands.

**Gates outside the code.**
- The plan's verification record was missing from the branch. This record is it. It is to be committed to the branch.
- Architecture §8.2, question 2 still reads "Answer: not yet given". It was needed before T10b merges; the architecture step, spec §5.10 and plan §1 item 0 now say it is needed before the T10 release, which waits for the owner's recorded OK in any case. T10b is built and merged on the recommended answer, which keeps what T05 built.

## A separate note: accept against counter (was already there, not T10b's)

A counter and an accept on the same offer can both succeed. Each saves the offer through a copy read before its write, and a party's action never moves `Offer.Version`. Two orders were forced on SQLite and PostgreSQL:
- The accept lands after the counter reads the offer, before the counter's transaction: accept 200, counter 201. The original ends Superseded, with two contact grants, and the counter is Open.
- The counter commits after the accept reads the offer, before the accept's save: both succeed. The original ends Accepted, with the counter still Open beside it.

`main` at `fc5718c` has the same code, so the outcomes are not new. T10b widens the counter's window by one read and a possible wait on the listing claim. **Owner: T13.** The architecture step's section 6, T13 point 3, says T13's single-step accept takes the listing row, and section 2 puts accept, Agreed and reserve in one database step there. The fix for T13: after claiming the listing, write every party move on an offer as a conditional update on `Id`, `Status = Open` and `Version`, moving `Version`, including the accept's cancel of the other offers. Treat 0 rows as 409.

## Tests run

| Test | Where | Result |
|------|-------|--------|
| Release build | Windows, .NET SDK 10.0.302 | 0 errors. The 5 warnings of a full build are all in files T10b does not touch. |
| The edit, race, migration, status, moves and start classes; the database check, migration baseline, confirm-token migration and release-rule classes; the admin edit, delete and offer-history classes | Windows, SQLite (verifier) | 505 passed, 32 skipped (the PostgreSQL-only facts), 0 failed |
| `ListingEditTests`, both `ListingRace` classes, `ListingMigrationTests`, `DatabaseCheckPostgresTests`, and the admin edit, delete and offer-history classes | Windows, a throwaway PostgreSQL 16 container, since removed (verifier) | 374 passed, 0 skipped, 0 failed. The existing admin race tests pass unchanged. |
| Finding 1's mutation: the cancel without its "not deleted" condition | SQLite, on a scratch copy (verifier) | 224 passed, 15 skipped, 0 failed: nothing catches it |
| By the three lenses | PostgreSQL 16, throwaway containers | The edit, race, migration, database check and admin edit classes: 305 passed, 0 skipped. Admin edit, delete and offer-history classes with the race edit class: 262 passed. `ListingRaceEditTests` with statement and lock-wait logging: 25 passed. |
| Probes, written outside the review checkout and deleted | SQLite and PostgreSQL | The parallel rounds, the forced R4 and accept-against-counter orders, the content-row and cancel probes, and the two mutations of findings 1 and 2 |
| The fixes: `ListingEditTests`, `ListingRaceEditTests`, `ListingMigrationTests`, `DatabaseCheckCommandTests` and `AdminOfferHistoryTests` | Windows, SQLite (builder) | 162 passed, 11 skipped (the PostgreSQL-only facts), 0 failed |
| The fixes: `ListingEditTests`, `ListingRaceEditTests`, `DatabaseCheckPostgresTests` and `ListingMigrationTests` | Windows, a throwaway PostgreSQL 16 container, since removed (builder) | 131 passed, 0 skipped, 0 failed |
| The mutations of findings 1 and 2 again, after the fixes | SQLite (builder) | Each now fails T10-12: the soft-deleted offer, or the other listing's offer, comes back Cancelled |
| The new test of finding 6, before the fix | SQLite (builder) | Failed, as it should: the replace ran outside a transaction |

CI on `180f74a`:

| Job | Result |
|-----|--------|
| Build & Test (SQLite) | Pass: 2887 tests, 2844 passed, 43 skipped, 0 failed |
| PostgreSQL Sec Tests | Pass: 555 tests, 555 passed, 0 skipped. It includes `ListingEditTests`, `ListingRace`, `ListingMigrationTests` and `DatabaseCheckPostgresTests`. |
| Database changes since the last release | Pass |
| Upgrade rehearsal from the last release | Pass: release-7 runs on this schema and writes every kind of record |
| New database rehearsal | Pass |
| Image build | Pass |
| Admin UI headless tests (Chromium, Firefox, WebKit) | Pass |

## Verdict

**Merge.** Finding 1 and nits 2, 3, 5, 6 and 7 are fixed; nits 4, 8 and 9 are recorded. The owner's answer to architecture §8.2, question 2 is needed before the T10 release. T10b meets plan section 3 and the spec sections it names. An Accepted offer is never cancelled, and no Open offer on old content survives a material edit, on either database and in either order. The migration only adds, and the previous release runs on the new schema.

## What is not done here

- Pause, resume and removal through their calls (T10c), and T10-14's pause-and-resume clause.
- The listing limit (T10d), and T10-41's last clause, which needs T10c.
- The accept-against-counter race (T13, above).
- The owner's answers to architecture §8.2: question 2 before the T10 release, question 1 before T10 closes.
- The release: it waits for the last T10 piece and the owner's recorded OK.
