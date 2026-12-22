# T19: the Stage 1 exit-run tool

| Field | Value |
|-------|-------|
| Scope | General Plan step T19, the engine side: the exit-run tool (`tools/Dealoware.ExitRun`) and its offline tests T19-01 to T19-05, per HLS X10 and S7. The receiver (T19-06) is built and tested in the private infrastructure repository; the live run (T19-07) is recorded below in "The live run (22 Dec 2026)" |
| Task document | `docs/specs/2026-12-21__spec__spec__t19-stage-1-exit-run.md` (one short document for the step, as for T14 to T18); what the build added or settled is in its 5.4 |
| Branch | `claude/t19-exit-run`, with `main` merged at `c3fd9cc` (T17 and T18); pull request #131; code head `8db7a78`, then this record (documents only; its own CI run is named in the pull request); the live run's section added in pull request #136 (documents only) |
| Source | Rebuilt from the 13 Dec local test `Stage1ExitRun` (`2e21a4f`) as a console tool against the public API (task document 5.1) |
| Reviews | Three independent reviewers (security; correctness; the specification and its tests) at `0760d02`, each **merge after fixes**; fixes in `fec2a6b`; three re-checks of `fec2a6b`, each **accept**; their leftover items in `8db7a78` |
| Run | **Passed on 22 December 2026**, the first live run, under the owner's OK: every check C01 to C21 passed. See "The live run" below |

## The owner's answers (21 Dec 2026)

| Question | Answer |
|----------|--------|
| 1. Where the receiver runs | A small receiver in AWS, in a stack of its own, with its own release under the owner's OK |
| 2. How many test participants | Three: the seller, the buyer, and a second buyer whose negotiation is paused, then closed |
| 3. After the run | The owner deletes the three participants and then the listing in the admin console |
| 4. The OK for the live run | One OK covers up to three runs of the same tool version against the same engine version within 7 days |
| 5. S7 scope | The channels that exist in Stage 1 and have their checks; the rest at the Stage 2 exit run (T38) |

## The code review (at `0760d02`) and its re-checks

Every finding and how it is met is in the task document, 5.4. In short:

