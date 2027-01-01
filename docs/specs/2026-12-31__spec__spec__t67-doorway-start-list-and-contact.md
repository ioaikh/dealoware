# T67 — Task document: a start and a list at the doorway, and the contact of a deal (the engine's part)

| Field | Value |
|-------|-------|
| Step | T67 of the General Plan (Stage 3), its engine part |
| Implements | High Level Specification: **E5.11** (an assistant starts a negotiation and lists its owner's), **E5.6** (what a doorway answer may hold), **E7.1** and **E7.3** (the mark on a start). Constraints it keeps: **E5.8** (a start copies the owner's default strategy), **E3.4** (a repeat is safe), **S7** (the other side learns nothing of how a person acts) |
| Depends on | T12, T16, T22, T28, T62, T63, T64 |
| Status | Built on 31 December 2026 on `claude/t67-doorway` |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only |

## 1. Scope

Two tools more at the assistant doorway, `start_negotiation` and `list_negotiations`, fifteen in all; one member more of `get_negotiation`, `includeContact`; and a few fields more in answers that exist. What a caller sends and gets is in the README, "The Assistant Doorway and Waiting Accepts", and, with examples, in `contracts/platform/v1/README.md`.

Everything is added. No route is new, no public answer changes, `POST /negotiations` stays closed to an assistant key, `formatVersion` stays 1, and there is no migration and no setting.

## 2. The start

The start moved out of the handler of `POST /negotiations` into `Moves/NegotiationStarts.cs`, beside `DealMoves`, unchanged: the same checks and statements in the same order, in one transaction. The route and `Doorway/DoorwayStarts.cs` both call it, each with its origin (its request key, and at the doorway the bot) and its own builder of the answer. The doorway's answer is built and checked against the tool's declared classes before the commit, so a start is never stored with an answer the gateway would refuse; its receipt holds it, so a repeat gets it again.

It is no move: no guard judges it, it is no round, and it is counted once, after it is stored, as its side's first call of the day on the new negotiation. The caller cannot name a strategy, a goal, a time or a party.

## 3. The list

`Negotiations/PartyNegotiationPages.cs` reads one page of a party's negotiations, for `GET /negotiations` and for the doorway. The doorway answers it field by field, with the classes of `get_negotiation` and the listing's name.

## 4. The contact of a deal

`dealContactEmail` has a class of its own, `DealContactEmail`, which only `get_negotiation` declares and which the field policy lets the owner's agent read with the accept's grant alone. `ContactEmail`, `LoginEmail` and `DisplayName` are refused to every assistant as before.

It is given when `ContactRelease`, the rule of the person's own read, gives a verified address, and also: the assistant bot has a row in the negotiation's history or a waiting accept there, and the Platform signed the call. In every other case the answer is the one without the question. It is worked out in each read. No other doorway answer, receipt or log line holds it; the signed deal carries both addresses as before.

## 5. The small additions

`yourIntent` in `get_negotiation`; `ownerRejected` on an open offer of the other side whose accept the reader's owner rejected, for that owner's assistants alone; `negotiationId` in an accept that waits, and in the refusal of a move that names only an offer.

## 6. The mark

`EngineEvent.TakesDoorwayBot` also takes `negotiation-started`. The column is T64's. The member `botId` is on the copy to the assistant's owner alone; the other side's copy is that of any start.

## 7. Tests

| Test | What | Where |
|------|------|-------|
| T67-01, 02, 03, 05 | The rows, events and copies of a start by hand and at the doorway compared; each refusal beside the route's own; the request key; the default strategy and what is not set; the counters | `DoorwayStartTests` |
| T67-04 | The list beside `GET /negotiations`; the owner's no; what neither tool ever holds, in every state | `DoorwayListTests`, `DoorwayPrivacyTests` |
| T67-22 | The mark on a start, recorded and delivered | `DoorwayMoveMarkTests` |
| T67-43 | The contact of a deal: who gets it, when, and where it never is | `DoorwayContactTests` |
| The contract | Examples `35` to `40`, message `01`, and the answers the folder's README shows | `PlatformContractTests` |

CI runs them on SQLite and on PostgreSQL.

## 8. Release and rollback

Nothing runs before the new image. The previous image reads every row the new one writes: it sends a start's mark that the new one recorded, to the same one person, and refuses the two tools as not on its list. Two copies of the two releases can run side by side; a caller should use the two tools only once every copy is the new one.
