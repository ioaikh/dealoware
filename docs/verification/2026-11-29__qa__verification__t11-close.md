# T11: closing record (search)

> **DRAFT.** Every `<<PROOF: …>>` is a number or a short text that the 10-million-listing speed proof produces. Fill each from the tool's output (its `record.md`) and its plans, then remove this note. Every `<<CLOSE: …>>` is filled when the closing pull request is opened or merged. Nothing else in this record waits for the run.

| Field | Value |
|-------|-------|
| Scope | Closing T11 of the General Plan, version 9 (Stage 1): search with a text index, filters and pages. HLS version 10, items E2.1 and E2.3. Implementation plan, section 11 ("Closing T11"), item by item against the General Plan's "When a task is closed" list; and the speed proof of spec §13 (plan section 8) |
| Documents | [Architecture step](../architecture/2026-11-29__sa__architecture__t11-search.md), [specification](../specs/2026-11-29__spec__spec__t11-search.md), [implementation plan](../plans/2026-11-29__devplan__plan__t11-search.md), each corrected at the close where the build departed from it (section 4) |
| Branch | `claude/t11-close` from `main` at `fb78e0c` (pull request #106 merged), pull request <<CLOSE: number>> |
| Date | 2026-11-29 (proof run: <<PROOF: start date and time>> to <<PROOF: end date and time>>) |
| Result | <<CLOSE: **T11 closed** when every item of section 2 holds; or what is still open>> |

## 1. What was merged

| Pull request | What | Merged into `main` as | Record |
|--------------|------|-----------------------|--------|
| #99 | The three T11 task documents: architecture step, specification (T11-01 to T11-57), implementation plan | `46a8ef3` | Reviewed in the pull request (documents only) |
| #100 | **T11a**: each listing's searchable text on its row, the mark, the word list, the seven indexes, the refill pass, the one migration | `2d726e4` | [t11a-search-text](2026-11-29__qa__verification__t11a-search-text.md) |
| #102 | **T11b**: the search call, who is shown (own listings left out), pages by cursor, the time limit and its 422 | `ab43db1` | [t11b-search-call](2026-11-29__qa__verification__t11b-search-call.md) |
| #101 | **The listing-read fix**: each collection of a listing read by its own statement. A fault already on `main`, found while building T11a; approved by Ivan on 29 November 2026 at 15:25 ET as its own pull request | `1f61ff6` | [listing-split-reads](2026-11-29__qa__verification__listing-split-reads.md) |
| #103 | **T11c**: the word search on PostgreSQL and best match | `2d37e62` | [t11c-word-search](2026-11-29__qa__verification__t11c-word-search.md) |
| #104 | **T11d**: the filters | `2b78794` | [t11d-filters](2026-11-29__qa__verification__t11d-filters.md) |
| #105 | **T11e**: the speed-proof tool and its script | `71ab025` | [t11e-speed-proof-tool](2026-11-29__qa__verification__t11e-speed-proof-tool.md) |
| #106 | The proof script gives `openssl` Windows paths on Windows, and says so when `openssl` fails. Found at the proof's second start; no engine code changed | `fb78e0c` | Reviewed in the pull request |
| <<CLOSE: number>> | This record; the specification, architecture step and plan as corrected at the close (section 4) | <<CLOSE: merge commit>> | This record |

Every piece had a builder and a separate adversarial reviewer with three lenses (correctness against the specification, security, tests and CI), who did not write it, tried to break it, and re-reviewed each fix. Each piece's record lists its findings and what was done.

## 2. The General Plan's closing list, item by item

| Item | How T11 meets it | Holds |
|------|------------------|-------|
| 1. The code is merged and the automated tests pass | The eight pull requests of section 1 are merged, and the closing one when it merges. Each merged after its CI ran on its last commit; each piece's record gives its runs and the PostgreSQL job's results. CI on `main` after this record merges: <<CLOSE: all checks green, or which not>>. | <<CLOSE: yes>> |
| 2. The tests named in the specification pass, and each HLS item has at least one | T11-01 to T11-46 and T11-49 to T11-57 run in CI, on SQLite in the main job and on PostgreSQL 16 in the PostgreSQL job, as each piece's record shows from the job's results file (spec §16 maps each rule of E2.1 and E2.3 to its tests). T11-43 is the upgrade rehearsal. **T11-47 and T11-48 are the proof's**: section 5 below. | Yes for CI; T11-47 <<PROOF: holds or not>>; T11-48 <<PROOF: holds or not>> |
| 3. The security review at each step has passed, and nothing it found is left open without Ivan's acceptance | Each piece's adversarial review and re-review ended **Merge** (section 1). Every blocker and should-fix was fixed in its pull request, with two exceptions: T11a's finding 1, a fault already on `main`, was fixed by #101; T11b's finding 3 became a named limit. Three named limits were put to Ivan, each as a plain question with a recommended answer, and **he accepted all three on 29 November 2026 at 18:08 ET** (section 3). The findings recorded and not fixed are behaviours the corrected specification now states; they are listed in section 3.2. A miss of the proof goes to Ivan before T11 closes (section 5.5): <<PROOF: no miss, or the miss and Ivan's answer>>. | <<PROOF: yes, when no judged search missed or Ivan answered each miss>> |
| 4. Where the task changes a database, existing data survives the change and the previous release still runs | One migration, additions only (`20261129000100_ListingSearchWordList`). The release migration check (T11-40); the upgrade rehearsal from release-8 in every piece's CI, in which release-8 writes a listing on the new schema and a second participant finds it by search (T11-43); rows of the previous release are stale and refilled (T11-44, T11-54); the database check's fingerprint leaves the search columns out (T11-57). | Yes |
| 5. Where the task touches the contract between the Platform and the engine, the contract tests pass on both sides | Not touched. The search answer keeps every field and gains `nextCursor` (T11-01). | Not applicable |
| 6. What is needed to run the task's work is in place: its alerts, and a note for the operator if anything is done by hand | No alert is added (spec §10.4). The operator's note is in the plan, section 12, and goes with the release note. A proposal for an alarm on a run of newest-first time-limit lines goes to Ivan with the release note, as a deployment change outside T11. Nothing is done by hand: the refill runs in the migrate step and in the engine. | Yes |
| 7. The General Plan's private tracker names the pull request or the document that proves it | Pull requests #99 to #106 and <<CLOSE: number>>; the six records of section 1 and this record, which holds the proof | <<CLOSE: yes, when the tracker's T11 row names them>> |

Releasing to production is not part of closing. It is the next step, with Ivan's recorded OK (plan section 12).

## 3. Accepted limits, and findings recorded

### 3.1 The three limits Ivan accepted

Accepted by Ivan on 29 November 2026 at 18:08 ET, as recommended. Each is written in the specification, section 5.10.

| # | Limit | Until | Where it comes from |
|---|-------|-------|---------------------|
| 1 | Two or three listings at the largest allowed size on one page can make a search for their words answer 422, for every caller. The time limit covers loading the page; measured on PostgreSQL: one such listing 1.1 to 2.1 s, two on a page refused one search in two, three always | T18, which sets size limits on every endpoint | T11b review, finding 3; spec §5.10 item 7, §10.1 |
| 2 | No speed limit for each caller on search. Each call is bounded: at most 100 results a page, 200 characters and 10 words, the time limit | T18 | Plan section 11, item 3; spec §5.10 item 8, §10 |
| 3 | A word PostgreSQL cuts in two, such as "12e45abc", repeated in a listing's properties, can lift that listing in best match above one with the word once in its name | T51, order by score | Spec §6.2, T11-19; §5.10 item 9 |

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

## 4. The specification as corrected at the close

Each place is marked "Corrected at T11's close" in the specification. No other rule changed.

| Section | Correction | From |
|---------|------------|------|
| 1.1 | GA version 10 and HLS version 10 were accepted before the first piece | The record of the pieces |
| 5.1, rule 6; 9.5 | A repeated word is sent once; an earlier copy of the last word gives way to its start | T11c, finding 3 |
| 5.5 | The shortest start of a word is one named number, 3, as built | T11c |
| 5.10, items 7 to 9; 6.2; 10; 10.1 | The three limits accepted on 29 November 2026 at 18:08 ET | Section 3.1 |
| 7.6 | On PostgreSQL a time bound finer than a microsecond goes to the whole microsecond on its own side; the last moment stays | T11d, findings 1 and 8 |
| 9.4, points 5 to 7, and "Who runs it" | The refill's sweeps; its stop after three sweeps that fill nothing; a fault in one listing logged and the pass going on, ten in a row ending it, at most two Error lines a pass; an idle pass sends one statement; the migrate step's fault line; the setting that turns the engine's pass off | T11a, findings 2, 3, 4, 6 and 7 |
| 9.5 | No statement but the refill selects a text column (SQLite's statement 2 compares them); the load's known race | T11b, departures and finding 4 |
| 10.2, rule 6 | The search's warm-up once at start, and the setting that turns it off | T11b, finding 2 |
| 13.3, 13.5 | N19 rebuilt as common words (1%, 3%, 5%) under a filter of a category, a state and a city that leaves 30 shown listings; the category-state word set dropped; each search's own word in a round | T11e, findings 1 and 2 |
| 13.6, rules 2 and 6 | The cold step as built, the engine's own start-up work, the call refused before round 1; answers compared with a reference in exact order | T11e, findings 3 and 4 |
| 13.7 | Index 7 by its name; a whole-index read counts as a full read; the harness's `VACUUM ANALYZE` and join settings; what the test proves and what the proof must show | T11a 5; T11c 1, 2; T11d 4, 5 |
| 13.8 | The choices the tool fixed; the indexes made fresh by the data maker; plans read warm after the run; a 422's time as a lower bound | T11e, departures and nits |
| 17 | A note for T22 on a lone surrogate in a free-text filter | T11d, finding 6 |
| T11-38, T11-54 | Worded for what is built (selects no text column; the per-listing fault handling) | T11b departures; T11a findings 4 and 7 |

The architecture step (sections 8.1 and 4.4) and the plan (sections 3, 6, 7, 8, 11 and 12) carry the matching corrections, marked the same way.

## 5. The speed proof

E2.3 by Ivan's answer to question 2: a **local** proof, for one caller at a time (spec §13.1). The hosted check at this size joins the load test of the growth step that reaches it (HLS X6).

### 5.1 The run

| What | Value |
|------|-------|
| Tool and script | `tools/Dealoware.SearchProof/` and its `proof.sh`, at <<PROOF: tool commit as the record states it>> |
| Engine | Built for release from <<PROOF: engine commit>>, production settings, logs at the shipped level, tracing off, on the same machine outside the container |
| Seed | <<PROOF: seed (default 20261129)>> |
| Word lists (SHA-256 of the fingerprint) | <<PROOF: word-list fingerprint>> |
| Steps | build, start, make, count, cursors, cold, run, plans, writes, machine, report (plan section 8) |
| Run started / ended | <<PROOF: start>> / <<PROOF: end>> |
| The whole make (fill) | <<PROOF: make duration>> |
| The timed run | <<PROOF: run minutes>> minutes, <<PROOF: rounds (200)>> rounds, <<PROOF: calls (7,200)>> calls |

### 5.2 The data (spec §13.3, T11-47)

| What | Spec §13.3 | Counted |
|------|------------|---------|
| Listings, inserted in the order of their creation times | 10,000,000 | <<PROOF: Artifacts rows>> |
| Order on disk: correlation of creation time with the rows' place | 1 is the same order | <<PROOF: correlation>>; rows put after a newer one: <<PROOF: out-of-order rows>> |
| Catalog after the fill matches the migration | must be yes | <<PROOF: yes or no>> |
| Subject entities / properties / values / time periods rows | 90% one entity, 10% two; 0 to 6 properties each, 3 on average; values 25% none, 70% USD, 5% two units; periods 30% | <<PROOF: SubjectEntities rows>> / <<PROOF: EntityProperties rows>> / <<PROOF: ArtifactValues rows>> / <<PROOF: TimePeriods rows>> |
| Active | 80% | <<PROOF: Active count and share>> |
| Paused / Held / Reserved / Completed / removed | 5% / 1% / 4% / 5% / 5% | <<PROOF: each count and share>> |
| Categories | goods 50, services 15, vehicles 10, rentals 10, other 10, property 5 (%) | <<PROOF: each share>> |
| Intents | sell 50, buy 20, rent 10, offer 10, exchange 5, others 5 (%) | <<PROOF: each share>> |
| Shapes: listings with a location, with the largest, smallest and M2's state, different cities, ZIPs and owners, two entities, no value, a USD value, two values, a time period, older than a year, in step | 85% with a location; largest state about 12%, smallest under 0.2%; 20,000 cities; 40,000 ZIPs; 500,000 owners | <<PROOF: copy the tool's "Shape" table>> |
| The caller's listings / Active and holding every 10% word | 100 | <<PROOF: caller listings>> / <<PROOF: caller listings Active with every 10% word>> |
| N9: the three-letter start with the most matches | | `<<PROOF: start>>`, <<PROOF: its Active matches>> |
| N16: `the` alone, as a start | | <<PROOF: Active matches>> |
| Old-only words held by a listing of the last year | must be 0 | <<PROOF: count>> |
| 10% words shown under N18's state and category | must be 0 | <<PROOF: count>> |
| N19, word 1 (1%, California): share of all / older and newer than a year / shown under its filter | 1 to 50 shown; 30 placed | <<PROOF: share>> / <<PROOF: older>> and <<PROOF: newer>> / <<PROOF: shown>> |
| N19, word 2 (3%, Texas) | the same | <<PROOF: share>> / <<PROOF: older>> and <<PROOF: newer>> / <<PROOF: shown>> |
| N19, word 3 (5%, Ohio) | the same | <<PROOF: share>> / <<PROOF: older>> and <<PROOF: newer>> / <<PROOF: shown>> |

**Every class word**, with the Active listings it matches typed as the last word: <<PROOF: copy the tool's table "Every class word" here, or attach it as an appendix of this record>>. Each class's words must sit near its share of Active listings (spec §13.3: 50%, 10%, 5%, 2%, 1%, 0.4%, 0.1%, 0.001%); <<PROOF: every class within its share, or the words that are not>>.

**Made again from the same seed**, the data maker gives the same counts: shown at 5,000 listings by the tool's PostgreSQL test (`ListingSearchProofToolTests`, T11e record).

### 5.3 The machine (spec §13.4)

| What | Value |
|------|-------|
| Processor | <<PROOF: processor, logical processors>> |
| Memory | <<PROOF: MB>> |
| Operating system | <<PROOF: operating system>> |
| Disk | <<PROOF: disk>> |
| Disk read after the cache was emptied | <<PROOF: disk read>> |
| Container limits | 2 cores, 4 GB, no more swap: <<PROOF: as the record reads them>> |
| Shared memory in the container | <<PROOF: 1 GB>> |
| Data | On a named Docker volume, not a folder of the host |
| PostgreSQL | <<PROOF: version, 16.x>>; `shared_buffers` <<PROOF: 1GB>>; every other setting at PostgreSQL 16's default (<<PROOF: the settings table, copied>>) |
| How the cache was emptied | <<PROOF: as the record states it: database stopped, the page cache of Docker's Linux machine dropped, database started>> |
| TLS, logins | A throwaway certificate; the two limited logins made by the engine's `dbroles`, as the rehearsals do |
| Quiet machine | <<PROOF: what else ran during the timed run (nothing, or what)>> |

### 5.4 The timed searches (spec §13.5, §13.6, T11-48)

200 rounds, interleaved in one fixed mixed order, no warm-up run; each call timed whole at the client, from sending the request to the last byte, signed in with a key. Before round 1, one call refused before the database took the engine process's first-request work: <<PROOF: status and ms>>; it is in no search's times. The run waited for the engine's own start-up work: <<PROOF: the record's line>>. Wrong answers: <<PROOF: count (must be 0)>>.

The 95th percentile is the 190th of 200 calls in order; the pass mark is **500 ms** for each judged search on its own, the cold first call among its calls, and every call right (a 422 counts as a failed call).

| # | Search | Parameters (first call) | Judged | Cold first call ms | Median ms | 95th percentile ms | Slowest ms | Failed calls / refused at the time limit | Pass |
|---|--------|-------------------------|--------|-------------------:|----------:|-------------------:|-----------:|------------------------------------------|------|
| N1 | Newest first, a word of class 0.001% | `<<PROOF: N1 parameters>>` | Yes | <<PROOF: N1 cold ms>> | <<PROOF: N1 median ms>> | **<<PROOF: N1 p95 ms>>** | <<PROOF: N1 slowest ms>> | <<PROOF: N1 failed calls>> | <<PROOF: N1 pass or MISS>> |
| N2 | Newest first, a word of class 0.1% | `<<PROOF: N2 parameters>>` | Yes | <<PROOF: N2 cold ms>> | <<PROOF: N2 median ms>> | **<<PROOF: N2 p95 ms>>** | <<PROOF: N2 slowest ms>> | <<PROOF: N2 failed calls>> | <<PROOF: N2 pass or MISS>> |
| N3 | Newest first, a word of class 0.4% | `<<PROOF: N3 parameters>>` | Yes | <<PROOF: N3 cold ms>> | <<PROOF: N3 median ms>> | **<<PROOF: N3 p95 ms>>** | <<PROOF: N3 slowest ms>> | <<PROOF: N3 failed calls>> | <<PROOF: N3 pass or MISS>> |
| N4 | Newest first, a word of class 1% | `<<PROOF: N4 parameters>>` | Yes | <<PROOF: N4 cold ms>> | <<PROOF: N4 median ms>> | **<<PROOF: N4 p95 ms>>** | <<PROOF: N4 slowest ms>> | <<PROOF: N4 failed calls>> | <<PROOF: N4 pass or MISS>> |
| N5 | Newest first, a word of class 2% | `<<PROOF: N5 parameters>>` | Yes | <<PROOF: N5 cold ms>> | <<PROOF: N5 median ms>> | **<<PROOF: N5 p95 ms>>** | <<PROOF: N5 slowest ms>> | <<PROOF: N5 failed calls>> | <<PROOF: N5 pass or MISS>> |
| N6 | Newest first, a word of class 5% | `<<PROOF: N6 parameters>>` | Yes | <<PROOF: N6 cold ms>> | <<PROOF: N6 median ms>> | **<<PROOF: N6 p95 ms>>** | <<PROOF: N6 slowest ms>> | <<PROOF: N6 failed calls>> | <<PROOF: N6 pass or MISS>> |
| N7 | Newest first, a word of class 10% | `<<PROOF: N7 parameters>>` | Yes | <<PROOF: N7 cold ms>> | <<PROOF: N7 median ms>> | **<<PROOF: N7 p95 ms>>** | <<PROOF: N7 slowest ms>> | <<PROOF: N7 failed calls>> | <<PROOF: N7 pass or MISS>> |
| N8 | Newest first, the 50% word sell | `<<PROOF: N8 parameters>>` | Yes | <<PROOF: N8 cold ms>> | <<PROOF: N8 median ms>> | **<<PROOF: N8 p95 ms>>** | <<PROOF: N8 slowest ms>> | <<PROOF: N8 failed calls>> | <<PROOF: N8 pass or MISS>> |
| N9 | Newest first, the three-letter start with the most matches | `<<PROOF: N9 parameters>>` | Yes | <<PROOF: N9 cold ms>> | <<PROOF: N9 median ms>> | **<<PROOF: N9 p95 ms>>** | <<PROOF: N9 slowest ms>> | <<PROOF: N9 failed calls>> | <<PROOF: N9 pass or MISS>> |
| N10 | A 10% word with limit=100 | `<<PROOF: N10 parameters>>` | Yes | <<PROOF: N10 cold ms>> | <<PROOF: N10 median ms>> | **<<PROOF: N10 p95 ms>>** | <<PROOF: N10 slowest ms>> | <<PROOF: N10 failed calls>> | <<PROOF: N10 pass or MISS>> |
| N11 | Ten words: two of each class from 10% down to 0.4% | `<<PROOF: N11 parameters>>` | Yes | <<PROOF: N11 cold ms>> | <<PROOF: N11 median ms>> | **<<PROOF: N11 p95 ms>>** | <<PROOF: N11 slowest ms>> | <<PROOF: N11 failed calls>> | <<PROOF: N11 pass or MISS>> |
| N12 | Two common words often together: a 10% word and sell | `<<PROOF: N12 parameters>>` | Yes | <<PROOF: N12 cold ms>> | <<PROOF: N12 median ms>> | **<<PROOF: N12 p95 ms>>** | <<PROOF: N12 slowest ms>> | <<PROOF: N12 failed calls>> | <<PROOF: N12 pass or MISS>> |
| N13 | Two common words rarely together: a 10% word and a 1% word | `<<PROOF: N13 parameters>>` | Yes | <<PROOF: N13 cold ms>> | <<PROOF: N13 median ms>> | **<<PROOF: N13 p95 ms>>** | <<PROOF: N13 slowest ms>> | <<PROOF: N13 failed calls>> | <<PROOF: N13 pass or MISS>> |
| N14 | The 100th page of a 10% word (cursor read before the run) | `<<PROOF: N14 parameters>>` | Yes | <<PROOF: N14 cold ms>> | <<PROOF: N14 median ms>> | **<<PROOF: N14 p95 ms>>** | <<PROOF: N14 slowest ms>> | <<PROOF: N14 failed calls>> | <<PROOF: N14 pass or MISS>> |
| N15 | A word in no listing | `<<PROOF: N15 parameters>>` | Yes | <<PROOF: N15 cold ms>> | <<PROOF: N15 median ms>> | **<<PROOF: N15 p95 ms>>** | <<PROOF: N15 slowest ms>> | <<PROOF: N15 failed calls>> | <<PROOF: N15 pass or MISS>> |
| N16 | The ignored word the alone, searched as a start of a word | `<<PROOF: N16 parameters>>` | Yes | <<PROOF: N16 cold ms>> | <<PROOF: N16 median ms>> | **<<PROOF: N16 p95 ms>>** | <<PROOF: N16 slowest ms>> | <<PROOF: N16 failed calls>> | <<PROOF: N16 pass or MISS>> |
| N17 | A word held only by listings older than a year | `<<PROOF: N17 parameters>>` | Yes | <<PROOF: N17 cold ms>> | <<PROOF: N17 median ms>> | **<<PROOF: N17 p95 ms>>** | <<PROOF: N17 slowest ms>> | <<PROOF: N17 failed calls>> | <<PROOF: N17 pass or MISS>> |
| N18 | A 10% word with a state and a category under which it has no match | `<<PROOF: N18 parameters>>` | Yes | <<PROOF: N18 cold ms>> | <<PROOF: N18 median ms>> | **<<PROOF: N18 p95 ms>>** | <<PROOF: N18 slowest ms>> | <<PROOF: N18 failed calls>> | <<PROOF: N18 pass or MISS>> |
| N19 | A common word (1% to 5% of listings) with a category, a state and a city under which it has 1 to 50 matches | `<<PROOF: N19 parameters>>` | Yes | <<PROOF: N19 cold ms>> | <<PROOF: N19 median ms>> | **<<PROOF: N19 p95 ms>>** | <<PROOF: N19 slowest ms>> | <<PROOF: N19 failed calls>> | <<PROOF: N19 pass or MISS>> |
| F1 | A 10% word, intent=sell | `<<PROOF: F1 parameters>>` | Yes | <<PROOF: F1 cold ms>> | <<PROOF: F1 median ms>> | **<<PROOF: F1 p95 ms>>** | <<PROOF: F1 slowest ms>> | <<PROOF: F1 failed calls>> | <<PROOF: F1 pass or MISS>> |
| F2 | A 10% word, category=goods | `<<PROOF: F2 parameters>>` | Yes | <<PROOF: F2 cold ms>> | <<PROOF: F2 median ms>> | **<<PROOF: F2 p95 ms>>** | <<PROOF: F2 slowest ms>> | <<PROOF: F2 failed calls>> | <<PROOF: F2 pass or MISS>> |
| F3 | A 10% word, category=property | `<<PROOF: F3 parameters>>` | Yes | <<PROOF: F3 cold ms>> | <<PROOF: F3 median ms>> | **<<PROOF: F3 p95 ms>>** | <<PROOF: F3 slowest ms>> | <<PROOF: F3 failed calls>> | <<PROOF: F3 pass or MISS>> |
| F4 | A 10% word, the largest state | `<<PROOF: F4 parameters>>` | Yes | <<PROOF: F4 cold ms>> | <<PROOF: F4 median ms>> | **<<PROOF: F4 p95 ms>>** | <<PROOF: F4 slowest ms>> | <<PROOF: F4 failed calls>> | <<PROOF: F4 pass or MISS>> |
| F5 | A 10% word, the smallest state | `<<PROOF: F5 parameters>>` | Yes | <<PROOF: F5 cold ms>> | <<PROOF: F5 median ms>> | **<<PROOF: F5 p95 ms>>** | <<PROOF: F5 slowest ms>> | <<PROOF: F5 failed calls>> | <<PROOF: F5 pass or MISS>> |
| F6 | A 10% word, a state and a city (a different city each round) | `<<PROOF: F6 parameters>>` | Yes | <<PROOF: F6 cold ms>> | <<PROOF: F6 median ms>> | **<<PROOF: F6 p95 ms>>** | <<PROOF: F6 slowest ms>> | <<PROOF: F6 failed calls>> | <<PROOF: F6 pass or MISS>> |
| F7 | A 10% word, a ZIP (a different ZIP each round) | `<<PROOF: F7 parameters>>` | Yes | <<PROOF: F7 cold ms>> | <<PROOF: F7 median ms>> | **<<PROOF: F7 p95 ms>>** | <<PROOF: F7 slowest ms>> | <<PROOF: F7 failed calls>> | <<PROOF: F7 pass or MISS>> |
| F8 | A 10% word, a value range of 10 to 500 USD | `<<PROOF: F8 parameters>>` | Yes | <<PROOF: F8 cold ms>> | <<PROOF: F8 median ms>> | **<<PROOF: F8 p95 ms>>** | <<PROOF: F8 slowest ms>> | <<PROOF: F8 failed calls>> | <<PROOF: F8 pass or MISS>> |
| F9 | A 10% word, a time window of one month | `<<PROOF: F9 parameters>>` | Yes | <<PROOF: F9 cold ms>> | <<PROOF: F9 median ms>> | **<<PROOF: F9 p95 ms>>** | <<PROOF: F9 slowest ms>> | <<PROOF: F9 failed calls>> | <<PROOF: F9 pass or MISS>> |
| M1 | A 10% word, category=goods, the largest state, the value range and the time window | `<<PROOF: M1 parameters>>` | Yes | <<PROOF: M1 cold ms>> | <<PROOF: M1 median ms>> | **<<PROOF: M1 p95 ms>>** | <<PROOF: M1 slowest ms>> | <<PROOF: M1 failed calls>> | <<PROOF: M1 pass or MISS>> |
| M2 | A 10% word, category=services, a state of about 8%, the value range and the time window | `<<PROOF: M2 parameters>>` | Yes | <<PROOF: M2 cold ms>> | <<PROOF: M2 median ms>> | **<<PROOF: M2 p95 ms>>** | <<PROOF: M2 slowest ms>> | <<PROOF: M2 failed calls>> | <<PROOF: M2 pass or MISS>> |
| B1 | Best match, a word of class 0.1% | `<<PROOF: B1 parameters>>` | Yes | <<PROOF: B1 cold ms>> | <<PROOF: B1 median ms>> | **<<PROOF: B1 p95 ms>>** | <<PROOF: B1 slowest ms>> | <<PROOF: B1 failed calls>> | <<PROOF: B1 pass or MISS>> |
| B2 | Best match, a word of class 0.4% | `<<PROOF: B2 parameters>>` | Yes | <<PROOF: B2 cold ms>> | <<PROOF: B2 median ms>> | **<<PROOF: B2 p95 ms>>** | <<PROOF: B2 slowest ms>> | <<PROOF: B2 failed calls>> | <<PROOF: B2 pass or MISS>> |
| B3 | Best match, the 20th page of a 0.4% word (cursor read before the run) | `<<PROOF: B3 parameters>>` | Yes | <<PROOF: B3 cold ms>> | <<PROOF: B3 median ms>> | **<<PROOF: B3 p95 ms>>** | <<PROOF: B3 slowest ms>> | <<PROOF: B3 failed calls>> | <<PROOF: B3 pass or MISS>> |
| B4 | Best match, a word of class 1% | `<<PROOF: B4 parameters>>` | No | <<PROOF: B4 cold ms>> | <<PROOF: B4 median ms>> | **<<PROOF: B4 p95 ms>>** | <<PROOF: B4 slowest ms>> | <<PROOF: B4 refused at the limit>> of 200 | not judged |
| B5 | Best match, a word of class 5% | `<<PROOF: B5 parameters>>` | No | <<PROOF: B5 cold ms>> | <<PROOF: B5 median ms>> | **<<PROOF: B5 p95 ms>>** | <<PROOF: B5 slowest ms>> | <<PROOF: B5 refused at the limit>> of 200 | not judged |
| B6 | Best match, a word of class 10% | `<<PROOF: B6 parameters>>` | No | <<PROOF: B6 cold ms>> | <<PROOF: B6 median ms>> | **<<PROOF: B6 p95 ms>>** | <<PROOF: B6 slowest ms>> | <<PROOF: B6 refused at the limit>> of 200 | not judged |

**Judged searches passed: <<PROOF: n>> of 33.** B4 to B6 are recorded and not judged (question 5).

### 5.5 Misses

<<PROOF: "None: every judged search has its 95th percentile at or below 500 ms and every answer right." — or, for each miss: the search, its numbers, the plan it ran, and the question put to Ivan with its recommended answer (a named limit or a rule, never a silent cap, a dropped search or a raised time limit; spec §13.6 rule 7), and his answer with its date and time. If an answer changes the specification, that change is made first (GP rule 2).>>

### 5.6 The plans of statement 2 (spec §13.8, item 4)

Read with `EXPLAIN (ANALYZE, BUFFERS)` on the statement the public search call sends, after the timed run, so on a warm cache: they show each plan's shape, not a cold call. No newest-first plan may read `Artifacts`, `ArtifactValues` or `TimePeriods` in full, nor a whole index with no condition or only the Active condition, but a plain walk of index 2 (spec §13.7, rule 2).

**To read first** (T11d review, finding 5; spec §13.6 rule 7): F2 to F5 and F9, whose filters have no index of their own or a wide one; N17 to N19, M1 and M2, the hard cases; B1 to B3, best match. <<PROOF: for each of these, one line: the index the plan used, the rows it read, and whether it fits the spec>>.

| # | Statements sent | Index or indexes named | Rows and buffers read | ms under EXPLAIN | Full read (must be no) |
|---|----------------:|------------------------|-----------------------|-----------------:|------------------------|
| N1 | <<PROOF: N1 statements sent>> | <<PROOF: N1 index(es) named in the plan>> | <<PROOF: N1 rows and buffers read>> | <<PROOF: N1 ms under EXPLAIN>> | <<PROOF: N1 full read? (must be no)>> |
| N2 | <<PROOF: N2 statements sent>> | <<PROOF: N2 index(es) named in the plan>> | <<PROOF: N2 rows and buffers read>> | <<PROOF: N2 ms under EXPLAIN>> | <<PROOF: N2 full read? (must be no)>> |
| N3 | <<PROOF: N3 statements sent>> | <<PROOF: N3 index(es) named in the plan>> | <<PROOF: N3 rows and buffers read>> | <<PROOF: N3 ms under EXPLAIN>> | <<PROOF: N3 full read? (must be no)>> |
| N4 | <<PROOF: N4 statements sent>> | <<PROOF: N4 index(es) named in the plan>> | <<PROOF: N4 rows and buffers read>> | <<PROOF: N4 ms under EXPLAIN>> | <<PROOF: N4 full read? (must be no)>> |
| N5 | <<PROOF: N5 statements sent>> | <<PROOF: N5 index(es) named in the plan>> | <<PROOF: N5 rows and buffers read>> | <<PROOF: N5 ms under EXPLAIN>> | <<PROOF: N5 full read? (must be no)>> |
| N6 | <<PROOF: N6 statements sent>> | <<PROOF: N6 index(es) named in the plan>> | <<PROOF: N6 rows and buffers read>> | <<PROOF: N6 ms under EXPLAIN>> | <<PROOF: N6 full read? (must be no)>> |
| N7 | <<PROOF: N7 statements sent>> | <<PROOF: N7 index(es) named in the plan>> | <<PROOF: N7 rows and buffers read>> | <<PROOF: N7 ms under EXPLAIN>> | <<PROOF: N7 full read? (must be no)>> |
| N8 | <<PROOF: N8 statements sent>> | <<PROOF: N8 index(es) named in the plan>> | <<PROOF: N8 rows and buffers read>> | <<PROOF: N8 ms under EXPLAIN>> | <<PROOF: N8 full read? (must be no)>> |
| N9 | <<PROOF: N9 statements sent>> | <<PROOF: N9 index(es) named in the plan>> | <<PROOF: N9 rows and buffers read>> | <<PROOF: N9 ms under EXPLAIN>> | <<PROOF: N9 full read? (must be no)>> |
| N10 | <<PROOF: N10 statements sent>> | <<PROOF: N10 index(es) named in the plan>> | <<PROOF: N10 rows and buffers read>> | <<PROOF: N10 ms under EXPLAIN>> | <<PROOF: N10 full read? (must be no)>> |
| N11 | <<PROOF: N11 statements sent>> | <<PROOF: N11 index(es) named in the plan>> | <<PROOF: N11 rows and buffers read>> | <<PROOF: N11 ms under EXPLAIN>> | <<PROOF: N11 full read? (must be no)>> |
| N12 | <<PROOF: N12 statements sent>> | <<PROOF: N12 index(es) named in the plan>> | <<PROOF: N12 rows and buffers read>> | <<PROOF: N12 ms under EXPLAIN>> | <<PROOF: N12 full read? (must be no)>> |
| N13 | <<PROOF: N13 statements sent>> | <<PROOF: N13 index(es) named in the plan>> | <<PROOF: N13 rows and buffers read>> | <<PROOF: N13 ms under EXPLAIN>> | <<PROOF: N13 full read? (must be no)>> |
| N14 | <<PROOF: N14 statements sent>> | <<PROOF: N14 index(es) named in the plan>> | <<PROOF: N14 rows and buffers read>> | <<PROOF: N14 ms under EXPLAIN>> | <<PROOF: N14 full read? (must be no)>> |
| N15 | <<PROOF: N15 statements sent>> | <<PROOF: N15 index(es) named in the plan>> | <<PROOF: N15 rows and buffers read>> | <<PROOF: N15 ms under EXPLAIN>> | <<PROOF: N15 full read? (must be no)>> |
| N16 | <<PROOF: N16 statements sent>> | <<PROOF: N16 index(es) named in the plan>> | <<PROOF: N16 rows and buffers read>> | <<PROOF: N16 ms under EXPLAIN>> | <<PROOF: N16 full read? (must be no)>> |
| N17 | <<PROOF: N17 statements sent>> | <<PROOF: N17 index(es) named in the plan>> | <<PROOF: N17 rows and buffers read>> | <<PROOF: N17 ms under EXPLAIN>> | <<PROOF: N17 full read? (must be no)>> |
| N18 | <<PROOF: N18 statements sent>> | <<PROOF: N18 index(es) named in the plan>> | <<PROOF: N18 rows and buffers read>> | <<PROOF: N18 ms under EXPLAIN>> | <<PROOF: N18 full read? (must be no)>> |
| N19 | <<PROOF: N19 statements sent>> | <<PROOF: N19 index(es) named in the plan>> | <<PROOF: N19 rows and buffers read>> | <<PROOF: N19 ms under EXPLAIN>> | <<PROOF: N19 full read? (must be no)>> |
| F1 | <<PROOF: F1 statements sent>> | <<PROOF: F1 index(es) named in the plan>> | <<PROOF: F1 rows and buffers read>> | <<PROOF: F1 ms under EXPLAIN>> | <<PROOF: F1 full read? (must be no)>> |
| F2 | <<PROOF: F2 statements sent>> | <<PROOF: F2 index(es) named in the plan>> | <<PROOF: F2 rows and buffers read>> | <<PROOF: F2 ms under EXPLAIN>> | <<PROOF: F2 full read? (must be no)>> |
| F3 | <<PROOF: F3 statements sent>> | <<PROOF: F3 index(es) named in the plan>> | <<PROOF: F3 rows and buffers read>> | <<PROOF: F3 ms under EXPLAIN>> | <<PROOF: F3 full read? (must be no)>> |
| F4 | <<PROOF: F4 statements sent>> | <<PROOF: F4 index(es) named in the plan>> | <<PROOF: F4 rows and buffers read>> | <<PROOF: F4 ms under EXPLAIN>> | <<PROOF: F4 full read? (must be no)>> |
| F5 | <<PROOF: F5 statements sent>> | <<PROOF: F5 index(es) named in the plan>> | <<PROOF: F5 rows and buffers read>> | <<PROOF: F5 ms under EXPLAIN>> | <<PROOF: F5 full read? (must be no)>> |
| F6 | <<PROOF: F6 statements sent>> | <<PROOF: F6 index(es) named in the plan>> | <<PROOF: F6 rows and buffers read>> | <<PROOF: F6 ms under EXPLAIN>> | <<PROOF: F6 full read? (must be no)>> |
| F7 | <<PROOF: F7 statements sent>> | <<PROOF: F7 index(es) named in the plan>> | <<PROOF: F7 rows and buffers read>> | <<PROOF: F7 ms under EXPLAIN>> | <<PROOF: F7 full read? (must be no)>> |
| F8 | <<PROOF: F8 statements sent>> | <<PROOF: F8 index(es) named in the plan>> | <<PROOF: F8 rows and buffers read>> | <<PROOF: F8 ms under EXPLAIN>> | <<PROOF: F8 full read? (must be no)>> |
| F9 | <<PROOF: F9 statements sent>> | <<PROOF: F9 index(es) named in the plan>> | <<PROOF: F9 rows and buffers read>> | <<PROOF: F9 ms under EXPLAIN>> | <<PROOF: F9 full read? (must be no)>> |
| M1 | <<PROOF: M1 statements sent>> | <<PROOF: M1 index(es) named in the plan>> | <<PROOF: M1 rows and buffers read>> | <<PROOF: M1 ms under EXPLAIN>> | <<PROOF: M1 full read? (must be no)>> |
| M2 | <<PROOF: M2 statements sent>> | <<PROOF: M2 index(es) named in the plan>> | <<PROOF: M2 rows and buffers read>> | <<PROOF: M2 ms under EXPLAIN>> | <<PROOF: M2 full read? (must be no)>> |
| B1 | <<PROOF: B1 statements sent>> | <<PROOF: B1 index(es) named in the plan>> | <<PROOF: B1 rows and buffers read>> | <<PROOF: B1 ms under EXPLAIN>> | <<PROOF: B1 full read? (must be no)>> |
| B2 | <<PROOF: B2 statements sent>> | <<PROOF: B2 index(es) named in the plan>> | <<PROOF: B2 rows and buffers read>> | <<PROOF: B2 ms under EXPLAIN>> | <<PROOF: B2 full read? (must be no)>> |
| B3 | <<PROOF: B3 statements sent>> | <<PROOF: B3 index(es) named in the plan>> | <<PROOF: B3 rows and buffers read>> | <<PROOF: B3 ms under EXPLAIN>> | <<PROOF: B3 full read? (must be no)>> |
| B4 | <<PROOF: B4 statements sent>> | <<PROOF: B4 index(es) named in the plan>> | <<PROOF: B4 rows and buffers read>> | <<PROOF: B4 ms under EXPLAIN>> | <<PROOF: B4 full read? (must be no)>> |
| B5 | <<PROOF: B5 statements sent>> | <<PROOF: B5 index(es) named in the plan>> | <<PROOF: B5 rows and buffers read>> | <<PROOF: B5 ms under EXPLAIN>> | <<PROOF: B5 full read? (must be no)>> |
| B6 | <<PROOF: B6 statements sent>> | <<PROOF: B6 index(es) named in the plan>> | <<PROOF: B6 rows and buffers read>> | <<PROOF: B6 ms under EXPLAIN>> | <<PROOF: B6 full read? (must be no)>> |

The full plans: <<PROOF: copy the tool's section 4 here, or attach it as an appendix of this record>>.

### 5.7 The time limit (spec §10.2, §13.6 rule 8)

| What | Value |
|------|-------|
| The slowest single newest-first call of the run, cold calls included | <<PROOF: ms>> (<<PROOF: search and round>>) |
| Twice that call | <<PROOF: ms>> |
| The time limit | <<PROOF: "Confirmed at 2,000 ms: at least twice the slowest call." — or "Raised to n ms by a change to spec §10.2 and to the named number, reviewed like a piece" — or "Above 5,000 ms: the value went to Ivan, who answered …">> |

### 5.8 Sizes and build times (spec §13.8, item 5)

| What | Size |
|------|-----:|
| `Artifacts`, the table | <<PROOF: bytes>> |
| `Artifacts`, with its large values and indexes | <<PROOF: bytes>> |
| Index 1, `IX_Artifacts_Search_Words` | <<PROOF: bytes>> |
| Index 2, `IX_Artifacts_Search_Newest` | <<PROOF: bytes>> |
| Index 3, `IX_Artifacts_Search_State_Category` | <<PROOF: bytes>> |
| Index 4, `IX_Artifacts_Search_Zip` | <<PROOF: bytes>> |
| Index 5, `IX_Artifacts_Search_City` | <<PROOF: bytes>> |
| Index 6, `IX_Artifacts_Search_Intent` | <<PROOF: bytes>> |
| Index 7, `IX_Artifacts_Search_Stale` (empty in normal running) | <<PROOF: bytes>> |

| Step of the fill | Time |
|------------------|-----:|
| The rows of the five tables, in creation order | <<PROOF: time>> |
| The word-list column added (`column: SearchWords`) | <<PROOF: time>> |
| Each primary key, index (the seven search indexes among them) and foreign key made again | <<PROOF: copy each line of the tool's table>> |
| The whole make | <<PROOF: time>> |

### 5.9 The writes on the filled table (spec §13.8, item 7; no pass mark)

These go to Ivan with this record. The target for calls other than search belongs to the load test (HLS X6).

| Write | Calls | Failed | First ms | Median ms | 95th percentile ms | Slowest ms |
|-------|------:|-------:|---------:|----------:|-------------------:|-----------:|
| listing create | <<PROOF: 200>> | <<PROOF: listing create, failed>> | <<PROOF: listing create, first ms>> | <<PROOF: listing create, median ms>> | <<PROOF: listing create, p95 ms>> | <<PROOF: listing create, slowest ms>> |
| owner edit | <<PROOF: 200>> | <<PROOF: owner edit, failed>> | <<PROOF: owner edit, first ms>> | <<PROOF: owner edit, median ms>> | <<PROOF: owner edit, p95 ms>> | <<PROOF: owner edit, slowest ms>> |
| offer write | <<PROOF: 200>> | <<PROOF: offer write, failed>> | <<PROOF: offer write, first ms>> | <<PROOF: offer write, median ms>> | <<PROOF: offer write, p95 ms>> | <<PROOF: offer write, slowest ms>> |
| pause, listing at the caps | <<PROOF: pause, listing at the caps, calls>> | <<PROOF: pause, listing at the caps, failed>> | <<PROOF: pause, listing at the caps, first ms>> | <<PROOF: pause, listing at the caps, median ms>> | <<PROOF: pause, listing at the caps, p95 ms>> | <<PROOF: pause, listing at the caps, slowest ms>> |
| edit of the text, listing at the caps | <<PROOF: edit of the text, listing at the caps, calls>> | <<PROOF: edit of the text, listing at the caps, failed>> | <<PROOF: edit of the text, listing at the caps, first ms>> | <<PROOF: edit of the text, listing at the caps, median ms>> | <<PROOF: edit of the text, listing at the caps, p95 ms>> | <<PROOF: edit of the text, listing at the caps, slowest ms>> |
| offer write, listing at the caps | <<PROOF: offer write, listing at the caps, calls>> | <<PROOF: offer write, listing at the caps, failed>> | <<PROOF: offer write, listing at the caps, first ms>> | <<PROOF: offer write, listing at the caps, median ms>> | <<PROOF: offer write, listing at the caps, p95 ms>> | <<PROOF: offer write, listing at the caps, slowest ms>> |
| refill of one listing, listing at the caps | <<PROOF: refill of one listing, listing at the caps, calls>> | <<PROOF: refill of one listing, listing at the caps, failed>> | <<PROOF: refill of one listing, listing at the caps, first ms>> | <<PROOF: refill of one listing, listing at the caps, median ms>> | <<PROOF: refill of one listing, listing at the caps, p95 ms>> | <<PROOF: refill of one listing, listing at the caps, slowest ms>> |

The listing at the caps: <<PROOF: the record's line with the three texts' lengths>>. The refill's time is the whole pass for one stale listing, its round reads and end counts included.

### 5.10 What this proof is, and what it is not

- A local proof on one machine held to the target size, for **one caller at a time**. The peak, with many callers at once, is the load test's; the hosted check at 10 million listings joins the load test of the growth step that reaches that size (spec §13.1, §13.8 item 8).
- The data is kinder than a live table in one way: the data maker made every index fresh after the load, so they are packed and the word index has no entries waiting to be merged (spec §13.8).
- A call refused at the time limit is timed at about the limit, so its time is a lower bound.
- The plans were read warm, after the run.
- Nothing private is in this record: no host, account, cost, key, password or user name. The tool refuses to write its own record if it would hold one.

## 6. What T11 leaves, and where it is tracked

- The three accepted limits (section 3.1) stay until T18 and T51; the General Plan's private tracker holds each as a dated follow-up.
- The hooks spec §17 names for later tasks, the note for T22 among them.
- The release of T11 and of the listing-read fix (#101) to production: the next step, with Ivan's recorded OK, by the procedure built in T09 (plan section 12).
