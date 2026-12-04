# T13b: complete, reopen, the pause limit and the console

| Field | Value |
|-------|-------|
| Scope | T13b of the T13 implementation plan (`docs/plans/2026-12-03__devplan__plan__t13-agreed-state.md` §4): spec §7, §9, §11.1, §11.2, §11.4, §12 rows 7, 8, 10 and 11, §16.3 (the browser tests' row), §17; tests T13-22 to T13-28, T13-32, T13-34 (the setting's and the edit's parts), and the parts of T13-04 and T13-06 that T13a left for complete and reopen. T13c follows: the callers outside the engine's code. |
| Branch | `claude/t13b-complete-reopen-pause-limit` from `main` at `6ab7ac4`, pull request #121 |
| Date | 2026-12-03 |
| Review | One independent, adversarial reviewer, who did not write the code: **merge after fixes** at `773e218` (one should-fix, five nits), fixed in the commits up to `5d5b7a4`; the re-check at `5d5b7a4`: **merge**, no new finding. Section "The review" |

## What was built

| Change | Where |
|--------|-------|
| `POST /artifacts/{id}/complete` (`CompleteArtifact`) and `POST /artifacts/{id}/reopen` (`ReopenArtifact`), owner only, no `If-Match`, beside pause and resume. Checks in this order: sign-in (401); the caller's listing, not removed (404); Reserved (409 rows 7 and 8 with the status, on the read copy). Then one engine transaction: the claim on the listing row at the version read and while Reserved (no match → the engine's 409, nothing written), then the move, then the listing's save. 200 with the listing and its `ETag` | `ArtifactEndpoints.cs` (`ReservedMoveAsync`, `CompleteArtifact`, `ReopenArtifact`, `NotCompletable`, `NotReopenable`), `ListingClaims.ForOwnerReservedMoveAsync`, `ArtifactRepository.ClaimReservedForOwnerAsync` |
| Complete (spec §7.2): the Paused, not deleted negotiations read, then ended by ID on `Status = Paused`, lapsed → Expired, then the rest → Closed, `PausedAt` kept; the IDs now Expired or Closed and not deleted read again, and their open offers cancelled; `Artifact.Complete`. The reservation and the Agreed negotiation are not touched | `NegotiationRepository.EndPausedOfListingAsync`, `OfferRepository.CancelOpenOffersOfNegotiationsAsync` |
| Reopen (spec §7.3): the holding reservation released (`ReleasedAt` = now); the pause limit read once; three statements on the Paused IDs read, each on `Status = Paused`: lapsed → Expired; `PausedAt` at or before now minus the limit, or null → Closed; the rest → Open, `PausedAt` cleared, frozen offers unchanged; the ended ones' open offers cancelled; `Artifact.Reopen` | `ListingReservationRepository.ReleaseHoldingAsync`, `NegotiationRepository.ResumePausedOfListingAsync` |
| The pause-limit pass (spec §9.2, points 3, 4, 6): the setting read once; the due rows (Paused, not deleted, and lapsed, or paused at or before now minus the limit, or with no `PausedAt`) read in order of ID, 100 at a time, each read after the last ID seen, until a read returns none; each in its own transaction, one conditional write by ID that holds the due condition (lapsed → Expired, otherwise Closed, `Version + 1`, `UpdatedAt`, `PausedAt` kept), then its open offers cancelled; a write that matches nothing is skipped, with no line; a fault rolls that row back and goes to the caller. It never takes the listing row | `src/Dealoware.Api/Negotiations/NegotiationPauseLimitPass.cs` (new) |
| The task (spec §9.2, points 1, 2, 5): a pass at start, then every 60 seconds; off when `DEALOWARE_PAUSE_LIMIT_DISABLED` is `true` (trimmed, any case), as the refill's setting is read; one Information line `Pause limit: {n} negotiations ended`; at most two Error lines a pass, `Pause limit failed: {Type}` and `Pause limit: {n} negotiations failed ({types})`, the type only. Registered beside the search refill. The test project sets the setting for its run | `NegotiationPauseLimitService.cs` (new), `Program.cs`, `tests/Dealoware.Api.Tests/TestCollection.cs` |
| The pause-limit setting in the console (spec §11.4): `GET` and `PATCH /admin/api/settings/engine/pause-limit` (`AdminGetPauseLimit`, `AdminPatchPauseLimit`), on the listing limit's code, now shared by both: Core owner, `If-Match`, 428, 409 when stale, the claim inside the transaction, one `entity_edit` audit row of type `EngineSetting`; a value that is not a whole JSON number from 1 to 90 → 400 under `fields.value` with the spec's sentence. The read shows the days in force (7 for a bad stored value) | `AdminEngineSettingsEndpoints.cs`, `AdminEditEndpoints.TryPauseLimit`, `AdminReadProjection.PauseLimitSetting`, `AdminEditCopy.PauseLimitInvalid`, `EngineSetting.PauseLimitText` |
| S-E1 gains a second row, the pause limit, edited in place beside the listing limit: each row is a record of its own (`#record`, as built, and `#record-pause`, whose parts' ids end in `-pause`), with its own edit token, Edit (the pause limit's named "Edit pause limit"), PATCH, errors and dialogs; the value in days; the spec's hint under its input. With the row missing, S-E1 says the default of 7 days is in use and offers no change of it | `AdminEngineSettingsPage.cs`, `AdminEditPage.cs` (`Plan.PauseLimit`, `Plan.Suffix`, `PauseLimitSetting`; the record's ids take the suffix), `AdminConsoleCopy.cs` |
| The console's edit script drives every record of a page: `#record`, and each element with `data-record-suffix`, whose parts it finds by their suffixed ids. One record is in edit mode at a time (the others' Edit buttons are hidden meanwhile); its history entry and its note after a save name the record, so the page says "Changes saved." and puts the focus at that record's Edit | `AdminAssets/console-edit.js` |
| E7 close takes Open or Paused, not lapsed; E8 expire and E6 the end time stay Open only; Agreed refused with the generic refusal. The close of a Paused negotiation cancels its frozen offers and keeps `PausedAt`; its claim is unchanged (it holds the status read). The page offers Close on a Paused negotiation, nothing on an Agreed one | `AdminEditEndpoints.PatchNegotiation`, `AdminEditPage.For` |
| E12: an offer whose negotiation is Paused is refused (`Refuse`); the cancel's transaction claims the negotiation while `Status = Open` and not soft-deleted (spec §2), then the offer (R6), so a pause or a soft delete between the read and the write makes it lose with 409. The offer's page offers no Cancel on a frozen offer | `AdminEditEndpoints.PatchOffer`, `AdminListPages.DetailPageAsync`, `AdminEditPage.For` |
| The delete screen counts Paused as live: `identity.isOpen` is true for Paused, a new `identity.isPaused`, `cascade.openNegotiations` counts Open and Paused. The confirm's words: a Paused negotiation is named as paused; a participant's warning says "open or paused" | `AdminDeleteEndpoints.cs`, `AdminDeleteCopy.cs`, `AdminDeletePage.cs`, `AdminAssets/console-delete.js` |
| Browser tests: the pause limit edited and saved on S-E1, beside the listing limit; Close on the seeded Paused negotiation, nothing on the Agreed one, no Cancel on the frozen offer; the delete warning's words. The harness turns the task off for the app it starts (departure 1) | `e2e/console/engine-settings.spec.ts`, `edit.spec.ts`, `delete.spec.ts`, `e2e/signed-out/harness.sh` |

