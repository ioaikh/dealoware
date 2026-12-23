# T11g: the search's settings, its gate, and the memory rule

| Field | Value |
|-------|-------|
| Scope | A piece added to T11 after its speed proof and the third measurement round (`round3.md`), under the owner's decision 87 of 2 December 2026 ("take the free fix, decide at growth"): spec §10.2 (the search's settings and the memory rule), §10.4 point 10 (the operator's note), T11-60, HLS E2.3's row |
| Branch | `claude/t11g-search-settings` from `main`, pull request #110: `59d8ca4`, `bb96e30`; review fixes `fbe9f27`, `c753e1a`; `main` merged at `d97f740` (with #111); re-review fixes `ce9a8a8`, `1f358ac`; second re-review fixes `bc52b0c`, `b38f91e`, `d12322c`; a cross-reference fixed with this record |
| Date | 2026-12-02 |
| Review | One independent, adversarial reviewer, who did not write the change, in four rounds. Each round ran the search classes on a throwaway PostgreSQL 16 and tried mutations; the second measured the plans of filtered statements; the fourth built three wiring breaks. |
| Result | **Merge.** Every should-fix is fixed; two nits remain open, recorded below. |

## What was built

| Change | Where |
|--------|-------|
| On PostgreSQL each search reads in its own read-only transaction, read committed, with `SET LOCAL effective_io_concurrency = 64`, `work_mem` from the engine's setting, `hash_mem_multiplier = 1` and `max_parallel_workers_per_gather = 0`; the settings end with the transaction | `ListingSearchStore.cs` |
| A gate: at most a set number of searches read PostgreSQL at once in one engine task; the wait for a place counts against the search's time limit, and a search that gets no place in time is refused with the time-limit refusal; a place is given back on every path | `ListingSearchGate.cs` |
| Two engine settings, read and checked at start-up: `Search:Places` (1 to 16, default 1) and `Search:WorkMemMegabytes` (16 to 64, default 16). A value out of range, signed, decimal, with a unit or not a number stops the engine (exit 1). One start-up line names the values and the bound, e.g. `[Search] Places: 1, WorkMemMegabytes: 16, at most 144 MB per engine task` | `ListingSearchOptions.cs`, `Program.cs`, `DependencyInjection.cs` |
| `work_mem` enters the fixed SQL text only as an integer from the checked setting, checked again against 16 to 64 where the text is made and written in the invariant culture, so only digits enter it; the places never reach SQL | `ListingSearchStore.SearchSettingsSql` |
| The speed-proof script gives the engine it starts 3 places and 32 MB, and the record names them | `tools/Dealoware.SearchProof/proof.sh`, `ProofRecord.cs` |
| Tests | `ListingSearchSettingsTests.cs`, `ListingSearchOptionsTests.cs` (new), `AdminHostFailClosedExitTests.cs`, and updates to the privacy, largest-read and proof-tool tests |

## The memory rule (spec §10.2)

Engine tasks × places × 9 × `work_mem` ≤ a quarter of the database server's memory. Nine is the most sorts, bitmaps, stored steps and hash steps one search statement was found to plan; `work_mem` stays at least 16 MB, and below that the places are lowered.

| Server | Values | Bound | A quarter of the server |
|--------|--------|-------|-------------------------|
| Production, RDS db.t3.micro, 1 GB, one engine task | the defaults: 1 place, 16 MB | 144 MB | 256 MB |
| The speed proof's server, 4 GB | 3 places, 32 MB | 864 MB | 1,024 MB |

A second engine task on production would make 288 MB, above its quarter, so it needs a larger server first or the rule recomputed. The rule is checked at every change of server size or of the number of engine tasks, and as the listing table grows, beside the statistics-target check of §10.4 point 10. The code checks the ranges, not the rule; the rule is the operator's, and the spec says so.

Why 16 and 32 MB are enough: a bitmap counts about 64 bytes of `work_mem` per heap page it keeps exact, so 16 MB keeps about 262,000 pages exact and 32 MB about 524,000, against 111,920 for M1, the largest bitmap measured at 10 million listings. A hash larger than `work_mem` goes to disk in batches. The measurements of round three ran at 64 MB; the final speed proof confirms 32 MB.

## Findings

| # | Round | Severity | Finding | What was done |
|---|-------|----------|---------|---------------|
| 1 | 1 | Should fix | `SET LOCAL work_mem` did not bound memory when many searches run at once | Fixed in steps: no parallel workers and a gate (`fbe9f27`); hashes held to `work_mem` and the bound stated (`ce9a8a8`, `1f358ac`); then, because the stated 2.25 GB was unsafe on the 4 GB server and nothing was stated for the 1 GB production server, the places and `work_mem` became checked engine settings with the rule above (`bc52b0c`, `b38f91e`, `d12322c`) |
| 2 | 1 | Should fix | CI red on `AdminEditApiTests.E6_TdAdm178`, a test that depended on the date | Fixed separately in #111, merged into the branch at `d97f740` |
| 3 | 1 | Should fix (spec wording) | F9 "not helped", N13's wording, the method of the settings' measurement | Fixed in `c753e1a`, as `round3.md` gives them |
| 4 | 1 | Nit | The find and the loads read at different moments (T11b nit 4's race unchanged) | Recorded in `c753e1a`: repeatable read is an option not taken |
| 5 | 1 | Nit | Locks are held for the whole search, so a migrate step can wait behind running searches | Stated in `c753e1a` and `1f358ac`, with the queueing of other reads and writes behind a waiting `ALTER TABLE` |
| 6 | 1 | Nit (tests) | The search ending its own transaction, the rollback when the settings command fails or is cancelled, and the wait counting against the time limit were not tested | Fixed in `fbe9f27` and `ce9a8a8`; the wait test fails under `EnterAsync(CancellationToken.None)` ("refused after 3,016 ms") |
| 7 | 2 | Nit | The cap is per engine task | Stated in `1f358ac` |
| 8 | 3 | Nit | The review's measurement was credited to 10 million listings; it was 1 million synthetic listings on the reviewer's own server | Fixed in `b38f91e` |
| 9 | 4 | Nit | The statistics-target check was cited as point 10 of §12.1; it is point 10 of §10.4 | Fixed with this record, in the spec and the plan |
| 10 | 4 | Nit, open | The proof's record writes the values the script gave the engine, not the values the engine read | The closing record of T11 copies the engine's own start-up line from the proof's engine log and checks it against 3 and 32 |

## What was checked

- **No configuration or caller text reaches the SQL.** Each setting is read with `NumberStyles.None` in the invariant culture after a trim; nothing in the repository uses the `Search` section otherwise.
- **A bad setting stops the real process.** `Process_Production_SearchPlacesOutOfRange_ExitsWithCode1` starts the real engine with `Search__Places=17`: exit 1, the setting's own line, no stack trace.
- **The defaults reach production by the tests' path.** The settings are registered from `Program.cs` before the infrastructure, whose fallbacks then change nothing; no deployment file sets `Search__*`. Three wiring breaks (the store ignoring its setting, the gate built with the default, `Program.cs` not registering what it read) each failed tests, one of which reads `work_mem` = 32MB on the server.
- **The gate.** No place leaks on any path (a cancelled wait takes none; a fault or cancel after taking one gives it back; a second dispose does nothing), no deadlock with the connection pool (a search waits for a place before it opens a connection), SQLite never waits, and no other request touches the gate.
- **Plans.** On 500,000 listings, 1,440 statements as sent planned identically with `hash_mem_multiplier` at 1 and at 2, and the timing differences were within noise (M1 +6%, M2 −11%, F9 +3%).
- **The numbers agree** across the spec, the release note, the code comments and the tests.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| Builder, after the last fix | SQLite / PostgreSQL 16 | 478 passed, 59 skipped / 537 passed, 2 skipped, 6 failed: Production-host start-up tests refusing the test's superuser login, as designed; they fail the same way before the change, pass on SQLite, and are outside CI's PostgreSQL filter (confirmed by the reviewer) |
| Reviewer, fourth round: `ListingSearch*`, `DiscoverySearchTests`, `ListingLargestRead`, `AdminHostFailClosedExitTests` | PostgreSQL 16 | 469 passed, 2 skipped (SQLite only) |
| CI on `d12322c` | GitHub | all nine checks passed |
