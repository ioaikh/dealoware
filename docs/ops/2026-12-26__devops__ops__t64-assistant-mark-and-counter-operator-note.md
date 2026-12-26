# T64: the assistant's mark and the end of the September counter, an operator's note

For the operator of the engine. It follows the T64 task document (`docs/specs/2026-12-26__spec__spec__t64-assistant-mark-and-counter.md`), sections 2.8 and 3. T64 goes out in **two releases**:

- **Release N**: the first release that carries T64's first pull request, planned as **release 19**. It marks a move an assistant made, and stops writing the usage counter of 28 September 2026 (table `ParticipantBudgets`). Nothing is removed from the database.
- **Release N+1**: the first release that carries T64's second pull request. It drops that table. Releases of other steps may come between the two.

Each needs the owner's recorded OK, as every release does. The last part of this note holds **only from release N+1**.

## What release N changes

- **The mark.** An offer, a counter, an accept that takes effect, a decline, a withdraw or a close made at the assistant doorway stores the assistant bot's ID on its event (`EngineEvents.DoorwayBotId`). The mover's own copy of the message, to the Platform and to the mover's own proved callback addresses, carries it as `botId`. The other side's copy does not change. On these moves, no `botId` means by hand, by a `full` bot, or not known; the events that follow from a move (a cancelled offer, a pause, a reservation, the deal) never have it, whoever made the move (README, "Events and Callback Addresses (T17)" and the doorway's "Events").
- **The counter.** Registration and the Platform's participant create make no `ParticipantBudgets` row any more, and no code reads the table. The safety limit (T22) is another counter and does not change: `GET /budget/status` answers it as before.
- **No new setting, log line, alert or console page.** The console's list of undelivered events shows neither a message's body nor the mark.

To see which moves of a negotiation an assistant made, on the engine's database with a read-only session:

```sql
SELECT "Type", "Reason", "CreatedAt", "ActorKind", "DoorwayBotId"
FROM "EngineEvents"
WHERE "NegotiationId" = '<the negotiation''s ID>'
ORDER BY "Sequence";
```

A bot's ID is the same in every negotiation, so it is given to that bot's owner only, never to the other side.

## The release of N

- **Migration 28** (`20261226110454_T64DoorwayMoveMark`) adds one nullable column and nothing else. Release 18 runs on the new schema: CI's upgrade rehearsal from release 18 proves it. The migrate step prints the same lines as release 18's.
- **While N is rolling out**, the copy of the previous release may send an event that N recorded, and it sends it without `botId`. Only the mark is missing. No wait and no clean-up is needed for T64. That copy also still makes counter rows; they harm nothing.
- **The restore test**: run it after N's migrate step, never across it, because both sides must have the same newest migration. The new column is compared like any other.

## A rollback from N

1. T63's own rollback rules hold first, if the rollback goes past T63 (`docs/ops/2026-12-25__devops__ops__t63-default-strategies-operator-note.md`).
2. Roll back without the migrate step, as for T13 to T63. (Release 18's own migrate step passes on this schema, as CI's upgrade rehearsal shows, since there is no table it does not know; skipping it loses nothing.) Leave migration 28's column in place: the previous release does not name it.

What the previous release then does with T64's data:

| Release | What it does |
|---------|--------------|
| 18 | Sends events that are still waiting without `botId`. Makes counter rows again for new participants and reads none, so a participant made under N, who has no row, notices nothing |
| 17 and earlier | Reads the counter. For a participant made under N, `GET /budget/status` answers 404 and the sample doorway refuses. Both refuse; neither lets anything through |

Going forward to N again needs nothing special.

## Before release N+1: check that nothing writes the counter

On the engine's database, after N's rollout has ended and again just before N+1 is prepared:

```sql
SELECT COUNT(*) AS row_count, MAX("CreatedAt") AS newest, MAX("UpdatedAt") AS last_change FROM "ParticipantBudgets";
```

The three values must be the same both times, and `newest` and `last_change` must be earlier than the end of N's rollout. If one is later, a release without T64's first pull request has run since: find out which, and do not deploy N+1 while it serves.

---

## From release N+1 only

**Everything below holds only from release N+1.** Until T64's second pull request is merged and released, the table is in the database and none of this applies.

**The release of N+1.**

- Deploy it only while the **live** release has T64's first pull request. The tag `release-19` lets the second pull request merge; it does not show what is live. If the first pull request went out in another release, the number here and in the migration's comment is that one.
- Its migration, number 32, `20261226170903_T64DropParticipantBudgets_Contract`, drops `ParticipantBudgets` with its rows. This is meant (HLS E6.4). The rows stay only in the backups, for as long as those are kept. No other table's rows change.
- While N+1 is rolling out, the copy of the previous release runs on the new schema: it does not use the table. CI's upgrade rehearsal proves it for the last tagged release.
- N+1 also carries T49, T24 and T61, so their release rules hold: run it only while no outside user exists, or after the old copies have stopped (T49's note, "The release"), and suspend and reinstate nobody until they have (T24's note, "The release").
- Run the next restore test after N+1's migrate step, never across it.

**A rollback from N+1 to N.** N never touches the table, so it runs. N+1 also carries T49 (migration 29), T24 (migration 30) and T61 (migration 31). Before the rollback, in the order T61's note gives (`docs/ops/2026-12-26__devops__ops__t61-field-checks-operator-note.md`, "A rollback past T61"): T61's steps 1 to 3 (end rules to "Allow", release the listings on hold, both outside services off), then steps 1 and 2 of T49's note (`docs/ops/2026-12-26__devops__ops__t49-ratings-operator-note.md`, "A rollback past T49"): stop every outside write, and wait until every `deal-feedback` event is expanded. What N then does with T24's suspended people, reports and blocks is in T24's note (`docs/ops/2026-12-26__devops__ops__t24-reports-suspension-operator-note.md`, "A rollback past T24"). Then roll back and skip N's migrate step: it would refuse ("8 table(s) in the database are in neither list; 1 listed table(s) are missing": T49's two, T24's two and T61's four, and this one) and change no grant. N's `dbcheck` lists the table too, so **no restore test can pass while N serves on this schema**.

**A rollback past N, to release 18 or earlier.** There, registration and the Platform's participant create write the table, and would answer 500 without it. **Before** the rollback, make the empty table again, by hand, as the master login (test T64-13 runs this very text on PostgreSQL 16):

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

Then roll back without the migrate step. What must be done before a rollback from N+1 to N holds here too, before the rollback: T61's steps 1 to 3, then T49's steps 1 and 2. T24's note says what the older release does with its data. T63's rollback rules hold if the rollback goes past T63.

The table is empty, so on release 17 and earlier every participant that existed before the rollback, not only those made under N, gets 404 from `GET /budget/status` and a refusal from the sample doorway. Release 18 reads no row, so nothing changes there.

**Forward again after that**, in this order, because release 18 and earlier write the table for as long as they run:

1. Deploy the newest release that has T64's first pull request and not the second. Its lists know the table and its code does not use it. Let its migrate step run, as for any release going forward: with the table made again its lists fit the database, so it passes, and after a rollback past T63 its full pass must run before it serves (T63's note, "A rollback past T63"). This holds only where the database has no other step's tables. **After a rollback from N+1 it always has T49's two (`Ratings`, `DealFeedbacks`), T24's two (`Reports`, `ParticipantBlocks`) and T61's four (`FieldCheckChains`, `FieldCheckTerms`, `FieldTermProposals`, `ListingHolds`), so release 19's step refuses them: do not deploy it. Do step 2 while the older release serves, and step 3 at once; N+1's own migrate step then runs the full pass.** Registration and the Platform's create answer 500 in between.
2. When no older copy runs any more: `DROP TABLE public."ParticipantBudgets";`, by hand, as `dealoware_migrate`.
3. Deploy N+1 or later. The drop's migration is already recorded, so it does not run again, and N+1's migrate step would refuse a table that is in neither of its lists.
