# T11e: the speed-proof tool

| Field | Value |
|-------|-------|
| Scope | T11e of the T11 implementation plan, sections 7 and 8: a console tool that makes the made-up data set of spec §13.3, counts it (T11-47), runs the timed searches of §13.5 and the write timings, captures the plans, and writes the record of §13.8; and the script that runs it all in a container held to the target size. This record covers the tool. The 10-million-listing run itself is recorded separately, when it has run. |
| Branch | `claude/t11e-speed-proof-tool` from T11b (`f7ebbe3`), pull request #105: `282bec9` to `b1d059e`; review fixes `d82f0da` to `2315546`; re-review fixes `dcec1f2`; `main` merged in after T11c and T11d |
| Date | 2026-11-29 |
| Review | One independent, adversarial reviewer. It did not write the change. It ran the tool's tests on SQLite and on a throwaway PostgreSQL 16, ran the whole script end to end on 5,000 listings in its own container, planted private values to test the record's privacy check, checked the word lists against PostgreSQL 16's English rules, and re-reviewed the fixes. |
| Result | **Merge.** The two blockers (the hard newest-first search and cold calls warmed by earlier ones) and the five should-fixes are fixed; the nits are fixed or recorded below. |

## What was built

Everything is under `tools/Dealoware.SearchProof/`, with its tests in `tests/Dealoware.Api.Tests/ListingSearchProofToolTests.cs`.

