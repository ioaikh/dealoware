# T11h: the search runs with JIT off, and the proof's plans under the engine's settings

| Field | Value |
|-------|-------|
| Scope | A piece added to T11 after the final 10-million-listing speed proof on `c603b34` (T11f and T11g), under the owner's decision 87: spec §10.2 (the search's settings), §13.8 item 4 (how the plans are taken), T11-60, and the implementation plan's release note point 10 |
| Branch | `claude/t11h-search-jit` from `main` at `00e2399`, pull request #114: `ac23bcd`, `0b89e21`; review's wording nits `a5b41d4` |
| Date | 2026-12-02 |
| Why | The proof passed 12 of 33 judged searches, with no wrong answer. Its plans showed PostgreSQL compiling the two-step newest-first statement with JIT: the estimated cost of the step that is never executed (about 1,080,000 for N7, `q=beside`) passes `jit_above_cost` (100,000) and the inline and optimize thresholds (500,000). N7's work took about 0.5 ms; its JIT took 248 ms (optimization 134, emission 100). JIT appeared in 24 of the 36 captured plans, at up to about 1,050 ms. Common-word newest-first searches had medians of 215 to 400 ms, against 35 to 90 ms before T11f. The proof's plans also showed parallel workers, which the engine does not use: the plan step did not run under the engine's settings. |
| Review | One independent, adversarial reviewer, who did not write the change. It ran the search classes on a throwaway PostgreSQL 16 with JIT available, tested the settings text as a login with no special right, checked the figures against the proof's record, and tried a mutation of the plan step. |
| Result | **Merge.** No blocker or should-fix. Two wording nits are fixed in `a5b41d4`; one test nit is answered by a check in the closing record. |

## What was built

| Change | Where |
|--------|-------|
| `SET LOCAL jit = off` joins the search's fixed settings text, after `max_parallel_workers_per_gather = 0`; set for the search's own transaction only | `ListingSearchStore.SearchSettingsSql` |
| The proof tool's plan step runs each `EXPLAIN (ANALYZE, BUFFERS)` in a read-committed transaction that starts with the engine's own settings text (the one `SearchSettingsSql`, now public, at the proof's `work_mem` passed by `proof.sh`), then rolls back; the old plain explain is gone | `tools/Dealoware.SearchProof/PlanCapture.cs`, `proof.sh` |
| Tests: `jit` reads off inside the search's transaction, before every statement, and is back at the server's value on the same server process after an answer, a time-limit cancel, or a settings command that fails or is cancelled; a session made eager for JIT and parallel workers shows `JIT:` and `Workers Planned` without the settings and neither under them | `ListingSearchSettingsTests.cs`, `ListingSearchProofToolTests.cs` |

## What was checked

- **Every statement that reads listings runs under `jit = off`.** The find and the loads run inside the search's transaction; the start-up warm-up goes through the same calls. Statement 1 runs before the transaction, by design; its plan is a function scan over the words (cost about 2), far below any JIT threshold.
- **The value comes back.** With no reset when a connection returns to the pool, the next command on the same server process reads `jit` at the server's value after every path.
- **Nothing widened.** `SearchSettingsSql` is a pure function of an integer and checks 16 to 64 itself; the engine passes the value checked at start-up, and the proof tool parses `--work-mem` with `NumberStyles.None`.
- **The proof's plans.** Every `EXPLAIN` of the tool now goes through the settings; `count`, `cursors` and `writes` do not explain, and `run` goes through the engine over HTTP.
- **The effect,** measured by the builder on 500,000 listings (PostgreSQL 16, 2 cores, 4 GB), each statement as sent, median of 7 interleaved runs. At the server's own thresholds the common-word costs are about 48,000, so JIT never fires at that size. With the thresholds scaled by the data's size (1/20), N7 took 1,049 ms with JIT and 1.1 ms without; two other 10% words 208 against 0.4 ms and 296 against 0.6 ms. The reviewer checked the figures quoted from the proof's record and did not re-run these timings.
- **Mutations.** Removing `jit = off` fails 5 tests. Skipping the settings in the helper fails the new plan test.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| Builder: `ListingSearch*`, `ListingLargestRead`, the host start-up classes, `DatabaseMigrationBaseline` | SQLite | 434 passed, 60 skipped |
| Builder: `ListingSearch*`, `ListingLargestRead`, `DatabaseMigrationBaseline`, `DatabaseCheckPostgres` | PostgreSQL 16 | 485 passed, 2 skipped |
| Reviewer: `ListingSearch*`, `DiscoverySearchTests`, `ListingLargestRead` | PostgreSQL 16, JIT available | 465 passed, 2 skipped (SQLite only) |
| CI on the branch | GitHub | the nine checks; merged only when all pass |

## Findings

| # | Severity | Finding | What was done |
|---|----------|---------|---------------|
| 1 | Nit (test) | No test proves that the plan step itself uses the settings: replacing them with `SELECT 1` in `CaptureAsync` passed, as no test calls it | Open. The closing record of T11 checks the repeated proof's plans for `JIT:`, `Gather` and `Workers Planned`, which a plan taken outside the settings would show on 10 million listings |
| 2 | Nit (docs) | "Amazon RDS has `jit` on by default" was stated without a source | Fixed in `a5b41d4`: the spec and the plan give PostgreSQL 16's default and do not assume the live database's value; the setting is right either way |
| 3 | Nit (docs, older) | The spec's RDS bullet said "Both are…" though five settings are set, and named release-note lines that do not exist | Fixed in `a5b41d4`: it names all five, and points to check 4 after the release (a live search finds a listing), which a refused `SET` would fail |
| 4 | Report only | The refill pass's stale count and rounds, the discovery list and the admin listing lists run with the server's JIT and could pay compile time on 10 million listings; an engine-wide `jit = off` (on the engine's login or its connection string) would be a separate change with the owner's OK | Recorded for the growth step (decision 87). Not measured; not in T11's scope |
