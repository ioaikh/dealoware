# T63: default strategies, an operator's note

For the operator of the engine. It covers the platform's default strategies on the admin console, how to find the negotiations that hold a copy of a text the operator wants gone, what T63 adds to the doorway, the one release that carries T22 and T63, the migrate step's lines, a rollback past T63 and the restore test. It follows the T63 task document (`docs/specs/2026-12-25__spec__spec__t63-default-strategies.md`), sections 2.5, 2.13, 2.14, 2.18, 3.7 and 4.3, known limits 1, 3, 7 and 11 of 5.4 and point V of 5.5, and the General Plan's closing rule 6 as the document's section 6 applies it. The README's section "Default Strategies (T63)" describes what persons see; the T22 note (`docs/ops/2026-12-24__devops__ops__t22-assistant-doorway-operator-note.md`) covers the doorway's settings, among them "every accept waits", and its log lines, with what T63 adds to them below.

## The platform's default strategies

From T63 no side of an Open or Paused negotiation is left without a strategy. A side with no copy of its own gets a **default copy**: of the original its person marked as their default, else of the platform's default strategy in use for the negotiation's type. The type comes from the listing's intent: `sale`, `rental`, `service`, `exchange`, or `other` for an intent outside the engine's table (task document 2.4). A platform default holds a name, guidance (`strategyBody`), the rounds at most, accepted terms, "stricter after a deal" and an end time in minutes. It never holds a price, a currency or an accept rule: a copy made from it has its prices not set, so its assistant makes no offer until the person gives them, and every accept its assistant asks for waits for the person (2.8, 2.9).

**The five built-ins.** The migrate step seeds one for each type, in use, where the type has none and the built-in's fixed ID is absent (2.5). A second run inserts nothing; an operator's edit of a built-in stays; a built-in the operator deleted is not put back. The texts are the ones the owner accepted on 25 December 2026 at 18:09 ET (Appendix A of the task document).

| Type | Fixed ID | Name |
|------|----------|------|
| `sale` | `5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101000` | Platform default: a sale |
| `rental` | `5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101100` | Platform default: a rental |
| `service` | `5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101200` | Platform default: a service |
| `exchange` | `5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101300` | Platform default: an exchange |
| `other` | `5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101400` | Platform default: a general trade |

Each built-in: at most 8 rounds, an end time of 20,160 minutes (14 days) from when a copy is made, no accepted terms, not stricter after a deal.

**The page.** Sign in to the admin console as the CoreOwner and open "Default strategies" (in the nav after "Engine settings"). The page lists every row not deleted, by type, the one in use first. Behind it: `/admin/api/platform-defaults`, with the console's version check (`If-Match`; 428 without, 409 when stale) and its two-step delete.

- **Change one**: "Edit" on its row, then "Save". The type cannot be changed: to move a text to another type, add a new row of that type.
- **Add one**: "Add a default strategy". A new row is not in use until it is chosen. The end time is required, from 1 to 525,600 minutes; it can never be "no limit", since it bounds an assistant on a default its person never chose.
- **Choose which is in use**: "Use for its type" on a row not in use. The row it replaces stays, not in use. A choice moves both rows' versions, so copies made from the old row read `changed` from then on.
- **Delete one**: "Delete" on a row not in use, then confirm. The row in use has no Delete, and the API refuses it (409, "This default is in use for its type. Choose another to use first."), so every type always keeps one in use. A delete is a soft delete; copies already made from the row keep its text.
- **At most 100 rows** not deleted: the 101st add is refused (409, "There are the most default strategies allowed. Delete one first.").
- **Refused texts**: a name over 500 characters or guidance over 10,000; an email address, a link or a phone number in the name, the guidance or an accepted term; more than 20 accepted terms.

Every add, change, choice and delete writes an audit row in the same transaction (record type `PlatformDefaultStrategy`; an add is `entity_create`; a choice writes two `entity_edit` rows, one for each row, under one correlation ID; a delete is `entity_delete`). The audit keeps the guidance as its length and SHA-256 only, with the row's version after the change (`EntityVersion`).

