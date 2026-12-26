# T64: the assistant's mark on a move, and the end of the September usage counter

| Field | Value |
|-------|-------|
| Scope | General Plan step T64: HLS E7.1 (the mark on a move event made at the assistant doorway) and E6.4 (the September counter's table removed). Nothing of T29 (the notices), T30, T32 or T38 |
| Task document | `docs/specs/2026-12-26__spec__spec__t64-assistant-mark-and-counter.md`, one document in place of the architecture step, the specification and the implementation plan |
| State | **T64 is not closed.** It is one step with two pull requests. This record covers the first, branch `claude/t64-mark-counter`: the mark, the counter's writes and its unused code. The second drops the table (task document, section 3); it can merge only after a release that carries the first is live and tagged, and it ends this record and closes T64 |
| Built from | `main` at `701bcf8` (T63's close, release 18) |
| Reviews | The task document: two independent reviews on 26 December 2026, their findings applied in `c77fd9e`. The first pull request: reviewed independently at `48f60c6` on 26 December 2026. Four findings, all in the documents and none in the code, each checked and fixed ("The review's findings", below) |
| Released | **No.** The owner's OK is asked for the release, as always. The operator's note is `docs/ops/2026-12-26__devops__ops__t64-assistant-mark-and-counter-operator-note.md` |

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
| T64-12, T64-13 | The drop | `CounterTableDropTests` | Second pull request |

**Tests that went with what they tested**, ten from `StageCBudgetMeterTests`: three of `BudgetCheckResult`, six of `BudgetService`, and `BudgetStatus_FromBudget_MapsCorrectly`; the in-memory repository went with them.

**Tests changed**, none loosened: `BudgetStatus_NoFieldClassLeakage` reads `BudgetStatus.Of`; `Register_ProvisionsBudget` is now `T64_11_Register_GivesTheSafetyLimit_AndNoCounterRow` and pins the limit at 1,000, where it asked only for a limit above 0; T20-05 and T20-08a expect no counter row; T22-16 writes its own row with a use of 7 and checks that the doorway leaves it alone, its change time included; T22-31 checks that there is no row before and after; `UnmarkedPartyAsync` in `PlatformTestSupport` writes none.

## CI

Counts are from each run's results files (`.trx`), over every `UnitTestResult`. "Not executed" are skipped tests: on SQLite the PostgreSQL-only tests, on PostgreSQL the few that skip there. In each run every job passed: Build & Test, PostgreSQL Sec Tests, the database changes since the last release, the upgrade rehearsal from release 18, the new database rehearsal and the image build.

| Head | CI run | Build & Test (SQLite) | PostgreSQL Sec Tests |
|------|--------|-----------------------|----------------------|
| `adda418` (the mark) | 51947553836 | 5,878 passed, 0 failed (350 not executed) | 3,329 passed, 0 failed (3) |
| `7e8d811` (the counter) | 51950586532 | 5,872 passed, 0 failed (350 not executed) | 3,323 passed, 0 failed (3) |
| `48f60c6` (the documents; the pull request's run) | 51954106326 | 5,872 passed, 0 failed (350 not executed) | 3,323 passed, 0 failed (3) |

Ten tests went and four came between `adda418` and `7e8d811`, in both jobs. The commits after `7e8d811` change only documents and one comment of the migration. The pull request's checks on `48f60c6` all passed, the Admin UI's three browsers (run 51954106260) included; the review's fixes, documents only, have the pull request's next run.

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

## What is left for the second pull request

After a release that carries this pull request is live and tagged `release-<N>`: the migration `<ID>_T64DropParticipantBudgets_Contract`, what goes with it, the upgrade rehearsal's text, T64-12 and T64-13, and the end of this record. The task document's section 3 has the exact content.

## Handed to later steps

- **T25**: the Platform's copy of `contracts/platform/v1` moves to this pull request's merge commit. In the folder, the 21 messages change (`03` its body, all their signatures, and `08` its deal's signature) and so does the `README.md`; the requests, `contract.json` and `test-keys.json` do not.
- **T29**: `botId` on the six types says which of the person's assistants moved; there, no `botId` means by hand or not known. The events that follow from a move never have it.
- **T30, T32, T38**: as the task document's section 5 says.
