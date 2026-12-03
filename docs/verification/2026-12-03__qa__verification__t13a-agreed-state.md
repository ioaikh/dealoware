# T13a: the Agreed state, the reservation and the party moves

| Field | Value |
|-------|-------|
| Scope | T13a of the T13 implementation plan (`docs/plans/2026-12-03__devplan__plan__t13-agreed-state.md` §3): spec §3 to §6, §8, §10, §11.1, §11.3, §12 rows 1 to 6 and 9, §13 to §15, §16.2, §16.3 (the guide's, the browser tests' list and the rehearsal's rows), §16.4, §17.2; tests T13-01 to T13-21, T13-29 to T13-31, T13-33, T13-34 (the list's part), T13-35 to T13-37, T13-39, T13-40. T13b follows: complete and reopen, the pause-limit task and setting, the operator's close of a Paused negotiation and the refused cancel of a frozen offer. |
| Branch | `claude/t13a-agreed-state` from `main` at `ece6dc5`, pull request #120 |
| Date | 2026-12-03 |
| Review | One independent, adversarial reviewer, who did not write the code: **merge after fixes** at `cd8bf1d` (three blockers, all on PostgreSQL; two should-fix; four nits), all fixed in `6f1306a` to `68bfe00`; the re-check at `68bfe00`: **merge**, no new finding. Section "The review" |

## What was built

| Change | Where |
|--------|-------|
| Negotiation statuses Paused = 3 and Agreed = 4; one table of seven moves; `Agree`, `Pause` (sets `PausedAt`), `Resume`; `Close` from Open or Paused; expiry and `HasLapsed` on Open and Paused; `Expire` stays Open only | `NegotiationStatus.cs`, `NegotiationMoves.cs` (new), `Negotiation.cs` |
| Listings: Paused → Reserved (13 moves); `Reserve` from Active or Paused; `Complete` and `Reopen` from Reserved (used in T13b) | `ListingMoves.cs`, `Artifact.cs` |
| The reservation and the after-deal hook; `NoStricterRule`, the engine's own answer (never single), registered by default | `ListingReservation.cs`, `IAfterDealRule.cs`, `AfterDealRules/NoStricterRule.cs`, `DependencyInjection.cs` |
| The accept in one engine transaction, in the order of spec §4.3; a write that matches nothing rolls back and the negotiation is read again (§4.5); only the holding index's unique violation is caught (row 5); the messages of rows 3 to 6 as named constants | `OfferEndpoints.cs`; `ArtifactRepository` (`ClaimForAcceptAsync`, `GetClaimedForAcceptAsync`); `NegotiationRepository` (`AgreeAsync`, `PauseOthersOnListingAsync`, `ExpireLapsedOthersOnListingAsync`, `GetStatusAsync`); `OfferRepository` (`MoveOpenOfferAsync`, `CancelOpenOffersOfNegotiationsAsync`); `ListingReservationRepository` (new); `DatabaseErrors.IsUniqueViolationOfIndex` |
| Decline, counter, place and a party's close, each with the negotiation taken in its transaction (§6.1), rows 3 and 4 after the expiry check, the lost-race reads of §6.2; the counter's supersede inside its transaction | `OfferEndpoints.cs`, `NegotiationEndpoints.cs`, `NegotiationRepository` (`ClaimOpenAsync`, `CloseAsync`) |
| The removal ends Paused negotiations (lapsed → Expired, otherwise Closed, `PausedAt` kept) and leaves Agreed ones; renamed `EndLiveNegotiationsOfListingAsync` | `NegotiationRepository`, `ArtifactEndpoints.cs` |
| The live check counts Paused | `NegotiationRepository.FindLiveNegotiationAsync` |
| The operator's owner move refused on a Reserved listing, or one with Open or Paused negotiations, inside its claim (§11.3); the operator's close and expire stay Open only in T13a | `AdminEditEndpoints.cs`, `AdminEditCopy.cs` |
| Migration `20261203000100_NegotiationDealAndReservations`: `ListingReservations` with three restricted foreign keys, the filtered unique index `IX_ListingReservations_ArtifactId_Holding` and the negotiation index; `Negotiations.PausedAt`; the `negotiation-pause-limit-days` row at 7. The model snapshot, the seed, and the lists that follow the schema | `Migrations/`, `ListingReservationEntityConfiguration.cs`, `NegotiationEntityConfiguration.cs`, `EngineSettingEntityConfiguration.cs`, `EngineSetting.cs`, `DatabaseCheck.cs`, `DatabaseTableGrants.cs`, `SqliteDateTimeOffsetRewrite.cs` |
| CI's PostgreSQL filter gains `NegotiationDeal` | `.github/workflows/ci.yml` |
| The console's seed: Pine bookcase, Reserved, with its Agreed negotiation, the holding reservation and one Paused negotiation with a frozen offer; `ListingReservations` emptied first. The list spec's five statuses and the counts the rows change | `e2e/console/seed_entities.py`, `entities.ts`, `lists.spec.ts` |
| The upgrade rehearsal's step 4b: the previous release's migrate step again, on this commit's schema | `scripts/upgrade-rehearsal/run.sh` |
| The PoC scenarios guide: a dated T13 note; S6 ends Agreed | `docs/product/2026-09-20__product__guide__poc-negotiation-scenarios.md` |
| New test classes, each test carrying its T13 number, and the harness's `RepeatableBody`, `WithAcceptHooks` and `WaitUntilARequestWaitsAtAsync` | `tests/Dealoware.Api.Tests/NegotiationDeal*.cs`, `ListingTestHarness.Deal.cs` |

