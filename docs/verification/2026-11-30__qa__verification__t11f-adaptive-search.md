# T11f: newest first in two steps, and the word list's statistics

| Field | Value |
|-------|-------|
| Scope | A piece added to T11 after its speed proof: spec §9.5 (statement 2 on PostgreSQL in two steps), §10.2 (what newest first costs, and what remains bound by memory), §10.4 point 10 (the operator's note), §12.1 (a second migration), §13.7, §16 (T11-58, T11-59) |
| Branch | `claude/t11f-adaptive-search` from `main` at `c5bafcf`, pull request #108: `ad1a0ee`, `e541763`, `b700ba8`, `8e2143a`; review fixes `d29cc31` |
| Date | 2026-11-30 |
| Why | The 10-million-listing speed proof of 29–30 November 2026 (PostgreSQL 16, 2 cores, 4 GB) found that PostgreSQL walked the newest-order index for rare words, words no listing holds, words held only by old listings, and filters that leave few matches, reading millions of rows: 41 to 96 s for those searches, refused at the time limit in the timed run. The specification's design had relied on PostgreSQL choosing well by itself. |
| Review | One independent, adversarial reviewer, who did not write the change: correctness, cost, security and limits, tests and CI. It ran the search and migration classes on a throwaway PostgreSQL 16, measured both statements on a 2-million-listing table of its own, read CI's PostgreSQL results, tried 10 mutations, and re-reviewed the fixes. |
| Result | **Merge.** No code fault in the two steps. Should-fix 1 to 3 and nits 4 to 6 are fixed in `d29cc31`. |

## What was built

| Change | Where |
|--------|-------|
| Migration `20261130000100_ListingSearchWordStatistics`: the word list's statistics target set to 1,000 on PostgreSQL only (no ANALYZE run by the migration); the same statement in the start-up schema path, from the one rules class | migration, `ListingSearchRules.cs`, `DatabaseSchemaBootstrap.cs` |
| Newest first on PostgreSQL in two steps inside one statement: step 1 reads the newest K = 50,000 Active listings after the cursor's place under a row bound and applies the words, filters and own-listings rule; step 2, only when step 1 does not fill the page, finds the matches through the word index or a filter's index (a materialized common table expression with no order or limit inside) and orders and limits outside | `ListingSearchStore.cs` |
| A filter set that no index narrows (a value range and/or a time window, with no intent, category, state, city or ZIP) is sent as the single statement, as before | `ListingSearchStore.NoIndexNarrowsTheFilters` |
| Best match and SQLite keep their single statement | `ListingSearchStore.cs` |
| Tests: T11-58 (the statistics target after migrate, Down, Up and the start-up path); T11-59 (whole walks of 17 searches × 2 page sizes × 5 values of K, with ties of three, page for page and cursor for cursor against the single statement; step 1 alone answers common words; step 2 answers rare, absent and old-only words and filters with no match; plans) | `ListingSearchWordStatisticsTests.cs`, `ListingSearchStepsTests.cs` (new), `ListingSearchPlanTests.cs` |

## The two numbers, and why

- **K = 50,000.** Measured on 500,000 made-up listings in a 2-core, 4 GB PostgreSQL 16: when step 1 finds nothing it reads about 6,000 pages, 27–36 ms warm. At 50,000, a search matching at least about 0.1% of the newest Active listings is answered by step 1; from the measured pages, the break-even with step 2 at 10 million listings is near 58,000.
- **Statistics target 1,000.** A rare word's estimate falls from 0.198% of listings (the default) to 0.011%, nine times under the point (about 0.095% at 10 million) above which PostgreSQL walks the newest-order index. One analysis samples 300 × target listings, capped by the table's size: about 340 MB on the proof's data, up to about 1 GB with large rows. A target of 10,000 needed more than 4 GB and stopped the proof's 4 GB server.

## What was checked

- **Correctness.** Step 1 reads the newest K after the cursor's place in a strict order, so if it fills the page no older listing can come first, and its rows are the single statement's first rows; otherwise step 2 runs the same conditions with the same place. Both steps are one statement and see the same data. Step 2 never runs when step 1 is full because PostgreSQL turns the row-independent count condition into a one-time filter checked first; this is structural, confirmed under a generic plan, and pinned on PostgreSQL 16 by the plan test's "never executed".
- **Security and limits.** Every value, K included, is a parameter; the statement starts with `SELECT` and writes nothing; it is still one statement under the same time limit and log line.
- **Mutations, all caught:** step 1 used when only partly full; both steps run when step 1 is full; no cursor place in step 1; step 1 reading the oldest K; step 1 without its row bound; ties by ID ascending; never sending the single statement for value and time filters; any filter sending it; dropping the value-or-time condition; not counting ZIP as narrowing.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| The full CI PostgreSQL filter (builder) | PostgreSQL 16 in Docker | all passed except the known Windows temp-file lock test |
| The full suite (builder) | SQLite | 3,353 passed; 6 Windows-only failures, none in search |
| `ListingSearch*`, discovery, migration baseline, release rules, database check (reviewer) | PostgreSQL 16 | 505 passed, 2 skipped (SQLite only) |
| After the review fixes | PostgreSQL 16 / SQLite | the touched classes 22 of 22 / 428 passed, 50 skipped; `ListingSearch*` 399 passed, 2 skipped (reviewer) |
| CI on `8e2143a` and `d29cc31` | GitHub | the PostgreSQL job 1,152 of 1,154 passed on `8e2143a` (2 SQLite-only not run), every new class ran |

## Findings

| # | Severity | Finding | What was done |
|---|----------|---------|---------------|
| 1 | Should fix | A value range or time window alone made step 2 read the listing table in full, against §13.7 rule 2 and T11-42 | Fixed in `d29cc31`: that filter set is sent as the single statement, and T11-42 holds with no exception |
| 2 | Should fix | A common word with a window just past the newest K took 398–419 ms in two steps against 44–56 ms as the single statement (2 million listings), and the gap grows with the table | Fixed in `d29cc31` by the same routing; a walk and a plan test pin it |
| 3 | Should fix | The operator's note implied that only the operator applies the statistics target | Fixed in `d29cc31`: §10.2, §10.4 point 10 and the migration's comment say the routine analysis applies it by itself with the same memory, that the memory grows only past about 300,000 listings, and that the operator checks the server before then (a lower target or a larger server, with the owner's OK) |
| 4 | Nit | The guarantee that step 2 never runs rests on PostgreSQL's one-time filter | Fixed in `d29cc31`: §9.5 states it; T11-59 pins it |
| 5 | Nit | Setting the target takes a ShareUpdateExclusiveLock and can wait behind a manual ANALYZE or an anti-wraparound vacuum | Fixed in `d29cc31`, in §12.1, the migration and the rules class |
| 6 | Nit | Step 1 carries a fixed list of columns | Fixed in `d29cc31` with a comment; the T11-59 walks catch a miss |

## What T11f does not fix (spec §10.2)

On a database server whose memory does not hold the listing table, and with the data read cold: words held only by old listings (step 2 reads every match: 9.3 s for a 1–5% word at 10 million listings on 4 GB); a common word under a value or time filter whose matches lie far back (walked under the row limit; a window with no match reads every Active listing); best match on middling-frequency words. These go to the owner with the speed proof's second run.
