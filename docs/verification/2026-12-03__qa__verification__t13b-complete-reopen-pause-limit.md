# T13b: complete, reopen, the pause limit and the console

| Field | Value |
|-------|-------|
| Scope | T13b of the T13 implementation plan (`docs/plans/2026-12-03__devplan__plan__t13-agreed-state.md` §4): spec §7, §9, §11.1, §11.2, §11.4, §12 rows 7, 8, 10 and 11, §16.3 (the browser tests' row), §17; tests T13-22 to T13-28, T13-32, T13-34 (the setting's and the edit's parts), and the parts of T13-04 and T13-06 that T13a left for complete and reopen. T13c follows: the callers outside the engine's code. |
| Branch | `claude/t13b-complete-reopen-pause-limit` from `main` at `6ab7ac4`, pull request #121 |
| Date | 2026-12-03 |
| Review | Written separately, by a reviewer who did not write the code |

## What was built

| Change | Where |
|--------|-------|
| `POST /artifacts/{id}/complete` (`CompleteArtifact`) and `POST /artifacts/{id}/reopen` (`ReopenArtifact`), owner only, no `If-Match`, beside pause and resume. Checks in this order: sign-in (401); the caller's listing, not removed (404); Reserved (409 rows 7 and 8 with the status, on the read copy). Then one engine transaction: the claim on the listing row at the version read and while Reserved (no match → the engine's 409, nothing written), then the move, then the listing's save. 200 with the listing and its `ETag` | `ArtifactEndpoints.cs` (`ReservedMoveAsync`, `CompleteArtifact`, `ReopenArtifact`, `NotCompletable`, `NotReopenable`), `ListingClaims.ForOwnerReservedMoveAsync`, `ArtifactRepository.ClaimReservedForOwnerAsync` |
| Complete (spec §7.2): the Paused, not deleted negotiations read, then ended by ID on `Status = Paused`, lapsed → Expired, then the rest → Closed, `PausedAt` kept; the IDs now Expired or Closed and not deleted read again, and their open offers cancelled; `Artifact.Complete`. The reservation and the Agreed negotiation are not touched | `NegotiationRepository.EndPausedOfListingAsync`, `OfferRepository.CancelOpenOffersOfNegotiationsAsync` |
| Reopen (spec §7.3): the holding reservation released (`ReleasedAt` = now); the pause limit read once; three statements on the Paused IDs read, each on `Status = Paused`: lapsed → Expired; `PausedAt` at or before now minus the limit, or null → Closed; the rest → Open, `PausedAt` cleared, frozen offers unchanged; the ended ones' open offers cancelled; `Artifact.Reopen` | `ListingReservationRepository.ReleaseHoldingAsync`, `NegotiationRepository.ResumePausedOfListingAsync` |
| The pause-limit pass (spec §9.2, points 3, 4, 6): the setting read once; the due rows (Paused, not deleted, and lapsed, or paused at or before now minus the limit, or with no `PausedAt`) read in order of ID, 100 at a time, each read after the last ID seen, until a read returns none; each in its own transaction, one conditional write by ID that holds the due condition (lapsed → Expired, otherwise Closed, `Version + 1`, `UpdatedAt`, `PausedAt` kept), then its open offers cancelled; a write that matches nothing is skipped, with no line; a fault rolls that row back and goes to the caller. It never takes the listing row | `src/Dealoware.Api/Negotiations/NegotiationPauseLimitPass.cs` (new) |
| The task (spec §9.2, points 1, 2, 5): a pass at start, then every 60 seconds; off when `DEALOWARE_PAUSE_LIMIT_DISABLED` is `true` (trimmed, any case), as the refill's setting is read; one Information line `Pause limit: {n} negotiations ended`; at most two Error lines a pass, `Pause limit failed: {Type}` and `Pause limit: {n} negotiations failed ({types})`, the type only. Registered beside the search refill. The test project sets the setting for its run | `NegotiationPauseLimitService.cs` (new), `Program.cs`, `tests/Dealoware.Api.Tests/TestCollection.cs` |
| The pause-limit setting in the console (spec §11.4): `GET` and `PATCH /admin/api/settings/engine/pause-limit` (`AdminGetPauseLimit`, `AdminPatchPauseLimit`), on the listing limit's code, now shared by both: Core owner, `If-Match`, 428, 409 when stale, the claim inside the transaction, one `entity_edit` audit row of type `EngineSetting`; a value that is not a whole JSON number from 1 to 90 → 400 under `fields.value` with the spec's sentence. The read shows the days in force (7 for a bad stored value) | `AdminEngineSettingsEndpoints.cs`, `AdminEditEndpoints.TryPauseLimit`, `AdminReadProjection.PauseLimitSetting`, `AdminEditCopy.PauseLimitInvalid`, `EngineSetting.PauseLimitText` |
| S-E1 gains a second row, read only: "Pause limit", the value in days, the spec's hint, and a link "Change the pause limit" to the setting's own page, `/admin/settings/engine/pause-limit`, in the same edit pattern as S-E1's listing limit (departure 1). With the row missing, both pages say the default of 7 days is in use and offer no change. The new page is a return path after sign-in, as S-E1 is | `AdminEngineSettingsPage.cs`, `AdminEditPage.cs` (`Plan.PauseLimit`, `PauseLimitSetting`), `AdminConsoleCopy.cs`, `AdminSignedInPage.PauseLimitSetting`, `AdminConsolePages.cs`, `AdminReturnPath.cs` |
| E7 close takes Open or Paused, not lapsed; E8 expire and E6 the end time stay Open only; Agreed refused with the generic refusal. The close of a Paused negotiation cancels its frozen offers and keeps `PausedAt`; its claim is unchanged (it holds the status read). The page offers Close on a Paused negotiation, nothing on an Agreed one | `AdminEditEndpoints.PatchNegotiation`, `AdminEditPage.For` |
| E12: an offer whose negotiation is Paused is refused (`Refuse`); the cancel's transaction claims the negotiation while `Status = Open`, then the offer (R6), so a pause between the read and the write makes it lose with 409. The offer's page offers no Cancel on a frozen offer | `AdminEditEndpoints.PatchOffer`, `AdminListPages.DetailPageAsync`, `AdminEditPage.For` |
| The delete screen counts Paused as live: `identity.isOpen` is true for Paused, a new `identity.isPaused`, `cascade.openNegotiations` counts Open and Paused. The confirm's words: a Paused negotiation is named as paused; a participant's warning says "open or paused" | `AdminDeleteEndpoints.cs`, `AdminDeleteCopy.cs`, `AdminDeletePage.cs`, `AdminAssets/console-delete.js` |
| Browser tests: the pause limit on S-E1 and its page saved; Close on the seeded Paused negotiation, nothing on the Agreed one, no Cancel on the frozen offer; the delete warning's words. The harness turns the task off for the app it starts (departure 3) | `e2e/console/engine-settings.spec.ts`, `edit.spec.ts`, `delete.spec.ts`, `e2e/signed-out/harness.sh` |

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
| `AdminRouteTable` | the route table | Three new rows: the pause limit's page (S-E1), and its `GET` and `PATCH` |
| `AdminRouteDenialTests` | `TdAdmUiNaX01_EveryPageIsOneSpecScreen_…` | S-E1 is two addresses, the engine settings and the pause limit's page under it (S-B6 stays four, every other screen one) |
| `e2e/console/signed-out-walk.spec.ts` | `SIGNED_IN_PAGES` (held to the table by `TdAdm131_TheSignedOutBrowserWalk_…`) | The pause limit's page is walked signed out |
| `AdminRouteDenialTests` (`Checks.cs`) | `TdAdm005_TdAdm141_AWriteWithBadOrForbiddenValues_…` | The write to either setting gets that setting's real edit token (it named the listing limit's only) |
| `AdminReturnPathTests` | `T10_TheEngineSettingsPage_IsOnTheList_AsOneExactPath` | Three new cases: the pause limit's page, exactly and with a query, and its API (not a return path) |
| `AdminDeletePageTests` | the copy's placeholders | The new `pausedMany` key has its one count placeholder |
| `e2e/console/delete.spec.ts` | the participant's delete (`:296`) | The warning reads "1 of these negotiations is open or paused." (spec §11.2: "the confirm's wording is brought in line") |
| `NegotiationDealHelper`, `NegotiationDealAdminTests` | the class declarations | `partial`, for the new files beside them |

