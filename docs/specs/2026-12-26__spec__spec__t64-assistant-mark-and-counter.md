# T64 — Task document: the mark on an assistant's moves, and the end of the September usage counter

| Field | Value |
|-------|-------|
| Step | T64 of the General Plan, version 19 (Stage 2, engine), after T22 and before T29 |
| Implements | High Level Specification, version 20: **E7.1** (the mark on a move event made at the assistant doorway) and **E6.4** (the September counter's table removed). Constraints it keeps: **E7.2** (the format's version), **E7.3** and **S7** (no identity before an accept), **S6** (only an assistant key reaches the doorway), **P7.2** (who is told) |
| Depends on | T22 (closed 25 December 2026). Written at `main` `701bcf8`, after T63's close. T29 and T38 depend on T64 |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T22, T53, T62 and T63 |
| Source | The plan items above; GA, version 19, C3 and its events part; PRD, version 20, NTF-1, NTF-5, AST-18 and decision 25; T22's question 18, answered (a), and items 3 and 18 of its 5.5 (`docs/specs/2026-12-23__spec__spec__t22-assistant-doorway-actions.md`); `main` as it is now |
| Status | Written 26 December 2026 and changed after its two independent reviews of the same day. The first pull request, #177, is built on `claude/t64-mark-counter` and merged (`eca45fd`): sections 2 and 4 (T64-01 to T64-11) and the operator's note. The review of that branch corrected 2.1, 2.6, 2.7 and section 3 the same day. Section 3 is built on `claude/t64-drop-counter`, with release 19 as release N, and corrected to what was built (T64-12, T64-13) and by that branch's review. It can merge only when `release-19` is tagged |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only |

Short names: **the mark** is the assistant bot's engine ID on a move's event and on the mover's copy of its message. **The counter** is the usage counter of 28 September 2026, table `ParticipantBudgets`. **The mover** is the participant whose assistant moved. **Release N** is the first release that carries this document's first pull request; **N+1** is the first that carries the second. **By hand** has T22's meaning: every move not made at the doorway, a `full` bot's included.

## 1. Scope

| Plan item | In short | Section |
|-----------|----------|---------|
| E7.1, NTF-1 | The six move events made at the doorway store the assistant bot that made them; the mover's own copy of the message carries it as `botId`; the other side's copy does not change | 2.2, 2.3 |
| E6.4, C3 | The two writes that still make a counter row stop, and the counter's code goes (first pull request); the table is dropped (second pull request) | 2.4, 3 |

