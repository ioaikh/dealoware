# T13: closing record (the Agreed state, the after-deal rule, one agreed deal at a time)

| Field | Value |
|-------|-------|
| Scope | Closing T13 of the General Plan, version 13 (Stage 1): the Agreed state, the after-deal rule, and one agreed deal at a time on a single item. HLS items E3.5, E3.6, E3.11 and E3.13, and T13's parts of E1.3, E1.4, A1 and A6. The implementation plan's section 7 ("Closing T13"), item by item against the General Plan's "When a task is closed" list |
| Documents | [Architecture step](../architecture/2026-12-03__sa__architecture__t13-agreed-state.md), [specification](../specs/2026-12-03__spec__spec__t13-agreed-state.md), [implementation plan](../plans/2026-12-03__devplan__plan__t13-agreed-state.md) |
| Branch | `claude/t13-close` from `main` at `c64efa7` (T13c, pull request #122, merged); this pull request |
| Date | 2026-12-04 |
| The owner's decisions | PRD version 15, decisions 91 to 96 (3 December 2026, by 09:26 ET), with GA version 14, HLS version 14 and GP version 13, accepted by 10:26 ET the same day. No question was open when the pieces were built. Times are ET |
| Result | **T13 closes** when this pull request merges with CI green on `main`. The owner answered the known limits of section 3 on 4 December (section 3, "The owner's answers") |

## 1. What was merged

| Pull request | What | Merged (ET) | Merge commit | Record |
|--------------|------|-------------|--------------|--------|
| #119 | The three task documents | 2026-12-03 11:32 | `ece6dc5` | [T13 documents](2026-12-03__qa__verification__t13-documents.md) |
| #120 | T13a: the statuses, the accept in one transaction, the reservation, the party moves all-or-nothing, the removal, the live check, the after-deal hook, the owner move, the migration, every engine test of T13a's part, the rehearsal's step 4b | 2026-12-03 14:30 | `6ab7ac4` | [T13a](2026-12-03__qa__verification__t13a-agreed-state.md) |
| #121 | T13b: complete and reopen, the pause-limit task and its setting, the console's close of a Paused negotiation and its refused cancel of a frozen offer, the delete screen, the browser tests | 2026-12-03 22:51 | `6303ee4` | [T13b](2026-12-03__qa__verification__t13b-complete-reopen-pause-limit.md) |
| #122 | T13c: the README and the Postman collection for the agreed state (T13-38, its Postman part) | 2026-12-04 00:01 | `c64efa7` | [T13c](2026-12-03__qa__verification__t13c-deal-callers.md) |
| This pull request | This record; the spec's two errata from T13a's record; the plan's closing list naming T13-01 to T13-40; the QA guide's folder names | when it merges | on merge | This record |

Each piece had one independent, adversarial reviewer who did not write it, and merged only with all nine checks passing on its pull request (the six jobs of `ci.yml` and the three browser jobs of `admin-ui-ci.yml`).

**CI on `main`.** Every merge above ran CI on `main` and passed: `ece6dc5` (run 47151905584), `6ab7ac4` (run 47185767374), `6303ee4` (run 47262283236), and `c64efa7`, which holds all three pieces (run 47270805834): all six jobs pass. Build & Test, SQLite (`test-results.trx`): 3,883 tests, 3,703 passed, 180 skipped (PostgreSQL only), 0 failed. PostgreSQL Sec Tests (`postgres-sec-results.trx`): 1,553 tests, 1,551 passed, 2 skipped (SQLite only), 0 failed. The database-change check, the image build, the upgrade rehearsal and the new-database rehearsal pass. The browser tests run on pull requests only; on #122's final head `7d2e842` (run 47267795199) each of chromium, firefox and webkit passed 229 of 229 (bootstrap 30, console 105, enrol 25, reset 28, sign-in 41; 0 failed, 0 flaky, 0 skipped). This pull request's own head passes all nine checks before it merges (the pull request's checks).

## 2. The General Plan's closing list, item by item

| Item | How T13 meets it |
|------|------------------|
| 1. Merged, automated tests pass | #119 to #122 are merged; CI is green on `main` at `c64efa7` (run 47270805834), and this pull request merges only with its nine checks passing |
| 2. The spec's tests pass; each HLS item has one | T13-01 to T13-40 are in the repository, each engine test carrying its number in its name, and each passed in CI (section 2.1). Spec §17.1 maps every rule of E3.5, E3.6, E3.11, E3.13 and T13's parts of E1.3, E1.4, A1 and A6 to its tests. One rule rests on a later step, as §17.1 says: "told" is T17's events; until then the status is read (T13-08) |
| 3. Security review passed | Each piece's adversarial review and its re-review, in its record (section 2.2): every blocker and should-fix fixed. T13a's and T13b's re-reviews checked each fix in the code: **merge**, no new finding. The documents' re-check accepted its fixes. T13c's re-review checked each fix too: **merge**. T13c's record was written with its fixes, before the re-check, so the re-check is recorded here (section 2.2). The limits the reviews left are in section 3, each with a recommended answer for the owner (plan §7 item 3 asks for them before this pull request; they go with it, and it does not merge until the owner has answered them) |
| 4. Existing data survives; the previous release still runs | T13-35 and T13-36 pass on SQLite and PostgreSQL; CI's upgrade rehearsal from the last release passes on `main` at `c64efa7`, step 4b included (section 2.3) |
| 5. Contract tests, where the task touches the Platform contract | Not touched: the Platform is not built. The accept, complete and reopen are part of the API the Platform will call (T25 onward) |
| 6. Alerts and an operator's note | The pause-limit task writes Error lines only on a fault, with the fault's type only, at most two a pass; the operator's note is the implementation plan's section 8 (section 2.4) |
| 7. The General Plan's private tracker names the proof | Recorded in the owner's private tracker: the four pull requests, their four records and this record. The T10 race follow-up (accept, decline, counter and a party's close all-or-nothing against each other, C18 item 5), due before T13 closes, is closed by T13a's record: T13-13 to T13-17, T13-39 and T13-40 |

### 2.1 Item 2: every T13 test, where it lives, and its CI result

Counted by name in the test code at `c64efa7` (`T13_nn_…` in `tests/Dealoware.Api.Tests/`), and read from the results files of CI run 47270805834 on `main` at `c64efa7`: `test-results.trx` (SQLite) and `postgres-sec-results.trx` (PostgreSQL). "SQLite" and "PG" are the tests of that number that passed there; a test marked PostgreSQL only is skipped on SQLite, and a test for SQLite only is skipped on PostgreSQL. No T13 test failed in either file.

| Test | File, in `tests/Dealoware.Api.Tests/` | Piece | Tests | SQLite: passed, skipped | PostgreSQL: passed |
|------|------|-------|-------|-------------------------|--------------------|
| T13-01 | `NegotiationDealDomainTests` | T13a | 9 | 9, 0 | 9 |
| T13-02 | `NegotiationDealDomainTests` | T13a | 2 | 2, 0 | 2 |
| T13-03 | `NegotiationDealAcceptTests` | T13a | 1 | 1, 0 | 1 |
| T13-04 | `NegotiationDealAcceptTests`, `NegotiationDealPauseLimitTests` | T13a, T13b | 3 | 3, 0 | 3 |
| T13-05 | `NegotiationDealAcceptTests` | T13a | 1 | 1, 0 | 1 |
| T13-06 | `NegotiationDealAcceptTests`, `NegotiationDealCompleteReopenTests` | T13a, T13b | 2 | 2, 0 | 2 |
| T13-07 | `NegotiationDealAcceptTests` | T13a | 4 | 5, 0 | 5 |
| T13-08 | `NegotiationDealAcceptTests` | T13a | 3 | 3, 0 | 3 |
| T13-09 | `NegotiationDealOneAtATimeTests` | T13a | 3 | 3, 0 | 3 |
| T13-10 | `NegotiationDealOneAtATimeTests` | T13a | 2 | 2, 0 | 2 |
| T13-11 | `NegotiationDealOneAtATimeTests` | T13a | 2 | 0, 2 | 2 |
| T13-12 | `NegotiationDealOneAtATimeTests` | T13a | 1 | 1, 0 | 1 |
| T13-13 | `NegotiationDealRaceTests` | T13a | 5 | 2, 3 | 5 |
| T13-14 | `NegotiationDealRaceTests` | T13a | 3 | 2, 1 | 3 |
| T13-15 | `NegotiationDealRaceTests` | T13a | 3 | 2, 1 | 3 |
| T13-16 | `NegotiationDealRaceTests` | T13a | 2 | 2, 0 | 2 |
| T13-17 | `NegotiationDealRaceTests` | T13a | 2 | 2, 0 | 2 |
| T13-18 | `NegotiationDealRaceTests` | T13a | 5 | 4, 2 | 6 |
| T13-19 | `NegotiationDealRaceTests` | T13a | 4 | 2, 2 | 4 |
| T13-20 | `NegotiationDealRaceTests` | T13a | 4 | 2, 2 | 4 |
| T13-21 | `NegotiationDealRaceTests` | T13a | 4 | 3, 1 | 4 |
| T13-22 | `NegotiationDealCompleteReopenTests` | T13b | 3 | 5, 0 | 5 |
| T13-23 | `NegotiationDealCompleteReopenTests` | T13b | 3 | 5, 0 | 5 |
| T13-24 | `NegotiationDealCompleteReopenTests` | T13b | 11 | 3, 8 | 11 |
| T13-25 | `NegotiationDealAdminTests.Console` | T13b | 11 | 18, 1 | 19 |
| T13-26 | `NegotiationDealPauseLimitTests` | T13b | 8 | 8, 0 | 8 |
| T13-27 | `NegotiationDealPauseLimitTests` | T13b | 10 | 0, 10 | 10 |
| T13-28 | `NegotiationDealPauseLimitTests` | T13b | 4 | 10, 0 | 10 |
| T13-29 | `NegotiationDealAcceptTests` | T13a | 3 | 3, 0 | 3 |
| T13-30 | `NegotiationDealLiveAndRemovalTests` | T13a | 3 | 3, 0 | 3 |
| T13-31 | `NegotiationDealLiveAndRemovalTests` | T13a | 2 | 2, 0 | 2 |
| T13-32 | `NegotiationDealAdminTests.Console` | T13b | 11 | 10, 1 | 11 |
| T13-33 | `NegotiationDealAdminTests` | T13a | 9 | 5, 4 | 9 |
| T13-34 | Browser tests, `e2e/console` (below) | T13a, T13b | 4 | (browser jobs) | (browser jobs) |
| T13-35 | `NegotiationDealMigrationTests` | T13a | 5 | 4, 1 | 5 |
| T13-36 | `NegotiationDealMigrationTests` | T13a | 2 | 2, 0 | 2 |
| T13-37 | `NegotiationDealPrivacyTests` | T13a | 1 | 1, 0 | 1 |
| T13-38 | `PostmanCollectionHygieneTests` | T13a, T13c | 1 | 1, 0 | not in its filter |
| T13-39 | `NegotiationDealRaceTests` | T13a | 2 | 1, 1 | 2 |
| T13-40 | `NegotiationDealRaceTests` | T13a | 4 | 2, 2 | 4 |

"Tests" counts the test methods; the passed and skipped columns count results, so a theory counts once for each of its cases (T13-07, T13-18, T13-22, T13-23, T13-25, T13-28). One test, `T13_22_T13_23_AnotherParticipant404_…`, covers the refusals of both T13-22 and T13-23 and is counted under T13-22. In all, 158 test methods carry a T13 number in the code, the same 158 are in the results files, and each passed in at least one of the two runs; none failed. The PostgreSQL job runs every `NegotiationDeal` class (its filter, plan §1 item 5), so every test skipped on SQLite as PostgreSQL only passed there.

**Where T13-34 lives.** It has no number in its names; it is the console's browser tests in `e2e/console`: the five statuses in the negotiations list's filter (`lists.spec.ts:53`, T13a), the pause-limit row on S-E1 saved (`engine-settings.spec.ts:202`, and `:254` with the listing limit's row missing, T13b), and Close offered on a Paused negotiation and nothing on an Agreed one (`edit.spec.ts:548`, T13b). All three passed in chromium, firefox and webkit on #122's final head (run 47267795199). Its server side (what the edit page offers on each status) is also in `NegotiationDealAdminTests.Console.cs` under T13-32.

**Where T13-38 lives.** Its engine part is every existing class, changed only by spec §17.2: the whole SQLite and PostgreSQL runs above, 0 failed, with each changed test listed in T13a's and T13b's records against its rule. Its Postman part is `PostmanCollectionHygieneTests.T13_38_TheNegotiationsCollection_CreatesTheSellListingRepeatable` (T13c), and T13c's newman run of the collection: 60 requests, 118 assertions, 0 failed.

**What a piece deferred, and where it landed.**

- **T13-04**, the part "not changed by the task": T13a had no task. It landed in T13b as `NegotiationDealPauseLimitTests.T13_04_AnAgreedNegotiationPastItsEndTime_IsNotChangedByTheTask`. T13a's two tests hold the rest (the five moves refused with row 4; reads through `GET`, the list and the inbound connector).
- **T13-06**, the part "after reopen, Active": T13a had no reopen, and checked that the route was not there yet. It landed in T13b as `NegotiationDealCompleteReopenTests.T13_06_SinglePausedByTheOwner_TheAcceptReservesIt_TheReopenGoesToActive`, beside T13a's `NegotiationDealAcceptTests.T13_06_SinglePausedByTheOwner_TheAcceptReservesIt`.
- **T13-34**, the list's part in T13a, the setting's and the edit's parts in T13b (above).
- **T13-25, T13-32**: the console's parts came with T13b, as the plan places them; T13-33 (the owner move) came with T13a, before an accept could reserve (plan §2).

Nothing of T13-01 to T13-40 was left undone.

### 2.2 Item 3: the reviews

| Piece | Review | Findings | Re-review |
|-------|--------|----------|-----------|
| Documents (#119) | Accept after fixes | 0 blockers, 6 should-fix, 8 nits, all fixed | Accepted at `d66d186`; three nits left, fixed with the record |
| T13a (#120) | Merge after fixes, at `cd8bf1d` | 3 blockers (all on PostgreSQL: the T11 proof tool's foreign keys, T13-35's catalog query, T13-10's batch count), 2 should-fix, 4 nits; all fixed in `6f1306a` to `68bfe00`, each code fix with a test | **Merge** at `68bfe00`, no new finding; all 9 checks pass |
| T13b (#121) | Merge after fixes, at `773e218` | 1 should-fix (the edit script without `#record`), 5 nits: 3 fixed with a test each, 1 recorded (EF Core's Error lines), 1 left by choice (a browser test not re-runnable on the same seed) | **Merge** at `5d5b7a4`, no new finding; all 9 checks pass |
| T13c (#122) | Merge after fixes, at `6c058a8` | 1 should-fix (the README's Identity Seal section), 5 nits, all fixed | **Merge** at `7d2e842`, no new finding (re-checked after T13c's record was written, so not in it); the fixes change wording only (the README, one line of the collection's description, the scenarios guide's folder list); all 9 checks pass on `7d2e842` |

Each review read the spec sections its piece names, compared the whole diff with them, read CI's results files, and checked that nothing private was added. T13a's review confirmed that every race test marked **PG** ran on PostgreSQL and was not skipped; T13b's did the same for its PostgreSQL-only tests (T13-24, T13-27, T13-25's claim, T13-32).

### 2.3 Item 4: existing data, and the previous release

- **T13-35** (5 tests): the migration `20261203000100_NegotiationDealAndReservations` follows T12's and passes the release check; the table, its filtered unique index, the foreign keys, the column and the setting row, down and up, on SQLite and on PostgreSQL; no pending model change; the lists that follow the schema name the table.
- **T13-36** (2 tests): a negotiation stored with the previous release's columns reads as before and its accept makes the deal; an old Open negotiation holding an Accepted offer is shown as it is and can be closed.
- **The upgrade rehearsal** (CI job "Upgrade rehearsal from the last release", run 47270805834 on `main` at `c64efa7`, job 144832645440). The last release is now `release-10`, which tags the same commit as `release-9` (`385655c`). It builds `release-10` and this commit, migrates with `release-10`, writes the fixed data set through `release-10`'s API, then runs this commit's migrate. **Step 4b** then runs `release-10`'s migrate step again, on this commit's schema: it stops with `1 table(s) in the database are in neither list; 0 listed table(s) are missing` (the new `ListingReservations`) and exits 1, changing no grant, which is the settled outcome the step passes on (spec §16.2). `release-10`'s API then runs on the new schema: every seeded record reads back unchanged, and it writes every kind.
- **What step 4b means for a rollback.** A deploy that goes back to the previous release must not run that release's migrate step: it would stop the deploy at that check. The rollback path is handled by an infrastructure change, built separately, that skips the migrate step when a deploy goes back to an older engine version. It must ship before T13's release (section 3, item 1).

### 2.4 Item 6: alerts and the operator's note

- **The pause-limit task's lines** (`src/Dealoware.Api/Negotiations/NegotiationPauseLimitService.cs:127`, `:131`, `:134`): one Information line when a pass ended any, `Pause limit: {n} negotiations ended`; on a fault, `Pause limit failed: {type}` for the first fault of a pass and `Pause limit: {n} negotiations failed ({types})` as its summary, both at Error, the fault's type only, never its message, at most two a pass. T13-26 and T13-28 prove them, and T13b's review checked them (its findings 3 and 5). The alarms that count Error lines are outside this repository; by the plan's section 7, item 6, they count these as they count the search refill's, which this record cannot prove from the repository. EF Core's own Error lines beside them are a known limit (section 3, item 4).
- **The new refusals** are 400 and 409, never a server error, and write no line at Error.
- **The operator's note** is the implementation plan's section 8, "The operator's note": the task's lines; a Reserved listing cannot be moved to another owner; an Agreed negotiation cannot be changed in the console and a Paused one can only be closed; the pause limit is changed on the engine settings screen and recorded in the audit log. As built, the task can also be turned off with `DEALOWARE_PAUSE_LIMIT_DISABLED=true` (spec §9.2, point 2); the test project and the browser tests' harness set it. The note does not name it; the release check confirms it is unset on the live engine.
- **Plan section 8's other parts** (the checks before and after the release, the rollback path, the previous release's name) belong to the private release note and are not repeated here.

## 3. Known limits for the owner

Every limit the four reviews left, and the one question T13b's record left for this pull request. Each is judged: a product limit for the owner to decide, or a note on tests or logging.

| # | Limit | Where found | Kind | Recommended answer |
|---|-------|-------------|------|--------------------|
| 1 | **The rollback runs past the previous release's migrate.** The previous release's migrate step refuses the new table (exit 1, "in neither list"), so a rollback by the current procedure would stop. | T13a's record, the rehearsal's step 4b; this record, section 2.3 | Product (release) | The owner decided on 3 December to build that infrastructure change, and it is built, reviewed and merged. Release it first, with its own OK; then release T13 with a rollback that skips the previous release's migrate. |
| 2 | **The owner's removal racing an accept on a single item.** A removal that read the listing before the accept gets the engine's 409; a retry removes it, leaving the Agreed negotiation and its reservation. | T13a's record, departure 6; the spec's errata (§13) | Product (behaviour, now in the spec) | Accept: it is the engine's usual answer to a lost race, nothing wrong is stored, and a retry succeeds. |
| 3 | **Two accepts on one single item: the loser may get row 3 or row 5.** Both say the item was agreed in another negotiation. | T13a's record, departure 7; the spec's errata (T13-11); the README says so | Product (wording of a refusal, now in the spec) | Accept: both messages tell the loser the same thing, and each is correct for what its request found. |
| 4 | **EF Core's own Error lines.** When a row faults in the pause-limit task, EF Core also writes its own Error lines with the exception, every 60 seconds while the fault lasts, beside the task's two. The search refill does the same. | T13b's review, finding 5; its record, "Not done" | Logging | Accept for now: the alarm still fires on a lasting fault. Quieting EF Core's lines for both background tasks is a small logging change for a later task. |
| 5 | **A browser test cannot be re-run on the same seed.** The test that closes the seeded Paused negotiation leaves it Closed. | T13b's review, finding 6 | Test | Accept: every run of the browser tests' harness makes a new database in a new folder (`e2e/signed-out/harness.sh:90-91`), so CI is not affected. |
| 6 | **The accept's expiry of lapsed others reports what it read again, not only what it ended.** `ExpireLapsedOthersOnListingAsync` returns the IDs now Expired, which on PostgreSQL could include a negotiation another writer expired first; the accept then cancels that negotiation's open offers. | T13b's record, "Not done" | Code note, no effect | Accept, unchanged: the other writers that can expire an Open negotiation meanwhile (a party's move, a single or list read, the inbound connector, each of which loads the negotiation's offers, the list read included at `NegotiationRepository.cs:36-41`; and the operator's expire) cancel its open offers in the same save. The removal waits on the listing row the accept holds; the pause-limit task, complete and reopen touch only Paused negotiations. So the accept finds nothing left to cancel. If it ever did, an Open offer on an Expired negotiation is what every expiry cancels, so no wrong state results. Tidy it when that code is next changed. |
| 7 | **Older lines name a person as the one who approves a live Postman run**: `README.md:530`, the collection's description, `scripts/run-newman.sh:28`. | T13c's record, "Not done" | Wording, in a public repository | Change them to "the owner" in a small follow-up pull request; it touches a script and the collection, so it is not in this documents-only pull request. |

### The owner's answers (4 December 2026, by 06:34 ET)

| Limits | Answer |
|--------|--------|
| 1 | Already decided on 3 December: build the infrastructure change that skips the migrate step on a rollback; it ships, with its own OK, before T13's release |
| 2 and 3 | **Accept both**, as built; the spec is corrected to say so |
| 4, 5 and 6 | **Accept, tidy later**: quieting EF Core's lines and tidying the accept's expiry go into a later logging or maintenance change |
| 7 | **Yes, a small follow-up pull request** after T13 closes, with its own review, changing the three lines to "the owner" |

## 4. What this pull request changes

- **The spec's two errata**, as T13a's record lists them ("Spec errata, for T13's closing pull request"), each marked "Corrected at T13's close", with a new header row naming both: §13, the row "Accept and the owner's removal" (section 3, item 2), and T13-11 (section 3, item 3).
- **The plan's closing list**, item 2, names T13-01 to T13-40, not T13-38: the documents' review added T13-39 and T13-40 (its finding 5). Marked "corrected at T13's close".
- **The QA guide** (`docs/qa/2026-09-20__qa__guide__poc-test-suite.md`): the run starts with `00-Health` and `01-Auth`, not `01-Bootstrap`, which the negotiations collection does not have; its scenario table's Postman column names the collection's real folders (`01-Auth` to `10-Other-Intents`), where it named folders from an older layout.

## 5. The review

One independent, adversarial reviewer, who wrote none of T13, read this pull request only. It checked the record against GitHub (the four merges and their times), main's CI run 47270805834 (both results files downloaded and parsed: 158 `T13_nn_` methods, every row of section 2.1 matching the code; SQLite 3,883: 3,703 passed, 180 skipped; PostgreSQL 1,553: 1,551 passed, 2 skipped; nothing failed), the browser run on `7d2e842` (229 per browser), the rehearsal's step 4b log, every cited line, the errata against the code (`LostRaceAnswerAsync` and the pre-check for T13-11; the removal's claim at the version it read), and each row of the QA guide's remapped table against the collection's folders. **Merge after fixes** at `90a2d22`:

| # | Severity | Finding | How it was closed |
|---|----------|---------|-------------------|
| 1 | Should fix | Item 3 and section 2.2 said T13c had no re-review; its reviewer re-checked the fixes at `7d2e842` and said merge, after T13c's record was written | Item 3 and section 2.2's T13c row now record that re-check |
| 2 | Nit | "the three piece records": there are four | "their four records" |
| 3 | Nit | Limit 6's list of writers was loose (the inbound connector missing; the list read's loading of offers not shown) | Every writer traced, `NegotiationRepository.cs:36-41` cited; and an Open offer on an Expired negotiation is what every expiry cancels |
| 4 | Nit | Plan §7 item 3 asks for the known limits before the closing pull request | Item 3 says they go with it, and it does not merge until the owner has answered them |
| 5 | Nit | The errata's "one on a repeatable listing, waits" holds only while the after-deal rule leaves the listing repeatable | "a repeatable listing that the after-deal rule does not treat as single" |
| 6 | Nit | The pause limit's off-switch was in prose only | "the release check confirms it is unset on the live engine" |

It also answered two questions put to it: T13c's re-review did take place (finding 1); and limit 6 has no effect, because every writer that can expire an Open negotiation meanwhile loads its offers and cancels them in the same save. It found no known limit missing from section 3, and nothing private. **The re-check at `ad1cef1`: merge**, all six fixed, nothing else changed.

## 6. What T13 leaves, and where it is tracked

- **The release.** Not part of closing. It needs the owner's recorded OK, the infrastructure change of section 3, item 1, shipped first, and the checks of the plan's section 8 in the private release note. T14 depends on T13 and may go out with it.
- **Later steps named by the documents** (architecture step, section 6), among them: the events (T17), the unalterable history (T16), withdraw and the end-time task (T15), whose strategy counts for "treat as single" (T21), suspension and the paused buyers (T24), speed limits on complete and reopen (T18).
- **Recorded nits** in the piece records stay as recorded there.

## Timing

T13 ran from 10:57 ET on 3 December 2026 (the documents) to this pull request, opened at about 00:15 ET on 4 December: about 13 h 20 min, with an outage of about 4 h 25 min on the build machine (15:10 to 19:35 ET), so about 8 h 55 min of working time before this pull request's review, inside the plan's estimate of 11.2 to 14.8 hours (its section 6).
