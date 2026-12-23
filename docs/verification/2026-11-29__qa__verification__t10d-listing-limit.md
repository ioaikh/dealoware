# T10d: the listing limit, the engine settings table, and the admin setting and override

| Field | Value |
|-------|-------|
| Scope | T10d of the T10 implementation plan, section 5: spec §7, §8 (with §7.5), §9.4 (the create's refusal), §10 and §10.1 (the T10d rows), §11.3 (the create row); tests T10-23 to T10-28, T10-36, T10-38, T10-39, T10-41 and T10-42 |
| Branch and head | `claude/t10d-listing-limit` at `b3ef31c`, from `main` at `fc5718c` (pull request #94, draft). It merges cleanly. |
| Date | 2026-11-29 |
| Review | Three independent, adversarial lenses (the limit and its transactions; the admin console; data, migration and lists), then a verifier who re-checked every finding. None of them took part in writing the change. |
| Result | **Fix first, then merge.** No blocker. Two should-fix items open, twelve nits. Merging ahead of T10b and T10c needs the owner's recorded OK (below). |

## What was built

| Plan item | Where |
|-----------|-------|
| The setting: key `listing-limit`, default 100, bounds 1 to 10,000; a stored value that is not a limit reads as 100 | `src/Dealoware.Domain/Settings/EngineSetting.cs` |
| The `EngineSettings` table, unique index on `Key`, `Version` as concurrency token, the seeded row | `EngineSettingEntityConfiguration.cs`, migration `20261128000400_EngineSettingsAndListingLimit`, model snapshot |
| `Participants.ListingLimitOverride`, nullable, no default | `Participant.cs`, `ParticipantEntityConfiguration.cs`, the same migration |
| The create in one transaction: claim the owner's row (401 if it matches nothing), read the override and the setting, count, store or refuse with 409 | `ArtifactEndpoints.cs`, `ParticipantRepository.cs`, `ArtifactRepository.cs`, `EngineSettingRepository.cs` |
| Two field classes, Core owner only | `FieldClass.cs`, `FieldPolicy.cs` |
| `GET` and `PATCH /admin/api/settings/engine/listing-limit`, in the admin edit pattern with its own token type and one audit row | `AdminEngineSettingsEndpoints.cs`, `AdminEditToken.cs`; helpers of `AdminEditEndpoints.cs` made internal |
| Screen S-E1 and its nav entry; the override on the participant's detail and edit page | `AdminEngineSettingsPage.cs`, `AdminSignedInPage.cs`, `AdminEditPage.cs`, `AdminReadProjection.cs`, `console-edit.js` |
| The audit viewer offers `EngineSetting`, linked to S-E1 | `AdminAuditPages.cs` |
| The grants list, the database check's two lists, the SQLite time-column list | `DatabaseTableGrants.cs`, `DatabaseCheck.cs`, `SqliteDateTimeOffsetRewrite.cs` |
| The owner's guide subsection "The listing limit", inside §8; nothing renumbered | `docs/product/2026-11-26__product__guide__core-admin-console.md` |
| The PostgreSQL job also runs `AdminEngineSettingsTests` | `.github/workflows/ci.yml` |

## What was checked

**The limit and its transactions.**
- PostgreSQL statement logging of one create: begin (read committed), the claim on the participant row, the override, the setting, the count, the inserts, commit. The three reads share the claim's transaction.
- In the logged T10-36 round, the second create waited on the claim until the first committed, then counted it and answered 409.
- Probes (deleted afterwards): 2 creates for 1 free place and 6 for 2, eight rounds each, on both databases. Exactly the free places were taken; every other reply was 409.
- The count is not removed and not Completed (spec §7.1). Removed is never stored as a status.
- A deactivation holding the row: the waiting create answers 401, nothing stored. An override change holding the row: the waiting create uses the new limit.
- No deadlock path: the create waits only at its claim; the admin edit and delete claim the participant row first; a T10a start and a create do not wait on each other.
- The claim sets `Version` to itself, so an admin edit token read before a create stays valid.
- The 409 body is exactly `{error}` with the spec's sentence.

**The admin console.**
- The new routes are rows of the route table, so the session, cross-site, 405, no-store and wrong-address checks cover them (but see finding 2).
- S-E1 has no inline script, style or handler; the browser suites assert no CSP messages.
- The change runs the admin edit's order: owner, `If-Match` (428), keys and policy, value rule, token (409). Claim and audit row are stored together or not at all. A refused, stale, no-change or failed-audit write leaves no audit row.
- The setting's token is typed `engine-setting`, so a participant's token cannot match it.
- The override is on the participant's detail only: not in list rows, `/profile`, `/artifacts`, `/negotiations` or the create answer. A participant cannot set it.
- 0, `"5"`, 1.5 and `true` are refused for the override; the domain setter refuses out-of-range values too.
- The browser test `engine-settings.spec.ts` passes in all three browsers.

**Data, migration and lists.**
- Up only adds: the nullable column, the table, its unique index (on the new table), and the seed row by one plain `INSERT`. The release check passed in CI; T10-39 pins four operations per provider. `BaselineSchema` and the baseline lists are unchanged.
- The seed row matches `HasData` and the snapshot.
- `UpdatedAt` as `string` in the snapshot is EF's own output: EF's scaffolder, run against the branch's snapshot, gave an empty migration. Changing it to `DateTimeOffset?` makes the SQLite pending-changes test fail. PostgreSQL gets `timestamp with time zone` from the migration.
- All four lists name the table in sorted place; their tests and the PostgreSQL logins test pass. The logins test now allows the one seeded row and still asserts every other table empty.
- The restore test compares this table by its count of uncut rows and its known records, so it passes with the seeded row.
- The upgrade rehearsal from release-7 and the new-database rehearsal passed.

**Public safety.** The added lines hold no email address but the existing `example.test` placeholder, no local path, no LAN address and no secret.

## Findings

| # | Severity | Where | Finding | Fix | Status |
|---|----------|-------|---------|-----|--------|
| 1 | Should-fix | Plan §1 item 7 and §5; `ListingLimitTests.cs:221`; `ListingMigrationTests.cs:334` | No verification record on the branch. Two tests are skipped (T10-24's last clause, T10-41's last clause). T10b's pull request predates them, so nothing switches them on, and T10 could close with them unrun. | Commit this record. The later of T10b and T10c to merge removes both Skips, and its record says so. At T10's close (plan §6, item 2), check that no T10 test is still skipped. | **Fixed**: this record is committed, named for the day it was written. After the merge with `main` (`1cefeec`) both tests run, unskipped, through the real T10b and T10c calls (see "After the merge with main"). |
| 2 | Should-fix | `AdminRouteDenialTests.Checks.cs:385-387` | The check "a write with bad or forbidden values" (TdAdm005, TdAdm141) sends `If-Match: "0"` to the listing-limit PATCH. That fails the token shape (`AdminEditToken.cs:132`, `:185`), so the generic 400 comes at `AdminEditEndpoints.cs:725`, before the body is read. The PR's own test shows `"0"` gives the generic 400 whatever the body (`AdminEngineSettingsTests.cs:212`). The check passes without testing this route. | Fetch the real token for this row: when `row.Pattern == AdminEngineSettingsEndpoints.ListingLimitPath`, use `await ETagAsync(AdminEngineSettingsEndpoints.ListingLimitPath, session)`. The expected 400 stays, now from the key table. | **Fixed** as proposed: the check sends the setting's real token, so its 400 comes from the key table; it still checks that no probe value is repeated and that no row (now the settings table too) changed. |
| 3 | Nit | `EngineSetting.cs:83-84` | A stored override is used as stored. One of 0 or below, written by hand in the database, refuses every create ("your limit of 0 listings"). The setting has a fallback; the override has none. | `participantOverride is { } o && IsListingLimit(o) ? o : ListingLimitFrom(settingValue)`, with a theory over 0, -1 and 10001. | **Fixed** as proposed. Tests: `ListingLimitTests.T10_24_AStoredOverrideThatIsNotALimit_IsIgnored_TheSettingApplies` (0, -1, 10001 stored by hand: the create is refused naming the setting's 3) and a theory over `EngineSetting.ListingLimitFor`. |
| 4 | Nit | `ListingRaceLimitTests.cs` | No PostgreSQL test shows a waiting create answering 401 after a deactivation, or using a new override, and no test checks a committed create leaves the participant's `Version` and `UpdatedAt` alone (only after a fault, `:111`). | Two `[PostgresOnlyFact]` tests that hold the row with those updates; in the 201 tests, assert `Version` and `UpdatedAt` unchanged. | **Fixed**: `PostgresLive_ASuspensionHoldsTheParticipantRow_TheCreateWaits_Then401` and `PostgresLive_AnOverrideChangeHoldsTheParticipantRow_TheCreateWaits_ThenUsesTheNewLimit`; `ACommittedCreate_LeavesTheParticipantsVersionAndUpdatedAtAsTheyWere` (both databases), and the same check after the live 201 and 409 in `PostgresLive_TheFirstCreateHoldsTheRow_TheSecondWaits_Then409`. The participant is given a version and a time first, so a write moving either shows. |
| 5 | Nit | `ci.yml:141`; `ListingLimitTests.cs:18` | `ListingLimitTests` has its own PostgreSQL database, but the PostgreSQL job does not run it, so T10-23 and T10-24 run in CI on SQLite only. They pass on PostgreSQL locally. | Add `FullyQualifiedName~ListingLimitTests` to the filter. | **Fixed** as proposed. |
| 6 | Nit | `AdminEngineSettingsEndpoints.cs:132` | The audit row's "before" is the limit the stored text gives, not the stored text. After a hand edit to a value that is not a limit, the audit shows 100, and saving 100 writes a row where before equals after. | Record the stored text as "before", or add it when the two differ. | **Fixed**: before and after are both the value as stored, as text. Saving 100 over a hand-written `12abc` is a change with before `12abc` and after `100` (`AdminEngineSettingsTests.T10_25_TheAuditRowHoldsTheValueAsStored_BeforeAndAfter`). |
| 7 | Nit | `AdminReturnPath.cs:21-28`, `:106-133` | S-E1 is not on the return-path list, so after a lapsed session the owner lands on Stats. Guide §12 says the console returns to the page asked for. | Add `/admin/settings/engine` as an exact path, with a row in `AdminReturnPathTests`; or one line in guide §12. | **Fixed** by code: an exact path on a new list of pages that are not lists, kept without any query. `AdminReturnPathTests` has the row and a theory (the page; with a query; below it; beside it; its API). |
| 8 | Nit | `EngineSettingRepository.cs:16-21`; `AdminEngineSettingsEndpoints.cs:80-81`, `:111-112`; `AdminEngineSettingsPage.cs:68-70` | The engine finds the row by key, the console by its fixed id. With the row missing, S-E1 shows 100 with no Edit button and no word why. | Use one handle in both. With no row, say that the default is in use. | **Fixed**: the console finds the row by its key, as the engine does, and the page uses the row's own id. With no row, S-E1 says "No listing limit setting is stored, so the default of 100 is in use." and offers no change; the read and the change are 404. Tests: `TheEngineAndTheConsole_FindTheSettingByItsKey` (a row under another id is read, changed and used by the next create) and `S_E1_WithTheSettingRowMissing_SaysTheDefaultIsInUse_AndOffersNoChange`. |
| 9 | Nit | `AdminConsoleCopy.cs:332-343`; guide line 19 | New owner-facing wording the spec does not fix. "Settings that apply to every participant" is not true for one with their own limit. The hint says "engine setting", the spec's error sentence "listing limit setting". | Reword (for example "Settings for the whole engine"), and get the project owner's wording OK. | **Fixed** in wording; the project owner's OK still needed (below). The lede is "Settings for the whole engine. ..."; the hint says the setting applies to a participant without a limit of their own; "listing limit setting" is used throughout, as in the spec's error sentence (the participant page shows "Uses the listing limit setting"). Guide line 19 and its subsection follow. |
| 10 | Nit | `AdminEditEndpoints.cs:34-41` | The class comment says a value of the wrong JSON type gets the generic 400. For `value` and `listingLimitOverride` it now gets the field sentence, as T10-25 and T10-26 require. | Name the exception in the comment. | **Fixed** as proposed. |
| 11 | Nit (process) | Plan line 9 and §1 item 1 | The plan builds and merges a, b, c, d in order. T10d was built before T10b passed and may merge before T10b and T10c. Its 409 sentence says "Remove one to add another", but the removal call comes with T10c. No effect in production: the release waits for every piece. | The owner's recorded OK for the order, or hold the merge until T10c has merged. | **Settled** by the coordinator's decision of 29 Nov 2026: T10d merges last, after T10b (#93) and T10c (#95), keeping the plan's order. No OK for another order is needed. |
| 12 | Nit (lowered from should-fix) | Spec T10-43 (line 695) | T10-43 says only two existing tests change. Thirteen existing test files and four browser specs change: `AdminAuditPageTests`, `AdminConsoleShellTests`, `AdminDeleteConfirmTokenMigrationTests`, `AdminEditPageTests`, `AdminOfferHistoryTests`, `AdminRouteDenialTests.Support`, `AdminRouteTable`, `AdminSecuritySettingsPageTests`, `DatabaseCheckCommandTests`, `DatabaseCheckPostgresTests`, `DatabaseMigrationBaselineTests`, `DatabaseRolesPostgresTests`, `ListingMigrationTests`; `audit`, `console`, `edit` and `signed-out-walk` specs. Each change is forced by the new table, nav entry or column, and none weakens an assertion; the two table readings now cover more. Lowered because the plan itself names five of them and T10a recorded the same gap as a nit. | No code change. Reword T10-43 at T10's close, with T10a's nit 2. | **Recorded**: no code change; for T10's close. |
| 13 | Nit | `ListingMigrationTests.cs:269` | It asserts this migration is the app's newest, which the next migration breaks (as T10a's did here). | Compare with `PreviousMigrationId` instead. | **Fixed**: it asserts this migration sorts after the previous release's last one and after T10a's. |
| 14 | Nit | `ListingMigrationTests.cs`, the PostgreSQL settings test | Down runs on SQLite only; its raw `DROP COLUMN` never runs on PostgreSQL. | Migrate back in that test and check the table and column are gone. | **Fixed**: the PostgreSQL test migrates back to the migration before this one and checks the table and the column are gone, and the participants and their `Version` stay. |

**For T10b's rebase, not this pull request.** T10b's migration `20261128000200_ListingContentVersion` sorts before this one. Whichever merges second must update the newest-migration pins, the migration list and count, and the model snapshot.

**Refuted.** None of the reviewers' findings was refuted. Two sets of duplicates were merged: the missing record (three reviewers) is finding 1, and the audit "before" value (two reviewers) is finding 6. One severity changed (finding 12).

## After the review

The builder fixed findings 2 to 10, 13 and 14 in commit `3ebe577`, on the same branch, tests first: each new or changed test was run against the unfixed code and failed (14 failures on SQLite; the PostgreSQL-only ones were skipped there), then passed after the fix. Finding 1 is this record, committed. Finding 11 is settled by the coordinator's decision that T10d merges last; finding 12 is recorded for T10's close. The branch is not yet rebased on `main` with T10b and T10c: that rebase updates the migration pins, list, count and snapshot for T10b's `20261128000200_ListingContentVersion`, and removes the two Skips of finding 1.

| Test | Where | Result |
|------|-------|--------|
| `ListingLimitTests`, `ListingRaceLimitTests`, `AdminEngineSettingsTests`, `AdminReturnPathTests`, `ListingMigrationTests`, `AdminRouteDenialTests`, `AdminOfferHistoryTests`, `AdminEditApiTests`, `AdminEditPageTests`, `AdminAuditPageTests`, `AdminConsoleShellTests`, `AdminSecuritySettingsPageTests`, `CoreOwnerFieldPolicyTests`, `DatabasePendingModelChangesTests`, `ListingStatusTests`, `AdminSignInPageTests`, `AdminSessionTimerTests` | Windows, SQLite | 863 passed, 15 skipped (PostgreSQL-only, and the 2 skips of finding 1), 0 failed |
| `AdminEngineSettingsTests`, `ListingRace*`, `ListingMigrationTests`, `ListingLimitTests`, `AdminOfferHistoryTests`, `DatabaseRolesPostgresTests`, `DatabaseCheckPostgresTests`, `AdminEditApiTests` | Windows, a throwaway PostgreSQL 16 container, removed afterwards | 292 tests: 290 passed, 2 skipped (finding 1), 0 failed |
| `engine-settings.spec.ts` (its participant-page text changed with finding 9) | Windows, Chromium | 4 passed |

## After the merge with main

`main` at `7e7cc8f`, with T10b (#93, `be8fb71`) and T10c (#95, `251c37c`) merged, was merged into this branch as `1cefeec`. Every conflict kept both sides: the listing repository and the artifact endpoints (T10d's count and 409 reason beside T10b's and T10c's claims and reasons), the PostgreSQL filter (both pieces' classes), and the migration pins. T10b's `20261128000200_ListingContentVersion` sorts before T10d's `20261128000400`, so the migration list has 14 entries, the database check expects T10d's as the newest, and each piece's migration test asserts the order it is in rather than that it is the newest. The model snapshot merged without a conflict, and the SQLite pending-changes test passes on it.

The two tests of finding 1 now run, through the real calls (finding 1 is closed):

- `ListingLimitTests.T10_24_OverALoweredLimit_TheOwnersPauseEditAndResumeStillSucceed`: over a lowered limit the owner's pause, edit (with `If-Match`) and resume all succeed; only a create is refused.
- `ListingMigrationTests.T10_41_TheOwnerPausesEditsAndRemovesAListingOfThePreviousRelease`: a participant, a listing, a negotiation and an offer written with release-7's columns. The owner pauses the listing, edits it (the old open offer, with no content version, is cancelled), and removes it (its negotiation is closed, and the listing is gone for its owner).

| Test | Where | Result |
|------|-------|--------|
| Every `Listing*` class, `AdminEngineSettingsTests`, `AdminRouteDenial*`, `AdminOfferHistoryTests`, `DatabaseMigrationBaselineTests`, `DatabaseCheckCommandTests`, `ReleaseMigrationRules*`, `DatabasePendingModelChangesTests` | Windows, SQLite | 717 tests: 675 passed, 42 skipped (all PostgreSQL-only), 0 failed |
| The CI "PostgreSQL Sec Tests" step exactly (its filter read from `ci.yml`, Release, the CI's `DB_*`), after the pool fix below | Windows, a fresh stock `postgres:16` (`max_connections` 100) for each run, removed afterwards | Two runs: each 728 tests, 727 passed, 1 failed: `AdminTotpTests.SecSc6_NewServiceInstanceKeepsFactorLock`, one of the known Windows-only failures, which passes in CI. `DatabaseRolesPostgresTests` 10 of 10 in both. Peak connections 67 and 69. |

No T10 test is skipped any more, apart from the PostgreSQL-only facts when the run is on SQLite.

### The PostgreSQL job's connections

After the merge, CI's PostgreSQL job (run 46235930641, head `89fbf07`) failed: 728 tests, 10 failed, all `DatabaseRolesPostgresTests`, with `53300: remaining connection slots are reserved for roles with the SUPERUSER attribute`.

- **Cause.** Nine fixtures have a database of their own and the rest share `dealoware_ci`; each database has its own Npgsql pool, and Npgsql keeps an idle pooled connection for 300 seconds by default. The tests run one at a time, but a 40-request burst (the reset tests' `C2_PostgresParallelWrongCodes`, `SC6_B2_ParallelBadTokenBurst`) leaves 40 idle connections behind for five minutes. The merged filter runs enough such classes back to back for those idle connections to fill postgres:16's 100 slots. The logins test signs in as roles without SUPERUSER, which get only 97 of them.
- **Evidence.** The CI step run exactly against a fresh stock `postgres:16`, with `pg_stat_activity` sampled every second: the peak was 95 client connections, 94 of them idle (40 in `dealoware_ci_pwreset`, 38 in `dealoware_ci`, the rest in eight other fixtures' databases), and 67 of 231 samples were at 90 or more. Locally the logins tests ran just outside that window and passed; in CI they fell inside it. With 97 connections held, `DatabaseRolesPostgresTests` fails 10 of 10 with the same 53300, as in CI.
- **Fix (tests only, `TestCollection.cs`).** The test PostgreSQL connection string sets `Connection Idle Lifetime=5` and `Connection Pruning Interval=1`, so an idle connection closes about five seconds after its test. A fixture clears its database's pool when it is disposed (for the fixtures on `dealoware_ci`, that pool is shared; tests run one at a time, so nothing in use is cut). No pool size cap: the 40-request bursts need their connections, and the tests' active connections were never the problem. `max_connections` in CI is not raised.
- **After.** The same step on fresh stock containers, twice: peaks 67 and 69 (each a two- or three-second overlap of two consecutive bursts in two databases), 1 and 2 of about 235 samples at 50 or more, no 53300, the logins tests 10 of 10, run times 7.4 and 7.7 minutes (7.5 before).
- **Also found.** Running the step a second time on the same container also failed two tests that read rows an earlier run left in an append-only audit log. One was T10d's `TheEngineAndTheConsole_FindTheSettingByItsKey`, which used a fixed id; it now takes a new id each run. The other is `AdminSecuritySettingsTests.Sa12Activity_OwnLast20_NoRawIp_AndTheLockNotice`, from before T10. CI always starts from a fresh container, so neither can fail there. The second is left as it is and recorded here.

## Tests run

| Test | Where | Result |
|------|-------|--------|
| Release build | Windows, .NET 10 | 0 errors |
| `ListingLimitTests`, `ListingRaceLimitTests`, `AdminEngineSettingsTests`, `ListingMigrationTests`, `AdminRouteDenialTests`, `AdminOfferHistoryTests`, `DatabaseCheckCommandTests`, `DatabaseMigrationBaselineTests`, `TD_ADM_066`, the grants tests, `AdminReturnPathTests` | Windows, SQLite | 466 passed, 8 skipped (6 PostgreSQL-only, the 2 skips of finding 1), 0 failed |
| `ListingLimitTests`, `ListingRaceLimitTests`, `AdminEngineSettingsTests`, `ListingMigrationTests`, `DatabaseRolesPostgresTests`, `DatabaseCheckPostgresTests` | Windows, a throwaway PostgreSQL 16 container, removed afterwards | 89 passed, 2 skipped (finding 1), 0 failed |
| The admin classes and field-policy tests (admin lens) | Windows, SQLite | 660 passed, 7 skipped, 0 failed |
| Statement logging, race probes, EF scaffolder (limit and data lenses) | PostgreSQL 16; a scratch clone | As under "What was checked"; probes deleted |

CI on `b3ef31c`:

| Job | Result |
|-----|--------|
| Build & Test (SQLite) | Pass: 2849 tests, 2810 passed, 39 skipped, 0 failed |
| PostgreSQL Sec Tests | Pass: 500 tests, 499 passed, 1 skipped (finding 1) |
| Database changes since the last release | Pass: 38 tests (release migration check, required) |
| Upgrade rehearsal from the last release | Pass: from release-7 |
| New database rehearsal | Pass |
| Image build | Pass |
| Admin UI headless tests (Chromium, Firefox, WebKit) | Pass |

## Verdict

**Fix first, then merge.** The limit holds on both databases, the console change and its audit row go together or not at all, the override never leaves the console, and the migration only adds. Before merging: commit this record (finding 1) and fix the denial check's token (finding 2), and have the owner's OK for merging ahead of T10b and T10c, or wait for them (finding 11). The other nits can be fixed here or carried.

## Needs the owner

- The new console wording: the nav label "Engine settings", the S-E1 lede, the two hints, "Engine setting" on the participant page, and the guide subsection "The listing limit" (finding 9).
- ~~Merging T10d before T10b and T10c~~: settled, T10d merges last (finding 11).
- Rewording T10-43 at T10's close (finding 12, with T10a's nit 2).

## What is not done here

- The owner's edit (T10b) and pause, resume and removal (T10c).
- T10-24's last clause and T10-41's last clause, which wait for T10b and T10c.
- The nits above, unless fixed in this pull request.
- The owner's two answers from the architecture step (section 8.2).
- The release: it waits for the last T10 piece and the owner's recorded OK.