| Part | What it does |
|------|--------------|
| `words/` | 20,000 background words and 277 class words, from the vocabulary of BERT-Base Uncased (Apache 2.0, The Google AI Language Team Authors; source named in the files' headers), with slurs, crude words and politicians' names removed; a fingerprint that does not depend on line endings |
| `ProofDataSpec.cs`, `ListingPlanner.cs`, `ProofGeography.cs` | Each listing is a pure function of a seed and its index: status, owner, times, category, intent, location, content, values, periods, and the placed words (frequency classes; words held only by listings older than a year; the caller's 100 listings; the N19 words, common and spread over time, each on exactly 30 shown listings under its narrow filter) |
| `DataMaker.cs` (`make`) | Migrates with the engine's own migrations, records the catalog, loads the rows in creation order by binary copy with texts from the engine's own builder, rebuilds every key, index and foreign key (each timed), vacuums, and checks the catalog is identical |
| `DataCounter.cs` (`count`) | Row counts, creation order on disk, every share, every placed word counted as the search sees it, the N17, N18 and N19 checks; table and index sizes |
| `ProofSearches.cs`, `SearchRunner.cs` (`cursors`, `run`) | The 36 searches of §13.5 in one fixed mixed order over 200 rounds, each search with its own word in a round; the whole call timed at the client, signed in by key; one call refused before the database is sent before round 1 so the engine's first-request work is in no search's time; raw calls written before any check |
| `AnswerChecker.cs` | Every answer compared with a reference written from the specification: newest first the same listings in the same order; best match the same listings in the reference's exact order (rank, creation time, ID) |
| `ProofStats.cs` | The 95th percentile (190th of 200), the pass mark, and the time-limit rule (2,000 ms, or twice the slowest newest-first call rounded up to 500 ms; above 5,000 ms it goes to the owner) |
| `PlanCapture.cs`, `WriteTimer.cs`, `MachineInfo.cs`, `ProofRecord.cs` | Plans of the statements the engine actually sends; the write timings including four writes on a listing at the caps; the machine and PostgreSQL settings; the record, refused if it would hold a key, a key part, an ID, a password, a host or a user name |
| `proof.sh` | The whole run: PostgreSQL 16 in a container limited to 2 cores, 4 GB, `shared_buffers=1GB`, `--shm-size=1g`, data on a named volume, TLS; the engine in release build with production settings; a cold step (stop, drop the Linux machine's page cache, start) with one disk read recorded; names guarded to start with `dealoware-speed-proof`; only its own engine stopped; no password left in its output |

## What was checked

- **Faithful to the specification.** Every share of §13.3, every search of §13.5 and its parameters, the round order and interleaving, the percentile, the pass mark and the time-limit arithmetic match.
- **Nothing makes a slow search look fast.** The cold step drops the page cache of Docker's Linux machine; each judged search reads its word cold within its round (only the 10% class, with 5 words for 20 uses, must share, and no recorded-only search reads a word before a judged search that uses it); the engine's first-request cost is taken by the refused call before round 1 (it fell the first timed call from 1,247 ms to 225 ms on 5,000 listings); the script waits until the engine's own start-up warm-up is done.
- **The checker can fail a wrong answer and cannot fail a right one.** On a branch without the word search and filters it reported wrong sets and wrong orders; with them, 0 wrong answers.
- **Safety on this machine.** PostgreSQL and the engine listen on 127.0.0.1 only, never on 5432 or 55432; the privileged container runs only the cache drop, with no mounts or ports; an output folder inside a git work tree is refused and `proof-out/` is ignored; planted private values are refused by the record's check.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| The tool's tests | SQLite / PostgreSQL 16 | 29 passed, 1 skipped / 30 passed, including the reference queries on made data |
| `proof.sh` end to end, 20,000 listings, with T11c and T11d (builder) | Docker Desktop | 33 of 33 judged searches passed, 0 wrong answers |
| `proof.sh` end to end, 5,000 listings (reviewer, twice) | Docker Desktop | Exit 0; every step ran; the catalog matched; the guards, the cold step, the idle wait, the refused call before round 1 and the cleanup worked |
| After merging `main` (T11c, T11d) | SQLite | the tool's tests and two search classes: 66 passed, 1 skipped |

## Findings

| # | Severity | Finding | What was done |
|---|----------|---------|---------------|
| 1 | Blocker | N19 was a rare-word search (each word on 40 listings), so it could not show the hard case the specification names | Rebuilt: three common words (1%, 3%, 5%, spread over time), each searched with category, state and city, under which it has exactly 30 shown listings. The category-state word set the specification lists is dropped, as nothing else used it; the specification's line is corrected at T11's close |
| 2 | Blocker | Cold calls of B1 to B3 were warmed by newest-first searches of the same word earlier in the round | Each search has its own word in a round; a test pins it, and that no recorded-only search warms a judged one |
| 3 | Should fix | The checker counted results only | Compares listings and order with the reference |
| 4 | Should fix | The run's first call carried the engine's first-request cost, which would set the time limit | A call refused before the database is sent before round 1 |
| 5 | Should fix | A fault in the checker would lose the timed run | `calls.json` written first |
| 6 | Should fix | The default output folder was inside the working tree and not ignored | Refused inside a work tree; `proof-out/` ignored |
| 7 | Should fix | The word list held slurs and crude words | Regenerated without them; the source and holder named |
| 8–14 | Nits | Record notes (freshly packed indexes and an empty pending list in the word index, the engine's warm-up, warm plans, a 422 as a lower bound, the refill's bookkeeping); name guards; stopping only its own engine; a dirty-tree flag; a disk read after the cold step; the privacy check of each key part; the licence header | Done |
| 15 | Nit | The test class sat in a shared collection | Moved out |
| — | Nits (re-review) | A recorded-only search could warm a judged one with the same 10% word; best match was checked by rank order only; two comments | Fixed in `dcec1f2` |

## Departures from the plan, recorded

- `make` drops and rebuilds every key, index and foreign key of the five listing tables for the load; the catalog check proves the result is identical. The data is therefore kinder than a live table in one way: freshly packed indexes and an empty pending list in the word index. The record says so.
- Plans are captured through the statement the engine's public search call sends, not by calling an internal builder.
- Choices the specification leaves open: the data ends on 1 November 2026; the F9, M1 and M2 window is May 2026; N18 is California and services; state weights and the "other" intents as the tool's header records.
