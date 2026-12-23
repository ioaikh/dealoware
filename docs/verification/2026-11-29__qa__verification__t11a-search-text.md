# T11a: each listing's searchable text on its row, the mark, the word index and the refill

| Field | Value |
|-------|-------|
| Scope | T11a of the T11 implementation plan, section 3: spec §9 (9.1 to 9.7: the stored text, the caps, the write paths, the mark, the refill pass, the one class), §10.4 point 9, §11.4, §12 (the migration and the test schema) and §12.4 (the database check); tests T11-38 to T11-42 and T11-52 to T11-57 |
| Branch | `claude/t11a-word-list` from `main` at `46a8ef3` (pull request #100); build in `061b91c`, `cf0d72a`, `a4cde2a`; review fixes in `87453e2` and `8af383b` |
| Date | 2026-11-29 |
| Review | One independent, adversarial reviewer, with three lenses: correctness against the specification; security and safety; tests and CI. It did not write the change. It ran the tests on SQLite and on a throwaway PostgreSQL 16, tried two mutations, and re-reviewed each fix. |
| Result | **Merge.** No blocker. Should-fix 2 and nit 4 are fixed (`87453e2`), and the Error-line nit of the re-review is fixed (`8af383b`). Nits 3, 5 and 6 are recorded below. Finding 1 is a fault that is already on `main` and is not caused by T11a: it is recorded below and put to the owner. |

## What was built

| Plan item | Where |
|-----------|-------|
| The one class of spec §9.7: the fold table (172 letters and 112 accent marks), the engine's fold, clean and cut, the word-list expression, the raw index statements and their undo statements, the Active and stale conditions, the index names | `src/Dealoware.Domain/Artifacts/ListingSearchRules.cs` (new) |
| The three texts, built in a fixed order and capped at 5,000, 20,000 and 20,000 characters, never cut inside a two-unit character; a second form with names and descriptions only | `ListingSearchText.cs` (new) |
| The three text columns as a second entity type on `Artifacts` (a table split: required, not owned, not loaded by any read) | `ArtifactSearchText.cs` (new), `ArtifactEntityConfiguration.cs`, `DealowareDbContext.cs` |
| The mark `SearchTextVersion`; `SetContent` sets the texts and the mark; one private step moves the version and moves the mark only when it was in step | `Artifact.cs` |
| The owner's edit writes all three texts in its transaction; the operator's correction writes names and descriptions only, never `SearchProperties` | `ArtifactRepository.cs`, `AdminEditEndpoints.cs` |
| The refill pass: one listing per transaction, the version read before the content, one conditional write; sweeps in ID order; an idle pass sends one statement | `SearchTextRefill.cs` (new) |
| The migrate step runs the pass after the migrations and always prints `Search text refilled: Listings=<n>, StaleLeft=<m>, StaleNew=<k>`; it ends with 1 on a fault or when `StaleLeft` is not 0 | `DatabaseMigrateCommand.cs` |
| The background pass at start and every 5 minutes; a fault never stops the engine; at most two Error lines a pass; off when `DEALOWARE_SEARCH_REFILL_DISABLED=true` | `Api/Search/SearchTextRefillService.cs` (new), `Program.cs` |
| The start-up schema runs the same PostgreSQL statements as the migration | `DatabaseSchemaBootstrap.cs` |
| The database check leaves the five search columns out of a listing's fingerprint | `DatabaseCheck.cs` |
| Migration `20261129000100_ListingSearchWordList`: part 1 through the model, part 2 as raw SQL on PostgreSQL only; `Down` drops the generated column before the columns it reads | migration, model snapshot |
| CI: `FullyQualifiedName~ListingSearch` in the PostgreSQL job; the new-database rehearsal checks the refill line; the upgrade rehearsal searches as a second participant | `.github/workflows/ci.yml`, `scripts/new-database-rehearsal.sh`, `scripts/upgrade-rehearsal/records.mjs` |
| Tests: the background pass off for the whole test run; the command counter keeps each statement's text; an optional skip reason on the two database-only attributes; the pinned migration lists; the `Artifacts` entity found by type | `TestCollection.cs`, `PostgresOnlyFactAttribute.cs`, `SqliteOnlyFactAttribute.cs`, `DatabaseMigrationBaselineTests.cs`, `DatabaseCheckPostgresTests.cs` |

## What was checked

**Correctness against the specification.**
- Every version move goes through one step (`Artifact.cs:207`, `:268`, `:285`, `:336`); no other code moves `Artifacts.Version` (the claims set it to itself).
- `Version` is a concurrency token, so a write loaded in step cannot meet a row made stale meanwhile; a write loaded stale that races the refill leaves the row stale, which is the safe direction.
- The refill reads the version, then the content, then writes once only where the version is unchanged. Under read committed, PostgreSQL checks the version again after waiting for a lock. It writes only the three texts and the mark and holds one row lock, so it cannot deadlock with an edit or a correction.
- Up and Down of the migration, on both databases; the start-up path runs the same statement list.
- The database check: with the search columns left out, a copy restored from before T11 still compares with a live database after it.

**Security and safety.**
- The refill, the background pass and the migrate step print counts or a fault's type, never listing text; the database command log shows no parameter values.
- The raw SQL is fixed text; the only value it takes is an ID the database returned, as a parameter.
- The background pass catches every fault, waits 5 minutes between runs and never ends the host. A pass cannot loop without end: each sweep reads strictly after the last ID, listings that fail are not counted as work, and three sweeps in a row that fill nothing end it.
- The setting that turns the pass off is set only by the test project.

**Tests and CI.**
- The CI filter `ListingSearch` selects exactly the five new classes.
- No existing assertion is weakened: the pinned migration lists gain the new one, the `Artifacts` entity is looked up by type, the skip reasons are optional.
- Two mutations were caught: a mark that always moves with the version fails `T11_53_OnAStaleRow_…`; a correction that writes `SearchProperties` as NULL fails `T11_53_TheOperatorsCorrection_…`.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| The new classes | Windows, SQLite | 54 passed, 9 skipped (PostgreSQL only), 0 failed (builder) |
| The new classes | PostgreSQL 16 in Docker | 63 passed, 0 skipped (builder) |
| CI's main-job filter, browser suites left out | Windows, SQLite | 3,036 passed, 79 skipped, 5 failed: the known Windows-only failures (a temp-file lock, four bash-script tests); they pass on GitHub |
| ListingSearch*, migration baseline, release rules, listing migration, edit, pause and removal, admin edit and delete, database check | Windows, SQLite | 495 passed, 28 skipped, 0 failed (reviewer) |
| The same on PostgreSQL, with `DatabaseCheckPostgresTests`, `ListingMigrationTests`, `ListingRace*` | PostgreSQL 16 in Docker | 507 passed, 0 failed (reviewer) |
| CI on `a4cde2a` | GitHub | all nine checks passed; the PostgreSQL job ran 791 tests, every ListingSearch test included. A WebKit sign-in test failed once ("navigation interrupted by another navigation") and passed on re-run; T11a touches no sign-in code |
| The refill classes on `87453e2` | SQLite and PostgreSQL 16 | 32 passed, 2 skipped; 34 passed (reviewer's re-review) |

## Findings

| # | Severity | Where | Finding | What was done |
|---|----------|-------|---------|---------------|
| 1 | Should fix, already on `main` | `ArtifactRepository.cs:21-54` | The listing reads load a listing with one joined query, which returns one row per combination of property, value and time period. A listing at the validator's limits gives 2,500,000 rows: about 55 s and 1.2 GB of row text per read with tiny text; with long text it does not finish. Any participant can reach it through a negotiation start or today's search, and the owner through every listing call. Not caused by T11a: the code is unchanged since 26 November. | Recorded, and put to the project owner on 29 November 2026. The fix is split queries on the three reads; the reviewer proved that the largest listing then edits in about 4 s. Until it is in, T11-55's edit starts from a 50 × 50 listing with one value and one period (the builder's departure 1). |
| 2 | Should fix | `SearchTextRefill.cs` | The two end counts ran on every pass, idle ones included, as a sequential scan | Fixed in `87453e2`: an idle pass sends one statement and counts nothing; a test proves it |
| 3 | Nit | `SearchTextRefill.cs` | The stop after three sweeps that fill nothing is not in spec §9.4 | Recorded. It stops the pass from spinning while another writer keeps changing rows; the rows wait for the next pass. To be written into the specification at T11's close. |
| 4 | Nit | `SearchTextRefillService.cs` | A fault ended the whole pass, where spec §9.4 point 7 says the round goes on | Fixed in `87453e2`: in the background pass a listing's fault is logged and the pass goes on; the migrate step still stops at the first fault |
| 5 | Nit | `ListingSearchSchemaTests.cs` | Index 7 is checked by its name only, in T11-42 rule 1 | Recorded: its condition is the index's own clause, so no condition on a column appears; T11-54 shows `Index Only Scan using "IX_Artifacts_Search_Stale"` |
| 6 | Nit | `DatabaseMigrateCommand.cs` | On a fault the migrate step prints the fault line, not the counts line | Recorded: acceptable as built |
| 7 | Nit (re-review) | `SearchTextRefill.cs`, `SearchTextRefillService.cs` | One Error line per failing listing: a database outage, or a fault every listing shares, could write hundreds of Error lines, which the alarms count | Fixed in `8af383b`: at most two Error lines a pass, and the pass stops after 10 faults in a row |

## Departures from the plan, recorded

- T11-55's edit starts from a smaller listing, as finding 1 says.
- The migration has no designer file, as T10's migrations have none.
- The branch is named `claude/t11a-word-list`, not `claude/t11a-search-text`.
- T11-53's failing write is made by a test interceptor that fails the edit's write of the texts; the edit answers 500 and nothing of it stays.