**What a change reaches.** Only copies made after it. A copy never changes on its own (task document 2.2): every Open or Paused negotiation that got a copy while a text was in use keeps that text for its life, unless its person edits the copy, attaches a strategy of their own, or detaches the copy (which gives the side a new default copy: its own default if marked by then, else the platform's then in use).

**What the guidance may say.** It reaches every assistant on a copy made while it is in use, through the doorway's `get_strategy`, and any person can read the guidance in use for a type by starting a negotiation of that type with no default of their own and reading their own copy (4.3). So it must hold **nothing the operator would not show to every user**: no price, no person's or company's detail, nothing private. The engine binds every assistant by the copy's guardrails whatever the guidance says: a text cannot loosen a guardrail, but within them it steers the assistant.

## A bad text: finding the negotiations that hold it

A text the operator saved and regrets (a mistake, or a change made by someone who took over the operator's session) stays in every copy made while it was in use (5.4, item 7). Changing it back protects only copies made afterwards. To find the copies that hold it, so that their owners can be asked to replace them:

1. **Find the versions that held the text.** In the audit viewer, filter on record type `PlatformDefaultStrategy` and the row, and find the change that saved the bad text by its time and actor. Take the guidance's SHA-256 from that audit row's "After" (upper-case hex of its UTF-8 bytes). Do not compute it again in a shell: inside quotes a shell changes `$`, backticks, `\` and `!`, so guidance such as "never below $50" would be hashed as another text and match nothing. If the change cannot be found, save the exact text to a file, UTF-8 with no byte order mark and no line end after the last character, and hash the file (`sha256sum < file`, or `Get-FileHash -Algorithm SHA256 file` in PowerShell); compare without regard to case. Each audit row shows the row before and after the change, each with that SHA-256 and the row's version (`EntityVersion`). **Note every version at which a "Before" or an "After" of that row shows the SHA-256**, not only the version the text was saved as: an in-use choice ("Use for its type"), the clear of the row a choice replaces, and an edit that leaves the guidance as it was (only the name, the rounds, the accepted terms, "stricter after a deal" or the end time) each move the row's version and keep its text, so copies made at those versions hold it too. For example, a text added as a new row is saved at version 0, while the row is not in use, so no copy is ever made at version 0; "Use for its type" moves it to version 1 with the same text, and every copy then records version 1. A text that was saved again after another text adds its later versions to the list. A built-in's version 0 is the seed's, which writes no audit row; the "Before" of the built-in's first change shows it. A bad name or accepted term is traced the same way, by the versions whose snapshot shows it.
2. **List the Open and Paused negotiations holding a copy made from those versions.** A copy records the row it was made from and the row's version at that moment (`SourceStrategyId`, `SourceVersion`; `DefaultKind` 2 marks a platform default copy). On the engine's database, with a read-only session, the versions of step 1 in the list:

```sql
SELECT n."Id"            AS negotiation_id,
       n."Status"        AS status,            -- 0 Open, 3 Paused
       a."Id"            AS copy_id,
       a."OwnerParticipantId" AS copy_owner,
       a."SourceVersion" AS made_from_version,
       (a."UpdatedAt" IS NULL) AS never_edited -- true: the person never edited the copy
FROM "AttachedStrategies" a
JOIN "Negotiations" n ON n."Id" = a."TargetId"
WHERE a."TargetKind" = 2                       -- a copy on a negotiation
  AND a."DefaultKind" = 2                      -- made from a platform default
  AND a."DetachedAt" IS NULL                   -- still the side's copy
  AND a."SourceStrategyId" = '<the row''s ID>'
  AND a."SourceVersion" IN (<the versions of step 1>)
  AND n."DeletedAt" IS NULL
  AND n."Status" IN (0, 3)
ORDER BY a."AttachedAt";
```

A copy with `never_edited` false was edited by its person after it was made; its guidance may or may not still hold the text. A copy made by the engine from a built-in with no row read (the fail-safe of 2.3, item 4) records the built-in's fixed ID and version 0, the same as an unedited seeded built-in. The query reads IDs only; telling the owners is outside the engine (T29's notices are not built). It finds only copies that name the row: a person who saved such a copy as a template (T62) holds the text in an original of their own, which keeps no link to the row, and the copies made later from that original (attached, or as that person's own default) are not listed.

## The doorway after T63

T22's note lists the doorway's settings, waits and log lines as T22 left them. T63 adds to them (2.14; point V; the README's "Default Strategies (T63)" and "Refusals and their reasons"):

- **"Every accept waits" off does not release every accept.** When it is turned off at the launch (T46, as T22's note says), an accept still waits on a copy with anything not set (reason `notSet`), and every accept on a platform default copy waits (reason `platformDefault`), whatever the setting and the copy's `acceptNeedsOwner` say, until the person attaches a strategy of their own there. T22's note's list of the owner's own reasons does not name these two.
- **`refused notSet` in the log is not a fault.** It is a place or a counter by an assistant whose person has not yet given the copy's prices or end time. At T63's release every side the full pass fills gets a platform default copy with its prices not set, so expect these lines, repeated from one bot while it keeps trying; the daily call limit and the safety limit bound it, as they bound any refused call.
- **Two changes of what an assistant may do** (point V): it may decline, withdraw and close where `noCopy` refused them before, and on a copy with anything not set; and a detach no longer stops a side's assistant, since it gives the side its default copy. To stop an assistant in one negotiation the person sets the copy's end time a moment ahead, or switches the assistant off on the Platform.

## The release: T22 and T63 together

**One release carries both.** At acceptance, on 25 December 2026 at 11:54 ET, the owner chose to release T22 and T63 together, after T63 closes ("Together (Recommended)", point P of the task document). T22 closed on 25 December 2026 and is not released. The live service runs release 17 (`8a7b3cc`), which has neither.

**Never T22 alone.** Beside not-set copies, a release with T22's doorway that does not know T63 reads a not-set price as "no limit": its guard would let an assistant on such a copy offer any amount, which the other side can accept by hand, and "every accept waits" holds only the assistant's own accepts (2.18; 5.4, item 3). Releasing both at once removes the gap: a rollback past both brings back the stub doorway, which changes nothing. If T22 has gone out alone all the same, then, while any assistant key is live, before T63's migrate step and before any rollback past T63: revoke every assistant key or have the Platform switch every assistant off, and turn "every accept waits" on, until a release that knows not-set copies serves alone. Until T25 sets the Platform's identity on the live service, it has no assistant key (T22 2.15).

**Before the release.**

- The owner's recorded OK on this release (task document section 7, "Order"; point P).
- A release with the admin console on needs a passing restore test no older than 35 days.
- Run T63's migrate step only while no outside user exists (the hosted service holds test data only until the invite beta), or after the previous release's tasks have stopped. The migrate step records `parameters-needed` for the default copies it makes, and a delivery pass of the previous release, if it holds the delivery lease, would send them to both parties: release 17 sends every negotiation event to both (2.18; 5.4, item 11).
- A detach by the previous release leaves that side with no copy on a negotiation already marked as given its defaults: one T63 started, or one T63's migrate step or the engine's run gave its defaults. The engine's run reads unmarked negotiations only, so the side keeps T22's fallback (`noCopy`, `noStrategy`) until the next release's migrate step (5.4, item 1). Running the migrate step only after the previous release's tasks have stopped, or running it again then (a run again is safe, and its full pass reads every Open or Paused negotiation), closes the gap.
- Migration 27 only adds (3.7), so the previous release still runs on the migrated database.

**The migrate step's lines**, in the order it prints them (each a count only; a fault prints its type only and stops the step with exit 1, and a run again is safe):

| Line | What it says | At T63's first run |
|------|--------------|--------------------|
| `Database migrations applied.` | Migration 27 applied | — |
| `Search text refilled: Listings=n, StaleLeft=m, StaleNew=k, SizesStale=s` | T11's refill, as before | As before |
| `Platform default strategies seeded: Inserted=n` | The built-ins inserted where a type had none (fault: `Platform default seed failed: <type>`) | `Inserted=5`; 0 on any later run |
| `Strategy copies filled: Negotiations=n, Copies=m` and `Strategy end times converted: Originals=n, Clamped=m` | T62's fill and conversion, as before (fault: `Strategy copy fill failed: <type>`) | As before |
| `Strategy defaults given: Negotiations=n, Copies=m` | The full pass: every Open or Paused negotiation held (`n`), and the default copies made for the sides with no copy (`m`) (fault: `Strategy defaults fill failed: <type>`) | `n` the Open and Paused negotiations; `m` one for each side without a copy |

Then the PostgreSQL grants, as before. The full pass also clears a stale "not set" mark beside a value that an earlier release's edit wrote, and sets that copy's `UpdatedAt` to the pass's time (not its version); that count is not printed (2.13). At T63's release nobody has marked a default, so each side the pass fills gets a platform default copy with its prices not set.

**While it serves.** The engine's run, at its start and every 5 minutes (off with `DEALOWARE_STRATEGY_FILL_DISABLED=true`; the migrate step is not affected), seeds a missing built-in and gives defaults to the negotiations an earlier release started. It logs the same lines at Information only when it did something; errors: `Platform default seed failed: <type>`, `Strategy copy fill failed: <type>` and the run's summary `Strategy copy fill: <n> negotiations failed (<types>)`. A negotiation that faults is skipped and tried again on the next run.

## A rollback past T63

What the previous release gets wrong on T63's rows (2.18):

- It reads a not-set price as "no limit" (above): with T22 in it and an assistant key live, an assistant on such a copy could offer any amount. A platform default copy still holds "accepts need the owner", which the person cannot clear while T63 serves, so its accepts still wait, unless the person clears the flag through the previous release's own edit.
- It sends `parameters-needed` to both parties: an event recorded but not yet expanded into its deliveries at the rollback would tell the other side that a side's prices are not set (5.4, item 11).
- Its detach leaves a side with no copy and its start makes no default; T22's fallback (`noCopy`, `noStrategy`) applies there until the next release's migrate step fills them.
- It reads a platform default copy's `copiedFrom.state` as `deleted`; its waiting accepts list no word for the reasons `notSet` and `platformDefault`; a template it saves from a not-set copy gets "no limit" price defaults the person never chose.

**Before such a rollback:**

1. If T22 went out alone at any time: revoke every assistant key or have the Platform switch every assistant off, and turn "every accept waits" on (above).
2. Stop every outside write: no call with a participant key, a bot key (`full` or `assistant`), a token of either, or the Platform's pass may reach the engine. A start or a detach made with a participant key, a `full` bot key, a token of either or a pass can record `parameters-needed`; the console's changes record no `parameters-needed` (a console close, expiry or offer cancel records its own event, which goes to both parties under either release), but may be stopped too. Keep them stopped until the previous release serves alone. Keep at least one engine task running with event delivery on (`DEALOWARE_EVENT_DELIVERY_DISABLED` not `true`), since its delivery pass does the next step.
3. Wait until the delivery pass has expanded every recorded event into its deliveries. On the engine's database:

```sql
SELECT COUNT(*) AS not_expanded FROM "EngineEvents" WHERE "ExpandedAt" IS NULL;
```

   Roll back only when it reads 0, and read it again just before the rollback starts. The engine's own passes (an expiry, the pause limit) and console changes still record events, which the delivery pass expands within moments: wait for 0 again. If the count keeps rising, see which types are waiting:

```sql
SELECT "Type", COUNT(*) AS not_expanded FROM "EngineEvents" WHERE "ExpandedAt" IS NULL GROUP BY "Type";
```

   Only `negotiation-expiring`, `negotiation-expired`, `negotiation-closed` and `offer-cancelled` come from the engine's passes and the console. A `parameters-needed` can also come from the engine's own fill, on an Open or Paused negotiation an earlier release started; it then logs `Strategy defaults given: Negotiations=n, Copies=m`. Any other type means an outside write got through: find it, stop it and wait again. Deliveries already expanded are kept per recipient, so the previous release sends a `parameters-needed` only to its owner.
4. Roll back skipping the migrate step, as for T13 to T22: the previous release's migrate step refuses a database that holds a migration it does not know (2.18).

After the rollback, the next release with T63 fills every side the previous release left without a copy in its migrate step's full pass, before it serves (2.13).

## The restore test

The restore test's database check keeps comparing T63's columns, with one exception (3.7; the owner's answer of 25 December 2026, 17:48 ET):

- `Negotiations.StrategyDefaultsGiven` is not hashed: the fill sets it without moving the negotiation's `UpdatedAt`, as T62's marker.
- `AttachedStrategies.NotSet` stays hashed: the full pass's clear of a stale mark sets the copy's `UpdatedAt`, so a copy cleared after a backup's cutoff is left out of the live side's known records, as any copy changed after the cutoff is.
- The new tables follow the usual rules: `PlatformDefaultStrategies` is judged changed by `UpdatedAt` and `DeletedAt`, `ParticipantDefaultChoices` by `UpdatedAt`, and `NegotiationSideGoals` is written once by the start and never changed.
