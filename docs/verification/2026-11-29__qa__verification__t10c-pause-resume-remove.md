# T10c: the owner's pause, resume and removal of a listing

| Field | Value |
|-------|-------|
| Scope | T10c of the T10 implementation plan, section 4: spec §6 (E1.3, and the E1.4 moves the owner makes), §9 (the pause, resume and remove rows), §11 (the removal rows of 11.3 and 11.5), and tests T10-06, T10-07, T10-14 (its pause and resume clause), T10-17 to T10-22, T10-32 to T10-35 and T10-37 (for T10-32) |
| Branch and head | `claude/t10c-pause-remove` at `6a457ca` (pull request #95, draft), stacked on T10b (`claude/t10b-owner-edit`, pull request #93, head `7b8080c`). T10c's own commits are `0e5c0ae` (tests first), `5abaf47` (the code) and `fc28b5f` (CI filter). The merge `1929fbb` brings in T10b's review fixes (`2d90389`, `7b8080c`). `6a457ca` changes documents only. The review read the diff from `180f74a` (T10b before its fixes) to `6a457ca`. After the review: `947a96b` merges `main` with T10b merged (#93, `be8fb71`), and `1ed524e` fixes findings 1 to 6 and 9. |
| Date | 2026-11-29 |
| Review | Three independent, adversarial lenses: races and the removal's transaction; spec conformance and the API; the tests. A verifier then checked each finding again against the code, with a test run where it was cheap. None of them wrote the change. |
| Result | **Merge, once CI is green on the fixed head.** No blocker. The two should-fix items (findings 1 and 2) and nits 3, 4, 5, 6 and 9 are fixed in this pull request, each with a test where one applies. Nits 7 and 8 are recorded. Nit 10 is accepted: `6a457ca` lands on `main` with T10c. T10b (#93) has merged, and `main` is merged into this branch. Finding 2 changes only the spec's text, with no change in behaviour, so Ivan is told of it here. |

## What was built

| Plan item | Where |
|-----------|-------|
| Pause only from Active and resume only from Paused, both through the move table. Each moves the version and the time of last change, and never the content version. Removal is the move to Removed, which is the soft delete. It is named `MarkRemoved` because the source scan treats `.Remove(` as a hard delete. | `src/Dealoware.Domain/Artifacts/Artifact.cs` |
| `POST /artifacts/{id}/pause` and `/resume`: sign-in, then 404 unless the caller owns the listing and it is not removed, then 409 with the spec's reason, then one save inside the engine's unit of work. The answer is 200 with the listing and its `ETag`. | `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs` |
| `DELETE /artifacts/{id}`: one transaction in the order of R6. First the claim on the listing at the version read. Then the time is taken. Then the open negotiations are ended: Expired when the end time is at or before that time, Closed otherwise. Then T10b's cancel of the open offers runs, then the soft delete. The answer is 204. A claim that matches nothing is 409. | `ArtifactEndpoints.cs`, `ListingClaims.cs`, `ArtifactRepository.ClaimForOwnerRemovalAsync` |
| The end of the open negotiations: two conditional updates, each limited to rows still Open and not deleted. Each row changed gets the next version and the removal's time. | `NegotiationRepository.EndOpenNegotiationsOfListingAsync` |
| The 409 middleware's comment now covers the removal | `EngineWriteConflictMiddleware.cs` (comment only) |
| The PostgreSQL job also runs `ListingPauseRemoveTests`. The race class is already matched by `ListingRace`. | `.github/workflows/ci.yml` |
| After the review (`1ed524e`): the tests of findings 1 and 3 to 6, the spec text of finding 2, and the CI step's name (finding 9). No change to the code under `src/`. | `ListingPauseRemoveTests.cs`, `ListingRaceRemoveTests.cs`, spec §9.1 and §13.1, `.github/workflows/ci.yml` |

## What was checked

**Races and the transaction.**
- Statement order, read from the PostgreSQL log: a read-committed begin, then the claim (`SET "Version" = "Version"` with the owner, not-deleted and version conditions), then Expired, then Closed, then the offer cancel, then the soft delete checked on the version, then the commit. The claim is the first statement, and the time is taken after it returns.
- An Accepted offer is never cancelled. The cancel changes only Open rows, and a waiting update checks the row again after the accept commits.
- An accept that read an offer before the removal fails its version check: 409, and no contact grant is stored.
- Starts, offers and counters claim the listing first. Each one either commits before the removal's claim, and the removal then ends what it made, or it fails its claim afterwards with 404 or 409.
- One time is used for the listing's `DeletedAt`, for every row's time of last change and for the split between Expired and Closed.
- Lock order is listing, then negotiations, then offers. T10b's edit, the admin listing edit and the admin listing delete all take the listing row first.
- Pause and resume are one version-checked update. The loser of a race gets 409.
- Eight extra PostgreSQL tests by this lens all passed. They covered:
  - removal against a material edit, in both orders;
  - removal against a pause, in both orders;
  - removal against a party's close, 15 rounds;
  - removal against an admin rename, 10 rounds;
  - removal against an accept with two open offers, 25 rounds;
  - a fault between the Expired and Closed statements.

**Spec and API.**
- Moves: pause and resume follow §6.1 and §6.2. Removal works from every status, and the Status column keeps the last one (T10-22).
- Owner only: 404 comes before any 409 for all three calls. A party to the negotiation also gets 404, and no 404 body names the status.
- Answers: the reasons match §9.4 word for word. A second removal is 404, and a call without sign-in is 401.
- What a removal ends:
  - the set-based end gives the same statuses as the domain's close;
  - on a Paused listing, offers, counters, declines, accepts and closes all still work (T10-19);
  - pause and resume touch no offer, no negotiation and not the content version (T10-14).
- Compatibility: the routes are additive. There is no migration.

**Tests.**
- Two mutations were run:
  - Dropping the removal's claim fails 8 PostgreSQL live and parallel tests.
  - Dropping the not-deleted condition fails nothing (finding 1; after its fix, the new test fails).
- The T10-21 fault hook sees, inside the transaction, the steps up to each fault point. It shows that claim, negotiations, offers and listing run on one connection.
- On SQLite the end-time comparison is a comparison of fixed-width UTC text written by the sortable converter.
- The database check lists `UpdatedAt` as a changed column for negotiations and offers, so rows the removal changes leave the live known records.
- No test name contains `secr`. No email address, local path or LAN address was added.

**The plan's review list.**
- No Open offer or Open negotiation remains on a removed listing, in any order: yes.
- An accept that committed first stands: yes.
- Negotiations already ended, and offers that are not Open, are left alone: yes. The not-deleted part had no test (finding 1, now fixed).
- The set-based end matches the domain's close, plus the version and time it moves: yes.
- 404 before 409 for anyone but the owner: yes.
- Pause and resume touch nothing else: yes.
- A paused listing keeps working: yes.

## Findings

| # | Severity | Where | Finding | Fix | Status |
|---|----------|-------|---------|-----|--------|
| 1 | Should-fix | `NegotiationRepository.cs:64`, `:76`; `ListingPauseRemoveTests.cs:367` (T10-20) | No test checks the not-deleted condition that plan §4 requires. The admin console can soft-delete a negotiation, or a participant with their negotiations, and the row's status stays Open. Without the condition, the owner's later removal would close that deleted row and move its version and time. The verifier dropped the condition: all 54 SQLite tests of the two classes still passed. A scratch test failed on that change and passed on the real code. In it, an Open negotiation and its offer are soft-deleted, the listing is removed, and both rows must stay byte-identical. | In T10-20 (or a new test beside it), add an Open negotiation with an Open offer and soft-delete both. Use the admin delete, or set `DeletedAt` directly. Assert that the negotiation's and the offer's rows are equal before and after the removal. | Fixed. A new test beside T10-20, `T10_20_ARemoval_LeavesSoftDeletedNegotiationsAndTheirOffers_StillOpenInTheirRows_AsTheyWere`, soft-deletes two negotiations in the database whose rows still say Open, one of them past its end time, and their Open offers. It then removes the listing and checks all four rows byte for byte. With the not-deleted condition dropped from the Expired statement, and then from the Closed one, that test fails each time (57 passed, 1 failed); on the code it passes. |
| 2 | Should-fix | Spec §9.1, Remove row (spec line 397); §13.1 | The §9.1 table gives Remove's refusals as "401, 404". §11.3, §11.5 and T10-35 require 409 when the removal's claim matches nothing. The code follows them: it declares 409 at `ArtifactEndpoints.cs:96`, and `T10_35_AnAdminDeleteInsideTheOwnersRemovalBeforeItsTransaction_TheRemoval409_ThenARetry404` expects it. The spec contradicts itself in the contract table of the route this piece adds. Also, §13.1 does not list that a party's accept, decline, close or expiring read can now get 409 after an owner's removal (R4). | Change the cell to "401, 404, 409 (the listing changed during the removal; retry)". Add the party 409 to the §13.1 list. Only the text changes, with no change in behaviour, so Ivan is told of it in this record. | Fixed. The §9.1 Remove row reads "401, 404, 409 (the listing changed during the removal; retry)". §13.1 adds that after an owner's removal or a material edit, a party's accept, decline, close, or read that expires a negotiation can be 409 when it had read a row that the removal or edit then changed (R4). The text changes; the behaviour does not. |
| 3 | Nit | `ListingPauseRemoveTests.cs:544-551` (T10-21) | The test data has no negotiation past its end time. The Expired statement therefore changes nothing, and the test never shows that an Expired write is rolled back. The race lens showed that it is, with a test of its own. | Add a lapsed negotiation to the arrange step (`StartEndingAsync`, then `SetEndsAtAsync` to the past). Optionally add a fault point between the two negotiation statements. Update the expected counts. | Fixed. T10-21 has a negotiation past its end time with an Open offer, and a fourth fault point between the Expired and the Closed statements. The counts taken inside the transaction now include the Expired negotiations. As (Open, Expired, Open offers, removed listings) they are (1, 1, 3, 0) between the two statements, (0, 1, 3, 0) before the offers' cancel, (0, 1, 0, 0) before the listing's save and (0, 1, 0, 1) at the commit. After each fault the lapsed negotiation is still Open in its row. After the removal that follows without a fault, it is Expired. |
| 4 | Nit (should-fix as found) | `ListingRaceRemoveTests.cs:967-975`; `ListingTestHarness.cs:274-283` | T10-37 for T10-32 can never fail: it looks only at Open offers, and after a removal none remain. That is the spec's own wording, and R5 is about Open offers, so nothing it protects is lost. The removal never moves the content version, and the place and counter record it on the same path that T10-14 pins. Downgraded for that reason. | In `AssertCancelledByTheRemovalAsync` and `AssertAcceptStandsAsync`, also assert that the offer's `ArtifactVersion` equals the listing's content version. | Fixed. Both helpers also check that the offer's `ArtifactVersion` equals its listing's content version. |
| 5 | Nit | `ListingRaceRemoveTests.cs` | Some races in spec §11.5 have no test here, although the plan's T10-35 list does not require them: removal against a material edit, a pause, an admin edit, a party's close, and a party's expiring read (the last row of 11.5). Counter has no parallel round. The race lens's extra tests passed for the first four. | Add the two PostgreSQL live tests of removal against a material edit, one in each order. Add one SQLite test in which a removal lands inside a party's expiring read, expecting 409. | Fixed. Two PostgreSQL live tests: `PostgresLive_TheEditHoldsTheRow_TheRemovalWaitsThen409_TheEditStands` and `PostgresLive_TheRemovalHoldsTheRow_TheEditWaitsThen404_NothingOfTheEdit`. One test on both databases: `ARemovalInsideAnExpiringRead_TheRead409_ReadingAgainShowsTheRemovalsEnd`. In it the removal lands just before the read's save, and the read answers the engine's 409. The pause, admin edit and party close races, and a parallel round for the counter, stay as the race lens ran them, outside the branch. |
| 6 | Nit | Spec §8.6; `AdminReadEndpoints.cs:250-251`, `:318` | Nothing tests that an owner-removed listing shows in the console's "show deleted" lists. Reading the code, it does: both reads filter only on `DeletedAt`. | One test: after the removal, the admin list leaves the listing out without the toggle and shows it with `deletedAt` when the toggle is on. The admin detail without the toggle is 404. | Fixed. `T10_20_AnOwnerRemovedListing_IsInTheAdminListOnlyWithShowDeleted_AndItsDetailWithoutItIs404`. Without the toggle the list has no row for the listing, and with it the row has `deletedAt` set. The detail read is 404 without the toggle and shows `deletedAt` with it. |
| 7 | Nit | `OfferRepository.cs:69-80` against `OfferEndpoints.cs:162-178` | With two open offers in one negotiation, the accept updates them in key order, while the removal's set-based cancel locks them in scan order. A deadlock is possible. R6 accepts this: PostgreSQL ends one transaction, and the engine answers 409 with nothing kept (`DatabaseErrors.IsTransactionCollision`). In 25 parallel rounds there was no deadlock and no Accepted offer was cancelled. | No code change. Recorded here. | Recorded |
| 8 | Nit | `OfferRepository.cs:69-80` (T10b's cancel, reused) | The removal cancels Open offers in every negotiation of the listing. §6.3 step 3 says "in those negotiations", meaning the ones just ended. The two differ only for an Open offer in an ended or deleted negotiation, and no code path leaves one: every close and expiry loads its offers, and the admin delete takes the offers with it. The wider reach also guarantees the plan's first review point. | No code change. Recorded here. | Recorded |
| 9 | Nit | `.github/workflows/ci.yml:137`; plan §4; plan §1 item 7 | The PostgreSQL step's name does not mention the new class. The branch is `claude/t10c-pause-remove`, where plan §4 says `claude/t10c-pause-resume-remove`. The verification record was missing until this one. | Rename the step. Keep the branch name, noted here. Commit this record. | Fixed. The step's name now ends "the listing edit class and the listing pause and removal class". The branch name is kept, as noted. This record is committed. |
| 10 | Nit (verifier) | Commit `6a457ca` | It changes T10b's verification record and the architecture step, but it is only on T10c's branch. Pull request #93 at `7b8080c` does not carry it, so T10b's record on `main` names its fix commits only once T10c merges. | Add `6a457ca` to `claude/t10b-owner-edit` before #93 merges, or accept that it lands with T10c. | Accepted. #93 merged without it, so `6a457ca` lands on `main` with T10c, and T10b's record on `main` names its fix commits from then on. |

**Refuted.**
- *T10-41: pause and removal of rows written by the previous release are untested (should-fix).* Plan §5 gives T10-41's last clause to T10d ("which needs T10b and T10c"), and the T10a and T10b records say the same. It is not T10c's to do.
- *CI has not run on the pull request (should-fix).* It has now. CI ran on `6a457ca` for the pull request, and all six jobs that plan §1 item 4 requires passed (below).

## Tests run

| Test | Where | Result |
|------|-------|--------|
| `ListingPauseRemoveTests`, `ListingRaceRemoveTests` | Windows, .NET SDK 10.0.302, SQLite (verifier and two lenses) | 54 passed, 18 skipped (the PostgreSQL-only facts), 0 failed |
| The same two classes | Throwaway PostgreSQL 16 containers, one per lens, since removed | 72 passed, 0 failed, on each of the three lenses |
| `AdminDeleteApiTests`, `ListingRaceEditTests` | PostgreSQL 16 | 92 passed |
| The listing, admin delete, admin edit, negotiation and offer classes | SQLite | 635 passed, 42 skipped, 0 failed |
| Eight extra race tests (race lens), in a copy outside the branch | PostgreSQL 16 | All passed |
| Mutation: the removal's claim dropped | SQLite and PostgreSQL | SQLite: all pass, as expected. PostgreSQL: 8 live and parallel tests fail. |
| Mutation: the not-deleted condition dropped, plus the verifier's scratch test | SQLite | The 54 existing tests pass. The scratch test fails on the mutation and passes on the real code. |
| Other local runs | Windows | Failures only in `AdminTotpTests` (a lock on a temporary database file) and `PostmanCollectionHygieneTests` (`/bin/chmod` missing). Both come from the local machine, and T10c touches neither. CI passes both. |
| After the fixes (`1ed524e`, on `947a96b`): `ListingPauseRemoveTests`, `ListingRaceRemoveTests` | Windows, SQLite | 58 passed, 20 skipped (the PostgreSQL-only facts), 0 failed |
| After the fixes: the same two classes | Throwaway PostgreSQL 16 container, since removed | 78 passed, 0 failed |
| After the fixes: every `Listing*` class and `AdminDeleteApiTests` | The same PostgreSQL 16 container | 275 passed, 0 failed |
| After the fixes: the listing, artifact, negotiation, offer, search, database check, admin read, edit, delete and offer-history classes, and the hygiene and migration-rule classes | Windows, SQLite | 779 passed, 45 skipped, 0 failed |
| After the fixes: mutation, the not-deleted condition dropped from the Expired statement, then from the Closed one | Windows, SQLite | Each time 57 passed and 1 failed: the new finding-1 test. Restored afterwards. |

CI on `6a457ca` (pull request event):

| Job | Result |
|-----|--------|
| Build & Test (SQLite) | Pass: 2960 tests, 2899 passed, 61 skipped, 0 failed |
| PostgreSQL Sec Tests | Pass: 628 of 628, all 72 tests of the two new classes among them, the live and parallel ones included |
| Database changes since the last release | Pass (38 tests) |
| Upgrade rehearsal from the last release | Pass |
| New database rehearsal | Pass |
| Image build | Pass |
| Admin UI headless tests (Chromium, Firefox, WebKit) | Still running when this record was written. T10c changes no admin code. |

## Verdict

**Merge, once CI is green on the fixed head.** The code meets plan section 4 and the spec sections it names. On PostgreSQL read committed and on SQLite, the removal is one transaction in the order of R6. It leaves nothing Open on a removed listing and never cancels an accepted offer. Both should-fix items are fixed. The not-deleted condition is pinned by a test that fails without it (finding 1). The §9.1 table and §13.1 now name the 409s the code gives (finding 2). Nits 3 to 6 and 9 are fixed, 7 and 8 are recorded, and 10 is accepted. T10b (#93) has merged, and `main` is merged into this branch (`947a96b`).

## What is not done here

- T10-41's last clause (the owner pauses, edits and removes a listing written with only the previous release's columns). This is T10d's, by plan §5.
- The listing limit, the settings table and the admin setting (T10d).
- The event for a removed listing (T17), and the Agreed state that would keep an accepted deal's negotiation open (T13).
- The verifier did not run PostgreSQL itself. It relied on the three lenses' runs and on CI.
- Ivan's answer to architecture §8.2, question 2, which is needed before the T10 release.
- The release, which waits for the last T10 piece and Ivan's recorded OK.
