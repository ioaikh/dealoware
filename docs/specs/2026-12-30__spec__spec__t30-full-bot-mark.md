# T30 — Task document: the full bot's mark on events (the engine's part)

| Field | Value |
|-------|-------|
| Step | T30 of the General Plan (Stage 3), its engine part |
| Implements | High Level Specification: **E7.1** (the events), **E7.3** (who reads what of them). Constraints it keeps: **S7** and **E7.3** (the other side learns nothing of how a person acts), **S6** and **E7.2** (no new power for a bot, no new route) |
| Depends on | T17, T20, T22, T64 |
| Status | Written and built on 30 December 2026 on `claude/t30c-bot-marks` |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only |

## 1. Scope

T64 marks a move made at the assistant doorway with the assistant bot that made it. This step does the same for a `full` bot, so that a person can see what their bot did and what they did themselves. What a receiver sees is in the README, "The bot's mark", and in `contracts/platform/v1/README.md`.

Not here: any read or list of marks, a change to message addresses, a fill of old events.

## 2. What is stored

Migration 36 only adds: `EngineEvents.FullBotId`, nullable, with no default, index or constraint. Like `DoorwayBotId` it is an ID and not a foreign key.

## 3. Who sets it

`EngineEventLog.Stage`, the one place where a request's events are staged, asks `IAskingFullBot` who is asking, and `EngineEvent.NoteFullBot` keeps the bot only if all of this holds:

1. The caller the request's check found used a `full` bot's key or a token made from one. A participant key, its token, a pass, an assistant bot, the console and work with no request answer nothing.
2. The event's actor is that caller's participant. So what the engine or the operator does inside a bot's request (an expiry found on a read, a listing put on hold) has no mark.
3. The type is one of the twelve of `EngineEvent.TakesFullBot`: the six moves, `negotiation-started`, `listing-completed`, `listing-reopened`, `listing-removed`, `approval-answered`, `deal-feedback`.
4. The event names no assistant bot.

An event that does not take the mark is recorded without it; nothing is refused, since one request records several events.

`approval-needed` takes T64's `DoorwayBotId`, the assistant that asked, so seven types take that mark and not six. `EngineEvent.IsMove` is still the six.

Events written past the log (the console's, the expiry's, the pause limit's, an offer's cancel by another accept) are the engine's, the operator's or ones that follow, and take no mark.

## 4. Who reads it

`EventMessages.Build` writes `fullBotId` right after `by`, only where `by` is `you`. The other side's copy is byte for byte the copy of the same act by hand. `formatVersion` stays 1. The admin console and the signed deal do not show it.

## 5. The database check

`EngineEvents` is compared with its new column. A copy restored to a moment before migration 36 has one column fewer, and every row of the table then differs: a restore test after this release needs a cutoff after it.

## 6. Tests

| Test | What | Where |
|------|------|-------|
| T30-29 | Which events take the mark, over every type and reason; who counts as the asking bot; by key and by token through every marked type, to the Platform and to a proved address, with the other side's copy compared byte for byte; none by hand, by pass, by an assistant, by a background task or from the console | `FullBotMarkTests` |
| T30-29 | The migration, T28's rows and the previous release's insert, down and up | `FullBotMarkMigrationTests` |
| T30-29 | Examples `19` and `20` of `contracts/platform/v1/messages/`, byte for byte and as really sent | `PlatformContractTests` |

CI runs the first two on SQLite and on PostgreSQL. T64-01, T64-03 and T64-04 (`DoorwayMoveMarkTests`), T22-37 (`DoorwayEndToEndTests`) and `EventPrivacyTests` said that `approval-needed` has no mark; they now expect its assistant. T20-21 (`VerifiedEmailRuleTests`) said that no stored event holds a bot's ID before an accept; it now allows the owner's own full bot, once, in the row of what that bot did and in the owner's own copy of its message, and reads both sides' messages for anything more.

## 7. Release and rollback

The migration runs before the new image. The previous image works on the new schema: it neither writes nor sends the member, so what bots did in that time stays unmarked, and nothing else is lost. Its migrate step refuses a migration it does not know, so a rollback skips that step.