## Tests written first

The new tests were committed first (`cd5d33b`) on a compile surface whose pass threw and whose routes were not mapped: `NegotiationDealCompleteReopenTests`, `NegotiationDealPauseLimitTests`, `NegotiationDealAdminTests.Console.cs` (a partial of `NegotiationDealAdminTests`), and the helpers in `NegotiationDealHelper.Owner.cs`. On that commit, on SQLite, the three classes ran 85 tests: 44 failed, 22 skipped (PostgreSQL only), 19 passed.

The 19 that passed pin what stays or the surface:

- 9 are T13a's T13-33 tests in the same class.
- T13-28: the `IsDisabled` theory (7 cases), the constants, and a host with the setting `true` running no pass.
- T13-25's domain read (a missing row or a bad value gives 7), already in `EngineSetting`.
- T13-32: the list filters (T13a), the refusals on Agreed and of a lapsed close, expire and end time on Paused (the console refused every non-Open status before T13b), and the soft deletes as built.

When the code first ran them, one new test was wrong, not the code: T13-23's main test started two more negotiations after the accept, which a Reserved listing refuses. They are now started before the accept (`SceneAsync(extra: 2)`), with every assertion kept (`a51cc52`).

## Existing tests changed (spec §17.2)

Every assertion of every changed test stays.