## Tests run

| Run | Where | Result |
|-------|-------|--------|
| The new classes, first run (`cd5d33b`) | SQLite | 85: 19 passed, 44 failed, 22 skipped |
| `NegotiationDeal*`, `AdminEngineSettings*`, `AdminReturnPath*`, `AdminDeletePage*` (`e129671`) | SQLite | 306: 265 passed, 41 skipped (PostgreSQL only), 0 failed |
| The whole suite (`a122c73`) | SQLite | 3,885: 3,699 passed, 178 skipped (PostgreSQL only), 8 failed: the 6 of this machine that fail the same way without this change (the 4 Postman bash tests, `/bin/chmod`; `AdminAuditPostgres`, needs `DB_HOST`; `AdminTotpTests.SecSc6_NewServiceInstanceKeepsFactorLock`), and 2 route-table checks that the new page had not been added to (S-E1's address count, the signed-out walk's list), fixed in the next commit |
| `AdminRouteDenialTests`, after that fix | SQLite | 235 passed |
| CI on the pull request | GitHub | CI_RESULT |

## Departures, recorded

1. **The pause limit is changed on its own page.** Spec §11.4 says S-E1 "gains a second row". The console's edit script (`console-edit.js`) works on one record a page, with fixed element IDs, and S-E1's record is the listing limit. So S-E1 shows the pause limit as a read-only row (the days, the hint, a link), and `/admin/settings/engine/pause-limit` edits it in the same pattern: the same edit token, PATCH, error under the field, "Changes saved." and audit. T13-34's "the pause-limit row on S-E1 saved" is proven on that page. The owner may prefer one page with two edit forms, which needs the edit script to handle two records.
2. **The operator's offer cancel claims its negotiation while `Status = Open` with no `DeletedAt` condition.** Spec §11.2 names only the status. A soft-deleted negotiation's offers keep today's behaviour.
3. **The browser tests' harness turns the task off** (`DEALOWARE_PAUSE_LIMIT_DISABLED=true` in `e2e/signed-out/harness.sh`). The console's seed writes its rows at fixed times (`BASE`, 20 November 2026), so a running task would close the seeded Paused negotiation within a minute, and the lists' and the edit tests' expectations would depend on timing. The task is proven by the .NET tests (T13-26 to T13-28).
4. **The pass's keyset read uses `Guid.CompareTo` in LINQ** (`Id > last`), which EF translates on both databases. The order is each database's own order of the ID; the pass only needs one fixed order.
5. **The reopen's resume statement also requires not lapsed and `PausedAt` after the cutoff**, not only "otherwise". Inside the reopen's transaction nothing can make a row Paused again between the three statements, so this changes no outcome; it keeps the third statement safe on its own.
6. **`EngineSetting.PauseLimitText`** is new in the domain, beside `ListingLimitText`, so the setting is stored as plain digits.

## Not done

- No spec change. T13a's errata (its record, "Spec errata") wait for T13's closing pull request.
- T13c's callers outside the engine (the plan's §5).

## Open questions for the owner

1. **One page or two for the engine settings** (departure 1). Keep the pause limit's own page, or extend the edit script so S-E1 edits both rows in place?