## Tests written first

The new classes were committed (`a89575c`) on a compile surface (`082b8b2`) whose `Agree`, `Pause`, `Resume`, `Reserve`, `Complete` and `Reopen` threw. On that commit, on SQLite: 93 tests, 63 failed, 22 skipped (PostgreSQL only), 8 passed. The 8 pin what stays or the surface: T13-01's numbers and table of moves, T13-09's index and the grants' own unique index (500), T13-19 (a pause changes no negotiation), T13-30 (a lapsed Paused negotiation is not counted), T13-33 (a move with no live negotiation), T13-36 (an old Accepted row reads).

When the code first ran them, three of the new tests were wrong, not the code; they were fixed in `5d78df0`, with no expectation of the spec changed: T13-31 read the removal from the stored status (it reads `Status`); T13-35 named the table without the release check's `schema.name` key; T13-10 expected one write after the offer's (the grants are two inserts).

## Existing tests changed (spec §17.2)

Every assertion of every changed test stays, or is changed only as the rule named allows. Every accept in a changed test's setup asserts its status.

| Class | Test | Rule | Change |
|-------|------|------|--------|
| `ListingPauseRemoveTests` | `T10_19_OnAPausedListing_…_AllSucceed` | 2 | Listing repeatable |
| `ListingPauseRemoveTests` | `T10_20_ARemoval_204_…` | 2, 3, 4 | Listing repeatable; the place after the accept asserts 409 row 4; offers 10 → 9; `withAccept` asserted Agreed and as it was after the removal; the parties read it Agreed with the offer its accept cancelled |
| `ListingEditTests` | `T10_12_AMaterialEdit_CancelsEveryOpenOffer_…` | 2, 3, 4 | Listing repeatable; the place after the accept asserts row 4; offers 8 → 7; the second negotiation read as Agreed |
| `ListingRaceEditTests` | `T10_31_AnAcceptAfterTheOwnersRead_…`, `T10_31_AnAcceptInsideTheEditBeforeItsTransaction_Stands`, `T10_31_PostgresParallel_…` | 2 | Listing repeatable (`DealAsync(repeatable: true)`) |
| `ListingRaceEditTests` | `T10_31_AnEditInsideTheAcceptBeforeItsSave_…` | 5 | `BeforeSave<Offer>` → `WithAcceptHooks(beforeFirstWrite)` |
| `ListingRaceEditTests` | `T10_31_PostgresLive_TheAcceptHoldsTheOffer_…` | 2, 5 | Listing repeatable; `BeforeCommit<Offer>` → `WithAcceptHooks(beforeCommit)` |
| `ListingRaceRemoveTests` | `T10_32_AnAcceptAfterTheOwnersRead_Stands_TheRemovalLeavesItAgreed` (renamed from `…_TheRemovalClosesItsNegotiation`) | 2, 4 | Listing repeatable; Agreed |
| `ListingRaceRemoveTests` | `T10_32_AnAcceptInsideTheRemovalBeforeItsTransaction_Stands`, `T10_32_PostgresParallel_ARemovalAndAnAccept…` | 2, 4 | Listing repeatable; Agreed when the accept stands (`AssertRemovedWithNothingOpenAsync` takes the status, Closed by default) |
| `ListingRaceRemoveTests` | `T10_32_ARemovalInsideTheAcceptBeforeItsSave_…` | 5 | `BeforeSave<Offer>` → `WithAcceptHooks(beforeFirstWrite)` |
| `ListingRaceRemoveTests` | `T10_32_PostgresLive_TheAcceptHoldsTheOffer_…` | 2, 4, 5 | Listing repeatable; Agreed; `BeforeCommit<Offer>` → `WithAcceptHooks(beforeCommit)` |
| `AdminEditApiTests` | `EngineAccept_WhoseOfferAnAdminWriteJustChanged_…` | 5 | `BeforeSave<Offer>` → `WithAcceptHooks(beforeFirstWrite)` |
| `AdminEditApiTests` | `PartyAcceptFirstAsync` (`E12_PostgresLive_PartyAcceptHoldsTheRow_…`, `E7_PostgresLive_PartyAcceptHoldsTheOffer_…`) | 5 | `BeforeCommit<Offer>` → `WithAcceptHooks(beforeCommit)`; E7's negotiation asserted Agreed (rule 4) |
| `AdminEditApiTests` | `E7_PartyAcceptsAfterTheAdminReadTheNegotiation_…`, `E7_E8_PartyAcceptsBetweenTheServersReadAndItsWrite_…`, `E12_E7_PostgresParallel_…` | 4 | Agreed. In `E7_E8_…` the admin's retry on the Agreed negotiation now gets the generic refusal (spec §11.2, the Agreed row), and the offer stays Accepted |
| `AdminDeleteApiTests` | `EngineAccept_WhoseOfferADeleteJustMarked_…` | 5 | `BeforeSave<Offer>` → `WithAcceptHooks(beforeFirstWrite)` |
| `AdminDeleteApiTests` | `EngineSave_StoppedAsATransactionCollision_409_OtherFaults500` | 5 | `BeforeSave<Offer>` → `WithAcceptHooks(beforeCommit)`; its three outcomes kept (409, 409, 500) |
| `AdminDeleteApiTests` | `TdAdm092_PostgresLive_PartyAcceptHoldsTheRow_…`, `TdAdm093_PostgresLive_PartyAcceptHoldsAnOffer_…` | 5 | `BeforeCommit<Offer>` → `WithAcceptHooks(beforeCommit)`; TdAdm093's negotiation asserted Agreed at version 1 |
| `AdminListPageTests` | `EachList_…` (`:180`) | 6 | Paused, Agreed |
| `AdminEditApiTests` | the final-status loop (`:390`) | 6 | Paused, Agreed, both refused |
| `ListingMovesTests` | `T10_05_AllThirtySixPairs_ExactlyTheThirteenMovesOfTheSpecAreAllowed` (renamed from `…Twelve…`) | 7 | 13 moves, Paused → Reserved |
| `AdminEditDomainTests` | `TD_ADM_178_E7_E8_ClosedAndExpiredAreFinal` | 7 | Close on Paused; Expire refused on Paused |
| `DatabaseMigrationBaselineTests` (`:26-45`, `:745-746`), `DatabaseCheckPostgresTests` (`:97`), `ListingSearchSchemaTests` (`:338`), `ListingSearchWordStatisticsTests` (`:35`), `DatabaseRolesPostgresTests` (`:158-159`) | the migration pins | 8 | The new migration last; 18 migrations; two EngineSettings rows |
| `ListingMigrationTests` | `T10_38_TheModelsSeed_…`, `RunSettingsAsync` (`T10_38_T10_41_…`) | 8 | Two seed rows; the listing limit's as before |
| `AdminEngineSettingsTests` | `S_E1_WithTheSettingRowMissing_…` | 8 | The listing limit's row is the one missing; the pause limit's stays |
| `NegotiationStartMigrationTests` | `T12_20_…_AndIsAgreed` (renamed from `…_AndCloses`) | 3 | Listing repeatable (the owner is not a party: row 6 otherwise, covered by T13-07); the close after the accept asserts row 4; Agreed |
| `PocNegotiationScenarioTests` | `S6_2_…`, `Scenario_S1_to_S6_HappyPathDeal` | §16.3 | Read the negotiation as Agreed, as the guide's S6 now says; S6.2's accept asserts 200 |