T64 is **one step with two pull requests**, in two releases. The database only gains between two releases (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:14-49`), so the table can go only after a release that no longer uses it is live and tagged. The owner's instruction of 26 December 2026 is that steps are neither added nor split, so both pull requests are T64's, and T64 closes when the second is merged.

Not in T64: the notices (T29); showing the mark on any page or answer; marking a `full` bot's moves; any change to `GET /budget/status`.

## 2. Design

### 2.1 What exists on `main` (checked at `701bcf8`)

- **The event** (`src/Dealoware.Domain/Events/EngineEvent.cs:166-214`) has no column for a bot. `Record` (`:222-280`) takes none. The README says so: "The move events do not say that an assistant made the move" (`README.md:1222`).
- **The origin is known where each event is staged.** `MoveOrigin.DoorwayBotId` (`src/Dealoware.Api/Moves/MoveOrigin.cs:111`) is the caller's assistant bot, set by the doorway's runner from the key or a token made from it (`src/Dealoware.Api/Doorway/DoorwayMoveRunner.cs:244`), and null by hand. An approved waiting accept runs by hand. The six events are staged in `src/Dealoware.Api/Moves/DealMoves.cs`: place `:190`, counter `:333`, accept `:508`, decline `:700`, withdraw `:793`, close `:882`.
- **The history has the bot already** (`OfferHistory.DoorwayBotId`, T22's migration), but it cannot stand in for the mark: its rows are per offer, so a close with no open offer writes none.
- **The message** is built once per recipient (`src/Dealoware.Api/Events/EventDeliveryPass.cs:383`, `src/Dealoware.Api/Events/EventMessages.cs:57-102`), signed, and the same bytes go to the Platform and to that recipient's proved callback addresses. `by` is `you` on the mover's copy and `other-party` on the other (`EventMessages.cs:40-52`).
- **A precedent**: the waiting accept's answer shows its owner, and only its owner, the assistant bot that asked, as `botId` (`src/Dealoware.Api/Endpoints/WaitingAcceptEndpoints.cs`; `README.md:1196`).
- **The counter's two writes**: registration (`src/Dealoware.Api/Endpoints/AuthEndpoints.cs:114-116`, a save of its own after the participant's) and the Platform's participant create (`src/Dealoware.Api/Platform/PlatformEndpoints.cs:133-134`, in the power's transaction). Nothing reads the table for an answer since T22: `GET /budget/status` answers the safety limit (`src/Dealoware.Api/Endpoints/BudgetEndpoints.cs:48-70`).
- **The counter's code**: `src/Dealoware.Domain/Budget/` (`ParticipantBudget`, `IBudgetService`, `BudgetService`, `IBudgetRepository`, `BudgetCheckResult`; `BudgetStatus` stays in use), `src/Dealoware.Infrastructure/Persistence/BudgetRepository.cs`, `ParticipantBudgetEntityConfiguration.cs`, `DependencyInjection.cs:153-154`, `DealowareDbContext.cs:50` and `:259`.
- **Migrations**: 27; the last is `20261225170111_T63DefaultStrategies`, pinned as last in eleven test classes (4, T64-09).

### 2.2 The mark on the event

- **Column.** `EngineEvents.DoorwayBotId`, a nullable `Guid`: no default, no index, no foreign key (as `OfferHistory.DoorwayBotId`; a cancelled bot's past moves keep its ID). Null means by hand, or made by the engine or the operator, or recorded before T64 or by a release without it.
- **Six events carry it**, and only when the move was made at the doorway: `offer-placed`, `offer-countered`, `offer-accepted` (an accept that takes effect at the doorway), `offer-declined`, `offer-withdrawn`, and `negotiation-closed` with reason `party`. `DealMoves` passes `origin.DoorwayBotId` at the six lines of 2.1; no other caller of `Record` changes.
- **`EngineEvent.Record`** gains the last optional parameter `Guid? doorwayBotId = null`. It refuses (an `ArgumentException`, a fault in the code and never a caller's answer) an empty ID, an actor that is not a participant, and any event but those six, which `EngineEvent.IsMove` names in one place. So the mark cannot spread to another event by mistake.
- **What stays unmarked**, because the move's own event already says it: the events that follow from a move (`offer-cancelled`, `negotiation-paused`, `listing-reserved`, `deal`). `approval-needed` stays as it is: it goes to the owner alone, and `GET /waiting-accepts/{id}` answers its `botId`. `approval-answered` is the owner's own act, and so is the accept an approval makes. `doorway-stopped` stays as it is: two of its reasons go to both parties.

### 2.3 The mark in the message

- **One new optional member, `botId`**, written directly after `by`, only when `by` is `you` and the event has the mark. It is the ID the Platform's bot create answered (`POST /platform/participants/{sub}/bots`) and the waiting accept shows.
- **The other side's copy does not change by a byte**: `by` is `other-party`, with no `botId` and no other sign of an assistant.
- `by` keeps its four values and `formatVersion` stays 1: a member a receiver does not know can be skipped, and nothing a receiver reads today changes. The README and the contract's README now say so (2.6). No `v2` folder is needed (`contracts/platform/v1/README.md`, "Changing the examples").
- The body is still built and signed once, at expansion; a retry sends the same bytes. The signed deal is not touched.

Example, the mover's copy (the other side's copy has `"by":"other-party"` and goes on with `negotiationId`):

```json
{"kind":"dealoware.event","id":"…","eventId":"…","type":"offer-countered","formatVersion":1,"time":"…","recipient":"participant:…","by":"you","botId":"…","negotiationId":"…","offerId":"…","replacesOfferId":"…","amount":424.99,"currency":"USD"}
```

### 2.4 The counter: what goes in the first pull request

- **The writes**: `AuthEndpoints.cs:114-116` with the parameter (`:76`), the using (`:6`) and the summary's line (`:66`); `PlatformEndpoints.cs:133-134` with its using (`:8`). Both routes answer exactly as before.
- **The code**: `IBudgetService`, `BudgetService`, `IBudgetRepository`, `BudgetRepository`, `BudgetCheckResult`, `BudgetStatus.FromBudget`, and `DependencyInjection.cs:153-154` with its using (`:5`).
- **What stays until the second pull request**: the `ParticipantBudget` class, its configuration, the `DbSet`, the snapshot's block, the table, and its entries in `DatabaseTableGrants`, `DatabaseCheck` and `SqliteDateTimeOffsetRewrite`. Tests tie each of those lists to the model, and the previous release still writes the table.
- **What stays for good**: `BudgetStatus.Of`, `BudgetMapper`, `BudgetStatusResponse` and `GET /budget/status`, which answer the safety limit.

### 2.5 Rules, privacy, concurrency, errors, logs

- **Privacy (E7.3, S7).** A bot's ID is the same in every negotiation, so on the other side's copy it would let a counterparty recognise one person across negotiations before an accept. It is therefore written on the mover's own copy only, decided in one place (`EventMessages.Build`, by the same `By` that writes `by`), and tests look for it in every message to the other side (T64-04 to T64-06). The mover's callback addresses are the mover's own, proved by them.
- **Who may set it.** No request names it: it comes from the authenticated assistant key, or a token made from one (S6). No route answers it, and no field policy class is added; the history's answer still does not show `DoorwayBotId`.
- **Concurrency.** The mark is a value on a row the move already writes, in the same transaction, under the same locks. A repeat answered from its receipt (T16) makes no event, so no second mark. Registration does one save fewer; the Platform's create writes one row fewer in its transaction.
- **Errors.** No new answer, status or refusal. **Logs**: T64 adds no line and changes none. The doorway's own line for each call names the assistant bot and the target, as T22 built it (its 4.5, T22-35), and stays. The lines on an event's expansion and delivery do not name the bot.

### 2.6 Console, README, Postman, contract

- **Admin console**: no change. Its list of undelivered events shows neither a message's body nor the mark.
- **README**: the message's members (`:714`) gain "`botId` (T64: only beside `by` `you`, on a move made at the assistant doorway: the recipient's own assistant bot that made it)", with one sentence that a member may be added under the same `formatVersion`, so a receiver skips a member it does not know. The sentence of `:1222` is replaced: a doorway move is marked for its own side only, on six types; on those six, no `botId` means by hand, by a `full` bot, or not known; the events that follow from a move never have it, whoever made the move. The contract's README says the same.
- **Postman**: no change; no route, request or answer changes, and no request reads an event message.
- **Contract folder** (`contracts/platform/v1`): it keeps one message of each type (`PlatformContractTests.cs:77-84`), so one example is rewritten: `03-offer-countered.json` becomes "The buyer's assistant countered it at the doorway; to the buyer", with `by` `you` and `botId` a new fixed ID, the buyer's assistant (`BuyerAssistant = Id("bot:buyer-assistant")` in `PlatformContractExamples`): the bot whose key requests `12` to `14` show, never `Bot`, which is the seller's (requests `03` to `05`). `MessageSpec` gains an optional bot. The test's real moves already hold a doorway counter by the buyer's assistant, so the example's shape is one the engine sends. The other side's copy of a move stays shown by `02`, `04`, `05` and `07`. The folder is written again with `DEALOWARE_CONTRACT_WRITE=1`, which gives every message a new signature, and its README gains a paragraph "The assistant's mark (T64)", which names whose bot that is. If another step changes the folder first, it is written again, never merged by hand.

### 2.7 Migration 28

`20261226110454_T64DoorwayMoveMark`, written as the repository's others are: one file with the `[DbContext]` and `[Migration(MigrationId)]` attributes, the snapshot edited, no Designer file, no raw SQL in `Up`; `Down` drops the column by plain SQL that both databases run, as T22's and T63's do (EF's own `DropColumn` rebuilds the table on SQLite, from a target model these migrations do not carry).

```csharp
protected override void Up(MigrationBuilder migrationBuilder)
    => migrationBuilder.AddColumn<Guid>(name: "DoorwayBotId", table: "EngineEvents", nullable: true);

protected override void Down(MigrationBuilder migrationBuilder)
    => migrationBuilder.Sql("ALTER TABLE \"EngineEvents\" DROP COLUMN \"DoorwayBotId\";");
```

It adds no table, so `DatabaseTableGrants` and `DatabaseCheck.CreatedColumns` do not change; it adds no time, so `ChangedColumns` and `SqliteDateTimeOffsetRewrite` do not either. The column is written once, with its row, so the restore test's hash keeps it (no `UnhashedColumns` entry). If another step's migration merges first, this one is given a new ID that sorts last and the next number: the file's name, its constant, the pins and their comments (T64-09), the snapshot merged, and the ID and the number (28) wherever the migration's summary, this document, the operator's note, the record and the pull request's text give them. Its operations do not change.

### 2.8 Release and rollback

- **Release N.** Migration 28 only adds. The previous release does not name the column, so its inserts stay valid and read null (closing rule 4).
- **While N is rolling out**, and after a rollback from it, the previous release may send an event N recorded: that copy has no `botId`. The mark is lost and nothing else is; it fails towards saying less. No wait or clean-up is needed for T64's sake (T63's own rollback rules still hold).
- **A rollback from N.** Participants made under N have no counter row. Release 18 does not read one. Release 17 does: its `GET /budget/status` answers 404 and its sample doorway refuses for them. Both refuse, neither lets anything through.
- **Release N+1** (the drop) is section 3's. It is deployed only while the live release has the first pull request; the tag alone does not show that.
- The owner's OK is asked for each release, as always. No release is part of T64's close, but the second pull request waits for release N to be live and tagged.

## 3. The second pull request: the table is dropped

It is a branch of its own, `claude/t64-drop-counter`, which starts at the first pull request's head. It can merge only when the tag `release-<N>` exists and is in its branch's history: the check reads the tags merged into `HEAD` (`ReleaseMigrationRules.cs:392`) and refuses a `_Contract` migration that names an untagged release (`:171-188`). `<N>` is the release that really carried the first pull request. The branch is built with **N = 19**, the release planned to carry it. When that release is tagged, `main` with the tagged commit is merged into the branch; if another release carried it, the migration's comment, this document and the operator's note are changed to that number first.

Until then two CI jobs fail on the branch, for that reason alone: "Database changes since the last release" (`release-19` is not tagged), and "Upgrade rehearsal from the last release", which starts from release 18, the last one tagged. Release 18 still writes the table at registration, so it cannot write on this schema. Both are the rule doing its work: the drop must not follow release 18 directly. A manual CI run with `previous_ref` set to the first pull request's head, `b832144`, or its merge, `eca45fd`, stands in for release 19 in the rehearsal.

**The migration**, number 31, `20261226170903_T64DropParticipantBudgets_Contract.cs` (its summary is longer in the code):

```csharp
/// <summary>
/// T64 (E6.4): the usage counter of 28 September 2026 goes. Nothing has read it since T22, and
/// nothing has written it since the release named below. Its rows go with it, by design.
/// </summary>
// Code stopped using this in release-19
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T64DropParticipantBudgets_Contract : Migration
{
    public const string MigrationId = "20261226170903_T64DropParticipantBudgets_Contract";

    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropTable(name: "ParticipantBudgets");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ParticipantBudgets",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                ParticipantSub = table.Column<string>(maxLength: 256, nullable: false),
                LimitUnits = table.Column<long>(nullable: false),
                UsedUnits = table.Column<long>(nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ParticipantBudgets", x => x.Id));

        migrationBuilder.CreateIndex(
            name: "IX_ParticipantBudgets_ParticipantSub",
            table: "ParticipantBudgets",
            column: "ParticipantSub",
            unique: true);
    }
}
```

The ID must sort last on `main` when it merges. If another step's migration merges first, this one is given a new ID and the next number: the file's name and its constant, the pins and their comments (below; `CounterTableDropTests` finds the drop by its ID and needs no change), the snapshot merged, and the ID and the number (31) in this document, the operator's note, the record and the pull request's text. Its operations do not change.

A migration of another step that comes after this one changes one pin of `CounterTableDropTests`, `T64_12_TheMigration_IsLast`, besides those of the other classes.

**Removed with it** (lines at `701bcf8`):
- `src/Dealoware.Domain/Budget/ParticipantBudget.cs`; `ParticipantBudgetEntityConfiguration.cs`; `DealowareDbContext.cs:47-50` and `:258-259`, with the using; the snapshot's block (`DealowareDbContextModelSnapshot.cs:776-805`).
- The list entries: `DatabaseTableGrants.cs:70`, `DatabaseCheck.cs:82` and `:173`, `SqliteDateTimeOffsetRewrite.cs:122-123`.
- The comments that name the table: `AssistantService.cs:21-23`, `BudgetEndpoints.cs:43-45`.
- Tests: the six `ParticipantBudget_*` unit tests of `StageCBudgetMeterTests`, and the lines that read or write the table in T20-05, T20-08a, T22-16, T22-31, T64-10 and T64-11 (each test keeps its other checks; those named after the row lose that part of their name).
- The migration pins move to `T64DropParticipantBudgets_Contract`: the eleven classes of T64-09 and `MoveMarkMigrationTests` (the count, the last ID, and `DatabaseMigrationBaselineTests`' list of applied IDs).
- `DatabaseMigrationBaselineTests.Compare_Postgres_FrozenSpec_MatchesNpgsqlGeneratedModel` (`:263-300`) reads each frozen table from the current model, which no longer has this one. For `ParticipantBudgets` alone it takes the columns, their nullability and the key from the `CreateTableOperation` of the Baseline migration (each CLR type mapped by Npgsql's type mapping source), and still compares them with `BaselineSchema`; it also checks that the model has no such table. The other 14 tables are read from the model as before, and no frozen entry is removed.

**Kept**: the Baseline migration, `BaselineSchema.cs:88-93` and `:155`, and `DatabaseMigrationBaseline.cs:105` and `:129`. They describe old databases, which still pass through that table before the drop.

**The upgrade rehearsal** (`scripts/upgrade-rehearsal/run.sh:157-185`): release N's migrate step refuses the new schema because a table it lists is missing. The rehearsal already passed that, since the message holds the words it looks for, but it reported "a table in neither list". Its comments and its text now name both cases and print the message's two counts. What passes and what fails stays the same.

**The new database rehearsal** (`scripts/new-database-rehearsal.sh:209`): it checks `dbcheck`'s line with a pattern that took only letters and digits after a migration's time. This is the first `_Contract` migration, so `dbcheck` now prints an ID with an underscore in its name, and the pattern takes one. Nothing else in the script changes.

**Rollback, for the operator's note:**
- *From N+1 to N*: N never touches the table, so it runs. Skip its migrate step, as for every rollback since T13. N's `dbcheck` lists the table and fails without it, so no restore test can pass while N serves on this schema. Run the next restore test after N+1's migrate step, never across it.
- *Past N, to release 18 or earlier* (T64-13 runs this SQL as it stands in the operator's note, and checks that the text here is the same): registration and the Platform's create would answer 500. Release 17 and earlier also read it, and refuse for every participant with no row, which is then everyone made before the rollback. First make the empty table again by hand, as the master login, owned and granted as the migrate step would have it (run on PostgreSQL 16 on 26 December 2026: its table, key and index are the ones the migrations make):

```sql
BEGIN;
SET LOCAL ROLE dealoware_migrate;
CREATE TABLE public."ParticipantBudgets" (
  "Id" uuid NOT NULL CONSTRAINT "PK_ParticipantBudgets" PRIMARY KEY,
  "ParticipantSub" character varying(256) NOT NULL,
  "LimitUnits" bigint NOT NULL,
  "UsedUnits" bigint NOT NULL,
  "CreatedAt" timestamp with time zone NOT NULL,
  "UpdatedAt" timestamp with time zone NOT NULL
);
CREATE UNIQUE INDEX "IX_ParticipantBudgets_ParticipantSub" ON public."ParticipantBudgets" ("ParticipantSub");
GRANT SELECT, INSERT, UPDATE, DELETE ON public."ParticipantBudgets" TO dealoware_app;
COMMIT;
```

- *Forward again after that*, in this order, because release 18 and earlier write the table for as long as they run: (1) deploy the newest release that has the first pull request and not the second; its lists know the table and its code does not use it; let its migrate step run: with the table made again no table it lists is missing (T64-13), and after a rollback past T63 its full pass must run before it serves (after a rollback from a release with T49 or T24 this step is left out, because release 19's lists do not have T49's two tables or T24's two: the operator's note). (2) Once no older copy runs, `DROP TABLE public."ParticipantBudgets";` by hand, as `dealoware_migrate`. (3) Deploy N+1 or later. The drop's migration is already recorded, so it does not run again, and N+1's migrate step would refuse a table in neither list.
- *The data*: the counter's rows are deleted by the drop and stay only in the backups, for as long as those are kept. This is the one table for which closing rule 4's "existing data survives" does not hold, on purpose (E6.4). Every other table's rows are untouched (T64-13).

## 4. Tests

Classes marked "both" also run in CI's PostgreSQL job, whose list (`.github/workflows/ci.yml:156`) gains the new names. New classes: `DoorwayMoveMarkTests` (both), `MoveMarkMigrationTests` (both), `CounterWritesStoppedTests` (both); in the second pull request `CounterTableDropTests` (both).

| No. | HLS | Requirement | Proved by |
|-----|-----|-------------|-----------|
| T64-01 | E7.1 | `Record` keeps the mark on the six events and refuses it on every other type of `EngineEvent.Types`, on `negotiation-closed` with any reason but `party`, for the engine and the operator, and for an empty ID | `DoorwayMoveMarkTests` |
| T64-02 | E7.1 | Each of the six moves at the doorway, with an assistant key and one with a token made from it, stores that bot on its event (the accept with "every accept waits" off; a close with no open offer included); the events that follow (`offer-cancelled`, `negotiation-paused`, `listing-reserved`, `deal`) are null; a repeat by its request key adds no event | `DoorwayMoveMarkTests`, `DealMovesTests` (its two origin tests also read the events) |
| T64-03 | E7.1, S6 | By hand is null: a participant key, a `full` bot's key, a pass, and the accept made by approving a waiting one | `DoorwayMoveMarkTests` |
| T64-04 | E7.1, E7.2, E7.3 | The mover's copy, to the Platform and to the mover's callback address, has `by` `you`, then `botId`, `formatVersion` 1 and a good signature; the other side's copy has the members it had before T64, in order, and nowhere the bot's ID; the same for each of the six types and with either side as the mover | `DoorwayMoveMarkTests` |
| T64-05 | E7.3, S7 | Over the scenario of every event type: `botId` only on the six types and only beside `by` `you`; at least one message has it; no message to another party holds any bot's ID | `EventPrivacyTests` (`Fields` gains the member) |
| T64-06 | S7 | End to end with assistant keys: the bot's ID joins each side's identifying values, so no doorway answer and no message to the other side holds it; the approved accept's message has none | `DoorwayEndToEndTests` (`:82`) |
| T64-07 | E7.1 | Parity: the same moves by hand and at the doorway give the same event rows but for the mark, which is the mover's bot on one side and null on the other | `DoorwayParityTests` (the comparison and its summary) |
| T64-08 | E7.1 | The contract: `03` rewritten, its body the writer's byte for byte, its shape one the engine sends; its `botId` is the recipient's own assistant: it equals `BuyerAssistant`, not the seller's `Bot`, and no message example holds the ID of a bot that is not its recipient's; still one example of each type | `PlatformContractTests` |
| T64-09 | E7.1 | Migration 28 is last, only adds one nullable column with no default, passes the release check, and leaves no pending model change. On both databases, from 27 with event rows: every row keeps its values and reads null; the previous release's insert, which does not name the column, works; down to T63's migration and up again, with the event rows kept | `MoveMarkMigrationTests`; the pins in `DatabaseCheckPostgresTests`, `DatabaseMigrationBaselineTests`, `DefaultStrategyMigrationTests`, `DoorwayMigrationTests`, `EventsMigrationTests`, `ListingSearchSchemaTests`, `ListingSearchWordStatisticsTests`, `NegotiationDealMigrationTests`, `PlatformMigrationTests`, `StrategyMigrationTests`, `StrategyStartMigrationTests` |
| T64-10 | E6.4 | Registration and the Platform's create (once, repeated, and two at once) answer as before and make no counter row | `CounterWritesStoppedTests`, `PlatformParticipantTests` (T20-05), `PlatformCreatePostgresTests` |
| T64-11 | E6.4 | No statement names `ParticipantBudgets` while a participant registers, the Platform makes one, `GET /budget/status` is read and a doorway call runs; a new participant's status is 200 with the safety limit | `CounterWritesStoppedTests`, `StageCBudgetMeterTests` |
| T64-12 | E6.4 | *Second pull request.* It is the last migration; the drop is its only operation; the release check takes it with `release-<N>` tagged and refuses it without; `Down` makes the Baseline's table and index; the frozen schema still holds the table, compared with the Baseline migration's own operation (section 3) | `CounterTableDropTests`, `DatabaseMigrationBaselineTests` (`Compare_Postgres_FrozenSpec_MatchesNpgsqlGeneratedModel`) |
| T64-13 | E6.4 | *Second pull request.* From the schema before it, with counter rows beside participants, a listing, a negotiation, an offer, its history and an event: the whole migrate step passes, the table is gone, every other table's rows are the same, and so they stay down and up again. On PostgreSQL, with the two logins: the step's grants and `dbcheck` pass; the SQL of section 3, run as the master login, makes the very table release N left (columns, key, index, owner and rights), and no table release N lists is missing (T49's two and T24's two, which it does not list, are there too), and the API's login writes to it; after the drop by hand the step passes again | `CounterTableDropTests` |

**Tests changed because the thing they test goes.** From `StageCBudgetMeterTests`, the tests of the removed types go with them: three of `BudgetCheckResult`, six of `BudgetService`, `BudgetStatus_FromBudget_MapsCorrectly` and the in-memory repository. `BudgetStatus_NoFieldClassLeakage` moves to `BudgetStatus.Of`. `Register_ProvisionsBudget` becomes the check that a new participant has its safety limit and no row. T20-05's "a budget" and T20-08a's one row become no row. `PlatformTestSupport.cs:214` stops writing one. T22-16 now writes the row itself, so that "the doorway leaves it alone" still tests something; T22-31 has no row to delete any more, and checks that there is none. No other check is loosened.

In the second pull request the table is gone, so no test can write or count its rows. `T64-10` keeps the answers, once and repeated, and `T64-11`'s check that no statement names the table stands for "no counter row"; its control is now a statement that only names the table. T22-16 keeps its check of the doorway's statements, without the row. T20-05, T20-08a and T22-31 lose their line on the row. The six `ParticipantBudget_*` tests go with the class.

**The closing rules** (General Plan, version 19): each HLS item has a test (rule 2); migration 28 only adds, and the drop comes after the release that stopped using the table (rule 4, with the exception of section 3); the contract tests pass on the engine's side, and the Platform's copy of the folder moves in T25 (rule 5); the operator's note (rule 6).

## 5. The order of building

**First pull request**, branch `claude/t64-mark-counter`, one pull request, two parts one after the other:

1. **The mark**: migration 28, the event, the message, `DealMoves`, the contract folder, both READMEs, T64-01 to T64-09.
2. **The counter's writes and code**: 2.4, T64-10 and T64-11, the changed tests, and the operator's note `docs/ops/2026-12-26__devops__ops__t64-assistant-mark-and-counter-operator-note.md` (2.8, and section 3's rollback part marked as holding from release N+1).

**Second pull request**, branch `claude/t64-drop-counter`, built before release N and opened when release N is live and tagged: section 3, T64-12 and T64-13, and the end of the record `docs/verification/2026-12-26__qa__verification__t64-assistant-mark-and-counter.md`, which the first pull request starts and which closes T64.

**Hand-offs.** T29 reads `botId` on the six types: there, no `botId` means by hand or not known; the events that follow never have it, so T29 reads the move's own event for them; and Dealoware's own assistant's moves are marked like any other's, so T29 tells them apart by the ID. T30 may use it for a bot's actions; a `full` bot's moves have no mark. T32's assistant is marked too, so its person must not be told twice. T38 adds each assistant bot's ID to the values its exit run looks for in the other side's messages. T25 moves the Platform's copy of the contract folder.

## 6. Settled points

| Point | Settled as | Why |
|-------|------------|-----|
| A | Only the mover's own copy has the mark | It is the purpose the plan gives it (E7.1, P7.2, NTF-1); anything for the other side would need a new plan item, and E7.3 stands against an ID there |
| B | The mark is the bot's ID, not a yes or no | A person may have several assistants; the waiting accept already shows its owner the same ID |
| C | The member's name is `botId`; `formatVersion` stays 1; `by` keeps its four values | The name the waiting accept and the bot create use; an optional member breaks no reader (E7.2) |
| D | Every assistant's doorway moves are marked, Dealoware's own included | The engine cannot tell them apart (AST-18). E7.1's words on whose assistant it is say who needs the mark to be told, not which moves have it |
| E | An accept that takes effect at the doorway is marked | NTF-1 asks for every move; P7.2's list names the waiting accept, which has its own event |
| F | A `full` bot's moves are not marked | E7.1 is about the doorway, and only an assistant key reaches it (S6) |
| G | T64 stays one step, over two releases; it closes when the second pull request is merged | The owner's instruction of 26 December 2026; the release check (section 1) |
| H | The counter's code goes in the first pull request, its entity and lists with the table | Tests tie the lists to the model, and a model without the table would be a pending drop |
| I | The counter's rows are not kept or copied anywhere | E6.4 removes the table; nothing has read them since T22 |

## 7. Questions for the owner

None. The plan, the owner's answer to T22's question 18 and his instruction of 26 December 2026 settle everything T64 needs. His OK is still asked for each release.