| Class | Test | Change |
|-------|------|--------|
| `AdminRouteTable` | the route table | Two new rows: the pause limit's `GET` and `PATCH` |
| `AdminRouteDenialTests` (`Checks.cs`) | `TdAdm005_TdAdm141_AWriteWithBadOrForbiddenValues_…` | The write to either setting gets that setting's real edit token (it named the listing limit's only) |
| `AdminEngineSettingsTests` | `S_E1_TheEngineSettingsPage_ShowsTheLimit_…` | The one hidden edit part and the one `data-key` are checked on the listing limit's part of the page (`ListingLimitPart`), since the pause limit's record follows it |
| `AdminEngineSettingsTests` | `S_E1_WithTheSettingRowMissing_…` | No `edit-button` and no `console-edit.js` in the listing limit's part, and no `id="edit-button"` anywhere: the pause limit's record, still editable, has its own Edit and loads the script |
| `AdminEditPageTests` | `EditScript_KeepsToTheHouseRules` | Assertions added, none changed: a further record's history entries name it (`{ dwNote: note, dwRecord: suffix }`, `{ dwEdit: true, dwRecord: suffix }`); the first record's stay `{ dwNote: note }` and `{ dwEdit: true }`, so a single-record page's entries are as before (`edit.spec.ts` checks `{ dwEdit: true }` exactly) |
| `AdminDeletePageTests` | the copy's placeholders | The new `pausedMany` key has its one count placeholder |
| `e2e/console/engine-settings.spec.ts` | the listing limit's three tests | `.details .view` is `#record .details .view`: S-E1 has two values now. The first test also checks that the listing limit's edit-mode entry is `{ dwEdit: true }` (added) |
| `e2e/console/delete.spec.ts` | the participant's delete (`:296`) | The warning reads "1 of these negotiations is open or paused." (spec §11.2: "the confirm's wording is brought in line") |
| `NegotiationDealHelper`, `NegotiationDealAdminTests` | the class declarations | `partial`, for the new files beside them |

## Tests run

| Run | Where | Result |
|-------|-------|--------|
| The new classes, first run (`cd5d33b`) | SQLite | 85: 19 passed, 44 failed, 22 skipped |
| `NegotiationDeal*`, `AdminEngineSettings*`, `AdminReturnPath*`, `AdminDeletePage*` (`e129671`) | SQLite | 306: 265 passed, 41 skipped (PostgreSQL only), 0 failed |
| The whole suite (`a122c73`) | SQLite | 3,885: 3,699 passed, 178 skipped (PostgreSQL only), 8 failed: the 6 of this machine that fail the same way without this change (the 4 Postman bash tests, `/bin/chmod`; `AdminAuditPostgres`, needs `DB_HOST`; `AdminTotpTests.SecSc6_NewServiceInstanceKeepsFactorLock`), and 2 route-table checks that the new page had not been added to (S-E1's address count, the signed-out walk's list), fixed in the next commit |
| `AdminRouteDenialTests`, after that fix | SQLite | 235 passed |
| `NegotiationDeal*` and every `Admin*` class, after S-E1 edits both rows and the claim skips soft-deleted negotiations | SQLite | 1,865: 1,812 passed, 51 skipped (PostgreSQL only), 2 failed, both of this machine (`AdminTotpTests.SecSc6`, `AdminAuditPostgres`) |
| `NegotiationDeal*`, every `Admin*` and every `Listing*` class, after the review's fixes (`3aedc07` to `81836dd`) | SQLite | 2,717: 2,560 passed, 155 skipped (PostgreSQL only), 2 failed, both of this machine (`AdminTotpTests.SecSc6`, `AdminAuditPostgres`) |
| CI on the pull request, head `df185ab` (runs 47248322900 and 47248322887) | GitHub | All 9 checks pass. Build & Test, SQLite (`test-results.trx`): 3,878: 3,700 passed, 178 skipped (PostgreSQL only), 0 failed. PostgreSQL Sec Tests (`postgres-sec-results.trx`): 1,549: 1,547 passed, 2 skipped, 0 failed. Admin UI headless, each of chromium, firefox and webkit: 228 passed, 0 failed, 0 flaky, 0 skipped (bootstrap 30, console 104, enrol 25, reset 28, sign-in 41). The two heads before it failed only in the browser jobs: a test title whose apostrophes ended its string (`4e22eb3` fixed it), then the single-record page's history entry gaining `dwRecord` (`df185ab` keeps it `{ dwEdit: true }`) |

## The review

One independent, adversarial reviewer read the spec, the plan, the architecture step, T13a's and the documents' records and this record, compared the whole diff with them, and ran the three new classes on SQLite (86: 64 passed, 22 skipped, PostgreSQL only). It changed nothing. CI on `773e218`: all 9 checks pass.

### The plan's review list (§4), item by item

| Item | Judgement |
|------|-----------|
| Complete and reopen take the listing first | Holds: the listing claim is the transaction's first statement |
| They change only Paused negotiations and leave one ended meanwhile as it is | Holds for the status; finding 2 for the offers |
| Reopen's three outcomes follow "end time wins", then the limit | Holds: expire, then close at or before the cutoff (or with no `PausedAt`), then resume; the limit read once |
| A reopened deal stays Agreed with its grants | Holds (T13-23) |
| The task never takes the listing row | Holds |
| It ends each negotiation once against every other writer | Holds: every write is conditional on Paused, not deleted and still due; T13-27 on PostgreSQL, both orders |
| It tries each due row at most once a pass and always ends | Holds: the keyset key is set before the rows are processed and grows strictly; the order and the comparison both run in the database |
| At most two Error lines, the type only | Holds (findings 3 and 5) |
| Off in the test run | Holds (`TestCollection.cs`, T13-28) |
| The setting's range, audit and refusals follow the listing limit's | Holds: the same code; 1 to 90, the 400 under `fields.value`, 428, 409, one `entity_edit` row |
| The operator cannot change an Agreed negotiation or a frozen offer | Holds |
| The browser tests pass | Holds |

