# T11d: the search filters

| Field | Value |
|-------|-------|
| Scope | T11d of the T11 implementation plan, section 6: the filters intent, category, state, city, ZIP, value range and time window (spec §7: checks, refusal rows 2 and 8 to 20 in order and wording, trimming and case, how each matches and what it does to a listing without that field; §7.3, §7.5, §7.6; §9.5's filter lines; §13.7's plan rules; filter values as privacy markers); tests T11-03 rows 2 and 8 to 20, T11-04's state clause, T11-07, T11-21 to T11-25, the filter parts of T11-35 to T11-38, T11-42 rule 2 for F1 to F9, M1, M2, and T11-49 |
| Branch | `claude/t11d-filters` from T11b (`d769763`), pull request #104: `c53e0d4` to `0103417`; review fixes `2e05285`, `76e4fd8`, `4a4173d`; `main` merged in after T11b, the listing-read fix and T11c (`5fb5bd9`) |
| Date | 2026-11-29 |
| Review | One independent, adversarial reviewer, with three lenses: correctness against the specification, security, and tests and CI. It did not write the change. It ran the tests on SQLite and on a throwaway PostgreSQL 16, tried 20 mutations and seven probes, fuzzed every parameter, read CI's PostgreSQL results, and re-reviewed each fix. |
| Result | **Merge.** No blocker. Should-fix 1 and 2 and nits 3 and 4 are fixed; the regression the first fix brought in is fixed; nits 5 to 7 are recorded. |

## What was built

| Plan item | Where |
|-----------|-------|
| The checked filters and their names for the time-limit line (`intent,category,state,city,zip,value,time`, or `none`) | `src/Dealoware.Domain/Artifacts/ListingSearchFilters.cs` (new) |
| Row 2 (a control character in `intent`, `city` or `valueUnit`) first, then rows 8 to 20 in the table's order with the exact wording; category and state read by the create's own functions; the unit trimmed and upper-cased; strict readers for plain numbers (§7.5) and dates and times (§7.6) | `src/Dealoware.Application/Search/ListingSearchFilterReader.cs` (new), `ListingSearchQuery.cs`, `ListingSearch.cs` |
| The filter lines of statement 2, in the forms of §7.3 and §9.5, on both databases: one `EXISTS` holds a value's unit and both bounds; one `EXISTS` holds a period's overlap with the window; on SQLite intent and city through `lower(trim(…))`, times as the stored fixed-width text, amounts through EF Core's `ef_compare`; on PostgreSQL a time bound finer than a microsecond goes to the whole microsecond on its own side, and the last moment is kept as it is | `ListingSearchStore.cs`, `ListingSearchPage.cs` |
| Tests | `ListingSearchFilterTests.cs`, `ListingSearchFilterRefusalTests.cs` (new); sections added to the T11b classes and to `ListingSearchPlanTests` |

## What was checked

- **Correctness.** Rows 2 and 8 to 20 match the specification word for word and in order. Trimming uses .NET's white-space set, the set of §2; a blank value counts as left out. Every filter matches as §7 says on both databases, with negative and 18-digit amounts, equal bounds, `-0`, several values and periods per listing, open windows, offsets and zones. Filters combine with words, both orders and cursor walks where the filter leaves listings out between pages (limits 1, 2, 3 and 7). `Filters=` follows §10.3.
- **Security.** Every filter value is a parameter; the statement text is fixed. `%`, `_` and `\` mean themselves. Every filter line is joined with `AND`, so no filter can widen who is shown (a mutation to `OR` failed five tests, T11-07 and T11-38 among them). About 40 odd values per parameter on both databases, and invalid UTF-8 through HTTP: only 200 or 400, never 500 or an Error line. U+0000 cannot reach PostgreSQL through a free-text filter (row 2).
- **Tests and CI.** 20 mutations on SQLite: 17 caught at first; the two that survived (the time window split into two `EXISTS`, 16 digits allowed) are caught after fixes 2 and 3; one changed nothing. On PostgreSQL an intent line without `btrim` fails T11-42. T11b's tests were only added to.
- **The plans.** Each filter's own index is used with a condition on its first column (intent index 6, state with city index 5, ZIP index 4, the M1 and M2 mixes index 3); category alone and state alone walk index 2, which §13.7 rule 2 allows. After T11c was merged in, the filter plans search for a word every harness listing holds, so that the filter must do the narrowing, and each must pass T11c's stricter full-read check as well as the first-column check; they are also planned with a rare word that the word index may serve.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| `ListingSearch*`, `DiscoverySearchTests` (reviewer) | SQLite / PostgreSQL 16 | 335 passed, 14 skipped / 347 passed, 2 skipped |
| CI on `0103417` | GitHub | all nine checks passed; the PostgreSQL job 1,075 passed, 2 not run (SQLite only) |
| The fixes `2e05285`, `76e4fd8` (re-review) | SQLite / PostgreSQL 16 | 168 passed, 4 skipped / 172 passed, with one regression found at the last moment (finding 8) |
| `4a4173d` | SQLite / PostgreSQL 16 | `ListingSearchFilterTests` 11 of 11 on each; without the fix T11-24 fails on PostgreSQL |
| After merging `main` (`5fb5bd9`) | SQLite / PostgreSQL 16 | `ListingSearch*` and discovery: 343 passed, 38 skipped / 379 passed, 2 skipped (SQLite only) |

## Findings

| # | Severity | Where | Finding | What was done |
|---|----------|-------|---------|---------------|
| 1 | Should fix | `ListingSearchStore.cs` | On PostgreSQL, Npgsql rounded a `timeFrom` with a 7th fractional digit to the nearest microsecond, so the window grew (SQLite was right) | Fixed in `2e05285`: on PostgreSQL `timeFrom` goes up and `timeTo` down to the whole microsecond; T11-24 cases on both databases |
| 2 | Should fix | `ListingSearchFilterTests.cs` | No test pinned "one of the listing's periods overlaps": splitting the window into two `EXISTS` passed | Fixed in `2e05285`: a listing with Jan 1–2 and Jun 1–2 periods is not found by a March window |
| 3 | Nit | `ListingSearchFilterRefusalTests.cs` | Allowing 16 digits passed every test | Fixed in `76e4fd8`: `0000000000000001` refused |
| 4 | Nit | `ListingSearchPlanTests.cs` | The plan check accepted any condition, not one on the index's first column | Fixed in `76e4fd8` |
| 5 | Nit | the plan settings | Switching off planner routes proves a plan with no full read exists, not that PostgreSQL picks it | Recorded. The real guard is the full-size plans of the speed proof (§13.8 item 4); F2 to F5 and F9 are the plans to read there |
| 6 | Nit | the search function | Through HTTP a lone surrogate cannot reach a filter; a direct caller (T22) could pass one into a free-text filter | Recorded for T22 |
| 7 | Nit | privacy markers | State and category come from fixed lists, so they cannot be markers; a ZIP is checked as `zip=NNNNN` in logs and traces | Accepted |
| 8 | Regression (re-review) | `ListingSearchStore.cs` | Npgsql stores the last moment as `infinity`; rounding it down made `timeTo` at the last moment miss on PostgreSQL | Fixed in `4a4173d`: the last moment is kept as it is; a T11-24 case on both databases |

## Departures from the plan, recorded

- SQLite stores decimals as text, so amounts are compared with `ef_compare`, the function EF Core's SQLite provider adds; it only ever receives a decimal the engine parsed.
- The filter plans' own planning helper switches off hash and merge joins for the planning only.