- **Security.** S1: a record that could not be written threw inside the send, where it passed for a lost answer and could cause a resend, a sign-up among them. S2: a Ctrl+C could skip clean-up and leave working keys, proved addresses and a listing in live search. S3: a `--record` folder inside the public repository could put live IDs and the signed deal under version control. Nits: proxies, an answer size cap, the receiver's host, a released local engine without the OK, unknown arguments echoed, escaped JSON text not scanned.
- **Correctness.** 1: clean-up under a cancel (as S2). 2: record faults (as S1). 3: the search could take a first result that was not the run's listing. 4: some failures of step 1 were recorded but did not stop the run before its first write. Nits: the receiver read's `since` taken from this machine's clock, a missing `availableTools` passing, constructor and record-folder errors ending in an exception, resent copies not compared, at most 15 searches.
- **Specification and tests.** S1: the seller took some IDs (N0, N0's offer, O2, P2) from the other participants' answers, against 2.1. S2: as correctness 4. Nits: the README's guard section, step 3's possible double challenge, the T19-03 row, the write secret left in the live database, Ctrl+C in the README, the receiver's `headers` and `size`, the build date, a `[withheld]` mark in a passing run, a test for a message at no participant's address, the PowerShell form in the README.
- **Fixes (`fec2a6b`).** Clean-up runs without the cancel and the record always ends (`stopped`, exit code 1); record writes are best effort and recorded outside the send's no-answer handling; a `--record` folder inside a git work tree is refused and `.gitignore` names the record files; the seller takes its IDs from its own lists; every failure of step 1 stops the run before a write; the search takes only the one result named `TEST {word}` that is the run's listing; every nit as asked. New tests in T19-02 to T19-05 and `ExitRunStopTests`.
- **Re-checks.** Security, correctness, and the specification and tests: each **accept** at `fec2a6b`, with leftover items applied in `8db7a78`: a listing whose create answer was lost to a Ctrl+C is looked up by its name in clean-up, recorded and removed; a sign-up stopped by a cancel records the possible unused participant; the work-tree check follows junctions and symbolic links; an escaped backslash is decoded first; three more bad receiver pages; a search that never finds (exactly 15 searches, then C06); a receiver already holding the run's messages stops step 1; the `Distinct` summary moved back; the task document's 2.8 and the README say the record is written outside every work tree and copied into the private records afterwards.

## CI

Counts are from each run's results files (`.trx`), not the log.

| Head | Run | Build & Test (SQLite) | ExitRun tests there | PostgreSQL Sec Tests | ExitRun tests there |
|------|-----|-----------------------|---------------------|----------------------|---------------------|
| `0760d02` | 50973448803 (pull request) | 4268 run, 4268 passed, 0 failed | 90 | 1745 run, 1745 passed, 0 failed | 7 |
| `fec2a6b` | 50978363418 (dispatch); 50978369868 (pull request), also green | 4288 run, 4288 passed, 0 failed | 110 | 1746 run, 1746 passed, 0 failed | 8 |
| `8db7a78` | 50981188561 (dispatch); 50981195395 (pull request), also green | 4297 run, 4297 passed, 0 failed | 119 | 1747 run, 1747 passed, 0 failed | 9 |

Every job passed in each run listed: build and tests, PostgreSQL, the upgrade rehearsal from the last release, the new database rehearsal, the database changes since the last release, and the image build. The tests not run in each job are the other job's, as before T19. In the PostgreSQL job the ExitRun classes run are `ExitRunOfflineTests` (by name in its filter) and those whose test names match its other patterns.

T19-01 on SQLite: all 21 checks pass; 156 requests to the engine (35 changing calls by the seller, 25 by the buyer, 13 by the second buyer, one search each); the receiver read in 7 reads of 19 pages; the event table of 2.5 holds with no change.

## The live run (22 Dec 2026)

| Field | Value |
|-------|-------|
| Before it | The receiver released in its own stack (06:04 ET, the owner's OK); the signing key put by the owner (05:58 ET); release 16 of the engine (T17, T18 and the connection check, `e840142`) deployed at 10:37 ET and its checks passed at 10:53 ET, with `GET /events/keys` listing key `2026-12-22`; T18's speed limits read by the owner in the admin console, at their defaults |
| The OK | The owner, about 14:10 ET, after reading the limits |
| Tool | `main` at `408791f` (the tool's code as merged in `8db7a78`), built in Release from a clean work tree |
| Run | 14:13 to 14:15 ET, exit code 0, outcome **passed**: C01 to C21 each passed. The engine answered version `e840142` at the start and after step 15 |
| Size | 170 requests to the engine and the receiver; no `429` or `503`, so nothing was sent again; 37 messages received from the engine; the deal signed with key `2026-12-22` |
| Clean-up by the tool | The three callback addresses removed and each list then empty; the three keys revoked, and each refused (`401`) a minute later. The strategy had been deleted in step 5 (`204`, then `404` on a read); the listing was completed in the run, so it stays for the owner |
| The record | Its JSON and summary are in the private operations records; neither holds a `[withheld]` mark or the receiver's address |
| After it | The owner deleted the three test participants and then the listing in the admin console the same afternoon (question 3). Then the receiver was removed with the owner's OK (its stack, table, two secrets and log group), so the write secret left in the removed callback rows opens nothing |

## Open items for the owner

- **Before the run (all met on 22 Dec):** the receiver released (an AWS release with the owner's OK); T17's release B, which publishes the signing key at `GET /events/keys` (the run's C01 stops before any write without an ES256 key there); T18's release; the owner's OK for the run.
- **The speed limits (met on 22 Dec):** the run assumes T18's default limits on the live engine; the owner read the settings in the admin console before the run, at their defaults (task document 5.4).
- **After the run (done on 22 Dec):** the receiver's write secret stayed in the live database in the removed callback rows, so the receiver was removed after T19 closed, with the owner's OK (an AWS write); the secret now opens nothing. The owner deleted the three test participants and the listing on 22 Dec (question 3).
- **The record (done on 22 Dec):** written outside every git work tree and copied into the private operations records after the run.

## Known limits

See the task document, 5.4: the S7 channels not tested in Stage 1 (question 5); what stays in the database after a run; the listing in live search for a few minutes; one run proving the path once, on a quiet system, to one receiver.