It also found the lock order free of cycles, the PostgreSQL-only tests (T13-24, T13-27, T13-25's claim, T13-32) able to observe what they claim, no existing assertion weakened, the departures acceptable, and nothing private.

### Findings

| # | Severity | Finding | How it was closed |
|---|----------|---------|-------------------|
| 1 | Should fix | The console's edit script stopped when the page had no `#record`; with the listing-limit row missing, S-E1 still showed the pause limit, but its Edit stayed hidden | The script starts from `#record` if present, then every `[data-record-suffix]`, and stops only when neither exists; single-record pages keep exactly `{ dwEdit: true }` and `{ dwNote }`. A browser test removes the listing-limit row, edits the pause limit and restores the row |
| 2 | Nit | Complete and reopen cancelled the open offers of a negotiation another writer had ended meanwhile (against §7.2 step 3), and a remark said the opposite | The listing's Paused, not-deleted negotiations are locked first, then read: only the ones these statements end are reported, and only their offers are cancelled. Two PostgreSQL tests, one for complete and one for reopen, in which another writer expires the negotiation first: its offer is left as it was |
| 3 | Nit | A pass that ended some negotiations and then failed to read lost its Information line (§9.2.5) | The pass reports each ended negotiation as it goes; the service writes the line on a normal end, a cancellation and a fault. New test |
| 4 | Nit | A row's `OperationCanceledException` not asked for by the pass ended the whole pass | Counted as that row's fault. New test |
| 5 | Nit, older than this change | EF Core's own Error lines accompany a faulting row each pass (the search refill does the same) | Recorded under "Not done"; logging unchanged |
| 6 | Nit, optional | A browser test closes the seeded Paused negotiation, so it cannot be re-run on the same seed | Left as it is |

### The re-check

At `5d5b7a4` the reviewer checked each fix in the code: findings 1 to 4 fixed, 5 recorded, 6 left by choice; nothing else changed or weakened (two test helpers gained optional parameters whose defaults keep the old behaviour); nothing private. On SQLite the two changed classes ran 51: 33 passed, 18 skipped, 0 failed. **Verdict: merge.** CI on `5d5b7a4`: all 9 checks pass.

## Departures, recorded

1. **The browser tests' harness turns the task off** (`DEALOWARE_PAUSE_LIMIT_DISABLED=true` in `e2e/signed-out/harness.sh`). The console's seed writes its rows at fixed times (`BASE`, 20 November 2026), so a running task would close the seeded Paused negotiation within a minute, and the lists' and the edit tests' expectations would depend on timing. The task is proven by the .NET tests (T13-26 to T13-28).
2. **The pass's keyset read uses `Guid.CompareTo` in LINQ** (`Id > last`), which EF translates on both databases. The order is each database's own order of the ID; the pass only needs one fixed order.
3. **The reopen's resume statement also requires not lapsed and `PausedAt` after the cutoff**, not only "otherwise". Inside the reopen's transaction nothing can make a row Paused again between the three statements, so this changes no outcome; it keeps the third statement safe on its own.
4. **`EngineSetting.PauseLimitText`** is new in the domain, beside `ListingLimitText`, so the setting is stored as plain digits.

A first build put the pause limit's edit on a page of its own and left the offer cancel's claim without `DeletedAt`; both were brought in line with spec §11.4 and §2 in this pull request (S-E1 edits both rows; the claim skips soft-deleted negotiations, with `T13_32_AnOfferCancel_WhoseNegotiationIsSoftDeletedAfterItsRead_Loses409_NothingWritten`, which failed before the condition).

## Not done

- No spec change. T13a's errata (its record, "Spec errata") wait for T13's closing pull request.
- T13c's callers outside the engine (the plan's §5).
- A note for later, not caused by this change: when a row's write faults, EF Core's own loggers (`Microsoft.EntityFrameworkCore.Database.Command`'s `CommandError`, and `QueryIterationFailed` for a read) write their own Error lines, with the exception, beside the pass's two; with a row that faults every time, that is every 60 seconds. The search refill's task has the same pattern. The logging configuration is not changed here.
- The same report-only-what-was-ended question in T13a's `ExpireLapsedOthersOnListingAsync` (the accept's expiry of lapsed others): it re-reads the IDs now Expired, which on PostgreSQL could include one another writer expired first. Not changed here (T13a's code); for the closing pull request to weigh.
