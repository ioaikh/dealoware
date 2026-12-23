# T11: closing record (search)

| Field | Value |
|-------|-------|
| Scope | Closing T11 of the General Plan (Stage 1): search with a text index, filters and pages. HLS items E2.1 and E2.3. The implementation plan's section 11 ("Closing T11"), item by item against the General Plan's "When a task is closed" list; and the speed proof of spec §13 (plan section 8) |
| Documents | [Architecture step](../architecture/2026-11-29__sa__architecture__t11-search.md), [specification](../specs/2026-11-29__spec__spec__t11-search.md), [implementation plan](../plans/2026-11-29__devplan__plan__t11-search.md), each corrected at the close where the build departed from it, or where the owner decided after the proof (section 4) |
| Branch | `claude/t11-close`: drafts of 29 November 2026 (`d471a53`, `b34cb21`), brought up to `main` at `a231c51` (pull request #115 merged), with the proof script's fix `2ec4774`; this pull request |
| Date | 2026-12-03 (drafts 2026-11-29; the proof's clean run 3 December 2026, 09:34 to 10:49 UTC) |
| The owner's decisions | PRD decision 87 (2 December 2026, 15:08 ET) and PRD decision 90 (3 December 2026, 04:29 ET and, after a correction, before 06:36 ET): the proof's misses are known limits at 10 million listings, or searches near the target, decided at the growth step; T11 closes; the time limit stays 2,000 ms (section 5.5). At the close, the owner's answer on how the time limit's rule reads: at least about 1.5 times the slowest call of the searches expected to answer (section 5.7) |
| Time zones | The Started column of section 5.1 and every date and time of the proof's run (sections 5.1 to 5.10) are UTC, as the tool writes them. The times of the owner's decisions and answers (the owner's decisions row; sections 1, 2, 3.1, 4 and 5.5) are ET |
| Evidence | The tool's full output of each run (every class word, every plan in full) is kept privately by the project, by PRD decision 90; this record keeps its summary tables |
| Review | One independent, adversarial reviewer, who did not write this record. It compared every table's figures by script against the four runs' own files (read only), and the prose figures it could trace by hand, reparsed run 4's 36 plans, checked each miss against its decision, the time limit's arithmetic, the closing list's twelve pull requests with `gh`, the release note, the specification against the code, `proof.sh`, and privacy. Verdict: fix first; two should-fix findings and six nits, all fixed with this record (section 7); on re-check, merge, with two wording nits fixed |
| Result | **T11 closes** when this pull request merges with CI green on `main`, by PRD decision 90 |

## 1. What was merged

| Pull request | What | Merged into `main` as | Record |
|--------------|------|-----------------------|--------|
| #99 | The three T11 task documents: architecture step, specification (T11-01 to T11-57), implementation plan | `46a8ef3` | Reviewed in the pull request (documents only) |
| #100 | **T11a**: each listing's searchable text on its row, the mark, the word list, the seven indexes, the refill pass, the one migration | `2d726e4` | [t11a-search-text](2026-11-29__qa__verification__t11a-search-text.md) |
| #102 | **T11b**: the search call, who is shown (own listings left out), pages by cursor, the time limit and its 422 | `ab43db1` | [t11b-search-call](2026-11-29__qa__verification__t11b-search-call.md) |
| #101 | **The listing-read fix**: each collection of a listing read by its own statement. A fault already on `main`, found while building T11a; approved by the owner on 29 November 2026 at 15:25 ET as its own pull request | `1f61ff6` | [listing-split-reads](2026-11-29__qa__verification__listing-split-reads.md) |
| #103 | **T11c**: the word search on PostgreSQL and best match | `2d37e62` | [t11c-word-search](2026-11-29__qa__verification__t11c-word-search.md) |
| #104 | **T11d**: the filters | `2b78794` | [t11d-filters](2026-11-29__qa__verification__t11d-filters.md) |
| #105 | **T11e**: the speed-proof tool and its script | `71ab025` | [t11e-speed-proof-tool](2026-11-29__qa__verification__t11e-speed-proof-tool.md) |
| #106 | The proof script gives `openssl` Windows paths on Windows, and says so when `openssl` fails. Found at the proof's second start; no engine code changed | `fb78e0c` | Reviewed in the pull request |
| #109 | The proof tool asks again for an untimed cursor page that the time limit refused, and counts the retries in its record. No engine code changed | `d57f521` | Reviewed in the pull request |
| #108 | **T11f**, added after the first speed proof: newest first in two steps inside one statement; the word list's statistics target, a second migration | `29cb6b2` | [t11f-adaptive-search](2026-11-30__qa__verification__t11f-adaptive-search.md) |
| #110 | **T11g**, under PRD decision 87: each search in its own read-only transaction with its own settings; at most `Search:Places` searches at once per engine task; the memory rule | `c603b34` | [t11g-search-settings](2026-12-02__qa__verification__t11g-search-settings.md) |
| #114 | **T11h**, after the proof's run on `c603b34`: JIT off for the search; the proof's plans taken under the engine's settings | `5f6f11d` | [t11h-search-jit](2026-12-02__qa__verification__t11h-search-jit.md) |
| This pull request | This record; the proof script's fix (`2ec4774`: it connects by `127.0.0.1`, and its certificate names `127.0.0.1`); the specification, architecture step and plan as corrected at the close (section 4) | when it merges | This record |

Every piece had a builder and a separate adversarial reviewer, who did not write it, tried to break it, and re-reviewed each fix. Each piece's record lists its findings and what was done.

## 2. The General Plan's closing list, item by item

| Item | How T11 meets it | Holds |
|------|------------------|-------|
| 1. The code is merged and the automated tests pass | The twelve pull requests of section 1 before this one are merged; each merged after its CI ran on its last commit, and each piece's record gives its runs and the PostgreSQL job's results. This pull request changes the proof script and documents only; its CI runs every job. | Yes, when this pull request's CI and `main`'s are green |
| 2. The tests named in the specification pass, and each HLS item has at least one | T11-01 to T11-46, T11-49 to T11-57 and T11-58 to T11-60 run in CI, on SQLite in the main job and on PostgreSQL 16 in the PostgreSQL job, as each piece's record shows (spec §16 maps each rule of E2.1 and E2.3 to its tests). T11-43 is the upgrade rehearsal. **T11-47 and T11-48 are the proof's**: section 5. | Yes for CI. T11-47 holds (section 5.2). T11-48: the run is complete and every answer is right; 19 of 33 judged searches meet the 500 ms mark, and the 14 that do not were put to the owner and recorded by PRD decisions 87 and 90 (section 5.5) |
| 3. The security review at each step has passed, and nothing it found is left open without the owner's acceptance | Each piece's adversarial review and re-review ended **Merge** (section 1). Every blocker and should-fix was fixed in its pull request, with two exceptions: T11a's finding 1, a fault already on `main`, was fixed by #101; T11b's finding 3 became a named limit. Three named limits were accepted by the owner on 29 November 2026 at 18:08 ET (section 3.1). The proof's misses went to the owner before T11 closes (spec §13.6 rule 7) and are recorded by PRD decisions 87 and 90 (section 5.5). The open nits of T11g and T11h that point to this record are answered in section 3.2. | Yes |
| 4. Where the task changes a database, existing data survives the change and the previous release still runs | Two migrations, additions only: `20261129000100_ListingSearchWordList` (T11a) and `20261130000100_ListingSearchWordStatistics` (T11f, a statistics target and no data). The release migration check (T11-40); the upgrade rehearsal from the last release in every piece's CI, in which the previous release writes a listing on the new schema and a second participant finds it by search (T11-43); rows of the previous release are stale and refilled (T11-44, T11-54); the database check's fingerprint leaves the search columns out (T11-57); the statistics target after migrate, Down and Up (T11-58). | Yes |
| 5. Where the task touches the contract between the Platform and the engine, the contract tests pass on both sides | Not touched. The search answer keeps every field and gains `nextCursor` (T11-01). | Not applicable |
| 6. What is needed to run the task's work is in place: its alerts, and a note for the operator if anything is done by hand | No alert is added (spec §10.4). The operator's note is in the plan, section 12, points 1 to 10, with the search's two engine settings and the memory rule (point 10), and goes with the release note. A proposal for an alarm on a run of newest-first time-limit lines goes to the owner with the release note, as a deployment change outside T11. Nothing is done by hand: the refill runs in the migrate step and in the engine. | Yes |
| 7. The General Plan's private tracker names the pull request or the document that proves it | Pull requests #99 to #106, #108 to #110, #114 and this one; the eight piece records, the listing-read fix's record and this record, which holds the proof | Yes, when the tracker's T11 row names them |

Releasing to production is not part of closing. It is the next step, with the owner's recorded OK (plan section 12).

## 3. Accepted limits, and findings recorded

### 3.1 The three limits the owner accepted on 29 November 2026

Accepted by the owner on 29 November 2026 at 18:08 ET, as recommended. Each is written in the specification, section 5.10.

| # | Limit | Until | Where it comes from |
|---|-------|-------|---------------------|
| 1 | Two or three listings at the largest allowed size on one page can make a search for their words answer 422, for every caller. The time limit covers loading the page; measured on PostgreSQL: one such listing 1.1 to 2.1 s, two on a page refused one search in two, three always | T18, which sets size limits on every endpoint | T11b review, finding 3; spec §5.10 item 7, §10.1 |
| 2 | No speed limit for each caller on search. Each call is bounded: at most 100 results a page, 200 characters and 10 words, the time limit | T18 | Plan section 11, item 3; spec §5.10 item 8, §10 |
| 3 | A word PostgreSQL cuts in two, such as "12e45abc", repeated in a listing's properties, can lift that listing in best match above one with the word once in its name | T51, order by score | Spec §6.2, T11-19; §5.10 item 9 |

The known limits of speed at 10 million listings, decided after the proof, are in section 5.5 and spec §10.2.

### 3.2 Findings recorded and not fixed

None of these is an open fault: each is how the engine is meant to behave, and the corrected specification says so where it bears on a rule.

| Record | Finding | Where it stands |
|--------|---------|-----------------|
| T11a | 1: the joined listing read (a fault already on `main`) | Fixed by #101 |
| T11a | 3: the refill's stop after three sweeps that fill nothing | Written into spec §9.4 |
| T11a | 5: index 7 checked by its name in T11-42 | Written into spec §13.7 |
| T11a | 6: on a fault the migrate step prints the fault's line, not the counts | Written into spec §9.4, point 6, and the plan's checks after a release |
| T11b | 3: very large listings on one page and the 422 | Accepted limit 1 (section 3.1) |
| T11b | 4: a listing paused between two load statements can come back with fewer of its parts | Written into spec §9.5 as a known race: it shows less, never more |
| T11c | 2: the plan harness runs `VACUUM ANALYZE` | Written into spec §13.7; the full-size plans are read in section 5.6 |
| T11c | 6: T11-55 can pass the 2,000 ms limit on a busy machine with an old test database | It passes in CI on a fresh database; the cost of very large listings is accepted limit 1 |
| T11d | 5: switching planner routes off proves a plan exists, not that PostgreSQL picks it | Written into spec §13.7; F2 to F5 and F9 are read at full size in section 5.6 |
| T11d | 6: a direct caller could pass a lone surrogate into a free-text filter | Written into spec §17 for T22 |
| T11d | 7: state and category cannot be privacy markers | Accepted by the review |
| #101 | 5: time periods now come in the order of their IDs | Recorded; no caller relied on an order |
| T11g | 4: the find and the loads read at different moments | Recorded in spec §10.2: repeatable read is an option not taken |
| T11g | 10: the proof's record writes the values the script gave the engine, not the values the engine read | **Answered here.** The engine's own start-up line in the clean run's log reads `[Search] Places: 3, WorkMemMegabytes: 32, at most 864 MB per engine task`: 3 places and 32 MB, as the record says |
| T11h | 1: no test proves that the plan step itself uses the engine's settings | **Answered here.** The plans of the clean run hold 0 `JIT:` blocks, 0 `Gather` and 0 `Workers Planned`; run 3's (0, 0 and 0) likewise. The run on `c603b34`, before T11h, held 24, 18 and 18: on 10 million listings a plan taken outside the settings shows them |

## 4. The documents as corrected at the close

Each place is marked "Corrected at T11's close" in the specification. No other rule changed.

| Section | Correction | From |
|---------|------------|------|
| 1.1 | GA version 10 and HLS version 10 were accepted before the first piece | The record of the pieces |
| 5.1, rule 6; 9.5 | A repeated word is sent once; an earlier copy of the last word gives way to its start | T11c, finding 3 |
| 5.5 | The shortest start of a word is one named number, 3, as built | T11c |
| 5.10, items 7 to 9; 6.2; 10; 10.1 | The three limits accepted on 29 November 2026 at 18:08 ET; and a pointer to the known limits of speed in §10.2 | Section 3.1; PRD decisions 87 and 90 |
| 7.6 | On PostgreSQL a time bound finer than a microsecond goes to the whole microsecond on its own side; the last moment stays | T11d, findings 1 and 8 |
| 9.4, points 5 to 7, and "Who runs it" | The refill's sweeps; its stop after three sweeps that fill nothing; a fault in one listing logged and the pass going on, ten in a row ending it, at most two Error lines a pass; an idle pass sends one statement; the migrate step's fault line; the setting that turns the engine's pass off | T11a, findings 2, 3, 4, 6 and 7 |
| 9.5 | No statement but the refill selects a text column (SQLite's statement 2 compares them); the load's known race | T11b, departures and finding 4 |
| 10.2, rule 6 | The search's warm-up once at start, and the setting that turns it off | T11b, finding 2 |
| 10.2, the time limit | **The limit stays 2,000 ms**, and stays at least about 1.5 times the slowest single call of the searches expected to answer (every search but the known limits), cold first calls included, checked again at each growth step's load test; at the close about 1.7 times | PRD decision 90, and the owner's answer at the close on how the rule reads |
| 10.2, known limits at 10 million listings | N17, F9, M1, M2 and B2, B3 (decision 87, its fourth kind widened by decision 90); N13, N18 and F5 (decision 90); the five searches near the target (N1, N2, N10, N11, B1); with both final runs' figures | PRD decisions 87 and 90 |
| 13.3, 13.5 | N19 rebuilt as common words (1%, 3%, 5%) under a filter of a category, a state and a city that leaves 30 shown listings; the category-state word set dropped; each search's own word in a round | T11e, findings 1 and 2 |
| 13.6, rules 2 and 6 | The cold step as built, the engine's own start-up work, the call refused before round 1; answers compared with a reference in exact order | T11e, findings 3 and 4 |
| 13.6, rules 7 and 8 | The misses went to the owner and stay judged; the time limit as decided | PRD decisions 87 and 90 |
| 13.7 | Index 7 by its name; a whole-index read counts as a full read; the harness's `VACUUM ANALYZE` and join settings; what the test proves and what the proof must show | T11a 5; T11c 1, 2; T11d 4, 5 |
| 13.8 | The choices the tool fixed; the indexes made fresh by the data maker; plans read warm after the run; a 422's time as a lower bound; item 6 states both slowest calls; the proof connects by `127.0.0.1` | T11e, departures and nits; the first final run (section 5.1) |
| 17 | A note for T22 on a lone surrogate in a free-text filter | T11d, finding 6 |
| T11-38, T11-54 | Worded for what is built (selects no text column; the per-listing fault handling) | T11b departures; T11a findings 4 and 7 |

The architecture step (sections 4.4 and 8.1, and its time-limit paragraph) and the plan (sections 3, 6, 7, 8, 11 and 12) carry the matching corrections, marked the same way. The plan's release note (section 12) names what release 9 holds; section 6 below says what is left to the owner in it.

## 5. The speed proof

E2.3 by the owner's answer to question 2: a **local** proof, for one caller at a time (spec §13.1). The hosted check at this size joins the load test of the growth step that reaches it (HLS X6).

### 5.1 The runs

The 10-million-listing database was made once (29 November 2026) and timed four times. **The proof is run 4, the clean run.** Run 3 is shown beside it because the owner's decision 90 records both; runs 1 and 2 are named for the record.

| Run | Output folder | Engine and tool | Started | Timed run | Judged searches passed | What it shows |
|-----|---------------|-----------------|---------|----------:|-----------------------:|---------------|
| 1 | `baseline-4gb` | `71ab025` (T11e, with changes not committed) | 2026-11-30 02:56 | 190.7 min | 21 of 33 | Before T11f: newest first as one statement, which walked the newest-order index for rare, absent and old-only words, 41 to 96 s; the server's own settings. It led to T11f and T11g. Its refusals had the fault described below |
| 2 | `run2-final-jit-2dec` | `c603b34` (T11f and T11g) | 2026-12-03 01:12 | 121.7 min | 12 of 33 | JIT in 24 of the 36 captured plans; common words newest first went from tens of ms to hundreds. It led to T11h. Its refusals had the fault described below |
| 3 | `run3-final-2dec` | `5f6f11d` (T11h) | 2026-12-03 04:16 | 107.0 min | **24 of 33** | No JIT and no parallel workers. The fault in the test setup, as in runs 1 and 2: every refusal reached the client after about 4.1 s, not 2 s (below) |
| 4 | `run4-final-ipv4-3dec` | `b83210f`, a local commit that was not pushed: `main` at `a231c51` and the script's fix, which this pull request carries as `2ec4774`; its `src/` and `tools/` are otherwise `a231c51`'s | 2026-12-03 09:34 | 74.5 min | **19 of 33** | **The proof.** No JIT and no parallel workers; a refusal reaches the client at about 2.05 to 2.15 s |

**The fault of runs 1 to 3, and its fix.** The script connected the tool and the engine to the database by the name `localhost`. On Windows that name resolves to the IPv6 address first; the database's port was published on `127.0.0.1` only, and Windows waits about 2 s on a refused connect before it tries the next address. The database driver (Npgsql) opens a new connection for each cancel request, and the answer waits for that request to be sent. So when a search reached its limit, the cancel reached PostgreSQL about 2 s late, the statement kept reading for those 2 s, and the 422 reached the client after about 4.1 s. Runs 1 to 3 all connected by `localhost` and paid the same 2 s on each refusal: run 1, 2,601 refusals, median 4,096.4 ms; run 2, 1,133 refusals, median 4,108.4 ms; run 3, 1,039 refusals, 4,056.3 to 4,410.7 ms, median 4,107.8 ms, 95th percentile 4,162.4 ms. PostgreSQL acted on each cancel within milliseconds once it arrived, and no connection was broken. One M2 call of run 3 (round 110) was answered 200 after 4,082 ms: its search took 1.98 s inside the engine, and the other 2.1 s was a new connection opened for the sign-in, through the same wait, which the time limit does not cover (spec §10.2 rule 1). The fault was in the test setup only: production runs on Linux, where a refused connect fails at once, and connects to the database by its own address; that was reasoned, not measured there. The fix (`2ec4774` here; run 4 ran it as `b83210f`) connects by `127.0.0.1` and makes the throwaway certificate name `127.0.0.1` (spec §13.8). In run 4: 1,064 refusals: 2,026.2 to 3,399.5 ms, median 2,071.4 ms, 95th percentile 2,151.0 ms. The refusals above 2.2 s are rare; they are timed at the client, sign-in included, and are lower bounds of what the search would have taken.

The refused statements of run 3 read 2 s longer each, and so left more of the table in memory for the searches after them. That is why five searches that passed in run 3 missed narrowly in run 4 (section 5.5): which pages are in memory decides them, because a 4 GB server cannot hold the 10-million-listing table.

| What | Run 4 |
|------|-------|
| Tool and script | `tools/Dealoware.SearchProof/` and its `proof.sh`, at `b83210f` |
| Engine | Built for release from `b83210f`, production settings, logs at the shipped level, tracing off, on the same machine outside the container. The engine's search settings, from its own start-up line: `[Search] Places: 3, WorkMemMegabytes: 32, at most 864 MB per engine task` (spec §10.2) |
| Seed | 20261129 |
| Word lists (SHA-256 of the fingerprint) | 9c613c8a68d5bf8f5a9ea112d981d0cb6a52d52bdcb83451e819ee72faedca47 |
| Steps | build, cursors, cold, run, plans, writes, machine, report; the data was made and counted once, before run 1 (plan section 8) |
| The timed run | Started 2026-12-03 09:34:08 UTC; 74.5 minutes, 200 rounds, 7,200 calls |
| The engine's log | No line at Error or Critical level. 1,064 lines `Search time limit reached`, one for each refused call |

**Departures from the plan, in this run.**

- **The certificates.** The proof's throwaway certificates were made again by hand, with the start step's own commands, to add `127.0.0.1` to the server's names; the database and its data were not made again. The script's own start step now makes them that way (`2ec4774`).
- **The writes.** Run 3's write step failed: the tool on `5f6f11d` still sent the old body for starting a negotiation, which T12 had replaced, and T12b fixed the tool. Run 3's write timings are therefore run 2's (same data and server). Run 4 has its own (section 5.9).
- **Rows left by the runs.** After each run the listings and negotiations its write step added were deleted. After run 4, 206 participant rows were left, written by the tool's owner rows for the sampled listings (T12b). Search reads no participant row, so they change nothing it measures.
- **The upgrade rehearsal's script** (`scripts/upgrade-rehearsal/run.sh`) also connects by `localhost`. It runs in CI on Linux, where the name does no harm, and is left as it is; on Windows it would pay the same 2 s for each cancel or new connection.

### 5.2 The data (spec §13.3, T11-47)

As counted by the tool (at `71ab025`) before run 1; the same data in every run. The tool commit below is that of the tool that wrote run 4's record.

| What | Value |
|------|-------|
| Tool commit (run 4's record) | b83210f9721ee35bfce124094258c7e5ab9a573b |
| Seed | 20261129 |
| Word lists (SHA-256) | 9c613c8a68d5bf8f5a9ea112d981d0cb6a52d52bdcb83451e819ee72faedca47 |
| Listings asked for | 10,000,000 |
| Rows written | In the order of their creation times, one stream a table |
| Order on disk: correlation of creation time with the rows' place (1 is the same order) | 1.0000 |
| Rows that PostgreSQL put after a newer one (free space of an earlier page) | 49,210 |
| Catalog after the fill matches the migration | yes |

| Table | Rows |
|-------|------|
| Artifacts | 10,000,000 |
| SubjectEntities | 10,998,718 |
| EntityProperties | 33,001,230 |
| ArtifactValues | 7,996,085 |
| TimePeriods | 2,997,819 |

| Status | Listings | Share |
|--------|----------|-------|
| Active | 7,999,841 | 79.998% |
| Completed | 499,964 | 5.000% |
| Paused | 499,937 | 4.999% |
| Removed | 499,579 | 4.996% |
| Reserved | 400,408 | 4.004% |
| Held | 100,271 | 1.003% |

| Category | Listings | Share |
|----------|----------|-------|
| goods | 4,997,220 | 49.972% |
| services | 1,498,003 | 14.980% |
| rentals | 1,000,926 | 10.009% |
| other | 1,000,520 | 10.005% |
| vehicles | 1,000,342 | 10.003% |
| property | 502,989 | 5.030% |

| Intent | Listings | Share |
|--------|----------|-------|
| sell | 4,998,778 | 49.988% |
| buy | 2,001,369 | 20.014% |
| offer | 1,000,786 | 10.008% |
| rent | 999,728 | 9.997% |
| exchange | 500,321 | 5.003% |
| lease | 100,298 | 1.003% |
| trade | 100,122 | 1.001% |
| barter | 99,727 | 0.997% |
| swap | 99,500 | 0.995% |
| gift | 99,371 | 0.994% |

| Shape | Count |
|-------|-------|
| listings with a location | 8,501,467 |
| listings with the largest state | 1,005,147 |
| listings with the smallest state | 15,046 |
| listings with the state of M2 | 681,909 |
| different cities | 20,000 |
| different ZIPs | 40,000 |
| different owners | 500,001 |
| listings with two entities | 998,718 |
| listings with no value | 2,503,323 |
| listings with a value in USD | 7,496,677 |
| listings with two values | 499,408 |
| listings with a time period | 2,997,819 |
| listings older than a year | 5,000,000 |
| listings in step (mark equals version) | 10,000,000 |
| values from 10 to 500 USD | 2,123,175 |
| Active listings | 7,999,841 |
| The caller's listings / Active and holding every 10% word | 100 / 100 |
| N9: the three-letter start with the most matches / its Active matches | sel / 4,056,594 |
| N16: `the` alone, as a start of a word / its Active matches | 199,852 |
| Old-only words held by a listing of the last year (must be 0) | 0 |
| 10% words under N18's state and category, shown (must be 0) | 0 |
| N19: `ridden`, share of all listings / held older and newer than a year / shown under category goods, state CA, city Town 2074 (placed; 1 to 50) | 0.997% / 50,079 and 49,665 / 30 (30) |
| N19: `latitude`, share of all listings / held older and newer than a year / shown under category goods, state TX, city Town 16765 (placed; 1 to 50) | 3.004% / 150,083 and 150,299 / 30 (30) |
| N19: `crooked`, share of all listings / held older and newer than a year / shown under category goods, state OH, city Town 13884 (placed; 1 to 50) | 5.009% / 250,847 and 250,096 / 30 (30) |

**Every class word**, with the Active listings it matches typed as the last word: the full table of 278 words is in the tool's full output, kept privately by the project. By class, against spec §13.3:

| Class | Share asked | Words | Share of Active listings, lowest to highest |
|-------|-------------|------:|---------------------------------------------|
| share-50 | 50% | 1 | 50.172% to 50.172% |
| share-10 | 10% | 5 | 9.843% to 9.866% |
| share-5 | 5% | 5 | 4.990% to 5.011% |
| share-2 | 2% | 10 | 1.994% to 2.006% |
| share-1 | 1% | 10 | 0.994% to 1.006% |
| share-0.4 | 0.4% | 20 | 0.396% to 0.406% |
| share-0.1 | 0.1% | 20 | 0.098% to 0.103% |
| share-0.001 | 0.001% | 200 | 0.001% to 0.001% |
| old-only | 1%, 3% and 5% of all listings, only older than a year | 3 | 1.003% to 4.991% |
| few-under-filter | 1%, 3% and 5% (N19) | 3 | 0.998% to 5.011% |
| in-no-listing | none (N15) | 1 | 0.000% to 0.000% |

Every class's words sit at their share. **Made again from the same seed**, the data maker gives the same counts: shown at 5,000 listings by the tool's PostgreSQL test (`ListingSearchProofToolTests`, T11e record). **T11-47 holds.**

### 5.3 The machine (spec §13.4)

| What | Value |
|------|-------|
| Processor | 12th Gen Intel(R) Core(TM) i9-12900H, 20 logical processors |
| Memory | 65,235 MB |
| Operating system | Microsoft Windows 10.0.26300 |
| Disk | Samsung SSD 980 PRO 2TB, SSD, NVMe, 1863 GB; Samsung SSD 980 PRO 2TB, SSD, NVMe, 1863 GB |
| Disk read after the cache was emptied (a direct read of the listing table's first file) | 536870912 bytes (537 MB, 512 MiB) copied, 0.506745 s, 1.1 GB/s |
| Container: image | postgres:16 |
| Container: processors | 2 |
| Container: memory bytes | 4294967296 |
| Container: memory and swap bytes | 4294967296 |
| Container: shared memory bytes | 1073741824 |
| Container: data | volume dealoware-speed-proof-data |
| Shared memory in the container | 1.0G (shm) |
| How the cache was emptied | docker stop; 'sync; echo 3 > /proc/sys/vm/drop_caches' in a privileged container on Docker's Linux machine; docker start |
| Engine commit | b83210f9721ee35bfce124094258c7e5ab9a573b |
| The engine's search settings (spec §10.2) | 3 places, work_mem 32 MB (Search__Places=3, Search__WorkMemMegabytes=32) |
| PostgreSQL | PostgreSQL 16.15 (Debian 16.15-1.pgdg13+2) on x86_64-pc-linux-gnu, compiled by gcc (Debian 14.2.0-19) 14.2.0, 64-bit |

| PostgreSQL setting | Value |
|--------------------|-------|
| autovacuum | on (source: default) |
| client_encoding | UTF8 (source: client) |
| DateStyle | ISO, MDY (source: configuration file) |
| default_statistics_target | 100 (source: default) |
| default_text_search_config | pg_catalog.english (source: configuration file) |
| dynamic_shared_memory_type | posix (source: configuration file) |
| effective_cache_size | 524288 × 8kB (source: default) |
| huge_pages | try (source: default) |
| jit | on (source: default) |
| lc_messages | en_US.utf8 (source: configuration file) |
| lc_monetary | en_US.utf8 (source: configuration file) |
| lc_numeric | en_US.utf8 (source: configuration file) |
| lc_time | en_US.utf8 (source: configuration file) |
| listen_addresses | (set) (source: configuration file) |
| log_timezone | Etc/UTC (source: configuration file) |
| maintenance_work_mem | 65536 × kB (source: default) |
| max_connections | 100 (source: configuration file) |
| max_parallel_workers_per_gather | 2 (source: default) |
| max_wal_size | 1024 × MB (source: configuration file) |
| max_worker_processes | 8 (source: default) |
| min_wal_size | 80 × MB (source: configuration file) |
| random_page_cost | 4 (source: default) |
| shared_buffers | 131072 × 8kB (source: command line) |
| shared_memory_size | 1074 × MB (source: default) |
| ssl | on (source: command line) |
| ssl_cert_file | (set) (source: command line) |
| ssl_key_file | (set) (source: command line) |
| TimeZone | Etc/UTC (source: configuration file) |
| work_mem | 4096 × kB (source: default) |

`jit` and `max_parallel_workers_per_gather` above are the server's own; the search sets its own for its transaction (spec §10.2), and the plans of section 5.6 are taken under them. TLS with a throwaway certificate; the engine connected with the two limited logins made by its `dbroles` command, as the rehearsals do.

### 5.4 The timed searches (spec §13.5, §13.6, T11-48)

200 rounds, interleaved in one fixed mixed order, no warm-up run; each call timed whole at the client, from sending the request to the last byte, signed in with a key. Before round 1, one call refused before the database took the engine process's first-request work: 400 in 213.9 ms; it is in no search's times. The engine's own start-up work: the run began 10 s after the engine answered /health, once none of its statements had run for 11 s (an overlap with a statement shorter than the 1 s poll is not excluded).

The 95th percentile is the 190th of 200 calls in order; the pass mark is **500 ms** for each judged search on its own, the cold first call among its calls, and every call right (a 422 counts as a failed call).

**Every answer was right.** The tool counts 1,064 failed calls; every one is a refusal at the time limit (422), and every 200 held the right listings in the right order. Among the 200s, these were timed above 2,000 ms at the client: B2 round 44 (2,056.5 ms), M2 round 90 (2,017.0 ms), M2 round 91 (2,025.0 ms), M2 round 92 (2,001.1 ms), M2 round 106 (2,031.1 ms), M2 round 151 (2,014.8 ms); the search inside the engine is within the limit, and the rest is the sign-in and the HTTP call.

| # | Search | Parameters (first call) | Judged | Cold first call ms | Median ms | 95th percentile ms | Slowest ms | Failed calls / refused at the limit | Result |
|---|--------|-------------------------|--------|-------------------:|----------:|-------------------:|-----------:|-------------------------------------|--------|
| N1 | Newest first, a word of class 0.001% | `q=knights` | Yes | 168.7 | 301.1 | **548.0** | 839.0 | 0 / 0 | MISS: near the target (decision 90) |
| N2 | Newest first, a word of class 0.1% | `q=acoustic` | Yes | 203.8 | 274.8 | **507.6** | 993.5 | 0 / 0 | MISS: near the target (decision 90) |
| N3 | Newest first, a word of class 0.4% | `q=horror` | Yes | 134.1 | 219.8 | **403.5** | 540.6 | 0 / 0 | pass |
| N4 | Newest first, a word of class 1% | `q=rooms` | Yes | 160.5 | 187.7 | **348.8** | 481.0 | 0 / 0 | pass |
| N5 | Newest first, a word of class 2% | `q=audience` | Yes | 143.0 | 168.1 | **325.2** | 379.7 | 0 / 0 | pass |
| N6 | Newest first, a word of class 5% | `q=website` | Yes | 128.3 | 127.3 | **297.9** | 557.4 | 0 / 0 | pass |
| N7 | Newest first, a word of class 10% | `q=beside` | Yes | 140.9 | 70.2 | **194.4** | 246.2 | 0 / 0 | pass |
| N8 | Newest first, the 50% word sell | `q=sell` | Yes | 50.7 | 107.7 | **261.7** | 424.1 | 0 / 0 | pass |
| N9 | Newest first, the three-letter start with the most matches | `q=sel` | Yes | 189.3 | 53.7 | **149.3** | 268.0 | 0 / 0 | pass |
| N10 | A 10% word with limit=100 | `q=literature&limit=100` | Yes | 176.9 | 274.2 | **540.6** | 1,123.1 | 0 / 0 | MISS: near the target (decision 90) |
| N11 | Ten words: two of each class from 10% down to 0.4% | `q=urban contact typically enemy materials streets provincial comic counties ceiling` | Yes | 299.8 | 296.6 | **639.6** | 1,128.6 | 0 / 0 | MISS: near the target (decision 90) |
| N12 | Two common words often together: a 10% word and sell | `q=mountains sell` | Yes | 248.1 | 90.7 | **199.8** | 393.9 | 0 / 0 | pass |
| N13 | Two common words rarely together: a 10% word and a 1% word | `q=beside bachelor` | Yes | 245.1 | 524.3 | **2,055.9** | 2,150.0 | 14 / 14 | MISS: known limit (decision 90) |
| N14 | The 100th page of a 10% word (cursor read before the run) | `q=literature&cursor=(page 100)` | Yes | 122.3 | 194.7 | **379.3** | 499.4 | 0 / 0 | pass |
| N15 | A word in no listing | `q=adverse` | Yes | 48.9 | 53.1 | **156.0** | 300.8 | 0 / 0 | pass |
| N16 | The ignored word the alone, searched as a start of a word | `q=the` | Yes | 108.5 | 131.6 | **305.4** | 794.9 | 0 / 0 | pass |
| N17 | A word held only by listings older than a year | `q=unwilling` | Yes | 1,584.0 | 2,048.5 | **2,129.8** | 2,479.5 | 134 / 134 | MISS: known limit (decision 87) |
| N18 | A 10% word with a state and a category under which it has no match | `q=urban&category=services&state=CA` | Yes | 2,104.2 | 1,293.0 | **2,104.2** | 3,399.5 | 19 / 19 | MISS: known limit (decision 90) |
| N19 | A common word (1% to 5% of listings) with a category, a state and a city under which it has 1 to 50 matches | `q=ridden&category=goods&state=CA&city=Town 2074` | Yes | 135.2 | 190.4 | **370.6** | 579.1 | 0 / 0 | pass |
| F1 | A 10% word, intent=sell | `q=contact&intent=sell` | Yes | 80.8 | 129.5 | **289.7** | 486.8 | 0 / 0 | pass |
| F2 | A 10% word, category=goods | `q=beside&category=goods` | Yes | 87.4 | 96.8 | **189.7** | 330.6 | 0 / 0 | pass |
| F3 | A 10% word, category=property | `q=literature&category=property` | Yes | 148.4 | 199.4 | **379.3** | 441.6 | 0 / 0 | pass |
| F4 | A 10% word, the largest state | `q=urban&state=CA` | Yes | 207.0 | 185.5 | **327.9** | 638.7 | 0 / 0 | pass |
| F5 | A 10% word, the smallest state | `q=contact&state=WY` | Yes | 353.8 | 568.0 | **1,859.8** | 2,163.7 | 8 / 8 | MISS: known limit (decision 90) |
| F6 | A 10% word, a state and a city (a different city each round) | `q=beside&state=AL&city=Town 18` | Yes | 157.7 | 219.0 | **426.4** | 743.4 | 0 / 0 | pass |
| F7 | A 10% word, a ZIP (a different ZIP each round) | `q=literature&zip=10031` | Yes | 174.4 | 190.1 | **378.9** | 644.7 | 0 / 0 | pass |
| F8 | A 10% word, a value range of 10 to 500 USD | `q=urban&valueUnit=USD&valueMin=10&valueMax=500` | Yes | 157.7 | 247.4 | **475.0** | 1,107.5 | 0 / 0 | pass |
| F9 | A 10% word, a time window of one month | `q=mountains&timeFrom=2026-05-01T00:00:00Z&timeTo=2026-05-31T23:59:59Z` | Yes | 2,086.5 | 2,091.7 | **2,148.2** | 2,316.0 | 200 / 200 | MISS: known limit (decision 87) |
| M1 | A 10% word, category=goods, the largest state, the value range and the time window | `q=contact&category=goods&state=CA&valueUnit=USD&valueMin=10&valueMax=500&timeFrom=2026-05-01T00:00:00Z&timeTo=2026-05-31T23:59:59Z` | Yes | 2,067.0 | 2,062.5 | **2,114.8** | 2,204.7 | 200 / 200 | MISS: known limit (decision 87) |
| M2 | A 10% word, category=services, a state of about 8%, the value range and the time window | `q=mountains&category=services&state=TX&valueUnit=USD&valueMin=10&valueMax=500&timeFrom=2026-05-01T00:00:00Z&timeTo=2026-05-31T23:59:59Z` | Yes | 2,057.1 | 1,615.6 | **2,125.4** | 2,179.7 | 65 / 65 | MISS: known limit (decision 87) |
| B1 | Best match, a word of class 0.1% | `q=tribes&sort=best` | Yes | 243.1 | 387.3 | **596.7** | 847.8 | 0 / 0 | MISS: near the target (decision 90) |
| B2 | Best match, a word of class 0.4% | `q=blade&sort=best` | Yes | 523.5 | 639.9 | **1,040.7** | 2,125.8 | 2 / 2 | MISS: known limit (decision 87, 90) |
| B3 | Best match, the 20th page of a 0.4% word (cursor read before the run) | `q=experimental&sort=best&cursor=(page 20)` | Yes | 662.1 | 719.9 | **1,455.0** | 2,214.3 | 2 / 2 | MISS: known limit (decision 87, 90) |
| B4 | Best match, a word of class 1% | `q=pleasure&sort=best` | No | 1,643.9 | 1,334.7 | **2,101.6** | 2,460.2 | 20 / 20 | not judged |
| B5 | Best match, a word of class 5% | `q=crowd&sort=best` | No | 2,047.8 | 2,068.4 | **2,146.6** | 2,812.8 | 200 / 200 | not judged |
| B6 | Best match, a word of class 10% | `q=mountains&sort=best` | No | 2,098.0 | 2,066.2 | **2,150.8** | 2,225.0 | 200 / 200 | not judged |

**Judged searches passed: 19 of 33.** B4 to B6 are recorded and not judged (question 5). N14's cursor is of page 100 and B3's of page 20, read before the run.

**Run 4 beside the others.** For each search: the 95th percentile in ms; the calls refused at the limit, of 200; and pass, miss or not judged. The refusals of runs 1 to 3 were timed about 2 s later than run 4's, by the fault above.

| # | Run 4 (`b83210f`) | Run 3 (`5f6f11d`) | Run 2 (`c603b34`) | Run 1 (`71ab025`) |
|---|---|---|---|---|
| N1 | 548; 0; miss | 304; 0; pass | 441; 0; pass | 4,118; 200; miss |
| N2 | 508; 0; miss | 280; 0; pass | 423; 0; pass | 224; 0; pass |
| N3 | 404; 0; pass | 236; 0; pass | 302; 0; pass | 224; 0; pass |
| N4 | 349; 0; pass | 357; 0; pass | 354; 0; pass | 164; 0; pass |
| N5 | 325; 0; pass | 177; 0; pass | 207; 0; pass | 100; 0; pass |
| N6 | 298; 0; pass | 149; 0; pass | 623; 1; miss | 87; 0; pass |
| N7 | 194; 0; pass | 112; 0; pass | 596; 2; miss | 52; 0; pass |
| N8 | 262; 0; pass | 148; 0; pass | 552; 1; miss | 73; 0; pass |
| N9 | 149; 0; pass | 133; 0; pass | 566; 0; miss | 87; 0; pass |
| N10 | 541; 0; miss | 404; 0; pass | 802; 0; miss | 194; 0; pass |
| N11 | 640; 0; miss | 366; 0; pass | 553; 0; miss | 243; 0; pass |
| N12 | 200; 0; pass | 113; 0; pass | 674; 0; miss | 94; 0; pass |
| N13 | 2,056; 14; miss | 4,139; 36; miss | 4,130; 19; miss | 4,118; 200; miss |
| N14 | 379; 0; pass | 155; 0; pass | 721; 2; miss | 119; 0; pass |
| N15 | 156; 0; pass | 75; 0; pass | 118; 0; pass | 4,120; 200; miss |
| N16 | 305; 0; pass | 186; 0; pass | 215; 0; pass | 112; 0; pass |
| N17 | 2,130; 134; miss | 4,154; 124; miss | 4,169; 137; miss | 4,118; 200; miss |
| N18 | 2,104; 19; miss | 4,102; 15; miss | 4,131; 29; miss | 4,119; 200; miss |
| N19 | 371; 0; pass | 242; 0; pass | 294; 0; pass | 155; 0; pass |
| F1 | 290; 0; pass | 152; 0; pass | 213; 0; pass | 104; 0; pass |
| F2 | 190; 0; pass | 211; 0; pass | 788; 2; miss | 89; 0; pass |
| F3 | 379; 0; pass | 218; 0; pass | 740; 2; miss | 160; 0; pass |
| F4 | 328; 0; pass | 179; 0; pass | 669; 1; miss | 127; 0; pass |
| F5 | 1,860; 8; miss | 4,123; 26; miss | 4,140; 49; miss | 1,541; 4; miss |
| F6 | 426; 0; pass | 289; 0; pass | 308; 0; pass | 163; 0; pass |
| F7 | 379; 0; pass | 180; 0; pass | 260; 0; pass | 92; 0; pass |
| F8 | 475; 0; pass | 308; 0; pass | 328; 0; pass | 149; 0; pass |
| F9 | 2,148; 200; miss | 4,135; 200; miss | 4,142; 200; miss | 4,119; 200; miss |
| M1 | 2,115; 200; miss | 4,131; 200; miss | 4,159; 200; miss | 4,119; 192; miss |
| M2 | 2,125; 65; miss | 4,111; 22; miss | 4,131; 57; miss | 4,128; 200; miss |
| B1 | 597; 0; miss | 423; 0; pass | 640; 1; miss | 1,398; 5; miss |
| B2 | 1,041; 2; miss | 996; 4; miss | 1,352; 4; miss | 4,114; 200; miss |
| B3 | 1,455; 2; miss | 1,173; 2; miss | 1,575; 3; miss | 4,114; 200; miss |
| B4 | 2,102; 20; not judged | 1,977; 10; not judged | 4,135; 23; not judged | 4,139; 200; not judged |
| B5 | 2,147; 200; not judged | 4,164; 200; not judged | 4,169; 200; not judged | 4,152; 200; not judged |
| B6 | 2,151; 200; not judged | 4,156; 200; not judged | 4,173; 200; not judged | 4,227; 200; not judged |
| **Passed** | **19 of 33** | **24 of 33** | 12 of 33 | 21 of 33 |

### 5.5 Misses, and the owner's decisions

Every judged search that missed went to the owner before T11 closes, with its numbers, as a plain question with a recommended answer (spec §13.6 rule 7). None was settled by a silent cap, by taking it off the list, or by raising the time limit. The specification was changed first (spec §10.2, "Known limits at 10 million listings").

| Searches | Miss in run 4 | The owner's decision |
|----------|---------------|-----------------|
| N17: a word held only by listings older than a year | 95th percentile 2,130 ms; 134 of 200 refused | **PRD decision 87** (2 December 2026, 15:08 ET): a known limit at 10 million listings on a 4 GB database server |
| F9: a 10% word in a one-month window | 200 of 200 refused | **PRD decision 87** |
| M1, M2: all five filters at once | M1 200 refused; M2 2,125 ms, 65 refused | **PRD decision 87** |
| B2, B3: best match on a word of about 0.4% | 1,041 and 1,455 ms; 2 and 2 refused | **PRD decision 87** (on its first run), widened by **PRD decision 90** (beyond it) |
| N13: two common words rarely together | 2,056 ms; 14 refused | **PRD decision 90** (3 December 2026, 04:29 ET): a known limit |
| N18: a common word with a state and a category under which it has no match | 2,104 ms; 19 refused | **PRD decision 90** |
| F5: a common word in the smallest state | 1,860 ms; 8 refused | **PRD decision 90** |
| N1, N2, N10, N11, B1: near the target | 548, 508, 541, 640 and 597 ms; none refused. Each passed in run 3 (304, 280, 404, 366 and 423 ms) | **PRD decision 90**, after a correction, before 06:36 ET: recorded from both runs, 24 and 19 of 33, as near the target, not a further kind of slow search |

All are decided at the growth step that reaches 10 million listings, among the measured options. **T11 closes** (decision 90). The speed target for every other search stays as it is.

### 5.6 The plans of statement 2 (spec §13.8, item 4)

Read with `EXPLAIN (ANALYZE, BUFFERS)` on the statement the public search call sends, inside a transaction that begins with the engine's own settings text at 32 MB (T11h), after the timed run, so on a warm cache: they show each plan's shape, not a cold call. "Statements sent" is the number the search call sent in all: statement 1, the find and the loads of the page (spec §9.5); the command that opens the transaction is not counted. "Indexes named" includes those of a step that did not run. The full plans are in the tool's full output, kept privately by the project.

| # | Statements sent | Indexes named | Rows returned; pages read | ms under EXPLAIN | Full read of `Artifacts`, `ArtifactValues` or `TimePeriods` |
|---|----------------:|---------------|---------------------------|-----------------:|-------------------------------------------------------------|
| N1 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 6,086 pages hit, 0 read | 27.5 | no |
| N2 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 4,689 pages hit, 0 read | 31.8 | no |
| N3 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 1,333 pages hit, 0 read | 9.1 | no |
| N4 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 621 pages hit, 0 read | 5.6 | no |
| N5 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 390 pages hit, 0 read | 3.1 | no |
| N6 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 134 pages hit, 0 read | 1.5 | no |
| N7 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 69 pages hit, 0 read | 3.8 | no |
| N8 | 7 | `IX_Artifacts_Search_Newest` | 51 rows; 25 pages hit, 0 read | 0.6 | `Artifacts` read in full in step 2, **never executed** |
| N9 | 7 | `IX_Artifacts_Search_Newest` | 51 rows; 25 pages hit, 0 read | 1.0 | `Artifacts` read in full in step 2, **never executed** |
| N10 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 101 rows; 116 pages hit, 0 read | 1.5 | no |
| N11 | 2 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 0 rows; 7,200 pages hit, 0 read | 188.4 | no |
| N12 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 120 pages hit, 0 read | 1.2 | no |
| N13 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 5,776 pages hit, 0 read | 75.5 | no |
| N14 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 56 pages hit, 0 read | 1.1 | no |
| N15 | 2 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 0 rows; 6,007 pages hit, 0 read | 90.5 | no |
| N16 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 212 pages hit, 0 read | 3.2 | no |
| N17 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 80,049 pages hit, 1 read | 436.8 | no |
| N18 | 2 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_State_Category` | 0 rows; 76,902 pages hit, 43,205 read | 503.0 | no |
| N19 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_City` | 30 rows; 6,370 pages hit, 0 read | 33.6 | no |
| F1 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Intent` | 51 rows; 147 pages hit, 0 read | 1.1 | no |
| F2 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 136 pages hit, 0 read | 0.9 | no |
| F3 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 1,234 pages hit, 0 read | 9.9 | no |
| F4 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Words` | 51 rows; 642 pages hit, 0 read | 8.0 | no |
| F5 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_City` | 51 rows; 18,119 pages hit, 0 read | 106.2 | no |
| F6 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_City` | 36 rows; 6,394 pages hit, 0 read | 38.7 | no |
| F7 | 7 | `IX_Artifacts_Search_Newest`, `IX_Artifacts_Search_Zip` | 24 rows; 6,195 pages hit, 0 read | 30.2 | no |
| F8 | 7 | `IX_Artifacts_Search_Newest`, `IX_ArtifactValues_ArtifactId` | 51 rows; 1,233 pages hit, 0 read | 2.7 | no |
| F9 | 7 | `IX_Artifacts_Search_Newest`, `IX_TimePeriods_ArtifactId` | 51 rows; 576,611 pages hit, 191,288 read | 40,295.0 | no |
| M1 | 7 | `IX_Artifacts_Search_Newest`, `IX_ArtifactValues_ArtifactId`, `IX_TimePeriods_ArtifactId`, `IX_Artifacts_Search_State_Category` | 51 rows; 4,424 pages hit, 362,865 read | 12,263.6 | `TimePeriods` read in full, **executed** |
| M2 | 7 | `IX_Artifacts_Search_Newest`, `IX_ArtifactValues_ArtifactId`, `IX_TimePeriods_ArtifactId`, `IX_Artifacts_Search_State_Category` | 31 rows; 112,777 pages hit, 2 read | 365.7 | no |
| B1 | 7 | `IX_Artifacts_Search_Words` | 51 rows; 8,001 pages hit, 0 read | 34.0 | no |
| B2 | 7 | `IX_Artifacts_Search_Words` | 51 rows; 31,576 pages hit, 0 read | 254.6 | no |
| B3 | 7 | `IX_Artifacts_Search_Words` | 51 rows; 31,371 pages hit, 0 read | 202.0 | no |
| B4 | 7 | `IX_Artifacts_Search_Words` | 51 rows; 76,379 pages hit, 0 read | 311.2 | no |
| B5 | 7 | `IX_Artifacts_Search_Words` | 51 rows; 46 pages hit, 327,194 read | 15,034.8 | no |
| B6 | 7 | `IX_Artifacts_Search_Words` | 51 rows; 1 pages hit, 533,691 read | 32,237.7 | no |

**No JIT and no parallel worker**: 0 `JIT:` blocks, 0 `Gather` and 0 `Workers Planned` in the 36 plans.

**To read first** (T11d review, finding 5; spec §13.6 rule 7):

- **F2 to F5.** F2 and F3 (a category) and F4 (the largest state) are answered by step 1, the walk of index 2 under its row bound, with step 2 not run or small; F5 (the smallest state) goes to step 2, which reads the state's 12,000 listings through the first column of the city index (`IX_Artifacts_Search_City`, `Index Cond: LocationState = 'WY'`), 18,000 pages warm. None reads a table in full.
- **F9 and M1.** F9, a time window with no other filter, is sent as the single statement (spec §9.5): it walks index 2 and looks up each listing's periods by `IX_TimePeriods_ArtifactId`, 170,000 listings and 768,000 pages before it has a page, 40 s even warm; a known limit (decision 87). **M1's step 2 reads `TimePeriods` in full**, to hash the window's periods (190,000 of 3 million rows), and 367,000 pages in all, 12 s: against spec §13.7 rule 2 for a newest-first plan, in a search that decision 87 records as a known limit. M2 has the same plan shape and fewer matches: 113,000 pages, 366 ms.
- **N17 to N19.** N17 reads its old-only matches in step 2 through the word index (80,000 pages); N18 reads the state-and-category index (`IX_Artifacts_Search_State_Category`) and 43,000 pages from disk; N19 is answered through the city index. None reads a table in full.
- **B1 to B3** read the word index, then score every match, as best match does (spec §6).
- **N8 and N9** name a full read of `Artifacts` in step 2 that is **never executed**: step 1 fills the page, and PostgreSQL's one-time filter keeps step 2 from running (spec §9.5).

### 5.7 The time limit (spec §10.2, §13.6 rule 8)

The specification's first rule raised the limit to twice the slowest newest-first call of the proof. That went to the owner. **The limit stays 2,000 ms** (PRD decision 90), and the rule now reads (spec §10.2): the limit stays at least about **1.5 times the slowest single call of the searches expected to answer**, cold first calls included. Every search of spec §13.5 is counted but the known limits (N13, N17, N18, F5, F9, M1, M2, and best match on a 0.4% word, B2 and B3); the five searches near the target are counted; best match on a word of 1% or more (B4 to B6) is not judged and not counted. The rule is checked again at each growth step's load test, and if a later measurement breaks the 1.5 times, the value goes to the owner.

| What | Value |
|------|-------|
| The slowest single call of the searches expected to answer, run 4 (the clean run), cold first calls included | 1,128.6 ms (N11, round 196, answered 200) |
| The same, run 3 | 1,206.3 ms (N2, round 56, answered 200) |
| 2,000 ms against those calls | 1.77 and 1.66 times: **about 1.7 times**, above the rule's 1.5 |
| For the record: the slowest newest-first call of every search, run 4 | 3,399.5 ms (N18, round 193, answered 422): a known limit, refused |
| The time limit | **Stays 2,000 ms** |

### 5.8 Sizes and build times (spec §13.8, item 5)

| What | Bytes |
|------|------:|
| Artifacts (table) | 7,205,289,984 |
| Artifacts (table, with its large values and indexes) | 10,238,582,784 |
| index 1: IX_Artifacts_Search_Words | 552,632,320 |
| index 2: IX_Artifacts_Search_Newest | 323,993,600 |
| index 3: IX_Artifacts_Search_State_Category | 474,284,032 |
| index 4: IX_Artifacts_Search_Zip | 396,771,328 |
| index 5: IX_Artifacts_Search_City | 459,964,416 |
| index 6: IX_Artifacts_Search_Intent | 400,490,496 |
| index 7: IX_Artifacts_Search_Stale | 8,192 |
| database | 19,146,849,303 |

| Step of the fill | Time |
|------------------|-----:|
| fill: the rows of the five tables, in creation order | 0:22:45 |
| column: SearchWords (the word list) | 1:55:54 |
| primary key: PK_Artifacts | 31,971 ms |
| primary key: PK_ArtifactValues | 5,641 ms |
| primary key: PK_EntityProperties | 32,090 ms |
| primary key: PK_SubjectEntities | 11,626 ms |
| primary key: PK_TimePeriods | 1,485 ms |
| index: IX_ArtifactValues_ArtifactId | 6,665 ms |
| index: IX_Artifacts_OwnerParticipantId | 0:01:12 |
| index: IX_EntityProperties_SubjectEntityId | 29,280 ms |
| index: IX_SubjectEntities_ArtifactId | 11,081 ms |
| index: IX_TimePeriods_ArtifactId | 2,320 ms |
| index 1: IX_Artifacts_Search_Words | 0:02:28 |
| index 2: IX_Artifacts_Search_Newest | 9,653 ms |
| index 3: IX_Artifacts_Search_State_Category | 23,845 ms |
| index 4: IX_Artifacts_Search_Zip | 17,623 ms |
| index 5: IX_Artifacts_Search_City | 24,113 ms |
| index 6: IX_Artifacts_Search_Intent | 14,333 ms |
| index 7: IX_Artifacts_Search_Stale | 3,466 ms |
| foreign key: FK_ArtifactValues_Artifacts_ArtifactId | 9,394 ms |
| foreign key: FK_EntityProperties_SubjectEntities_SubjectEntityId | 15,986 ms |
| foreign key: FK_SubjectEntities_Artifacts_ArtifactId | 12,210 ms |
| foreign key: FK_TimePeriods_Artifacts_ArtifactId | 8,869 ms |
| vacuum and analyze: Artifacts | 20,334 ms |
| vacuum and analyze: SubjectEntities | 2,161 ms |
| vacuum and analyze: EntityProperties | 1,034 ms |
| vacuum and analyze: ArtifactValues | 919 ms |
| vacuum and analyze: TimePeriods | 209 ms |
| vacuum and analyze: Participants | 8 ms |
| vacuum and analyze: ApiKeyCredentials | 5 ms |
| The whole make | 2:27:45 |

### 5.9 The writes on the filled table (spec §13.8, item 7; no pass mark)

Run 4's own. These go to the owner with this record. The target for calls other than search belongs to the load test (HLS X6).

| Write | Calls | Failed | First ms | Median ms | 95th percentile ms | Slowest ms |
|-------|------:|-------:|---------:|----------:|-------------------:|-----------:|
| listing create | 200 | 0 | 1,866.0 | 78.1 | 145.6 | 1,866.0 |
| owner edit | 200 | 0 | 342.1 | 70.9 | 144.6 | 513.2 |
| offer write | 200 | 0 | 201.8 | 22.5 | 50.1 | 201.8 |
| offer write, listing at the caps | 20 | 0 | 24.9 | 24.8 | 39.8 | 40.1 |
| edit of the text, listing at the caps | 20 | 0 | 232.5 | 165.8 | 212.9 | 232.5 |
| pause, listing at the caps | 20 | 0 | 50.5 | 33.7 | 48.4 | 50.5 |
| refill of one listing, listing at the caps | 20 | 0 | 443.6 | 130.6 | 318.6 | 443.6 |

The listing at the caps: SearchNames (cap 5,000) 5,000; SearchDescriptions (cap 20,000) 20,000; SearchProperties (cap 20,000) 20,000; SearchWords (bytes) 64,146. The refill's time is the whole pass for one stale listing, its round reads and end counts included.

### 5.10 What this proof is, and what it is not

- A local proof on one machine held to the target size, for **one caller at a time**. The peak, with many callers at once, is the load test's; the hosted check at 10 million listings joins the load test of the growth step that reaches that size (spec §13.1, §13.8 item 8).
- The data is kinder than a live table in one way: the data maker made every index fresh after the load, so they are packed and the word index has no entries waiting to be merged (spec §13.8).
- A call refused at the time limit is timed at about the limit, so its time is a lower bound.
- The plans were read warm, after the run.
- The engine ran the proof server's settings, 3 places and 32 MB, by the memory rule of spec §10.2; production runs 1 place and 16 MB.
- Nothing private is in this record: no host, account, cost, key, password or user name. The tool refuses to write its own record if it would hold one.

## 6. What T11 leaves, and where it is tracked

- **The known limits at 10 million listings and the five searches near the target** (section 5.5): decided at the growth step that reaches that size (PRD decisions 87 and 90).
- **The time limit's rule** (section 5.7): checked again at each growth step's load test.
- The three limits accepted on 29 November 2026 (section 3.1) stay until T18 and T51; the General Plan's private tracker holds each as a dated follow-up.
- The hooks spec §17 names for later tasks, the note for T22 among them.
- **Release 9**, the next step, with the owner's recorded OK, by the procedure built in T09 (plan section 12): T11 with T11f, T11g and T11h, and the listing-read fix (#101). `main` also holds T12 (#113, #115), whose own plan releases it after T12 closes and gives its part of the note for a shared release; whether release 9 carries it is the owner's choice when the note is sent.
- `scripts/upgrade-rehearsal/run.sh` connects by `localhost` (section 5.1): harmless in CI on Linux, left as it is.

## 7. The review

| # | Severity | Finding | What was done |
|---|----------|---------|---------------|
| 1 | Should fix | The record named `b83210f` as run 4's commit and as the script's fix, but that commit was never pushed, so it would not be reachable after the merge | Fixed: the script's fix is named as this pull request's `2ec4774`; `b83210f` stays named as the commit run 4 ran, with what it is (`a231c51` and that same `proof.sh` change; its `src/` and `tools/` are otherwise `a231c51`'s), which the reviewer confirmed |
| 2 | Should fix | The `localhost` fault slowed the refusals of runs 1 and 2 as well (medians 4,096.4 and 4,108.4 ms), not only run 3's | Fixed in section 5.1, the four-run table's note, the plan's "How it ran" row and spec §13.8 |
| 3 | Nit | Round numbers were counted from 0; the tool counts rounds from 1 | Fixed: every round number counts from 1 |
| 4 | Nit | The class-word table has 278 words, not 277 | Fixed |
| 5 | Nit | Small roundings: the owner edit's median, run 4's refusal median, four values ending in .5 in the four-run table | Fixed: 70.9, 2,071.4, and the four rounded up |
| 6 | Nit | Spec §10.2 gave the near-target searches' medians as about 220 to 390 ms | Fixed: about 270 to 390 ms in run 4, 145 to 233 ms in run 3 |
| 7 | Nit | Section 5.2's tool commit is run 4's tool, not the tool that counted the data before run 1 | Fixed: both are named |
| 8 | Nit | Spec §13.8's "the final proof's first run of 3 December" was ambiguous | Fixed: run 3, on `5f6f11d` |
