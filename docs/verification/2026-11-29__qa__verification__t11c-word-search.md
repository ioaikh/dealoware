# T11c: the word search on PostgreSQL

| Field | Value |
|-------|-------|
| Scope | T11c of the T11 implementation plan, section 5: the word rules on PostgreSQL (the cut and fold, ignored words and statement 1, the last-word rules 1 to 5 of §5.5, the worked examples of §5.9), best match and its rank (§6.2), statement 2's word lines, and §13.7's plan rules; tests T11-13 to T11-17, T11-19, T11-20, the PostgreSQL clauses of T11-26, T11-27, T11-35, T11-42 rules 2 and 3, T11-50 and T11-51 |
| Branch | `claude/t11c-word-search` from T11b (`d769763`), pull request #103: `8db3dff` to `985632d`; review additions `1dcede8`, `3d16b26`; `main` merged in after T11b (#102) and the listing-read fix (#101) |
| Date | 2026-11-29 |
| Review | One independent, adversarial reviewer, with three lenses: correctness against the specification, security, and tests and CI. It did not write the change. It ran the tests on SQLite and on a throwaway PostgreSQL 16.15, reproduced the rank numbers of §6.2, read CI's PostgreSQL results file, and tried 13 mutations. |
| Result | **Merge.** No blocker. Should-fix 1 (in T11b's shared plan helper) and nits 3, 4 and 5 were acted on in `1dcede8` and `3d16b26`; nits 2 and 6 are recorded. |

## What was built

| Plan item | Where |
|-----------|-------|
| Statement 1: which typed words PostgreSQL's English rules ignore, the words as one array parameter, on PostgreSQL only and inside the time limit | `ListingSearchStore.cs`, `ArtifactRepository.cs`, `IArtifactRepository.cs` |
| The word lines of statement 2: each kept word matched whole with `phraseto_tsquery('english', …)`; the word typed last, of 3 characters or more, also as a start with `to_tsquery('english', … || ':*')`; when every word is ignored, the last tried as typed with `to_tsquery('simple', … || ':*')` (rule 5) | `ListingSearchStore.cs` |
| Best match: the rank of §6.2 (weights D 0.1, C 0.2, B 0.4, A 1.0; the words joined with "or"; the last word scored whole; last argument 0; times 1,000,000, rounded), a whole number carried in the cursor | `ListingSearchStore.cs` |
| `WordsToSend`: drops ignored words, applies the last-word rules, sends no search when no word is left to match | `ListingSearch.cs`, `ListingSearchLastWord.cs` (new), `ListingSearchPage.cs` |
| Tests | `ListingSearchWordRulesTests.cs`, `ListingSearchRankTests.cs` (new); methods added to the T11b classes |

The SQLite path keeps T11b's simple match.

## What was checked

- **Correctness.** Every row of §5.9 and the four gap rows of §5.5 pass on PostgreSQL 16.15, including "Pokémon" written as `e` with a separate accent mark. An ignored last word gives no start to the word before it; when every word is ignored, the last is tried as a start only from 3 characters; "of the" finds "Theatre"; "can" finds "canoe" but not "Trash can"; no search is sent without a text condition. Each word has its own condition, so different words need not stand next to each other (T11-17). The rank numbers reproduce exactly: 607,927; 399,048; 199,524; 121,585; 60,793; 0. Best match orders by rank, then creation time, then ID.
- **Security.** After the cut only `[a-z0-9]` remains; words reach the database only as parameters, and the only text added is the engine's fixed `:*`. Words of 200 characters of every kind the cut keeps give no error. Statement 1 makes PostgreSQL send a notice per ignored word, which Npgsql logs at Debug without the word. T11-35 shows statement 1 holds no marker, only reads and opens no transaction.
- **Tests and CI.** 13 mutations, each caught: the last word whole instead of a start; ignored words kept; the rank scoring the last word as a start; rule 5 with `english`; a shortest start of 4; weights reversed; the rank's last argument 1 (now also by the new T11-19 case); the words joined with "and"; statement 1 outside the time limit; earlier copies of the last word kept (now also by the new call test); an ignored last word passing its start back; no `VACUUM` in the plan harness. CI's PostgreSQL job on `985632d`: 932 tests, 930 passed, 2 skipped (both SQLite only), every T11c test among them.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| CI's PostgreSQL filter (builder) | PostgreSQL 16.15 | 927 passed; 3 failed: the Windows temp-file lock, T11-29 (fixed in `985632d`), T11-55 (a largest listing left by an earlier local run; passes on a fresh database) |
| The same filter with `StageCBasicUITests` (builder) | SQLite | 858 passed, 103 skipped; 2 known environment failures |
| `ListingSearch*`, `DiscoverySearchTests` (reviewer) | SQLite / PostgreSQL 16.15 | 280 passed, 40 skipped / 202 passed on a fresh run |
| The four touched classes after the review additions (builder) | PostgreSQL 16 / SQLite | 68 passed / 44 passed, 24 skipped |
| After merging `main` (T11b, the listing-read fix) | SQLite | `ListingSearch*` and discovery: 176 passed, 36 skipped; the largest-listing and overlapping classes: 20 passed, 1 skipped |
| CI on `17284d8` | GitHub | The PostgreSQL job: 940 run, 937 passed, 3 failed: the three cases of T11b's new T11-07 race test (`ListingSearchWhoTests`), which expected rank 0 in the best-match cursor, true only before T11c. Fixed in the next commit: the test reads the find's rank by database (above 0 on PostgreSQL, 0 on SQLite); `ListingSearchWhoTests` and `ListingSearchPageTests` then passed 49 of 49 on a fresh PostgreSQL 16 and 6 of 6 on SQLite. A WebKit console test (recovery codes) failed in the same run; T11c touches no admin console code |

## Findings

| # | Severity | Where | Finding | What was done |
|---|----------|-------|---------|---------------|
| 1 | Should fix (T11b's helper) | `ListingSearchPlanTests.cs`, `AssertNoFullRead` | It looked only for `Seq Scan on`; a bitmap read of a whole index with only the Active clause passed | Fixed in `1dcede8`: an index or bitmap index scan with no condition, or only the Active clause, fails, except a plain walk of index 2 (spec §13.7 rule 2); a test feeds it real PostgreSQL 16 plans |
| 2 | Nit | `ListingSearchPlanTests.cs` | The plan harness runs `VACUUM ANALYZE`: rows inserted after the word index wait in its list of rows not yet merged, and the planner then avoids it | Recorded. For the speed proof: plans depend on that list's state, which autovacuum and `gin_pending_list_limit` control in production |
| 3 | Nit | `ListingSearch.cs` | A word typed twice: spec §9.5 read literally would make "lam lam" ask more than "lam", against §5.1 rule 6. Repeats are sent once, and an earlier copy of the last word gives way to its start | Recorded, to be written into the specification at T11's close; a call test through the route added in `3d16b26` |
| 4 | Nit | `ListingSearchPageTests.cs` | T11-29 read the expected rank from the code under test | `3d16b26`: also asserts the rank is above 0 on PostgreSQL and 0 on SQLite |
| 5 | Nit | `ListingSearchStore.cs` | Only the known-flaw test guarded the rank's last argument | `3d16b26`: a T11-19 case where a long listing with the word in its name comes before a short one with it in a property |
| 6 | Nit | T11-55 (T11b's test) | On a busy local machine, loading the largest listing can run past the 2,000 ms limit; the test database is not dropped between local runs | Recorded. It passes in CI on a fresh database. The cost of loading very large listings within the limit is the first of the limits put to the owner |

## Departures from the plan, recorded

- The rank's weights are written with doubled braces only when the text is handed to EF Core's raw query, which reads it as a format string; the SQL sent to the database is the specification's.
- New files the plan did not list: `ListingSearchLastWord.cs`, an optional `LastWord` parameter on `ListingSearchPageQuery`, and `FindIgnoredSearchWordsAsync` on the repository for statement 1.
- Two of T11b's plan tests search for "item", a word every harness listing holds, so that walking index 2 is still the right plan; their assertions are unchanged.