**Further cases found (rule 9).**

| Class | Test | Why | Change |
|-------|------|-----|--------|
| `AdminEditApiTests`, `AdminDeleteApiTests`, `ListingRaceEditTests`, `ListingRaceRemoveTests` | `AssertAcceptStandsAsync` (each class's), and `E12_PartyAcceptsAfterTheAdminReadTheOffer_…` | The accept moves the offer by a conditional write (spec §2, §4.3 step 6; T13-03): version 1 and `UpdatedAt` set | 0 → 1; `UpdatedAt` null → set |
| `ListingRaceEditTests`, `ListingRaceRemoveTests` | `T10_30_ACounterInsideTheEditBeforeItsTransaction_…`, `T10_32_ACounterInsideTheRemovalBeforeItsTransaction_…` | The counter supersedes the original by a conditional write (§6.1) | The original's version 0 → 1 |
| `AdminDeleteApiTests` | `TdAdm093_PartyAddsAnOfferAfterTheIntent_…("counter")` | The same | `AssertLiveAsync` takes the expected version; 1 for the countered offer |
| `AdminEditApiTests` | `E7_PartyClosesBetweenTheServersReadAndItsWrite_AdminClose409_OneClose` | A party's close and its cancel of the open offers are conditional writes (§6.1) | The negotiation's and the offer's version 0 → 1 |
| `AdminEditApiTests` | `E5_TdAdm178_Owner_Reassigned_OnlyToAnExistingParticipantThatIsNotDeleted` | The seed's listing has live negotiations, which now refuse the move (§11.3; T13-33 covers the refusal) | The seed's Open and Paused negotiations on it are set Closed in the store first; every assertion kept |
| `NegotiationStartRaceTests` | `T12_14_PostgresLive_TheStartHoldsTheRow_TheMoveWaits_TheNegotiationKeepsTheOldOwner` | The move, once it has the row, counts the new Open negotiation (§11.3) | The move asserts the one-negotiation refusal; the listing keeps its owner; the negotiation's assertions kept |
| `AdminDeleteConfirmTokenMigrationTests` | `TdAdm090_Migration600_…` | The model now names `PausedAt`, which that schema has not got | The negotiation is inserted with the previous release's columns, as the participants, listing and offer already were |

The classes' private `BeforeSave<T>`, `BeforeCommit<T>` and `WithDbInterceptor` that no test used any more were removed.

## Tests run

| Run | Where | Result |
|-------|-------|--------|
| The whole suite, before the existing tests were moved | SQLite | 3,794: 3,588 passed, 159 skipped, 47 failed (41 to move, and the 6 below) |
| The whole suite, on `8520fee`'s tests | SQLite | 3,794: 3,629 passed, 159 skipped (PostgreSQL only), 6 failed, all of this machine: the 4 Postman bash tests (`/bin/chmod`), `AdminAuditPostgres` (needs `DB_HOST`) and `AdminTotpTests.SecSc6_NewServiceInstanceKeepsFactorLock`, which fail the same way without this change |
| `NegotiationDeal` | SQLite | 93: 71 passed, 22 skipped (PostgreSQL only) |
| The changed classes, `NegotiationStart`, `NegotiationDeal`, `PocNegotiation` | SQLite | 859: 782 passed, 77 skipped |
| CI on the pull request, on `4d5a3f4` (after the review's fixes) | GitHub | All 9 checks pass. Build & Test (SQLite): 3,796: 3,636 passed, 160 skipped (PostgreSQL only), 0 failed. PostgreSQL Sec Tests: 1,472: 1,470 passed, 2 skipped (SQLite only), 0 failed. On `cd8bf1d`, before the fixes, PostgreSQL failed 3 of 1,467 |
| The upgrade rehearsal from release-9, step 4b (CI job 144471363680, on `cd8bf1d`) | GitHub, PostgreSQL 16 | Passed on its settled outcome; below |

**The rehearsal's step 4b.** On CI's upgrade run from release-9, release-9's migrate step, run again on this commit's schema, exits 1 with `1 table(s) in the database are in neither list; 0 listed table(s) are missing` (the new `ListingReservations`), and changes no grant. The step passes on that settled outcome (spec §16.2); release-9 then runs on the new schema, every seeded record reads back unchanged, and it writes every kind. So a deploy that goes back to release-9 must not run release-9's migrate step: the rollback path goes to the owner with T13's release note, and an infrastructure change that skips the migrate step when a deploy goes back to an older engine version is being built separately.

## The review

One independent, adversarial reviewer read the spec, the plan, the architecture step, the documents' review and this record, compared the whole diff with them, and read CI's logs. It changed nothing. At `cd8bf1d` CI's PostgreSQL job failed 3 of 1,467; the other checks passed.

### What it found correct

- **The accept** claims the listing row in any status (not soft-deleted), reads the listing from the claimed row, then agrees the negotiation (Open, version, not deleted, not lapsed), then answers row 5 (Reserved) or row 6 (held, completed, or the owner not a party), then reserves, updates the listing, inserts the reservation, pauses, expires lapsed negotiations and cancels their offers, then writes the offers and the grants: spec §4.3's order.
- **Every conditional write** that matches nothing rolls the transaction back; the re-read is made after the rollback, untracked.
- **The unique-violation catch** matches only `IX_ListingReservations_ArtifactId_Holding` (PostgreSQL by constraint name, SQLite by column); the grants' violation stays a 500 (T13-09 on PostgreSQL).
- **Soft deletes:** every new statement filters `DeletedAt`.
- **Lock order:** decline and a party's close take the negotiation, then its offers; place and counter take the listing, the negotiation, then the offers; the removal, the owner move and the admin delete claims follow it. No cycle.
- **The migration** carries `[DbContext]` and `[Migration]`; the snapshot, the filtered index, the setting row and the lists match.
- **Rehearsal step 4b** relaxes `set -e` around the migrate only, and passes on exit 0, or on exit 1 with the "in neither list" text and an unchanged rights listing; anything else fails.
- **The moved tests:** every change maps to a §17.2 rule or a listed rule-9 case.
- **The seed:** Paused exists only on the Reserved listing with its holding reservation.
- **Nothing private** in the diff.
- **The PostgreSQL race tests** (T13-11, 13 to 15, 18 to 21, 33, 39, 40) all ran on PostgreSQL and passed; the statement-text wait does see the listing-row wait.
- **The ten departures:** 1, 2, 4, 5, 8, 9 and 10 harmless or allowed by the plan; 3 needed for the spec's order (confirmed on PostgreSQL by T13-10); 6 and 7 not code defects but spec errors (finding 5).

### Findings

| # | Severity | Finding | How it was closed |
|---|----------|---------|-------------------|
| 1 | Blocker | The T11 proof tool read only the foreign keys from listing tables, so it never dropped the new `FK_ListingReservations_Artifacts_ArtifactId`, and dropping `PK_Artifacts` failed (`2BP01`, `ListingSearchProofToolTests.T11_47`) | It also reads, drops and re-adds the foreign keys that point into a listing table, and its catalog check covers them; T11-47 asserts the new key is in the catalog (`6f1306a`) |
| 2 | Blocker | T13-35's catalog query concatenated a `"char"` column (`42725: operator is not unique`) | Both sides cast to `text` (`0424911`) |
| 3 | Blocker | T13-10 counted the two grant inserts as two commands; Npgsql sends them in one batch | Each command is split into its writes; exactly two `INSERT INTO "AcceptGrants"` from the first on, and nothing else writing (`99ccb1b`) |
| 4 | Should fix | The record said CI was pending and did not state step 4b's finding | The CI row with the counts, and the step 4b paragraph (`4d5a3f4`, `68bfe00`) |
| 5 | Should fix | The accepted spec contradicts what was built in two places (departures 6 and 7) | Section "Spec errata"; the closing pull request corrects the spec (`4d5a3f4`) |
| 6 | Nit | The lapsed negotiations' IDs came from a plain read, so their offers were cancelled even when the guarded update skipped the row (a soft delete in between) | The IDs are read again after the update, only those now Expired and not deleted; new test `T13_10_ALapsedNegotiationSoftDeletedBeforeTheAcceptExpiresIt_IsNotWritten_ItsOfferStaysOpen`, failing before the fix (`99ccb1b`) |
| 7 | Nit | The owner move was refused whenever the request named an owner, even the current one | Refused only when the new owner differs; new test `T13_33_TheCurrentOwnerNamed_ReservedOrLive_NotRefused_TheNameSaved` (`d983d2e`) |
| 8 | Nit | A party's close built its answer by closing again with a later clock, so the answer could say Expired while the row said Closed | `Close` takes the write's time; a domain test pins both sides of the end time (`41ddc62`) |
| 9 | Nit | Coverage: no single-item parallel accept and removal; T13-40's live test lacked the counter, and its decline could be refused at its pre-check; E12 no longer proved the admin's token sees a status change without a version change | A single-item parallel round, 204 or the engine's 409, then a retry (`02349e9`); T13-40 sends place, counter and decline together and waits until all three hold row locks (`02349e9`); a new E12 test (`d6c2c41`) |

### The re-check

At `68bfe00` the reviewer checked each fix in the code, not the fixer's claims: all nine fixed, no new finding, nothing weakened, nothing private. On finding 6 it found the re-read race-free: the rows the update expired stay locked until the commit, and a row another writer expired is genuinely Expired, whose open offers that writer cancels itself. On finding 9 it found the new live test cannot hang (the wait gives up after about 10 s and the accept rolls back, releasing the waiting requests). **Verdict: merge.** CI on `68bfe00`: all 9 checks pass.

## Departures from the plan, recorded

1. **No Designer file** for the migration, as T12a: the repository's migrations have none but the baseline's.
2. **`NoStricterRule` is registered in `DependencyInjection.cs`**, beside the repositories, with `TryAddScoped`, not in `Program.cs`: the infrastructure registers the engine's services, and `TryAdd` lets T21 or a test put another in front.
3. **The accept saves twice at step 5.3**: the listing's `UPDATE`, then the reservation's `INSERT`, each in its own `SaveChanges` inside the transaction. One `SaveChanges` would let EF order the insert before the update; the spec's order (T13-10) is update, then insert.
4. **The operator's close and expire stay Open only in T13a.** The close of a Paused negotiation is T13b's (plan §2); in T13a the operator gets the generic refusal on Paused and Agreed.
5. **T13-04 and T13-06, the parts that need complete or reopen**, are left to T13b; T13-06 checks the reopen route is not there yet.
6. **The removal against an accept on a single item, on PostgreSQL (T13-20):** the removal read the listing before the reservation moved its version, so its claim gets the engine's 409, and a retry removes it. On a repeatable listing it waits and then removes. Spec §13 says the removal "waits, then leaves the Agreed negotiation"; that holds for a removal that reads after the accept.
7. **T13-11's loser** may get row 3 (its negotiation was paused before its own accept's pre-check read it) rather than row 5; both say the item was agreed elsewhere, and the test accepts either.
8. **Eight new tests passed before the code** (above): they pin behaviour that stays.
9. **The rule-5 hooks** are the harness's `WithAcceptHooks`. `EngineSave_StoppedAsATransactionCollision_…` raises its fault at the accept's commit moment, not before its first write: a fault before the transaction begins would not be a save that PostgreSQL stopped, and at the commit the roll back is seen to leave nothing.
10. **No test adds a check of the lock's relation** among the moved PostgreSQL tests: none of them depends on which row the other request waits at. The comments that named the row were corrected where the accept now holds the listing or the negotiation first.

## Spec errata, for T13's closing pull request

The spec is not changed in this pull request. Its closing pull request corrects:

1. **§13, the row "Accept and the owner's removal"** says the removal waits. On a single item, a removal that read the listing before the accept gets the engine's 409: the accept moves the listing's version (it reserves the item), and §8 keeps the removal's claim at the version it read. A retry removes the listing and leaves the Agreed negotiation and its holding reservation. Only a removal that reads the listing after the accept, or one on a repeatable listing, waits and then removes it. (Departure 6.)
2. **T13-11** says the loser gets row 5 each round. It may get row 3: when the winner commits before the loser's pre-check reads its negotiation, that negotiation is already Paused, and §4.2's pre-check answers row 3 first. Both say the item was agreed elsewhere. (Departure 7.)

## Not done in T13a

The README and the Postman collections (T13c). Complete, reopen, the pause-limit task and its setting's routes and screen, the operator's close of a Paused negotiation and the refused cancel of a frozen offer, and T13-22 to T13-28, T13-32 and T13-34's setting and edit parts (T13b).
