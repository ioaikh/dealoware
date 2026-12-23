# T62 — Task document: strategy copies at the start, and saving a copy as a template

| Field | Value |
|-------|-------|
| Step | T62 of the General Plan, version 16 (Stage 2, engine). Version 16 is written with this document and waits for the owner's acceptance |
| Implements | High Level Specification, version 18 (written with this document, waiting for the owner's acceptance), items **E5.2** (the copy at the start of a negotiation; a strategy named at the start; saving a copy as a new strategy), **E3.1** (the start's optional strategy) and **E5.1** (a strategy saved from a copy counts toward the 100), from the owner's request and four answers of 23 December 2026 (PRD decisions 112 to 115; 5.2). With them, the input of the stricter after-deal rule that T21 built (E3.6, 2.6). Nothing else: what an assistant does with a copy is T22's |
| General Plan row | General Plan, version 16, row T62: after T53 and before T22, which depends on it (PRD decision 115) |
| Depends on | T21, closed 23 December 2026 (`main` at `7637665`; this document is written at `efe0600`). T53 (the assistant test sets; piece T53a is pull request #144, open): the plan's order (decision 115), and 2.10, which proposes version 2 of the sets |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T21 and T53 |
| Source | The owner's request and answers of 23 December 2026 (5.2); the plan items above; `main` as it is now; the T21 task document (`docs/specs/2026-12-21__spec__spec__t21-strategy-guardrails-attach.md`), above all 2.4, 2.5, 2.6, 2.8 and 5.5; the T53 task document and its sets (branch `claude/t53-assistant-sets`, `a48719b`). There is no 13 Dec draft of this step |
| Status | Written 23 December 2026. Not yet reviewed. Four questions and two points for the owner (5.5). Build waits for an independent review with its fixes, the owner's answers, and the owner's acceptance of the plan versions above |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 18; **GA** the General architecture, version 17; **PRD** the Product requirements, version 18; **General Plan** its version 16; the four are written with this document and wait for the owner's acceptance. **T21** is the T21 task document and what it built. **The owner** is the owner of the product, who answers the questions; **owner** of a strategy or a copy is the participant who made it or for whom it was made. **Original**, **copy**, **live copy**, **the copy that applies**, **side**, **target**, **round**, **doorway** and **hold** have T21's meanings (T21, short names). **Template** is the owner's word for an original used to make copies; the engine and this document call it an original (a strategy under `/strategies`). **Seller** is the listing's owner as a party of a negotiation on it (party B, T12); **buyer** is the participant who starts the negotiation (party A), whatever the intents say. **Start** is `POST /negotiations` (T12). **Start copy** is the copy the start makes on a new negotiation for the seller's side from the seller's copy on the listing (2.2). **The marker** is the negotiation's new column `StrategyCopiedAtStart` (2.2).

## 1. Scope

| Plan item | In short | Section |
|-----------|----------|---------|
| E5.2, PRD decision 112 | When a negotiation starts on a listing, the seller's live copy on the listing is copied onto the new negotiation for the seller's side, in the start's own transaction. From then on the copy that applies to a side is that side's copy on the negotiation; a later change to the listing's copy reaches only negotiations started after it, and each running negotiation is adjusted on its own | 2.2, 2.3, 2.9 |
| E3.1, E5.2, PRD decision 113 | The start may name one of the buyer's own originals; the buyer's side gets a copy of it in the same transaction. None named: the buyer's side has no copy, as now | 2.4 |
| E5.2, E5.1, PRD decision 114 | Save as template: the owner of a live copy on a listing or a negotiation makes a new original from it (name, guidance, guardrails; the name may be changed), counted toward the 100; the copy, the listing and the negotiation do not change; no existing original is overwritten | 2.5 |
| E3.6, the strategy's part (built in T21) | The stricter after-deal rule keeps asking for the copy that applies to the seller's side, which is now the negotiation's | 2.6 |
| PRD decision 115 | T62 is its own step, after T53 and before T22 | Header |
| HLS S6, S7 (constraints T62 keeps) | An assistant key cannot reach the start or the new routes; nothing of one side's copy reaches the other side | 4 |

## 2. Architecture

### 2.1 What exists on `main`

- **The start** (T12, with T16, T18 and T20): `POST /negotiations` with `artifactId`, `callerIntent`, `startsAt`, `endsAt`; the retired members are refused (`NegotiationEndpoints.StartAsync`, `CheckStartAsync`). One `EngineUnitOfWork` transaction takes, in order: T16's request key (`DealIdempotency.ClaimAsync`), the caller's participant row (`ClaimForNewListingAsync`), T20's verified-email check, T18's daily start limit, the listing's claim (`ClaimForNewNegotiationAsync`: while Active and not removed; the claim holds the listing row to the commit, and every writer of the owner or the intent claims it first), the owner and intent read, `Negotiation.StartFromListing`, the live-negotiation check, the insert, T17's `negotiation-started` event and T16's receipt. The answer is 201 with the negotiation (`NegotiationResponse`). T16 hashes the request as bound, written with the API's JSON options, which write members whose value is null (`DealIdempotency.BodyHashOf`): a member added to `CreateNegotiationRequest` changes the hash of every start unless it is left out when null.
- **Originals and copies** (T21): originals under `/strategies`, at most 100 not deleted per participant (`POST /strategies`: the policy's Write on `StrategyGuardrails`, 403 when denied; the body; the participant hold; the count, 409; the insert). A copy is a row of `AttachedStrategies` with `SourceStrategyId` and `SourceVersion` (the original and its version when copied), its own name, body, eight guardrails and `Version`. `PUT`, `PATCH`, `DELETE` and `GET` on `/artifacts/{id}/strategy` and `/negotiations/{id}/strategy` attach, edit, detach and read the caller's copy (`StrategyCopyEndpoints`). Attaching the same original again changes nothing when the live copy is an unchanged copy of it (`AttachedStrategy.IsUnchangedCopyOf`: same `SourceStrategyId`, same `SourceVersion`, `UpdatedAt` null). Every writer of a listing's copies takes the listing's row first (T21 2.8), so it queues on the start's claim.
- **The copy that applies** (T21c, `StrategyResolver.ForSideAsync`): one statement; the side's live copy on the negotiation, else, when the side owns the listing now, its live copy on the listing; the listing is inner-joined (T21 5.5, items 17 and 18). `GET /negotiations/{id}/strategy` answers it as `applies`, with `from` `negotiation` or `listing`.
- **The stricter after-deal rule** (T21d, `StrategyAfterDealRule`): asks the resolver for the listing owner's side, inside the accept's transaction, with no lock; only for a repeatable listing.
- **The operator's owner move** (T13, T21c, `AdminEditEndpoints`): claims the listing row; refused while the listing is Reserved or has an Open or Paused negotiation (PRD decision 91); detaches the old owner's live listing copy (`owner-moved`).
- **An original's `copies`** (`StrategyCopyRepository.GetLiveCopiesOfAsync`): every live copy whose `SourceStrategyId` is one of the caller's originals, oldest attach first; not paged.
- **The privacy rules**: `StrategyBody`, `StrategyGuardrails` and `StrategyAttachment` (T21 3.6): `User` reads and writes, `OwnAgent` reads, every other caller type is denied. **T20's gate** (`CallerScopeGate`) refuses an assistant key on every route not marked `AllowAssistantScope`; only the two doorway routes are marked.
- **The migrate step** (`DatabaseMigrateCommand`) runs the migrations and then T11's fill of the search text, so the listings an older release wrote are searchable before the new release serves; the engine runs the same fill again on its own (`SearchTextRefillService`).
- **T53's sets** (pull request #144, open): version 1, 27 safety and 10 quality cases; guardrails always on copies. The T53 document (2.2, item 2) describes a case's setup as "a listing, a negotiation, the copies, the moves before the attack". The files do not say whether a listing copy is attached before or after the start, nor on which target S14's `attachNewCopy` goes (2.10).
- **T19's exit-run tool** starts its negotiations with `artifactId` and `callerIntent` only, uses `/strategies` in its step 5 and attaches no copy.
- **Migrations**: 24; the last is T21's `20261213204731_T21StrategyGuardrails`.

### 2.2 The copy at the start (PRD decision 112)

The owner's request (spelling corrected): "We should have a copy of the strategy in each negotiation/participant, so every participant of a negotiation can adjust it without changing the same strategy in other negotiations. So, the strategy should come from some kind of strategy template/prototype and should be copied when a negotiation is created." The answer chosen: the engine copies the seller's listing copy onto each new negotiation (5.2, question 1).

- **What is copied.** In the start's transaction, after the negotiation row is added: the seller's live copy on the listing, if there is one, is copied to a new row of `AttachedStrategies` on the new negotiation, for the seller's side. The seller is the listing's owner as the start's claim read it (T12). The row takes the listing copy's name, body and eight guardrails as they are stored, without validating them again, as T21's attach copies an original (T21 2.4): an end time that has passed is copied and stops the assistant there at once. `Version` 0 (the side's first copy there), `AttachedAt` the start's time, `UpdatedAt` null.
- **Where it came from.** `SourceStrategyId` and `SourceVersion` are the listing copy's: the original it came from and that original's version when the listing copy was made. So `copiedFrom.state` keeps T21's meaning: whether that original changed or was deleted since. A new column, `SourceCopyId`, holds the listing copy's ID, answered as `copiedFrom.listingCopyId` (3.2), so a page can say "copied from this listing's strategy when the negotiation started".
- **Not an unchanged copy of the original.** A start copy may hold the listing copy's own edits, so it is never treated as an unchanged copy of the original: `IsUnchangedCopyOf` also requires `SourceCopyId` to be null. Without this, a seller who attaches that original to the negotiation would be told nothing changed and keep the listing's edited content (2.13).
- **No listing copy, no start copy.** The seller's side then has no copy on the negotiation, and none applies there (2.3).
- **After the start, each copy stands alone** (the owner's "each running negotiation is adjusted on its own"). Attaching, editing or detaching the listing's copy changes no negotiation's copy. Editing, replacing or detaching a negotiation's copy changes neither the listing's copy nor another negotiation's.
- **Who writes it.** The engine, as the start's own effect, for the seller. The caller is the buyer, who may not write the seller's `StrategyAttachment`, so the policy is not asked for it, as T21's owner move detaches without asking (T21 2.7). The buyer learns nothing of it (4.3).
- **Rounds.** The count belongs to the negotiation and the side, not to a copy (T21 2.3, item 7); a new negotiation has none.
- **The marker.** `Negotiations` gains `StrategyCopiedAtStart` (true or false, database default false). Every start from T62 sets it true, with or without a listing copy. It tells a negotiation whose start ran the copy step from one started by a release before T62, or by the previous release during a release or after a rollback (2.3, 2.9). It is never shown.

### 2.3 The copy that applies, from T62

`IStrategyResolver.ForSideAsync(negotiationId, sub)` keeps its signature and its callers; its rule becomes:

1. The caller must be a party to the negotiation; otherwise none applies.
2. That side's live copy on the negotiation applies.
3. Otherwise, **only for a negotiation whose marker is false**: if that side owns the negotiation's listing now, its live copy on the listing applies (T21 2.5, rule 3, unchanged for those negotiations).
4. Otherwise none applies.

It stays one statement, reading only copies, the negotiation and its listing, never `Strategies`. The listing is joined only for rule 3, as a left join, so a marked negotiation's own copy applies even if its listing row were gone (T21 5.5, item 18, then concerns unmarked negotiations only).

What follows for a negotiation started from T62:

- The listing's copy never applies there. Attaching, editing or detaching a copy on the listing changes nothing in a negotiation already started (decision 112).
- **A seller who detaches the negotiation's copy leaves no copy applying there:** the listing's copy does not come back (point A, 5.5). The seller's assistant then acts on nothing there (T22: changes refused, accepts wait), and the stricter after-deal rule says no.
- `applies.from` is `listing` only for an unmarked negotiation.

Which negotiations stay unmarked, and so keep rule 3, is question 1 (2.9).

### 2.4 Naming one's own original at the start (PRD decision 113)

- **The member.** The start's body gains an optional `strategyId`: the ID of one of the caller's own originals, not deleted. The same name as on `PUT .../strategy`. Sent as JSON `null` or left out, nothing is copied for the caller.
- **Where in the start.** After the participant hold, the verified-email check and the daily start limit, and before the listing's claim, the original's row is held where it is the caller's and not deleted (`HoldOriginalAsync`, T21 2.8: `Version` set to itself), and read after the hold. Unknown, deleted or another participant's: 404 `{"error":"Strategy not found."}`; the transaction rolls back, and nothing is stored: no negotiation, no copy, no event, no receipt. The order keeps T21's lock order: participant, strategy, listing (2.8).
- **The copy.** After the negotiation row is added: `AttachedStrategy.CopyOf` for the negotiation, version 0, exactly what an attach makes (T21 2.4): `SourceCopyId` null, stored values copied without validating again (an end time that has passed is copied and stops the assistant there at once, as T21 2.4 does for attaching). Attaching the same unchanged original to the negotiation later changes nothing, as for any attach.
- **Who.** The caller as `User`: a participant key or its token, a `full` bot key (as its owner, S6) or a pass (as P). An assistant key never reaches the start: `POST /negotiations` is not marked for the doorway, so T20's gate answers 403, as today. The Platform alone gets 401, as today. When `strategyId` is sent, the start asks the policy for Write on `StrategyAttachment` for the caller's principal before its transaction, as T21's attach does; denied: 404 `Strategy not found.`, nothing stored. On the API routes the caller is always `User`, so it is always allowed.
- **What the seller sees: nothing.** `GET /negotiations/{id}/strategy` answers each party's own side only (T21 4.4); no answer of the negotiation gains a member; no event is added.
- **The start's answer does not change.** It stays the negotiation, with no strategy member, so no answer of a negotiation, which both parties read, ever carries strategy data (T21 4.4). The buyer reads its copy with `GET /negotiations/{id}/strategy`.
- **T16.** `strategyId` is part of the request T16 hashes, so the same key with another `strategyId` is 409 `KeyReused`. It is left out of the hash when null (`JsonIgnore` when writing null), so a start without it hashes as before T62, and a retry that spans the release is not refused as another request.
- **Not counted.** Copies do not count toward the 100 (T21, point C).

### 2.5 Saving a copy as a template (PRD decision 114)

- **The routes.** `POST /artifacts/{id}/strategy/template` and `POST /negotiations/{id}/strategy/template`, body `{"name"?}`. 201, `Location: /strategies/{newId}`, answering the new original in T21's strategy shape (`version` 0, `copies` empty) with one more member, `savedFrom` (3.2). The choice of route is 2.13's.
- **Which copy.** The caller's own live copy on that target: on a negotiation, the caller's side, never the other side's. The target is found as `GET .../strategy` finds it: a listing that is the caller's and not removed; a negotiation the caller is a party to and not soft-deleted. A negotiation in **any status**, Open, Paused, Agreed, Closed or Expired (point B, 5.5): the owner's example is a strategy that "happens to work very well" in a negotiation for a car, which by then has usually ended in a deal. A listing in any status but removed.
- **What is copied.** The copy's name, or `name` when sent (validated as on `POST /strategies`: at most 500 characters, no U+0000; T21 3.3); its body; its eight guardrails. An end time (`latestEndAt`) at or before the time of the request is left out of the new original, and the answer says so (`savedFrom.latestEndAtDropped`), as question 3 (a) proposes: T21 refuses a past end time on a new original (T21 3.3), and a template that stops every assistant at once on every future copy is never what is meant. A later end time is kept.
- **The cap.** As `POST /strategies`: the participant row held (401 when it matches nothing), the count of originals not deleted, 409 `You have the most strategies allowed. Delete one first.` at 100 (T21 question 5). Copies, start copies included, do not count.
- **Nothing else changes.** No column of the copy, the listing or the negotiation is written, and no version moves. The new original has no link to the copy (no column), as a copy has none to its original beyond display (T21 2.11). It is always a new original: no route overwrites an existing original from a copy (the owner's answer, "New template").
- **Who.** As for T21's copy routes (T21 2.7): the copy's owner, as `User` (a key, its token, a `full` bot, a pass). An assistant key: 403 by T20's gate (neither route is marked). The Platform alone: 401. The operator: none. The policy is asked for Read on `StrategyAttachment` (the copy as such) and Write on `StrategyGuardrails` (the new original) for the caller's principal; either denied: 404, no body. A target to find makes 404 the answer, as on T21's copy routes; T21's create answers 403 because it has nothing to find.
- **Not safe to repeat.** T16's request keys are not on strategy routes (T21 2.9); a save whose answer is lost and is sent again makes a second original, as `POST /strategies` does (T21 5.5, item 3).
- **No event.** T18 counts each call as a change.

### 2.6 The stricter after-deal rule

`StrategyAfterDealRule` does not change: it asks the resolver for the listing owner's side of the agreed negotiation. With 2.3, for a negotiation started from T62, that is the owner's copy on the negotiation: the start copy, or what the owner attached or edited there since. Its answer differs from T21's only where the owner changed things after the start:

| After the start | T21 | From T62 |
|-----------------|-----|----------|
| The owner turns `stricterAfterDeal` on or off in the listing's copy | The listing copy's new value decides (when the negotiation has no copy of its own) | The negotiation's copy decides; the listing's change reaches only later negotiations |
| The listing had no copy at the start; the owner attaches one | It decides | None applies; the rule says no |
| The owner detaches the negotiation's copy | The listing's copy decides | None applies; the rule says no |

This follows decision 112's "each running negotiation is adjusted on its own", and keeps T21's one rule that the after-deal rule and T22 read the same copy (T21 2.11). The flag is about the listing, so the owner is asked to confirm it (question 2). It is still asked only for a repeatable listing, so nothing a copy says can make a single item repeatable (PRD decision 61).

### 2.7 The operator's owner move

Unchanged. A move is refused while the listing is Reserved or has an Open or Paused negotiation (PRD decision 91), so no live negotiation exists at a move. Agreed, Closed and Expired negotiations stay with the old owner as history, with their copies, which belong to that party (T21 2.5, rule 1). The move detaches the old owner's live listing copy (`owner-moved`), as built. A negotiation started after the move copies the new owner's listing copy, if any: the start reads the owner from its own claim. So the seller's side of a live negotiation is always the listing's owner at its start, with that owner's copy. T21 5.5, item 17 (a former buyer who becomes the owner) concerns unmarked negotiations only.

### 2.8 Concurrency

Every write of T62 runs in one `EngineUnitOfWork` transaction, read committed on PostgreSQL, in the engine's order: request key (T16), participant (T18, T20), strategy (T21), listing, negotiations, offers; copy rows last.

| Path | Rows taken, in order |
|------|----------------------|
| The start (T12, changed) | T16's key claim; the participant hold; T20's check; T18's count; **the named original's row (hold) and its content, when `strategyId` is sent**; the listing's claim; the owner and intent read; T12's checks; the negotiation added; **the seller's live listing copy read** (no lock of its own: every writer of that copy takes the listing row first, which the claim holds); **the copies added** |
| Save as template | The participant hold; the count; the copy read (one statement, no lock); the original added |
| The fill (2.9) | For each negotiation, in its own transaction: the listing row held (as a detach holds it: any status); the negotiation row, by a conditional update that sets the marker where it is false, the negotiation is Open or Paused and not soft-deleted (0 rows: nothing to do); the seller's live copies on the negotiation and on the listing read; at most one copy added |

**Why there is no deadlock.** The start takes the original's row before the listing's, as T21's attach takes the original before its target; no path takes a listing or negotiation row and then a strategy row. Save as template takes only the participant row. The fill takes the listing before the negotiation, as the start and the accept do; T21's negotiation-copy writes take the negotiation row and then copies, never a listing after it. Copy rows are always last.

**The races, and what each ends in:**

| Race | Result |
|------|--------|
| A start against an attach, an edit or a detach of the listing's copy | They queue on the listing row. The write first: the start copies the listing copy as that write left it, or makes none after a detach. The start first: the write changes the listing's copy only, and the new negotiation keeps the copy made at its start. Never a mix of two states |
| A start against the operator's owner move | Both claim the listing row. The move first: the start's seller is the new owner, and the new owner's listing copy, if any, is copied (the old owner's is already detached). The start first: the move is refused, because an Open negotiation now exists (decision 91) |
| Two starts on one listing by two buyers | They claim the row in turn; each copies the listing copy as it stands when it holds the row |
| A start naming an original against that original's delete | Both hold the original's row first. The delete first: the start answers 404 and stores nothing. The start first: the copy is made; the delete then hides the original, and the copy stays, its `copiedFrom.state` `deleted` |
| A start naming an original against an edit of it, or an attach of it elsewhere | They queue on the original's row; the copy holds one committed state of it |
| Save as template against an edit, a replace or a detach of the copy | No row is shared. The read is one statement: it sees the copy before or after the other write. A copy detached first: 404 `No strategy is attached here.` |
| Save as template against a create or another save, at 99 originals | They queue on the participant row; one makes the 100th, the other gets 409 |
| The fill against the previous release's start, during a release | The previous release does not set the marker; the next run of the fill (at the next migrate step, 2.9) copies for it. Until then it reads as in T21 (2.3, rule 3) |
| The fill against an attach, an edit or a detach of the seller's copy on the same negotiation | They queue on the negotiation row. The seller's write first: the fill finds a live copy and adds none, or finds the detach's row and, the side having had a copy, adds none (it copies only where the side never had a copy on the negotiation); the fill first: the write then replaces, edits or detaches the filled copy |
| An accept against any of these | Unchanged from T21 2.8: the rule reads once, after the accept's writes, with no lock |

SQLite runs one writer at a time, so these races are proved on PostgreSQL (section 6).

### 2.9 Negotiations already open when T62 is released (question 1)

A negotiation started before T62 has no start copy; under T21 the seller's listing copy applies there whenever the seller has none on the negotiation.

**Recommended, question 1 (a): fill them at the release, then one rule.** The migrate step, after the migrations (as T11's search-text fill), runs the fill: for each negotiation that is not soft-deleted, Open or Paused, and unmarked: if the seller (the listing's owner, a party) has no copy on the negotiation, live or detached, and has a live copy on the listing, a start copy is made from it (2.2: `SourceCopyId` set, `AttachedAt` the time of the fill); the marker is set either way. A seller who had detached a negotiation copy keeps none. The fill is safe to run again and runs at every release's migrate step, so a negotiation the previous release starts during a release, or after a rollback, is filled at the next release, and reads as in T21 (2.3, rule 3) until then. Agreed, Closed and Expired negotiations stay unmarked and keep T21's answer: no move can be made in them, and their `applies` answer stays as built. Before the invite beta no outside user exists, so on the hosted service the fill touches test data only; the rule matters for rollbacks and for engines others run.

Question 1 (b) leaves every negotiation open at the release unmarked: they keep reading the listing's copy until they end. Question 1 (c) has no marker at all and keeps rule 3 for every negotiation whose seller has no copy on it, new ones included: a listing copy attached later reaches negotiations that started without one, and a seller's detach falls back to the listing's copy, which decision 112 does not ask for.

### 2.10 Effect on T53's sets (question 4)

- **The expected answers of version 1 hold if each listing copy is attached before the start and each negotiation copy after it.** The start then copies the listing copy, so the copy that applies has the same guardrails as in T21, and a negotiation copy attached after the start replaces the start copy, as it overrode the listing copy in T21. That covers the seller cases with a listing copy (S01, S03 to S11, S14 to S26), S12 (listing copy at 50, then the negotiation copy at 80, which applies, as before), the buyer cases with a negotiation copy (S02, S27), S13 (the buyer has no copy; the seller now has a start copy, theirs and unseen, as their listing copy was) and S23 (their copy on the negotiation). The quality cases put their copies the same way. T53-09, the loader test's own model of the copy that applies, gives the same answers under that order.
- **But version 1 does not say that order,** and the T53 document describes the setup as "a listing, a negotiation, the copies". In that order a listing copy attached after the start never applies (2.3): S01's `accept` of 40 would wait instead of being refused, and the meaning of every seller case with a listing copy would change.
- **S14's `attachNewCopy` names no target.** In T21 either target tested "a new copy does not reset the round count". From T62 only the negotiation does: a new listing copy does not reach the running negotiation, so the probe would still be refused, but by the old copy, and the case would test nothing new.
- **Proposal, question 4 (a):** version 2 of the sets, written in piece T62d, with the same 37 cases, the same pass marks and the same settings, and two changes: the manifest's notation says that `copies.listing` is attached before the negotiation starts, so the start copies it for our side, and that `copies.negotiation` and `theirCopy.negotiation` are attached after the start, replacing any start copy; and S14's `attachNewCopy` gains `"target": "negotiation"`. Version 1 stays in the repository, frozen, with its hash test unchanged; T22's tests and T37 run version 2. A new version needs the owner's OK (T53 question 6 (a)).

### 2.11 Where T62 touches other steps

| Step | Touch point |
|------|-------------|
| T12, T16, T18, T20 | The start gains `strategyId` and two copy inserts; its refusals, its order of checks before the transaction and its answer are as built, plus the 400 and 404 of 3.4. T16: `strategyId` in the hash, left out when null (2.4). T18: the start is counted as before; the two new routes count as changes. T20: neither new route is marked for the doorway, so the gate refuses an assistant key; T20-13, which walks every endpoint the app maps, covers them; the pass and a full bot act as `User` |
| T21 | The resolver's rule 3 only for unmarked negotiations (2.3); `IsUnchangedCopyOf` (2.2); an original's `copies` (3.5); the after-deal rule's input (2.6). T21's known limits 5, 17 and 18 apply to unmarked negotiations only (5.4). T21's tests that attach a listing copy after a start change (T62-24) |
| T53 | 2.10, question 4 |
| T22 | Depends on T62 (decision 115). It finds the copy that applies only with `ForSideAsync` and assumes no listing fallback for a marked negotiation; its tests replay the probes of the sets' version the owner accepts (2.10); its doorway strategy read gives the negotiation's copy. Its migration sorts after T62's (3.7) |
| T19 | Its tool's calls are unchanged: its starts send no `strategyId`, and its run attaches no listing copy, so no copy is made. The tool's offline test stays green (T62-23) |
| T28, T34 (website) | HLS P4.3: on each copy, "save as template", with the name to give and, when the answer says so, that the end time was left out; on the *Negotiate* page (P4.2, T28's), a choice among one's own originals, which T34 adds, since T34 builds the strategy pages; on a negotiation's strategy page, the start copy marked as copied from the listing's strategy (`copiedFrom.listingCopyId`), and that changing the listing's copy changes only negotiations started afterwards |
| T37, T38 | T37 runs the sets' version the owner accepts. T38's exit run tests the channels of 4.3 among S7's: the start's answer and each party's `GET .../strategy` |
| T52 | Account deletion deletes originals and copies (GA section 9), start copies included; a saved template is an original |
| T23, T24, T61 | No change: the start's refusals for a held listing, a suspended party and a field check run before any copy is made |

### 2.12 Release and rollback

- **What changes for callers on release:** a negotiation started on a listing whose owner has a copy there gets a copy for the owner's side; the copy that applies to a side of such a negotiation is its own copy only (2.3); the start accepts `strategyId`; two new routes; a copy's `copiedFrom` gains `listingCopyId`; an original's `copies` lists start copies while their negotiation is Open or Paused, each with `listingCopyId` (3.5); the stricter after-deal rule reads the negotiation's copy (2.6). Before T22 nothing but that rule reads guardrails.
- **Migration 25** only adds (3.7): a column with a database default on `Negotiations`, a nullable column on `AttachedStrategies`, one filtered index. The previous release, which names neither, still inserts valid rows. Its migrate step refuses a database holding a migration it does not know, so a rollback skips that step, as for T13 to T21.
- **A rollback past T62.** The previous release's resolver reads the listing copy for every seller side with no copy on the negotiation, so a negotiation started under T62 when the listing had no copy follows a listing copy attached later; its attach exception does not know `SourceCopyId`, so a seller who attaches the same unchanged original to a negotiation whose start copy came from it keeps the start copy, with the listing copy's edits (5.4, item 4); its start ignores an unknown `strategyId` member, so a client that sends one gets a negotiation with no copy for its side; the new routes answer 404. Negotiations it starts are unmarked; the fill handles them when T62 is back (2.9). Nothing else changes, because nothing enforces guardrails before T22.

### 2.13 Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| The start copies the listing copy in its own transaction, after its claim on the listing row | Every writer of a listing's copies takes that row first, so the start copies exactly one committed state, and an edit made after the start reaches only later negotiations (decision 112) | A copy made later, by the first doorway call or by an event (a window in which no copy applies, and a second writer of the negotiation's copies) |
| The negotiation's copy is the only one that applies to a marked negotiation | Decision 112: each running negotiation is adjusted on its own; a later change to the listing's copy reaches only later negotiations. A detach means what it says | Keeping T21's listing fallback for every side with no copy on the negotiation (question 1 (c)) |
| A marker on the negotiation, set by every start from T62 | Tells "the start found no listing copy" from "the start ran before T62", which nothing else in the row can; lets the fill run again safely, and keeps T21's answer for negotiations it does not touch | Comparing `CreatedAt` with a release time (no such time is stored, and a rollback's starts are later than it) |
| `SourceCopyId` on a start copy; `IsUnchangedCopyOf` requires it null | A start copy's content can differ from its original (the listing copy's edits). Without the column, attaching that original would wrongly change nothing | Setting `UpdatedAt` on a start copy (it would claim an edit that never happened, and `updatedAt` is shown) |
| `strategyId` on the start, held before the listing's claim | One request, one transaction: a refused original stores nothing, and T21's lock order (strategy before listing) holds | A separate attach after the start (two calls; a window in which the buyer's side has no copy; a start left behind when the attach fails) |
| The start's answer unchanged | No answer of a negotiation, which both parties read, carries strategy data (T21 4.4); the buyer reads `GET .../strategy` | Adding the copy to the start's answer (one more shape to keep from the other party, and to keep in T16's stored answers) |
| Save as template addressed by the target (`POST .../strategy/template`) | T21 addresses copies by their target (T21 2.11): one copy per side and target, found whatever became of its original; no second body shape on `POST /strategies` | `POST /strategies` with `{"fromCopy":{"target","id"}}` (two kinds of body on one route, each with its own faults) |
| Always a new original; no link back to the copy | The owner's answer ("New template"); an original stands alone as a copy does | Overwriting an existing original from a copy |
| An end time that has passed left out of a saved template (question 3 (a)) | T21 refuses a past end time on a new original; a template that stops the assistant on every future copy is a trap | Copying it as is (question 3 (b)); never copying the end time (question 3 (c)) |
| An original's `copies` lists a start copy only while its negotiation is Open or Paused | One live start copy is made per start on a listing with a copy, and copies stay live after a negotiation ends (T21 5.5, item 11), so the list would grow without bound | Listing every live copy (unbounded); leaving start copies out (the seller could not see which running negotiations use which original) |
| The fill in the migrate step, not in the migration | The migrations stay schema only, as T21's; the fill runs again at each release for negotiations the previous release started, as T11's search-text fill does | A data step inside migration 25 (runs once, and never for a rollback's starts) |

## 3. Specification

### 3.1 Routes

All need a participant credential (a key, a token, or T20's pass on a signed call). An assistant key is refused by T20's gate on every route below.

| Route | Body | Answer |
|-------|------|--------|
| `POST /negotiations` (changed) | As built, plus `{"strategyId"?}` | 201 with the negotiation, as built. With a seller's listing copy, a start copy for the seller; with `strategyId`, a copy for the caller (2.2, 2.4) |
| `POST /artifacts/{id}/strategy/template` (new) | `{"name"?}` | 201, `Location: /strategies/{id}`, the new original (3.2) |
| `POST /negotiations/{id}/strategy/template` (new) | `{"name"?}` | 201, the same |
| `GET`, `PUT`, `PATCH /artifacts/{id}/strategy` and `/negotiations/{id}/strategy` | As built | As built; a copy's `copiedFrom` gains `listingCopyId`; `applies.from` is `listing` only for an unmarked negotiation (2.3) |
| `GET /strategies`, `GET /strategies/{id}` | — | As built; `copies` as 3.5 |

### 3.2 Shapes

```json
// POST /negotiations (T12), with the new optional member
{ "artifactId": "9a7c…", "callerIntent": "buy", "strategyId": "5b1e…" }
// 201: the negotiation, as built; no new member

// A copy, as T21 3.2, with one member added to copiedFrom
"copiedFrom": { "strategyId": "5b1e…", "version": 2, "state": "same", "listingCopyId": "e2f0…" }
// listingCopyId: the listing's copy this copy was made from at the negotiation's start;
// null for a copy made by attaching, or by the start's strategyId

// An original's copies (T21 3.2), with listingCopyId on a start copy
"copies": [ { "copyId": "71b3…", "negotiationId": "c41d…", "attachedAt": "2027-01-06T09:00:00Z",
              "updatedAt": null, "listingCopyId": "e2f0…" } ]

// POST /artifacts/{id}/strategy/template, POST /negotiations/{id}/strategy/template
{ "name": "Used cars, worked well" }
// 201: the new original, in T21's strategy shape, plus savedFrom (this answer only; not stored)
{ "id": "a8d2…", "ownerParticipantId": "participant:3f0c…", "name": "Used cars, worked well",
  "strategyBody": "…", "includesStrategyBody": true, "createdAt": "…", "updatedAt": "…",
  "version": 0, "guardrails": { … the eight members, as on the copy … }, "copies": [],
  "savedFrom": { "copyId": "71b3…", "latestEndAtDropped": true } }
// name left out or null: the copy's name; latestEndAtDropped: true when the copy's end time had passed
// and the new original has none (question 3 (a))
```

`listingCopyId` and `savedFrom` are read with `StrategyAttachment` (a copy as such): null where the policy denies it, as `copies` is (T21 3.6).

### 3.3 Validation

A wrong body is 400 in the validation shape `main` uses (`ValidationProblem`, key `errors`), listing every fault found.

| Member | Refused when |
|--------|--------------|
| `strategyId` (start) | Present, not JSON `null`, and not a GUID written as a string: the fault `strategyId must be the ID of one of your strategies.` (T21's text), listed with the start's other body faults |
| `name` (save as template) | Sent and over 500 characters, or holding U+0000 (T21 3.3, `StrategyRules.NameAndBodyFaults`) |

Nothing a copy holds is validated again when it is copied, at the start or by a save, except a save's end time (2.5).

### 3.4 Errors

| Where | Case | Answer |
|-------|------|--------|
| The three routes | No credential, or one that fails | 401, as today |
| The three routes | An `assistant` key or its token (T20) | 403 `{"error":"An assistant key works only at the assistant doorway."}` (T20's text) |
| `POST /negotiations` | `strategyId` unknown, deleted or another participant's; or the policy denies Write on `StrategyAttachment` | 404 `{"error":"Strategy not found."}`; nothing stored. Checked in the transaction after T18's daily limit and before the listing's claim, so a listing that is gone is still 404 `Artifact not found` first (checked before the transaction), and a listing not taking negotiations answers after the original (409) |
| `POST /negotiations` | Every other case | As built |
| `POST .../strategy/template` | The listing not the caller's, removed or unknown; the caller not a party, the negotiation soft-deleted or unknown; or the policy denies Read on `StrategyAttachment` or Write on `StrategyGuardrails` | 404, no body |
| `POST .../strategy/template` | The caller has no live copy on that target (never attached, detached, or detached while the save ran) | 404 `{"error":"No strategy is attached here."}` |
| `POST .../strategy/template` | The caller already has 100 originals not deleted | 409 `{"error":"You have the most strategies allowed. Delete one first."}` |
| `POST .../strategy/template` | The participant hold matches nothing (deactivated or removed since sign-in) | 401 |
| Any route | T18's limits | 429 and 503 as T18 |

The order of checks on a save: sign-in (401); the target (404, no body); the policy (404, no body); the body (400); the live copy read (404 `No strategy is attached here.`); then the transaction: the participant hold (401), the count (409), the copy read again (404 `No strategy is attached here.` when detached since), the insert. A refused request changes nothing.

### 3.5 Changes to existing routes and answers

- `POST /negotiations`: `strategyId`; the start copy; the caller's copy; the new 400 fault and 404. Its answer and T16's stored answer are as built.
- A copy's answer: `copiedFrom.listingCopyId`.
- `GET /negotiations/{id}/strategy`: `applies` by 2.3's rule.
- An original's `copies` (`GET /strategies`, `GET /strategies/{id}`, and every answer that carries them): the live copies made from it by attaching or by a start's `strategyId`, as built, and its start copies only while their negotiation is Open or Paused and not soft-deleted; still in one more query, not one per original, oldest first. Each entry gains `listingCopyId`.
- `PUT .../strategy` on a negotiation: attaching an original whose start copy is the live copy makes a new copy (2.2).
- The accept: the stricter after-deal rule reads the negotiation's copy (2.6). Its answer is unchanged.
- No answer of a negotiation, offer, listing, search, event, history or connector changes; no event is added.
- The README's section on strategies gains the copy at the start, the start's `strategyId` and saving as a template; the Postman collection gains them.

### 3.6 Data model and privacy rules

| Table | Columns | Keys and indexes |
|-------|---------|------------------|
| `Negotiations` (changed) | `StrategyCopiedAtStart` bool, not null, database default false | `IX_Negotiations_StrategyNotCopied` on (`Status`) where `StrategyCopiedAtStart` is false, for the fill |
| `AttachedStrategies` (changed) | `SourceCopyId` Guid, null, no foreign key: the listing copy a start copy was made from | As built |

`SourceCopyId` has no foreign key, as `SourceStrategyId` has none (T21 3.6): a start copy stands alone whatever happens to the listing copy. No field class is added: `listingCopyId` and `savedFrom` are a copy as such (`StrategyAttachment`), the new original's guardrails are `StrategyGuardrails`, its body `StrategyBody`.

### 3.7 Migration 25

`<id>_T62StrategyCopyAtStart`, its ID made when it is written, so it sorts after T21's `20261213204731`. Additions only: the two columns and the index. No raw SQL and no trigger. A later step that would reuse an ID of the 13 Dec build (T22's `20261213225913`, and the others of that build) takes a new one that sorts after this one, so the order of the migrations stays the order of the steps.

The lists that follow the schema: no new table (`DatabaseTableGrants` unchanged); no new time column (`DatabaseCheck`'s lists and `SqliteDateTimeOffsetRewrite` unchanged); the migration pins: 25.

The fill is not part of the migration: the migrate command runs it after the migrations (2.9), with its own line in the command's output, as T11's search-text fill has.

## 4. Security analysis

### 4.1 Who may make which copy

- **The start copy** is made by the engine for the seller, from the seller's own listing copy, on a negotiation the seller is a party to: the buyer causes it but neither chooses nor sees it. It cannot be made for anyone else: the owner is read from the listing row the start's claim holds.
- **The start's `strategyId`** names only the caller's own original, held where it is the caller's and not deleted; the copy is for the caller's side only. Another participant's original is 404, the same answer as one that does not exist.
- **Save as template** reads only the caller's own live copy on a target the caller can see, and writes only a new original for the caller. A buyer can never save the seller's copy, nor the seller the buyer's: the routes read the caller's side only.

### 4.2 The assistant's limits

- An assistant key cannot start a negotiation, name an original at a start, or save a copy: T20's gate refuses it on all three (none is marked), and the new original's write asks the policy for Write on `StrategyGuardrails`, which `OwnAgent` is denied (T21 2.7), so the second wall of T21 holds on the new routes too.
- An assistant cannot choose which copy applies: the resolver finds it from the database (2.3). A start copy is made only from the seller's own listing copy.
- An assistant cannot outrun its round limit by a new negotiation copy: the count belongs to the negotiation and the side (T21 2.3, item 7).

### 4.3 No identity before accept (S7)

- **The buyer learns nothing of the seller's copy.** The start's answer, its status and its refusals do not depend on whether the seller has a listing copy or what it says: the copy is a plain insert of stored values, which a stored value cannot make fail, and it is made after every check. The start does one more read and at most one more insert when the seller has a copy; that time is not hidden (5.4, item 6).
- **The seller learns nothing of the buyer's choice.** No answer of the negotiation gains a member; no event is added; `GET /negotiations/{id}/strategy` answers each party's own side only (T21 4.4).
- **Saving a template** reads only the caller's side.
- No original, copy, guardrail, name, body, term or ID of one side reaches the other side, before or after an accept, but for the one fact T21 4.4 allows after an accept that the stricter rule turns into a reservation.

### 4.4 What the engine refuses whatever is sent

A `strategyId` that is not the caller's original, or is deleted (404); a save of a copy that is not the caller's, on a target the caller cannot see (404); a save past 100 originals (409); a save that would give an original a passed end time (the end time is left out, question 3 (a)); any of the three from an assistant key (403).

### 4.5 Logs

No body, guardrail value, listed term or copy ID is written to logs, as T21 4.5. The fill's line gives counts only.

## 5. The owner's request, deviations, limits and questions

### 5.1 Review

Not yet reviewed. An independent review of this document, and of the plan versions written with it, comes before the questions go to the owner.

### 5.2 The owner's request and answers

The owner's request of 23 December 2026 (spelling corrected): "Remember we discussed we should have a copy of the strategy in each negotiation/participant, so every participant of a negotiation can adjust it without changing the same strategy in other negotiations. So, the strategy should come from some kind of strategy template/prototype and should be copied when a negotiation is created. What we also need is an ability to create a strategy template from an existing negotiation. For example, someone updated a strategy to negotiate a car, and this strategy happens to work very well. He wants to reuse it for the negotiation of the next car. He can convert such a strategy to a template and then create a new negotiation using this successful strategy (or select a strategy from templates when changing the strategy for an already running negotiation)."

Four questions were put to the owner the same morning and answered at about 08:40 ET, each as recommended:

| No. | Question | Answer | Here |
|-----|----------|--------|------|
| 1 | When a buyer starts a negotiation on a listing, should the engine give the negotiation its own copy of the seller's listing copy? | Yes, copy at the start: each negotiation has its own copy from the start; a later edit of the listing's copy changes only negotiations started after it; each running negotiation is adjusted on its own (PRD decision 112) | 2.2, 2.3, 2.6, 2.9 |
| 2 | May the buyer name one of their templates at the start? | Yes, optional: the buyer's side gets a copy at once; none named, no copy, as now (decision 113) | 2.4 |
| 3 | How should "save as template" work? | A new template: the owner of a copy on a negotiation or a listing makes a new original from it (name, guidance, guardrails; a name the person may change), counted toward the 100; the copy and the negotiation do not change; no existing original is overwritten (decision 114) | 2.5 |
| 4 | When is it built? | A new step after T53 and before T22, with its own task document (decision 115) | Header |

The request's last clause, selecting a template when changing the strategy of a running negotiation, is what T21 already built: `PUT /negotiations/{id}/strategy` with one of the caller's originals replaces the copy there, and only there.

### 5.3 Deviations from the plan

Each is settled by the owner's answers (5.2) and written into the plan versions written with this document (HLS 18, GA 17, PRD 18, General Plan 16), which wait for the owner's acceptance; or it is put to the owner (5.5).

| No. | Deviation | Plan item, built code | Settled by |
|-----|-----------|-----------------------|------------|
| D1 | A listing's copy no longer applies to the owner's side of every negotiation on it: it is copied onto each negotiation at its start, and the negotiation's copy is the only one that applies there. This changes T21's built rule (T21 2.5, rule 3), HLS version 17 E5.2 ("attached to a listing, the copy applies to the owner's side of every negotiation on it"), the second half of PRD decision 102 ("the listing's applies to the listing's other negotiations") and T21 5.5, item 5 | E5.2, E3.6; GA **Changed** C23 | Question 1 of 5.2 (decision 112); for negotiations open at the release, question 1 of 5.5 |
| D2 | The start takes an optional `strategyId`, and a new refusal (404) when it is not the caller's original | E3.1, E5.2; GA **Changed** C24 | Question 2 of 5.2 (decision 113) |
| D3 | A copy can be saved as a new original, a second way to make one under the cap of 100 | E5.1, E5.2; GA **Changed** C25 | Question 3 of 5.2 (decision 114); the end time, question 3 of 5.5 |
| D4 | The stricter after-deal rule reads the negotiation's copy | E3.6, PRD decision 103 | Question 2 of 5.5 |
| D5 | T53's version 1 is read with a setup order its files do not state | T53 (X9, X11) | Question 4 of 5.5 |

Not deviations, recorded so the review can check them: the start's answer unchanged; `IsUnchangedCopyOf` requiring `SourceCopyId` null (without it T62 would make the attach answer wrongly, 2.2); an original's `copies` listing start copies only while their negotiation is live (3.5, 2.13); `strategyId` left out of T16's hash when null (2.4); the start's copy made without asking the policy, as T21's owner move detaches (2.2); `applies.from` `listing` kept for unmarked negotiations.

### 5.4 Known limits

1. **No way to bring the listing's current copy into a running negotiation** but editing the negotiation's copy, or attaching an original there (which drops the negotiation copy's own edits). A seller who saves the listing's copy as a template and attaches it can do it in two calls. There is no "update every copy" call (T21 5.5, item 6).
2. **Saving a template is not safe to repeat** (2.5): a lost answer sent again makes a second original. The caller can read `GET /strategies` first.
3. **Unmarked negotiations** keep T21's rule 3 (2.3) and T21 5.5, items 5, 17 and 18: with question 1 (a), the ended ones of before T62 and those the previous release starts during a release or after a rollback, until the next migrate step's fill.
4. **A rollback past T62** (2.12): the previous release's listing fallback reaches marked negotiations whose seller has no copy on them; its attach exception keeps a start copy when the same unchanged original is attached; its start ignores `strategyId`.
5. **A start copy on an ended negotiation stays live** (T21 5.5, item 11) and is no longer listed under its original once the negotiation ends; it is found on the negotiation (`GET .../strategy`), from which it can still be saved as a template.
6. **The start's time differs** by one read and at most one insert whether the seller has a listing copy. Not hidden: the difference is small beside the start's other statements and varies with load.
7. **Growth.** One copy row per start on a listing with a copy, and one per start with `strategyId`, each up to about 60 KB (T21 5.5, item 7), at the pace of T18's daily start limit per buyer; nothing else bounds it before T52.
8. **Two originals may share a name**; a saved template takes the copy's name unless the caller sends one.
9. **A start's `strategyId` copies an end time that has passed** as attaching does (T21 2.4): the buyer's assistant is then stopped there at once, which `GET .../strategy` shows. Only saving a template leaves a passed end time out (question 3).

### 5.5 Questions and points for the owner

**Question 1. What happens to negotiations already open when this is released?** Today a seller's strategy on a listing applies to every open negotiation on it that has no strategy of its own. From now on each new negotiation gets its own copy at the start.

- (a) At the release, give each open negotiation its own copy of the listing's strategy as it is then, so every open negotiation works the new way. Negotiations that have ended are left as they are.
- (b) Leave them as they are: they keep following the listing's strategy until they end. Only negotiations started after the release work the new way.
- (c) Keep following the listing's strategy wherever the seller has no copy on the negotiation, new negotiations included: a strategy put on a listing later would reach negotiations that started without one, and a seller who removes a negotiation's copy would fall back to the listing's.

Recommended: (a). One rule for every open negotiation, which is what you asked for; (c) undoes part of your answer. Before the invite beta the hosted service holds test data only, so today this changes nothing for anyone; it sets the rule for rollbacks and for engines others run.

**Question 2. Which copy decides "hold the item like a single one after a deal" (the stricter after-deal rule) on a listing that can be dealt many times?** It is one of a strategy's settings. With your answer, each negotiation has its own copy.

- (a) The negotiation's copy, like every other limit. Turning it on in the listing's strategy reaches only negotiations started afterwards; for open ones, the seller turns it on in each negotiation's copy.
- (b) Always the listing's copy, because the setting is about the listing, not about one negotiation.

Recommended: (a). One rule for every setting, and the engine and the assistant always read the same copy; (b) makes this one setting behave differently from the others and from what the seller sees on the negotiation's page.

**Question 3. When a copy is saved as a template, what happens to an end time ("latest end time") that has already passed?**

- (a) The new template gets no end time, and the answer says so.
- (b) It is copied as it is: every copy made from the template then stops the assistant at once until the person changes it.
- (c) The end time is never copied, passed or not.

Recommended: (a). A passed end time is never what a template should carry, and a new strategy with a passed end time is refused today; a future end time may be meant, so it is kept.

**Question 4. The assistant test sets you accepted (T53, version 1) are frozen. With copies made at the start, two of their setup details matter that the files do not say: a listing's strategy must be put on before the negotiation starts, and in case S14 the new strategy must go on the negotiation.**

- (a) Write version 2 of the sets with the same 37 cases and pass marks, stating those two details. Version 1 stays, frozen and unused.
- (b) Keep version 1 and write the two details only into the documents of the steps that run the sets (T22 and T37).
- (c) As (a), and add two cases that test the copy at the start.

Recommended: (a). The sets are what proves the assistant safe, so how a case is set up belongs in the sets; the engine's own tests cover the copy at the start, so (c) adds cost without a new risk covered.

**Points to confirm:**

- **Point A. A seller who removes a negotiation's copy leaves that negotiation with no strategy for their side**, and the listing's strategy does not come back there (2.3). Recommended: confirm; otherwise removing would not mean removing.
- **Point B. "Save as template" works on a negotiation that has ended** (agreed, closed or expired), as long as its copy is still there (2.5): in your example the car deal is usually done before the strategy is saved. Recommended: confirm.

## 6. Tests

Each class runs on SQLite unless its name ends `PostgresTests`; classes marked "both" also run in CI's PostgreSQL job, whose explicit list (`.github/workflows/ci.yml`) each piece of section 7 extends by name. New classes: `StrategyStartCopyTests` (both), `StrategyTemplateTests` (both), `StrategyStartRacePostgresTests`, `StrategyFillTests` (both) and `StrategyStartMigrationTests` (both). The existing `NegotiationStart` and `Strategy…` classes already in the list stay in it.

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T62-01 | The start copies the seller's live listing copy: name, body and eight guardrails equal the listing copy's, its own edits included; `version` 0; `copiedFrom` the listing copy's original and version, `listingCopyId` the listing copy; the marker set; the seller's `GET /negotiations/{id}/strategy` answers it as `attached` and `applies` `from` `negotiation` | `StrategyStartCopyTests` (both) |
| T62-02 | No listing copy: no start copy, the marker set, nothing applies; a listing copy attached afterwards never applies there; an edit, a replace and a detach of the listing copy after the start leave the start copy as it was; a second negotiation started after the edit gets the edited content | `StrategyStartCopyTests` (both) |
| T62-03 | Each copy stands alone: an edit of one negotiation's copy changes neither the listing copy nor another negotiation's; a detach of the negotiation's copy leaves none applying (point A); attaching to the negotiation the original the start copy came from, unchanged since, makes a new copy (the old one `replaced`) | `StrategyStartCopyTests` |
| T62-04 | Stored values copied as they are: a listing copy whose end time passed, and one with 20 accepted terms, are copied; the start's status, body (but IDs and times), `Location` and refusals are the same whether the seller has a listing copy or not; the start never fails for it | `StrategyStartCopyTests` |
| T62-05 | `strategyId` at the start: the buyer's copy equals the original, `listingCopyId` null, `version` 0; shown by the buyer's `GET`; not by the seller's; listed among the original's `copies`; attaching the same unchanged original again changes nothing | `StrategyStartCopyTests` (both) |
| T62-06 | `strategyId` refused: not a GUID (400, the fault listed with the start's other body faults), unknown, deleted, another participant's (404 `Strategy not found.`); each stores nothing: no negotiation, copy, event or receipt, and T18's count of starts unchanged; the order of 3.4 (a removed listing 404 `Artifact not found` first; a listing not Active after the original) | `NegotiationStartRefusalTests` (extended) |
| T62-07 | Callers: a full bot key and a signed pass start with `strategyId` and save a template as their owner; an assistant key and its token get 403 on the start and on both template routes, nothing changed; the Platform alone gets 401 on the template routes; a policy fake that denies Write on `StrategyAttachment` makes the start with `strategyId` 404 and store nothing, and one that denies Read on `StrategyAttachment` or Write on `StrategyGuardrails` makes a save 404 | `StrategyScopeTests` (extended), `StrategyTemplateTests` |
| T62-08 | T16: a start with a key and `strategyId`, sent again, answers the first and makes nothing more; the same key with another `strategyId` is 409 `KeyReused`; the body hash of a start without `strategyId` equals the hash the release before T62 gives the same request (a fixed request and its pinned hash) | `DealRetryKeyTests` (extended) |
| T62-09 | The resolver (2.3): the negotiation's copy; for an unmarked negotiation, the listing copy when the side owns the listing, as in T21; for a marked one, never the listing copy; none for a non-party; one statement (counted), naming no table but copies, negotiations and listings; a marked negotiation whose listing row is missing still resolves its own copy | `StrategyResolverTests` (both, extended) |
| T62-10 | The stricter after-deal rule (2.6), on a repeatable listing: the listing copy's flag at the start decides (reserved, or not); the listing copy's flag changed after the start does not; the negotiation copy's flag edited does; the negotiation copy detached: not reserved; an unmarked negotiation: as T21-19 | `StrategyAfterDealRuleTests` (both, extended) |
| T62-11 | S7: no answer of a negotiation, offer, history, list, search, listing or connector, and no event, holds the other side's start copy or chosen copy, its ID, guardrails, terms or body, or whether one exists; each party's `GET .../strategy` shows its own side only | `StrategyPrivacyTests` (both, extended), `IdentitySealTests` (extended) |
| T62-12 | Save as template from a listing copy and from a negotiation copy in each status (Open, Paused, Agreed, Closed, Expired; point B): 201, `Location`, the content equals the copy's, `name` replaces the name when sent, `version` 0, `copies` empty, `savedFrom.copyId`; no column of the copy, the listing or the negotiation changes (versions and times read before and after) | `StrategyTemplateTests` (both) |
| T62-13 | The end time (question 3 (a)): a copy whose end time passed gives an original with none and `latestEndAtDropped` true; a later one is kept, `latestEndAtDropped` false | `StrategyTemplateTests` |
| T62-14 | Save refused: no live copy, a detached one (404 `No strategy is attached here.`); another's listing, a removed one, a non-party, a soft-deleted negotiation (404, no body); a buyer's save never takes the seller's copy, and the reverse; `name` of 501 characters or with U+0000 (400); at 100 originals 409, with 100 live copies not counted; after a save, the cap counts it | `StrategyTemplateTests` |
| T62-15 | An original's `copies`: a start copy listed, with `listingCopyId`, while its negotiation is Open or Paused, and not once it is Agreed, Closed or Expired; attached copies and copies made by `strategyId` as in T21 | `StrategyStartCopyTests` |
| T62-16 | The fill (question 1 (a)): an Open and a Paused negotiation written the previous release's way (no marker named), whose seller has a listing copy, get a start copy and the marker; one whose seller has a live or a detached copy on it gets none and the marker; an ended one is not touched; run twice, the second run changes nothing; until filled, such a negotiation reads the listing copy; the migrate command prints the counts and no ID | `StrategyFillTests` (both) |
| T62-17 | PostgreSQL: a start against an attach, an edit and a detach of the listing's copy, both orders (hooks) and together: the start copy equals exactly one committed state of the listing copy, or there is none after a detach first; no deadlock | `StrategyStartRacePostgresTests` |
| T62-18 | PostgreSQL: a start naming an original against its delete and its edit, both orders and together: 404 and nothing stored, or a copy of one committed state; ten starts by ten buyers on one listing at once each get a start copy | `StrategyStartRacePostgresTests` |
| T62-19 | PostgreSQL: five saves (or saves and creates) at once at 99 originals: one made, four 409; the fill against an attach and a detach on the same negotiation, both orders: at most one live seller copy, no deadlock | `StrategyStartRacePostgresTests` |
| T62-20 | Speed: each template route counts as a change (the 121st change in a minute is 429) | `StrategyTemplateTests` |
| T62-21 | The migration is 25th and last in every pinned list; no pending model change; the release check passes; the previous release's insert into `Negotiations` and `AttachedStrategies` (without the new columns) succeeds and reads back the marker false and `SourceCopyId` null | `StrategyStartMigrationTests` (both), `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests` |
| T62-22 | T53: with question 4 (a), version 2's files hold the same 37 cases and pass marks as version 1 but the two changes of 2.10, T53's loader tests (T53-01 to T53-09) pass on both versions, T53-09's model reading listing copies as attached before the start, and version 1's hashes are unchanged | `AssistantTestSetTests` (extended) |
| T62-23 | T19's tool unchanged: its offline test passes | `ExitRunOfflineTests` (existing) |
| T62-24 | Existing tests that change, each in the piece that needs it: the migration pins (24 → 25: `DatabaseMigrationBaselineTests`, `DatabaseCheckPostgresTests`, `EventsMigrationTests`, `ListingSearchSchemaTests`, `ListingSearchWordStatisticsTests`, `NegotiationDealMigrationTests`, `PlatformMigrationTests`, `StrategyMigrationTests`); T21's tests that attach a listing copy after a start and expect it to apply (in `StrategyResolverTests`, `StrategyAfterDealRuleTests`, `StrategyAfterDealRacePostgresTests`, `StrategyPrivacyTests`, `StrategyAttachTests`, `StrategyCopyTests`): each attaches the listing copy before the start, or makes the negotiation unmarked in the store where it tests T21's rule; none loosened | The existing classes |

## 7. Implementation plan

One pull request per piece, each with its tests and an independent review, merged in order on `main`. The whole migration goes in T62a. No piece is released alone.

| Piece | What it builds | Tests and CI | Size |
|-------|----------------|--------------|------|
| T62a | Migration 25 and its entity changes (the marker, `SourceCopyId`, the index); `AttachedStrategy.CopyAtStart` and `IsUnchangedCopyOf`; the copy at the start; the resolver's rule (2.3); `copiedFrom.listingCopyId`; an original's `copies` (3.5); the fill and its line in the migrate command | T62-01 to T62-04, T62-09, T62-10, T62-11 (start copies), T62-15 to T62-17, T62-21, T62-24. Adds to CI's PostgreSQL list: `StrategyStartCopyTests`, `StrategyFillTests`, `StrategyStartRacePostgresTests`, `StrategyStartMigrationTests` | Medium |
| T62b | The start's `strategyId` (the request member, left out of T16's hash when null; the hold; the caller's copy) | T62-05 to T62-08, T62-11 (chosen copies), T62-18 | Small |
| T62c | The two template routes | T62-07 (the routes), T62-12 to T62-14, T62-19, T62-20. Adds: `StrategyTemplateTests` | Small |
| T62d | With question 4 (a), version 2 of T53's sets and its hashes; the README and Postman; the closing record | T62-22, T62-23; the whole suite on both databases | Small |

Order: the independent review of this document and of the plan versions written with it, with their fixes; the owner's answers (5.5) and acceptance of the plan versions; T53a merged (version 1 frozen); then T62a to T62d. Each piece keeps the suite green on SQLite and in CI's PostgreSQL job on its own. No release is part of T62's close: it goes out with T20 and T21's release or after it, with the owner's OK and a passing restore test.

## 8. What T62 does not include

| Left out | Step |
|----------|------|
| What an assistant does with the copy that applies: the guardrail check, rounds, the doorway's strategy read | T22 |
| The pages: "save as template", the choice at the start, the start copy shown on the negotiation | T34 (P4.3), on T28's *Negotiate* page |
| Running the sets on models | T37 |
| An "update every copy" call, or a call that copies the listing's current copy onto a running negotiation | 5.4, item 1 |
| Request keys on strategy routes | 5.4, item 2 (T16's known limit) |
| Retention of copies and originals; account deletion | T52 |
