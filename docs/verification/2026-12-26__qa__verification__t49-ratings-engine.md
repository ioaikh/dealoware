# T49: ratings in the engine, a person's own standing, and feedback after a deal

| Field | Value |
|-------|-------|
| Scope | General Plan step T49: HLS E6.1 (power 4), E10.1, E10.2, E10.3 and E10.4, and the engine's half of X13 for power 4. Nothing of T50 (scoring, history, pages), T51 (search order, limits, review queue) or T52 (deletion and export) |
| Task document | `docs/specs/2026-12-26__spec__spec__t49-ratings-engine.md`, one document in place of the architecture step, the specification and the implementation plan |
| Pull request | #178, branch `claude/t49-ratings-engine`, the step's only one |
| Built from | `main` at `701bcf8` (T63's close, release 18). `main` at `eca45fd` (T64's first pull request, #177) was merged in at `4e56c91` |
| Reviews | The task document: two independent reviews on 26 December 2026, their findings applied in `8cf6a32`. The pull request: three independent reviews the same day, at `49f5181` and at `4e56c91`. All three approve it; their five small findings are below, all five fixed |
| Released | **No.** The owner's OK is asked for the release, as always. The operator's note is `docs/ops/2026-12-26__devops__ops__t49-ratings-operator-note.md` |

## The owner's answer

The task document had one question: which levels people see, and whether one is below New. It is settled by the owner's answer of 26 December 2026: **(a), the four levels Low, New, Known and Trusted**, as recommended (task document, section 8). No question is open.

## What was built

**The schema, power 4 and the standing** (`1397845` to `a850a6e`; task document 2.2 to 2.4, 2.7).

- Migration 29, `20261226112752_T49Ratings`: the tables `Ratings` and `DealFeedbacks` and the nullable column `PlatformUses.ArtifactId`. It only adds.
- `PUT /platform/participants/{id}/rating`, `PUT /platform/bots/{id}/rating`, `PUT /platform/listings/{id}/rating`: signed, a full replacement, `repeat` for the same again, a bot never above its participant.
- `GET /profile/standing`: the caller's own level and reasons.
- Three rulebook classes for ratings, contract requests 19 to 22, and `listingId` in the admin read of the Platform's uses.

**Feedback and its event** (`11f63d8` to `b610a10`; task document 2.5, 2.6).

- `POST` and `GET /negotiations/{id}/feedback`: once per side of an agreed negotiation, each side reading its own only.
- The 22nd event type, `deal-feedback`, to its giver and to the Platform for the giver.
- The rulebook class `DealFeedback`, contract request 23 and message 22.

**The outside and the closing** (`9eafced` to this record; task document 3.2 to 3.4, section 6 item 3).

- The README's section "Ratings and Feedback After a Deal (T49)", its three rows in the Platform's routes and the new event type; the contract README's rules for the reasons, the bots and the receiver.
- The Postman folder `20-Standing-and-Feedback`, 18 requests.
- The operator's note, and the CI filter with the six T49 classes that have work on PostgreSQL.

**Not changed**: the console's pages, the doorway's tools, search order and every limit.

## Points settled in building

1. **The migration's number.** T64's migration (28) merged while T49 was built, so T49's is the 29th. Its ID already sorts after T64's and was kept. The pins, the comments and the documents moved.
2. **Why a rollback skips the migrate step.** The documents first said that the previous release refuses a migration it does not know. It refuses a **table** in neither of its lists, and T49 adds two. The task document, the operator's note and the migration's comment now say so.
3. **A leaked Platform key.** The document first said that replacing the key stops everything it allowed. Three things outlast it: a bot's key made or replaced with it, which needs no signature; a callback address added with it, which belongs to the person; and a forged rating, which stays until its subject is set again, also a subject the Platform never rated. The document's section 4 and the operator's note now say so, and the note has a query for each.
4. **Two first ratings of one subject at once** overlap on PostgreSQL only, where the call that loses runs once more (T49-11). On SQLite a write transaction takes the write lock before it reads, so the second call finds the first one's row. The refused key is matched on both databases all the same (T49-COR-1).

## The reviews of the pull request

| No. | Finding | Checked | Fixed in |
|-----|---------|---------|----------|
| T49-COR-1 | The guard of a rating's first insert could not match on SQLite: it is the table's primary key, which SQLite refuses with code 1555, and the matcher took a unique index's 2067 only | A new test forces the clash. Without the fix the call answered 500 on SQLite; with it 200, one row and one use. No way was found to reach it by two real calls (point 4 above) | `PlatformEndpoints.cs`: a race is matched by T22's `DoorwayMoveRunner.IsKeyClash`, which takes both codes. The two create races of T20 are matched as before |
| T49-SEC-1 | The steps after a leaked Platform key left out callback addresses: one added with a pass or a `full` bot stays with the person and keeps getting their events, their feedback answers among them | Read in `CallbackEndpoints` and `EventDeliveryPass`; T20-14 shows a pass adding and proving one | The note's step 3 with its query; the task document's section 4 and its hand-off to T50 |
| T49-SEC-2 | The same steps said that a forged rating is gone once the Platform sends its ratings again. On a subject it never rated it stays, since no call removes a rating | The Platform's routes have none; each set leaves a `rating-set` row with its subject | The note's step 4 with its query; the task document's section 4 and its hand-off to T50 |
| F1 | The note counted one migration in the release. T64's is not released either, so there are two | 27 migrations at `701bcf8`, 29 here | The note's release step 2 |
| F2 | The summary of `PrincipalType.Platform` did not name the three rating classes among what the Platform writes | `FieldPolicy` allows them | `PrincipalType.cs` |

The note's queries were run again on PostgreSQL 16, on a database made by the rating tests, without an error. That database holds no feedback, so the query for forged feedback listed none. The one for callback addresses was given six: it listed the three added or proved after the leaked key's use, and not the one proved before it, the removed one or another person's.

## Tests

The full requirement of each row is in the task document's section 5. "Both" means the SQLite job and CI's PostgreSQL job.

| No. | Requirement, in short | Classes | Where |
|-----|-----------------------|---------|-------|
| T49-01 | The levels, the score, the reasons and their refusals | `RatingTests` | SQLite |
| T49-02 to T49-06 | The three routes: set, change, repeat; every 400; 404, 409 and 401 | `PlatformRatingTests` | Both |
| T49-07 | One use row per set, with no score, level or reason | `PlatformRatingTests` (both), `AdminPlatformUsesTests` (SQLite) | As named |
| T49-08, T49-09 | A bot never above its participant; it falls with it | `PlatformRatingTests` | Both |
| T49-10, T49-11 | The races of ratings; a first row that the key refuses, by force | `RatingPostgresTests` (PostgreSQL), `PlatformRatingTests` (both) | As named |
| T49-12 to T49-14 | New by default; one's own standing; who may read it | `StandingTests` | Both |
| T49-15 | No other answer holds a rating | `StandingTests` | Both |
| T49-20 to T49-24 | Feedback: once per side, repeats, refusals, any later state of the listing | `DealFeedbackTests`, `NegotiationStartPrivacyTests` (the pinned routes) | Both |
| T49-25 | Giving feedback changes nothing the other side reads | `DealFeedbackTests` | Both |
| T49-26 | The races of feedback | `DealFeedbackPostgresTests` | PostgreSQL |
| T49-27 | The event, to its giver only, with that giver's answers | `DealFeedbackTests`, `EventPrivacyTests`, `EventEndToEndTests` | Both |
| T49-30 | The four rulebook classes over all callers | `RatingFieldPolicyTests`, `FieldPolicyPlatformTests` (SQLite), `ListingSearchPrivacyTests` (both) | As named |
| T49-31 | No log line holds a score, a reason or an answer | `PlatformRatingTests`, `DealFeedbackTests` | Both |
| T49-32 | Migration 29 | `RatingMigrationTests` (both), `ReleaseMigrationRulesTests` (SQLite) | As named |
| T49-33 | The lists and pins match the model; feedback cannot be changed by the API's login | The list and pin classes, `RatingMigrationTests`, `DatabaseRolesPostgresTests` | As named |
| T49-34 | The contract's examples | `PlatformContractTests` | Both |
| T49-35 | The collection's rules | `PostmanCollectionHygieneTests` | SQLite |

No test was removed, skipped or loosened. Tests changed: the migration pins and the lists of tables, columns, event types, rulebook classes and routes gained T49's entries, and `EventScenario` gained a feedback event.

**The privacy sweep over both halves** (T49-15, T49-25 and both of T49-31, run together): 4 passed, 0 failed on SQLite. All four also run in both of CI's jobs.

## CI

Counts are from each run's results files (`.trx`), over every `UnitTestResult`. "Not executed" are skipped tests: on SQLite the PostgreSQL-only tests, on PostgreSQL the few that skip there. In each run every job passed: Build & Test, PostgreSQL Sec Tests, the database changes since the last release, the upgrade rehearsal, the new database rehearsal and the image build.

| Head | CI run | Build & Test (SQLite) | PostgreSQL Sec Tests |
|------|--------|-----------------------|----------------------|
| `bdc7904`, the same tree as `a850a6e` (part 1) | 51952365898 | 5,967 passed, 0 failed (356 not executed) | 3,383 passed, 0 failed (3) |
| `b610a10` (part 2) | 51962862756 | 6,002 passed, 0 failed (360 not executed) | 3,420 passed, 0 failed (3) |
| `4e56c91` (`main` with T64 merged in; the pull request's run) | 51967063141 | 6,025 passed, 0 failed (361 not executed) | 3,444 passed, 0 failed (3) |

The Admin UI's three browsers passed on `4e56c91` as well (run 51967063116).

The commits after `4e56c91` hold the reviews' fixes and this record. The pull request's own checks on its head cover them, and no figure of that run is written here.

The classes of T49's rows, passed at `4e56c91` (run 51967063141):

| Class | SQLite | PostgreSQL |
|-------|--------|------------|
| `RatingTests` | 33 | |
| `RatingFieldPolicyTests` | 6 | |
| `RatingMigrationTests` | 4 (1 not executed) | 5 |
| `PlatformRatingTests` | 22 | 22 |
| `StandingTests` | 4 | 4 |
| `RatingPostgresTests` | (5 not executed) | 5 |
| `DealFeedbackTests` | 18 | 18 |
| `DealFeedbackPostgresTests` | (4 not executed) | 4 |
| `PlatformContractTests` | 334 (1 not executed) | 334 (1 not executed) |
| `EventPrivacyTests` | 5 | 5 |
| `EventEndToEndTests` | 2 | 2 |
| `AdminPlatformUsesTests` | 4 | |
| `FieldPolicyPlatformTests` | 11 | |
| `ListingSearchPrivacyTests` | 9 (1 not executed) | 10 |
| `NegotiationStartPrivacyTests` | 4 | 4 |
| `ReleaseMigrationRulesTests` | 55 | |
| `DatabaseRolesPostgresTests` | (13 not executed) | 13 |
| `PostmanCollectionHygieneTests` | 13 | 4 |

T49-COR-1's test comes on top of these: `PlatformRatingTests` has 23 from the reviews' fixes on.

The one of `PlatformContractTests` not executed is the one that writes the folder, run on demand only.

## Local runs

All on 26 December 2026, on Windows.

- **After the merge, SQLite:** 27 classes that T49 or the merge touches, 661 tests: 632 passed, 12 failed, 17 not executed. Eight failures were migration pins that the merge had left one place off; the pins were corrected. The other four were the `RunNewmanScript_*` tests of `PostmanCollectionHygieneTests`, which start `/bin/chmod`; Windows has none, and they pass in CI.
- **Then the schema, pin, grant and rulebook classes:** 34 classes, 380 passed, 0 failed, 41 not executed (PostgreSQL only).
- **The whole Postman collection** with Newman on a local engine with a new SQLite file, after the merge: 215 requests, 411 assertions, 0 failed. The engine's log had no line that names a rating or feedback.
- **With the reviews' fixes, SQLite:** the 48 classes that they touch or that hold a pinned list, in one run: 900 passed, 0 failed, 46 not executed (45 PostgreSQL only, and the folder's writer). On PostgreSQL 16, T49-11's four tests, the new one among them: 4 passed, 0 failed.
- **Real signed calls** on a local engine with PostgreSQL 16, before the merge: a rating set, repeated and changed, the bot's 409 and its lowering with its participant, the refusals, the standing and the feedback answered as the README says. The operator note's three queries ran without an error. The delivery of `deal-feedback` was not watched there; T49-27 covers it.

## Known limits

- The previous release tells both parties of a `deal-feedback` event that it expands, without the answers. The release rule and the rollback's wait are in the operator's note (task document, section 4).
- Feedback cannot be changed or taken back in the engine, a forged one included. The Platform leaves it out of its scoring; the note has the query that lists what to check.
- A person reads the level of their own account only. The ratings of their bots and listings are stored and not shown (task document, section 7, point C).

## Handed to later steps

- **T25, the Platform's pin of `contracts/platform/v1`:** the folder is as in this pull request's merge commit; its git tree is `d5980a5d7485d3a18df91d320f8af7a0fa28ef88`, first in commit `4e56c91`, unless another step's examples merge before this pull request does. Since `701bcf8`, requests 19 to 23 and message 22 are new (T49), messages 01 to 21 were written again (T64), and the `README.md` changed (both). Since `eca45fd` only T49's seven files differ.
- **T50:** power 4 with its rules, the reasons' rule, `deal-feedback` paired with its `deal` by `negotiationId`, what to do after a leaked key (the feedback to leave out, the callback addresses to check, the subjects to set again), and the wording of the two questions and the levels.
- **T51:** what a subject with no rating reads as; the levels looked at again with beta data; the operator's read of ratings.
- **T52:** where ratings and feedback are found for a person, the bodies in `EventDeliveries` included, and the grant that changes if feedback is deleted.
