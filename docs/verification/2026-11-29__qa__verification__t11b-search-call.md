# T11b: the search call, who is shown, pages and the time limit

| Field | Value |
|-------|-------|
| Scope | T11b of the T11 implementation plan, section 4: the call's parameters, checks and refusals, who is shown (own listings left out), the simple match on both databases until T11c, both orders with every rank 0 until T11c, the cursor, the split load, the time limit and its 422, privacy, old-style calls; tests T11-01 to T11-12, T11-18, T11-20, T11-26 to T11-38, T11-44, T11-50, T11-51 and the search clauses of T11-53 to T11-55 |
| Branch | `claude/t11b-search-call` from T11a (`5503cff`, merged into `main` as #100), pull request #102; build `79ef1da` to `d769763`; review fixes `86be04b` and `f7ebbe3` |
| Date | 2026-11-29 |
| Review | One independent, adversarial reviewer, with three lenses: correctness against the specification; security and safety; tests and CI. It did not write the change. It ran the tests on SQLite and on a throwaway PostgreSQL 16, tried eight mutations and five probes in a scratch copy, read the PostgreSQL job's results file, and re-reviewed the fixes. |
| Result | **Merge.** No blocker. Should-fix 1 and 2 and nit 5 are fixed. Should-fix 3 is a limit put to the owner with the two the plan already names (plan section 11, item 3). Nit 4 is recorded as a known race. |

## What was built

| Plan item | Where |
|-----------|-------|
| The one search function: the checks of §3.5 in order (rows 3 to 5, 7, 21, 22; T11d adds row 2 and rows 8 to 20), a `q` with no word sends no statement, one cancellation source joined to the caller's and checked after each step, the cursor made from what the find returned, the time-limit Warning line | `src/Dealoware.Application/Search/ListingSearch.cs` (new), `ListingSearchQuery.cs` (new) |
| A generic cursor: encoded and strictly decoded, the ten refusals of §8.5, at most 102 characters for a listing | `src/Dealoware.Application/Paging/PageCursor.cs` (new) |
| The store: statement 2 in both orders from separate parts (who is shown, words, a filter slot, the place after the cursor); `ILIKE` on PostgreSQL and `LIKE` on SQLite with `ESCAPE '\'`; statements 3 to 7 as one split load that applies the four rules again and selects no text column | `ListingSearchStore.cs` (new), `ListingSearchPage.cs` (new), `IArtifactRepository.cs`, `ArtifactRepository.cs`, `DependencyInjection.cs` |
| The route: sign-in first; `limit` bound as before; other parameters read from the query string; 422 declared; `nextCursor` always present | `SearchEndpoints.cs`, `Program.cs`, `DiscoverableArtifactResponse.cs` |
| A warm-up at start, so the first search after a deploy does not pay for query compilation inside the time limit; off when `DEALOWARE_SEARCH_WARMUP_DISABLED=true` (set by the test run) | `src/Dealoware.Api/Search/ListingSearchWarmUpService.cs` (new) |
| CI: the PostgreSQL job also runs `DiscoverySearchTests` and `StageCBasicUITests.Search_DiscoveryOmitsPrivateFields` | `.github/workflows/ci.yml` |
| The application project references `Microsoft.Extensions.Logging.Abstractions` 10.0.4 (the same version as EF Core) so the search function writes its own line | `Dealoware.Application.csproj` |

## What was checked

- **Correctness.** The checks run in the order of §3.5 with exact wording, and a refused call sends no statement. The four rules are in statement 2 in both orders and in all five load statements, read from the captured SQL. Both orders, the tie-break on ID, the cursor's coding and strict reading, page walks with ties and with changes between pages, a short page that keeps its cursor (§8.2 rule 7), and old-style calls answering as before.
- **Security.** No typed value reaches a statement's text: every value is a parameter. `%`, `_` and `\` match themselves. No marker appears in a statement, a log line or a trace (T11-35 to T11-37). Hand-built cursors (year 1, the largest time, tick 0) give 200 or 400, never 500. Limits from 0.01 to 50 ms, 288 calls per database, gave only 200 or 422 and never an Error or Critical line.
- **Tests and CI.** Mutations caught: the tie-break dropped in either order (T11-27); the re-coding check removed (T11-30); any cancellation treated as the time limit (T11-34); own listings kept (T11-06, T11-31); and, after fix 1, the Active, removal and owner conditions dropped from the load and the cursor made from the loaded listings (the new T11-07 test). The new CI filter terms match exactly the 26 discovery tests and the one StageC test.
- **The warm-up.** It runs off the start path with its own 60 s cap, writes nothing on success and one Warning with the fault's type on a fault, and cannot be reached by a caller. Time from the limit's start to the first load statement on a fresh process: 253 to 545 ms (SQLite) and 380 to 414 ms (PostgreSQL) without it; 14 to 25 ms with it.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| All T11 classes, `DiscoverySearchTests`, the StageC search test | SQLite (builder) | 175 passed, 12 skipped (PostgreSQL only) |
| The same | PostgreSQL 16 in Docker (builder) | 185 passed, 2 skipped (T11-18 and T11-20, SQLite only) |
| ListingSearch*, discovery, StageC, `ListingMigrationTests`, `ListingStatusTests` | SQLite (reviewer) | 221 passed, 14 skipped, 0 failed |
| The same with `ListingPauseRemoveTests` and `AdminDeleteApiTests` | PostgreSQL 16 in Docker (reviewer) | 296 passed, 2 skipped, 0 failed |
| The fixes at `f7ebbe3` | SQLite and PostgreSQL 16 (re-review) | 175 passed, 12 skipped; 185 passed, 2 skipped |
| CI on `d769763` | GitHub | The PostgreSQL job ran 909 tests: 907 passed, 2 not run (SQLite only); every T11b PostgreSQL-only test and all 27 discovery tests ran there |

## Findings

| # | Severity | Where | Finding | What was done |
|---|----------|-------|---------|---------------|
| 1 | Should fix | `ListingSearchStore.cs`, `ListingSearch.cs` | No test checked the load statements' rules or the short page; two mutations survived | Fixed in `f7ebbe3`: a test on both databases and both orders pauses, removes, or moves to the caller the last listing of a page of 2 just before the load; every load mutation now fails it |
| 2 | Should fix | `ListingSearch.cs` | The first search of a process counted query compilation against the time limit (216 to 516 ms cold) | Fixed in `86be04b`: the warm-up at start |
| 3 | Should fix, for the owner | spec §10.1, §10.2 | Because the limit also covers loading the page, two or three listings at the largest allowed size on one page get 422 for every caller of their words (measured on PostgreSQL: 1 such listing 1.1 to 2.1 s; 2, one 422 in two tries; 3, always 422) | As the specification states. Put to the owner as a limit accepted until T18, which sets size limits, together with the two limits plan section 11 names |
| 4 | Nit | spec §9.5 | A listing paused between two load statements can come back with no entities, since the five load statements each repeat the rules and run without a transaction (§5.4) | Recorded as a known race: it shows less than was visible a moment before, never more |
| 5 | Nit | `SearchEndpoints.cs` | The time-limit line was written by the route, so a later direct caller (T22, T39) would write none | Fixed in `86be04b`: written by `ListingSearch`, same template and category |

## Departures from the plan, recorded

- A new domain file, `ListingSearchPage.cs`, holds the store's input types, as Infrastructure references only Domain.
- `ArtifactRepository` takes an optional `ListingSearchStore`, so existing tests that build it directly still work.
- T11a's T11-38 test now checks search statements for "no text column selected", because statement 2 names the text columns in its WHERE clause (spec §5.7, §9.5); the three listing reads keep the full check.
- T11-04's "400 with no body" is checked on a host with `ThrowOnBadRequest=false`, as the shipped engine runs.
- T11-11's start-of-word clause, and the filter values as markers in T11-35 to T11-37, belong to T11c and T11d.
- T11-55 searches for the largest listing within the 2,000 ms limit. Until T11c's word index replaces the simple match, it is sensitive to a busy machine; it passed in CI.
