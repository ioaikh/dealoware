# T64: the assistant's mark on a move, and the end of the September usage counter

| Field | Value |
|-------|-------|
| Scope | General Plan step T64: HLS E7.1 (the mark on a move event made at the assistant doorway) and E6.4 (the September counter's table removed). Nothing of T29 (the notices), T30, T32 or T38 |
| Task document | `docs/specs/2026-12-26__spec__spec__t64-assistant-mark-and-counter.md`, one document in place of the architecture step, the specification and the implementation plan |
| State | **T64 closes with the merge of its second pull request**, which brings the end of this record to `main`. It is one step with two. The first, #177, branch `claude/t64-mark-counter` (the mark, the counter's writes and its unused code), was merged on 26 December 2026 at 10:05 ET (`eca45fd`). The second, which brings this text, branch `claude/t64-drop-after-t49` (built on `claude/t64-drop-counter`, then merged with T49, T24 and T61, which come first on `main`), drops the table (task document, section 3). It can merge only when a release that carries the first is live and tagged: release 19, made from `eca45fd`; its tag, `release-19`, says since when. Everything above "The second pull request" is the first one's record, as it was then |
| Built from | `main` at `701bcf8` (T63's close, release 18) |
| Reviews | The task document: two independent reviews on 26 December 2026, their findings applied in `c77fd9e`. The first pull request: reviewed independently at `48f60c6` on 26 December 2026. Four findings, all in the documents and none in the code, each checked and fixed ("The review's findings", below). The second pull request: reviewed independently at `f888d61` on 26 December 2026. Three findings, two in the documents and one in a test, none in the engine's code, each checked and fixed ("The findings of the second pull request's review"); approved with none at `ef5a5b8`. After T49 was merged in, a re-check at `de3fca4` found the merged code right and six places in the notes, the document and two comments that T49 had made untrue: the rollback from the release that now carries both, the drop's number, what release 19's lists hold, T49's own release step, and a class summary. All six are corrected. After T24 and T61 were merged in, a re-check at `b0ef23a` found the code, the migration, the pins and the tests right, and nine places in the operator's notes, this record and a comment, where the notes of the steps that one release carries did not agree; all nine are corrected |
| Released | The first pull request: release 19, whose tag must exist before the second can merge. The second: **no**; its release is not part of T64's close, and the owner's OK is asked for it, as for each. The operator's note is `docs/ops/2026-12-26__devops__ops__t64-assistant-mark-and-counter-operator-note.md` |

## What was built

**The mark** (`adda418`; task document 2.2, 2.3, 2.6, 2.7).

- Migration 28, `20261226110454_T64DoorwayMoveMark`: one nullable column, `EngineEvents.DoorwayBotId`.
- `EngineEvent.Record` takes the assistant bot for the six moves of a participant and refuses it for anything else; `DealMoves` passes it at the six places a move's event is staged.
- `EventMessages.Build` writes `botId` right after `by`, only when `by` is `you`. The other side's copy does not change by a byte; `formatVersion` stays 1.
- The contract folder: `03-offer-countered.json` is now the buyer's own copy of its assistant's counter, and every message has a new signature. The folder's README and the engine's README describe the member and say that a receiver skips a member it does not know.

**The counter** (`7e8d811`; task document 2.4).

- Registration and the Platform's participant create make no `ParticipantBudgets` row. Both answer as before.
- Removed: `IBudgetService`, `BudgetService`, `IBudgetRepository`, `BudgetRepository`, `BudgetCheckResult`, `BudgetStatus.FromBudget` and their two registrations.
- Kept until the second pull request: the `ParticipantBudget` class, its configuration, the `DbSet`, the snapshot's block, the table and its entries in the grants, the database check and the SQLite time columns. Comments on the class and the `DbSet` say that nothing uses them.
- Kept for good: `BudgetStatus.Of`, `BudgetMapper`, `BudgetStatusResponse` and `GET /budget/status`, which answer the safety limit.

**Not changed**: the admin console, the Postman collection (no route, request or answer changes, and no request reads an event message), the settings, the log lines.

## Points settled in building

1. An engine never has a Platform identity and open sign-up together (`PlatformSettings` refuses it at the start), so `CounterWritesStoppedTests` uses two hosts: one with the identity for the Platform's create, one without for registration.
2. The check that no statement names the table has a control: the test then writes a counter row itself through the same context and sees that statement, so an empty log cannot pass it.
3. Migration 28's comment first said that the previous release's migrate step refuses the new schema. CI's upgrade rehearsal shows that it passes (exit 0): it refuses a table it does not know, and this migration adds none. The comment and the operator's note now say so. A rollback skips that step all the same.
4. The SQL that makes the counter's table again (task document, section 3; the operator's note) was run on PostgreSQL 16: its columns, key and index are the same as those the migrations make (compared by `pg_dump`), its owner is `dealoware_migrate`, and `dealoware_app` may read, add, change and remove.

## The review's findings

Of the first pull request, at `48f60c6`. No code, test, example or signature changed for them.

| Finding | What was wrong | Checked by | Fixed in |
|---------|----------------|------------|----------|
| FID-1 | Section 3 of the task document did not name `Compare_Postgres_FrozenSpec_MatchesNpgsqlGeneratedModel`, which fails once the counter's entity is gone | Tried, not kept: with the entity out of the model the test fails ("Sequence contains no matching element"); with the change section 3 now describes it passes, and it still fails on a wrong frozen entry | Section 3 and T64-12 |
| FID-2 | A wrong section number in 2.1 | Read | 2.1 |
| T64-COR-1 | Both READMEs said that `by` `you` with no `botId` means by hand. That holds for the six moves only: the events that follow from an assistant's move, and `approval-needed`, have `by` `you` and no `botId` too | Read in the code that stages those events; T64-01, T64-02 and T64-08 pin that they have no mark | Both READMEs, the operator's note, 2.6 and section 5 |
| T64-COR-2 | 2.7 listed too little to change if migration 28 is renumbered | A search for the ID and the number | 2.7 and the pull request's text |

## Tests

The full requirement of each row is in the task document's section 4. "Both" means SQLite and CI's PostgreSQL job.

| No. | Requirement, in short | Classes | Where |
|-----|-----------------------|---------|-------|
| T64-01 | What takes the mark and what refuses it | `DoorwayMoveMarkTests` | Both |
| T64-02 | Each of the six doorway moves stores its bot, by key and by token; the events that follow store none; a repeat adds none | `DoorwayMoveMarkTests`, `DealMovesTests` | Both |
| T64-03 | By hand is null: a participant key, a `full` bot, a pass, an approved accept | `DoorwayMoveMarkTests` | Both |
| T64-04 | The mover's copy has `botId`; the other side's copy is unchanged | `DoorwayMoveMarkTests` | Both |
| T64-05 | Over every event type, no bot's ID to another party | `EventPrivacyTests` | Both |
| T64-06 | End to end with assistant keys | `DoorwayEndToEndTests` | Both |
| T64-07 | Parity by hand and at the doorway, but for the mark | `DoorwayParityTests` | SQLite |
| T64-08 | The contract's example `03` | `PlatformContractTests` | Both |
| T64-09 | Migration 28 | `MoveMarkMigrationTests` and the eleven classes with migration pins | As named in the document |
| T64-10 | The two routes answer as before and make no counter row | `CounterWritesStoppedTests` (both), `PlatformParticipantTests` (SQLite), `PlatformCreatePostgresTests` (PostgreSQL: two creates at once) | As named |
| T64-11 | No statement names the table; a new participant has the safety limit | `CounterWritesStoppedTests`, `StageCBudgetMeterTests` | Both |
| T64-12, T64-13 | The drop | `CounterTableDropTests`, `DatabaseMigrationBaselineTests` | The second pull request, below |

**Tests that went with what they tested**, ten from `StageCBudgetMeterTests`: three of `BudgetCheckResult`, six of `BudgetService`, and `BudgetStatus_FromBudget_MapsCorrectly`; the in-memory repository went with them.

**Tests changed**, none loosened: `BudgetStatus_NoFieldClassLeakage` reads `BudgetStatus.Of`; `Register_ProvisionsBudget` is now `T64_11_Register_GivesTheSafetyLimit_AndNoCounterRow` and pins the limit at 1,000, where it asked only for a limit above 0; T20-05 and T20-08a expect no counter row; T22-16 writes its own row with a use of 7 and checks that the doorway leaves it alone, its change time included; T22-31 checks that there is no row before and after; `UnmarkedPartyAsync` in `PlatformTestSupport` writes none.

## CI

Counts are from each run's results files (`.trx`), over every `UnitTestResult`. "Not executed" are skipped tests: on SQLite the PostgreSQL-only tests, on PostgreSQL the few that skip there. In each run every job passed: Build & Test, PostgreSQL Sec Tests, the database changes since the last release, the upgrade rehearsal from release 18, the new database rehearsal and the image build.

| Head | CI run | Build & Test (SQLite) | PostgreSQL Sec Tests |
|------|--------|-----------------------|----------------------|
| `adda418` (the mark) | 51947553836 | 5,878 passed, 0 failed (350 not executed) | 3,329 passed, 0 failed (3) |
| `7e8d811` (the counter) | 51950586532 | 5,872 passed, 0 failed (350 not executed) | 3,323 passed, 0 failed (3) |
| `48f60c6` (the documents; the pull request's run) | 51954106326 | 5,872 passed, 0 failed (350 not executed) | 3,323 passed, 0 failed (3) |
| `b832144` (the review's fixes; the pull request's run) | 51962099964 | 5,872 passed, 0 failed (350 not executed) | 3,323 passed, 0 failed (3) |
| `eca45fd` (the merge; `main`'s run) | 51965539827 | 5,872 passed, 0 failed (350 not executed) | 3,323 passed, 0 failed (3) |

Ten tests went and four came between `adda418` and `7e8d811`, in both jobs. The commits after `7e8d811` change only documents and one comment of the migration. The Admin UI's run on `48f60c6`, 51954106260, passed on Chromium and Firefox; WebKit passed on its second attempt. The first failed one console test of 108 (S-E2, `platform-defaults.spec.ts:178`), which hit its 30-second limit; T64 changes nothing in the console. On `b832144`, the review's fixes, all three browsers passed at the first attempt (run 51962100176).

The classes of T64's rows at `7e8d811`:

| Class | SQLite job | PostgreSQL job |
|-------|------------|----------------|
| `DoorwayMoveMarkTests` | 25 | 25 |
| `MoveMarkMigrationTests` | 3 (1 not executed) | 4 |
| `CounterWritesStoppedTests` | 4 | 4 |
| `DealMovesTests` | 13 | 13 |
| `EventPrivacyTests` | 5 | 5 |
| `DoorwayEndToEndTests` | 1 | 1 |
| `DoorwayParityTests` | 2 | — |
| `PlatformContractTests` | 276 (1 not executed) | 276 (1 not executed) |
| `StageCBudgetMeterTests` | 22 | 22 |
| `PlatformParticipantTests` | 24 | — |
| `PlatformCreatePostgresTests` | — (7 not executed) | 7 |
| `DoorwaySafetyLimitTests` | 9 | 9 |

The one of `PlatformContractTests` not executed is the one that writes the folder, run on demand only.

Local runs of the counter's part, 26 December 2026: `CounterWritesStoppedTests`, `StageCBudgetMeterTests`, `PlatformParticipantTests`, `DoorwaySafetyLimitTests`, `AuthEndpointTests` and `OpenSignUpTests` on SQLite, 73 passed, 0 failed (7 not executed, `PlatformCreatePostgresTests`); `CounterWritesStoppedTests` and T20-08a's two creates at once on PostgreSQL 16, 5 passed, 0 failed; the pinned-list classes (grants, database check, SQLite time columns, migration baseline, pending model changes, release rules, field policies, the contract, migration 28) on SQLite, 555 passed, 0 failed (2 not executed).

## The second pull request: the table is dropped

Built on `claude/t64-drop-counter` on 26 December 2026, before release 19, from the first pull request's head (`b832144` merged in, then `main` at its merge, `eca45fd`, which changed no file).

**What was built** (`b4448ae`; task document, section 3).

- Migration 32 (T49's, 29, T24's, 30, and T61's, 31, came first), `20261226170903_T64DropParticipantBudgets_Contract`: it drops `ParticipantBudgets` and does nothing else; `Down` makes the Baseline's table and index again, empty. Its comment names `release-19`.
- Removed with the table: the `ParticipantBudget` class, its configuration, the `DbSet`, the snapshot's block, and its entries in the grants, the database check and the SQLite time columns.
- Kept: the Baseline migration and the frozen baseline (`BaselineSchema`, `DatabaseMigrationBaseline`), which describe databases from before the drop.
- The upgrade rehearsal's comments and text name both cases of the previous release's refusal and print its two counts. What passes and what fails is the same.
- No route, request, answer, setting, log line, console page or contract file changes.

**Points settled in building.**

1. `Compare_Postgres_FrozenSpec_MatchesNpgsqlGeneratedModel` takes this one table from the Baseline migration's own operation, as the first review's FID-1 describes. Three wrong frozen entries were tried one at a time (a column's kind, a column's nullability, the table's key), not kept: the test failed for each.
2. `scripts/new-database-rehearsal.sh` checked `dbcheck`'s line with a pattern that took no underscore in a migration's name. This is the first `_Contract` migration, so the pattern now takes one. Section 3 did not name this; it does now.
3. "No counter row" cannot be counted without the table. The check that no statement names it (T64-11) stands for it, and still has a control.

### The findings of the second pull request's review

At `f888d61`. The migration, the engine's code and the scripts did not change for them.

| Finding | What was wrong | Checked by | Fixed in |
|---------|----------------|------------|----------|
| R1, major | Going forward again from release 18 or earlier, the note and section 3 told the operator to skip the migrate step of the release with the first pull request. With the table made again that step passes, and after a rollback past T63 it must run before the release serves, to fill the sides the older release left without a strategy copy | T64-13 on PostgreSQL: after the note's SQL no listed table is missing and the only table too many is this one, which that release lists; T63's note, "A rollback past T63" | The note's step 1, with the case of another step's tables; section 3 |
| R2, minor | The note did not say that the table made again is empty, so that on release 17 and earlier every participant from before the rollback is refused, not only those made under N | Release 17's code: `GET /budget/status` answers 404 without a row, the sample doorway refuses, and a row is made only when a participant is | The note; section 3 |
| R3, minor | `CounterTableDropTests` found the migration before the drop by counting from the end of the list and compared every table, so the next step's migration would have turned T64-13 red | A migration 30 that adds a table, and a column to three of the seeded tables, tried on SQLite and not kept: the class as reviewed failed T64-13; as it is now only the pin of `T64_12_TheMigration_IsLast` fails, as it should | The class (`0042ae9`): the drop's own place, a seed on the newest schema taken down to the one before the drop, and a comparison of the tables and columns that were there; `dbcheck`'s newest migration too, which the finding did not name |

### Its tests

`CounterTableDropTests` is new:

| No. | Proved | Where |
|-----|--------|-------|
| T64-12 | The migration is the last and the drop is its only operation; the release check takes it with `release-19` tagged, and refuses it with no tag and with `release-18` alone; `Down` equals the Baseline's table and index; the model and the lists do not have the table, the frozen baseline does | Both |
| T64-13 | From the schema before it, with three counter rows beside two participants, a listing, its negotiation, an offer, its history and an event: the whole migrate step passes, the table is gone, every row of every other table is the same, and again after down and up | Both |
| T64-13 | With the two logins of `dbroles`: the step's rights and `dbcheck` pass; the operator's note's SQL, read from the note and run as the master login, makes the very table release N left (columns, key, index, owner, rights), and no table release N lists is missing (T49's, T24's and T61's, which it does not list, are there too); the API's login writes to it; after the drop by hand the step and `dbcheck` pass again | PostgreSQL |
| T64-13 | The note's SQL and the task document's are the same text | Both |

Gone with what they tested: the six `ParticipantBudget_*` tests of `StageCBudgetMeterTests`. Changed because no test can write or read the table any more, each with its other checks kept: `T20_05_Create_Is201_WithTheMark_AndNoKey`, T20-08a's two creates at once, `T22_16_TheDoorway_NamesNoUsageCounterTable`, T22-31, `T64_10_Register_AnswersAsBefore`, `T64_10_ThePlatformsCreate_AndItsRepeat_AnswerAsBefore`, `T64_11_Register_GivesTheSafetyLimit`. The migration pins of the eleven classes and of `MoveMarkMigrationTests` moved to the drop; with T49, T24 and T61 merged first, their `RatingMigrationTests`, `SuspensionMigrationTests` and `FieldCheckMigrationTests` too, and the drop is migration 32. T24-33 and T61-24 now go up to their own migration and no further: the drop takes away a table they had compared.

### Its CI

Runs started by hand on the branch; "not executed" as above. In each of them the new database rehearsal and the image build passed too.

| Head | CI run | Build & Test (SQLite) | PostgreSQL Sec Tests | Database changes since the last release | Upgrade rehearsal |
|------|--------|-----------------------|----------------------|------------------------------------------|-------------------|
| `7b8dc43` | 51962652449 | 5,872 passed, 0 failed (351 not executed) | 3,323 passed, **1 failed** (3) | Failed: no `release-19` | From `b832144`: passed |
| `f888d61` | 51965427185 | 5,872 passed, 0 failed (351 not executed) | 3,324 passed, 0 failed (3) | Failed: no `release-19` | From release 18: **failed** |
| `f888d61` | 51965447007 | 5,872 passed, 0 failed (351 not executed) | 3,324 passed, 0 failed (3) | Failed: no `release-19` | From `b832144`: passed |
| `ef5a5b8` | 51970654985 | 5,872 passed, 0 failed (351 not executed) | 3,324 passed, 0 failed (3) | Failed: no `release-19` | From `eca45fd`: passed |
| The pull request's last head, with T49 (`a6eade1`), T24 and T61 merged in | The pull request's own checks | In the pull request's text | In the pull request's text | Green only once `release-19` is tagged | From release 19, once it is tagged |

The one test that failed at `7b8dc43` was T64-13 on PostgreSQL, on the test's own number: it expected one event, and release N's own passes had added two (T63's, one for each side whose default copy needs its prices). It now compares every table's count with the rows read before the drop (`032a252`). On SQLite six tests went and six came; on PostgreSQL six went and seven came.

The classes at `f888d61`, the same in both of its runs:

| Class | SQLite job | PostgreSQL job |
|-------|------------|----------------|
| `CounterTableDropTests` | 6 (1 not executed) | 7 |
| `DatabaseMigrationBaselineTests` | 37 | — |
| `MoveMarkMigrationTests` | 3 (1 not executed) | 4 |
| `CounterWritesStoppedTests` | 4 | 4 |
| `StageCBudgetMeterTests` | 16 | 16 |
| `PlatformParticipantTests` | 24 | — |
| `PlatformCreatePostgresTests` | — (7 not executed) | 7 |
| `DoorwaySafetyLimitTests` | 9 | 9 |

Local runs, 26 December 2026, on SQLite, at `0042ae9`: `CounterTableDropTests` with the pinned-list classes (the migrations, the baseline, pending model changes, the release rules, the grants, the database check, the SQLite time columns), 237 passed, 1 failed (40 not executed). The one is the release rule's, below: here the tags are known, and `release-19` is not among them.

**What failed until `release-19` was tagged, and for that reason alone.**

| Job | Why | Proved another way |
|-----|-----|--------------------|
| Database changes since the last release | One finding, the rule's own: "contract: the release it names, release-19, is not tagged". The class's other 54 tests passed | In a throwaway clone of `0042ae9` with the check required: 54 passed and that 1 failed; with the tag put on `eca45fd`, 55 passed, 0 failed |
| Upgrade rehearsal from the last release | Without `previous_ref` it starts from release 18, whose registration still uses the table and answers 500 without it | With `previous_ref` at the first pull request's head, `b832144`, it passes: that commit's migrate step refuses the new schema ("0 table(s) in the database are in neither list; 1 listed table(s) are missing") and changes no grant, and its API reads every seeded record unchanged and writes every kind |

### Before its merge

1. Release 19, with the first pull request (`eca45fd`), is live and tagged. The check "Database changes since the last release" reads the tag, so it is green only when this holds; the two jobs above are then run again on the same commit. If another release carried it, the number changes first in the migration's comment, the task document, the operator's note and here.
2. `main` with the tagged commit is merged into the branch, and migration 32 still sorts last; if another step's migration came first, this one is renumbered (task document, section 3).
3. Every job passes on the pull request without `previous_ref`, the two above included. The counts of the last head are in the pull request's text, so that no figure needs another commit.

## Handed to later steps

- **T25**: the Platform's copy of `contracts/platform/v1` moves to the first pull request's merge commit, `eca45fd`, or a later one; the second changes nothing there. In the folder, the 21 messages change (`03` its body, all their signatures, and `08` its deal's signature) and so does the `README.md`; the requests, `contract.json` and `test-keys.json` do not.
- **T29**: `botId` on the six types says which of the person's assistants moved; there, no `botId` means by hand or not known. The events that follow from a move never have it.
- **T30, T32, T38**: as the task document's section 5 says.
