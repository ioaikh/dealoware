# T21 — Task document: strategy guardrails and attaching a strategy

| Field | Value |
|-------|-------|
| Step | T21 of the General Plan, version 14 (Stage 2, engine) |
| Implements | High Level Specification, version 15, items **E5.1** (the guardrails on a strategy, the owner's accepted terms and the optional stricter after-deal rule) and **E5.2** (attaching a strategy to a listing or to one negotiation, and detaching it), as the owner's answers of 22 December 2026 complete and change them (5.3, 5.4). With E5.1, the strategy's part of **E3.6** that T13 left as a hook for T21 (`IAfterDealRule`, `NoStricterRule`). Nothing else: checking a move against the guardrails, counting rounds and the platform limits are **E5.4** and **E5.7**, T22's |
| General Plan row | General Plan, version 14, row T21. The row needs nothing from the owner; the questions answered in 5.3 came from gaps and choices this document found (5.6) |
| Depends on | The General Plan row names T19. On `main` (`3d60645`): T14 to T18, and T19's exit-run tool (#131). T19 (the Stage 1 exit run) is not closed until its live run passes, and Stage 2 does not start before it (General Plan rule 5). T20 (the Platform caller, bots, scoped keys, the pass) is a task document on branch `claude/t20-platform-caller` (`57d2e0b`), to be built before T21; this document is written on top of that document and names each place it relies on it (2.9) |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T20 |
| Source | The plan items above; `main` as it is now; the T19 and T20 task documents; the T21 part of the 13 December build (commit `2e21a4f`, migration `20261213204731_T21StrategyGuardrails`), used as reference only and checked against `main` (section 5.1) |
| Status | Written 21 December 2026. Not built. Independent review and its re-check: made 21 December 2026, each accept after fixes; the fixes are made (5.2). **The owner's answers: given 22 December 2026, about 06:35 to 06:42 ET (5.3).** Reworked the same day for them: attaching makes a copy (question 3), what a round is and T22's two platform limits (question 4), the version check on copies too (question 7). Independent review of the rework: made 22 December 2026, accept after fixes; the fixes are made (5.2). Three new questions and four points to confirm (5.6): **answered 22 December 2026 at about 07:43 ET, each as recommended (5.3).** HLS version 16, General Plan version 15, GA version 16 and PRD version 17 written for the answers, independently reviewed, and **accepted by the owner on 22 December 2026 at about 08:09 ET** (5.4). Before T21a starts, this document's citations move to those versions (the items' numbers do not change). **Waiting for** T19 to close and T20 to be merged (section 7) |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 15; **GA** the General architecture, version 15; **PRD** the Product requirements, version 16; **General Plan** its version 14. The four were accepted by the owner on 22 December 2026 and leave E3.6, E5.1, E5.2, S6, the PRD's AST items, decisions 30, 61, 65 and 67, and the General Plan's row T21 as their previous versions had them; HLS version 15 adds one sentence to S7: the Stage 1 exit run (T19) tests the channels that exist in Stage 1 and have their check, and the Stage 2 exit run (T38) tests the rest, T21's among them (2.9). Two of the owner's answers change HLS items, so an HLS version 16 is written before T21 is built (5.4). **The 13 Dec draft** is the T21 part of commit `2e21a4f`. **T20** is T20 as its task document describes it. **Owner** of a strategy or a copy is the participant who made it; **the owner** alone, in 5.3 to 5.6, is the owner of the product, who answers the questions. **Side** is one party of a negotiation. **Target** is what a strategy is attached to: a listing or a negotiation. **Original** is a strategy as its owner keeps it under `/strategies`. **Copy** is what attaching puts on a target: a row of its own, for one side and one target, holding a name, a body and the eight guardrails, made from an original at the moment of attaching and changed after that only by its owner (2.4, question 3). **Live copy** is a copy not detached; each side has at most one on each target. **The copy that applies** is the one copy the engine uses for one side of one negotiation (2.5). **Guardrails** are the eight fields of 2.2. **Round** is defined in 2.3 (question 4). **Doorway** is the assistant doorway (`/assistant/invoke`, `/assistant/capabilities`). **Assistant** is a caller with an assistant key (T20) at the doorway; **by hand** is any other way a party acts (a participant key, a token, a full bot key, a pass). **Hold** is a conditional update that takes a row's lock and changes nothing the row's readers see (a column set to itself), as T17 and T20 use the word. **Sub** is a participant's public ID.

## 1. Scope

| Plan item | In short | Section |
|-----------|----------|---------|
| E5.1 | A strategy carries guardrails: lowest and highest acceptable value, the maximum number of rounds, the latest end time, whether an accept needs the owner, the terms the owner accepts, and an optional stricter after-deal rule. An accept needs the owner unless the strategy says otherwise | 2.2, 2.3, 3.1 to 3.3 |
| E5.1 with PRD AST-2 | The values are in one unit | 2.2 (`currency`) |
| E5.2, with question 3 | A strategy can be attached to a listing or to one negotiation, and detached. Attaching puts a copy on the target, which its owner can edit there alone; the original and the copy never change each other. On a listing the copy applies to the owner's side of every negotiation on it; on a negotiation, to the attaching party's side only | 2.4, 2.5, 3.1 |
| E3.6, the strategy's part | The copy that applies to the listing owner's side of the agreed negotiation can make the after-deal rule stricter for that deal, by treating a repeatable listing as a single item, never the reverse (PRD decision 61) | 2.6 |
| GA section 1, fact 2; HLS S6 (a constraint T21 keeps; S6 is on T20's row) | The engine keeps the limits itself: an assistant key cannot change a strategy, a copy, its guardrails or where it is attached | 2.7, 4.2 |
| HLS S7 (a constraint T21 keeps; S7 is on T19's row) | Nothing about a strategy or a copy reaches the other side | 4.4 |

The General Plan's row T21 lists E5.1 and E5.2 only. The stricter after-deal rule is one of E5.1's guardrails, and E3.6's last two sentences say what it does; T13's specification (section 10) left the hook for T21 to fill. S6 and S7 are not built here: T21 only keeps them.

Left to T22 (General Plan row T22, HLS E5.3 to E5.7): the doorway's real actions, the guardrail check before each doorway move, counting each side's rounds, the waiting accept, the setting "every accept waits", and the two platform limits the owner asked for (question 4): one on assistant rounds in a negotiation, one on assistant calls in a negotiation each day. T21 stores what T22 checks, defines what each guardrail means and what a round is (2.2, 2.3, for T22's document to confirm), says what T22 must add to count rounds (2.3), and gives T22 the one way to find the copy that applies (2.5).

## 2. Architecture

### 2.1 What exists on `main`

- **Strategies** (`Strategy`, `StrategyEndpoints`, `StrategyRepository`): `POST /strategies`, `GET /strategies`, `GET`, `PUT`, `PATCH` and `DELETE /strategies/{id}`. A strategy has a name (≤ 500), a free-text body (`StrategyBody`, ≤ 10,000), `CreatedAt`, `UpdatedAt` and `IsActive`. Every query is owner-scoped; another caller gets 404. `DELETE` sets `IsActive` false (the row stays). `PUT` replaces name and body (an absent member becomes null); `PATCH` changes only the members given. There is no version: the last write wins. There is no cap on how many a participant makes. The list is not paged and is sorted in memory (`StrategyRepository.GetByOwnerAsync`). Strategies are linked to nothing. T19's exit-run tool, now on `main`, calls these routes (2.9).
- **The privacy rules** (`FieldPolicy`) have one strategy field class, `StrategyBody`: `User` and `OwnAgent` read and write; `Counterparty`, `Stranger`, `Unauthenticated` and `CoreOwner` are denied (`FieldPolicy.cs:82-88`, `:224-235`).
- **The after-deal hook** (T13): the accept, inside its transaction, after the listing claim and the negotiation's move to Agreed, asks `IAfterDealRule.TreatAsSingleAsync` only for a repeatable listing (`OfferEndpoints.cs:293-301`). The engine's own rule, `NoStricterRule`, always answers no (`DependencyInjection.cs:116`). A yes reserves the listing with `ReservationReason.AfterDealRule`. The reason is stored on the reservation and is shown to no caller and in no event.
- **The doorway** is a stub (`StubToolExecutor`): `get_strategy` returns fixed sample text; `create_offer` and `accept_offer` change nothing. `AssistantService.InvokeAsync` loads a strategy named by the caller's own `strategyId` and reports its name; it applies no limit (`AssistantService.cs:53-77`). It counts one use per successful tool call for the owner (`RecordUsageAsync(ownerSub, 1)`, `AssistantService.cs:116-119`): per participant, not per negotiation. It already evaluates the privacy rules as the owner's agent (`FieldPrincipal.Agent(ownerSub)`, `AssistantService.cs:51`, the `OwnAgent` row), but it makes no move, so no move is stored as an agent's.
- **Offers and moves.** Offers carry an amount (`decimal(18,2)`, not negative), a currency of exactly three characters, upper-cased (`OfferPayload.cs:45-61`), and terms of at most 2,000 characters checked for contact details (`OfferTerms.Refusal`). A listing has zero or more values, at most one per currency (`ArtifactValue`). The moves a party can send the other side are: place an offer (`POST /negotiations/{id}/offers`), counter (`POST /offers/{id}/counter`), accept, decline, withdraw (`POST /offers/{id}/...`) and close the negotiation (`POST /negotiations/{id}/close`). Each offer move writes one row of the append-only offer history (`OfferHistoryEntry`), whose `Action` is `placed`, `countered`, `accepted`, `declined`, `withdrawn` (or the engine's `superseded`, `cancelled`, `removed`, `operator-correction`) and whose `Actor` is the caller's sub (or `engine`, `operator`). Nothing records which credential made a move. There is no other kind of message between the sides.
- **Callers.** T18 counts every `POST`, `PUT`, `PATCH` and `DELETE` as a change (120 a minute per participant). T20 adds bots with a scope, the `CallerScopeGate` (an assistant key is refused on every route not marked `AllowAssistantScope`), the pass, and the caller type `Platform`.

### 2.2 The guardrails (E5.1)

Eight fields, on the strategy row and on each copy's row (2.4), with one validator for both. Each has a default, so a strategy made without them, or made before T21, means "no limit set, and every accept asks the owner".

| Field | Type and rule at save | Default | What it means when T22 checks a doorway move (for T22's document to confirm) |
|-------|-----------------------|---------|-------------------------------------------------------------------------------|
| `lowestValue` | Decimal, at least 0, at most two decimal places, below 10^16 | none | A doorway move that names an amount (place, counter) or accepts an offer with an amount, below it, is refused |
| `highestValue` | As `lowestValue`; not below `lowestValue` | none | The same, above it |
| `currency` | Three letters `A-Z`, upper-cased on save. Needed when either value is set; may stand alone | none | A doorway move or accept whose amount is in another currency is refused (AST-2). Not compared with the listing's values (5.5, item 4) |
| `maxRounds` | Whole number, 1 to 100 | none | The most rounds (2.3) the side's assistant may make in one negotiation. A doorway place or counter that would be one more is refused. The platform's own limits (E5.7, T22) apply as well |
| `latestEndAt` | A time after the time of the request, stored in UTC | none | After it, every doorway move for that side where the copy applies is refused, accepts included. The negotiation itself goes on, and the person can still act by hand (question 6) |
| `acceptNeedsOwner` | `true` or `false` | `true` | An accept by the doorway waits for the owner (E5.5) unless this is `false` and the offer's terms are empty or listed in `acceptedTerms`. While the setting "every accept waits" is on (T22, PRD decision 67), every doorway accept waits whatever this says |
| `acceptedTerms` | A list of 0 to 20 texts (question 5); each 1 to 2,000 characters after trimming and passing the offer-terms check for contact details (`OfferTerms.Refusal`); no two the same after normalising | empty | An offer's terms count as listed when, normalised, they equal one entry normalised. Normalising: trim, every run of white space made one space, compared with case ignored (`StringComparison.OrdinalIgnoreCase`). T21 gives the function `AcceptedTerms.Lists(string? terms)` and its tests; T22 calls it |
| `stricterAfterDeal` | `true` or `false` | `false` | Built in T21 (2.6). Applies at every accept, made by hand or through the doorway |

- **One unit.** Values are kept and compared in `currency`. Offers and listing values already use three-character currency codes; the strategy accepts letters only, so a strategy can only ever match a real code.
- **Two decimal places.** The database keeps offer amounts at two places; a value with more is refused at save rather than rounded silently by PostgreSQL.
- **Each listed term must be one an offer could carry.** A listed term that fails the offer-terms check (too long, contact details) could never equal an offer's terms, so it is refused at save with the same message the offer would get.
- **Guardrails are owner data, not engine settings.** They are validated on save, stored on the strategy row and on each copy, and read from the database at the moment they are used (2.5). Nothing a caller sends at the time of a move can replace them. The guardrails that bind a negotiation are always a copy's, never an original's (2.5).

### 2.3 What a round is (question 4)

The owner's answer (5.3) defines the round; T21 stores the limit (`maxRounds`) and this definition, and T22 counts.

1. **A round is one message the side's assistant sends to the other side that carries a move.** Each offer it places and each counter it makes is one round, whatever the offer carries (an amount, terms or both).
2. **An accept or a decline is not a round, unless the assistant marks it as one** (the owner's "simple Yes/No answer", in the follow-up's words). No such mark exists today (below), and T22 decides whether to add one; without it no accept or decline counts. An accept that waits for the owner (E5.5) counts as the accept does; the owner's later approval is the owner's own move and never counts (item 5).
3. **A close is not a round**: it carries no offer and ends the negotiation. The same holds for a withdrawal, should a later step give the doorway one (E5.3 lists none). This was this document's reading; the owner confirmed it (5.3, point A).
4. **Any other message the assistant sends to the other side counts only when the assistant marks it as a round.** The engine carries no such message today (2.1); if a later step adds one to the doorway, its request carries the mark, and that step's document says so.
5. **Only the assistant's moves count.** A move made by hand, by a participant key, a token, a full bot key or a pass, never uses up the limit (the owner's follow-up; S6: a full key is bound by neither the guardrails nor the limit on rounds).
6. **A refused move is not a round**: nothing changed.
7. **Counted per side and per negotiation.** Each side's assistant has its own count, checked against that side's copy. The count belongs to the negotiation, not to a copy: replacing or editing the copy does not reset it, and a limit lowered below the count stops the assistant at its next place or counter. These two sentences were this document's reading; the owner confirmed them (5.3, point B).

**What the engine can tell apart today** (2.1): offers placed, counters, accepts, declines, withdrawals and closes, each by its route and, for offer moves, by the history's `Action`; which participant made each offer move (`Actor`, the sub). It **cannot** tell an assistant's move from one made by hand: the doorway makes no moves yet; it evaluates the privacy rules as the owner's agent (`FieldPrincipal.Agent`, `AssistantService.cs:51`), but that is not stored with any move; the history does not record the credential; and after T20 a request's bot and scope are known while it runs, but nothing stores them with a move. It has **no** message type other than the moves, so nothing can be "marked as a round" yet. Its only count of doorway use is per participant (`RecordUsageAsync`), not per negotiation or per day.

**What T22 must add** (2.9, the T22 row):

1. A record, on each offer history row written through the doorway, of the assistant that made it (for example the bot's ID, T20), so that a side's rounds are the count of its `placed` and `countered` history rows in that negotiation made by an assistant. The history is append-only, so the count cannot be lowered after the fact.
2. The count and the check before each doorway place or counter, inside the move's transaction and under the negotiation row's lock that the move already takes, so two moves at once cannot both pass the last allowed round.
3. The two platform limits of the owner's answer (5.3, question 4), as engine settings, on top of each strategy's own limit: **(a)** assistant rounds per negotiation (HLS E5.7); each side's assistant has its own count (question 10 (a)); **(b)** assistant calls per negotiation per day. The engine never sees a model call: the assistant calls its model elsewhere (the Platform's, P5, or anyone's), then calls the doorway, so what the engine can count is the doorway calls that name the negotiation. Each side has its own daily count, and past it that side's assistant is refused there until the next day (UTC) and its owner is told (question 8 (a)). The operator can change both limits on the admin console's settings page, each change recorded (question 9 (a), HLS A6). Both sit beside HLS E6.4's safety limit on doorway actions per participant per period, also T22's.
4. The mark of items 2 and 4 above: on accepts and declines only if T22 decides to add it; on another message only if T22 adds a doorway message type that is not a move.

### 2.4 Copies: attaching, editing and detaching (E5.2, question 3)

The owner's answer: "Listing must have a copy of strategy, which user can adjust (not breaking other listings strategies, which originated from the same strategy). So, deletion of strategy does not delete or alter in any way open negotiations." (spelling corrected). Follow-up: when the person later edits the original, copies already attached stay as they are.

- **What a copy is.** Its own row (`AttachedStrategies`, 3.6): the owner's sub, the target (kind and ID), its own name, body and eight guardrails, its own `Version`, the time it was attached, the time it was last edited, and, for display only, the original's ID and the original's `Version` at the time of copying. Nothing in the engine reads the original through that link to decide anything: the copy is the strategy for its target. The link has no foreign key, so the copy stands whatever happens to the original.
- **Attaching makes a copy.** `PUT /artifacts/{id}/strategy` and `PUT /negotiations/{id}/strategy` with `{"strategyId"}` copy the original's name, body and guardrails, as they are stored at that moment, onto the target for the caller's side. Stored values are copied as they are, without being validated again: an original's `latestEndAt` that has passed is copied and stops the assistant there at once (question 6), which the person sees in the answer.
- **One live copy per side and target.** A filtered unique index (3.6). Attaching where a live copy exists replaces it in the same step: the old copy is detached (reason `replaced`) and the new one made.
- **Attaching again is how a copy is updated.** A copy never changes on its own (the owner's follow-up). To bring a copy up to date with its original, the person attaches the original again: a new copy replaces the old one, and edits made to the old copy are dropped (the old row is kept, 2.4 "History"). One exception keeps a repeated `PUT` harmless: when the live copy was made from that same original at its current `Version` and has not been edited since, attaching it again changes nothing and answers as the first time. So these routes are safe to retry without T16's request key, and a retry does not grow the table.
- **Editing a copy.** `PATCH /artifacts/{id}/strategy` and `PATCH /negotiations/{id}/strategy` with `{"name"?,"strategyBody"?,"guardrails"?,"version"?}` edit the caller's live copy on that target and nothing else: not the original, not another copy of the same original (the owner's "not breaking other listings strategies"). The members and the version check are those of `PATCH /strategies/{id}` (3.1, question 7 (a); the check on copies is this document's reading, confirmed by the owner: 5.3, point D): only the members given change; `guardrails`, when given, replaces the whole set, validated as on a strategy. There is no `PUT` that edits a copy: `PUT` on the address attaches.
- **A copy's version never repeats on its target.** A new copy's `Version` is one more than the highest version of that side's copies on that target, live or detached, or 0 for the first. So a page that read an earlier copy and sends its version is refused (409) after a replace, and never edits the new copy by chance.
- **Who may attach, edit or detach what** (E5.2):
  - **A listing:** only its owner, with one of their own originals that is not deleted, on a listing that is not removed and not Completed. Active, Paused, Held and Reserved listings take one: a Reserved listing can be reopened (E3.6), and its later negotiations are then covered. The same rule for editing the copy.
  - **A negotiation:** either party, with one of their own originals, while the negotiation is Open or Paused and not past its end time (a Paused one can resume, E3.6). An Agreed, Closed or Expired negotiation takes no copy and its copy takes no edit (409): nothing in it can move again. A negotiation past its end time whose stored status is still Open or Paused (the expiry is applied on the next read or by the expiry pass, `ExpiryOnRead`, `NegotiationExpiryPass`) counts as Expired, as the accept's own write does (`NegotiationRepository.AgreeAsync`: `EndsAt` null or later than now); its stored status is left to those paths.
  - Everyone else gets 404, the same as for a listing or negotiation that does not exist, so the routes reveal nothing about others' listings or negotiations.
  - **Attaching or editing a copy is not an action in the negotiation nor an edit of the listing.** It writes only the caller's own copy rows and changes no column of the listing or the negotiation, so E3.11 ("no action is possible in a paused negotiation except closing it") and E1.2 ("a listing that is Reserved or Completed cannot be edited") are not touched.
- **Detach.** The copy's owner may detach at any time, whatever the target's status, a removed listing and a negotiation the operator deleted included. A detach where nothing is attached answers 204.
- **The original and its copies are independent** (question 3). Editing an original (`PUT`, `PATCH /strategies/{id}`) changes no copy. Deleting an original (`DELETE /strategies/{id}`, unchanged from `main`: it hides the original) changes no copy and no negotiation: its copies stay live, keep applying, and can still be edited and detached. The answers show it: a copy's `copiedFrom.state` says whether its original is unchanged, changed or deleted since the copy was made (3.2). The 13 Dec draft left attachments of a deleted strategy live and unreachable (5.1, F6), and the first version of this document detached them (reason `strategy-deleted`); under the owner's answer neither applies, and that reason is not used.
- **The operator's owner move** (T13, the admin console) detaches the old owner's live copy on that listing in its own transaction (reason `owner-moved`). The rule of 2.5 already ignores a listing copy whose owner is not the listing's owner, so this only keeps the old owner's copy from being listed among their copies, and from applying again should the listing come back to them.
- **History, not removal.** A detached copy keeps its row with `DetachedAt` and a reason (`detached`, `replaced`, `owner-moved`), so the activity log of a later step (AST-10) can say which guardrails were in force when. No row is deleted.
- **The cap of question 5 does not count copies** (this document's reading, confirmed by the owner: 5.3, point C). The 100 are originals not deleted. Live copies are bounded already, at one per side per listing and per negotiation, so by the listing limit and the limits on starting negotiations; detached copies are history, bounded only by T18's pace (5.5, item 7). Counting copies would also make attaching fail for a person with 100 originals, which the owner did not ask for. Every copy keeps the 20 accepted terms limit: it uses the same validator.

### 2.5 The copy that applies

One function, `IStrategyResolver.ForSideAsync(negotiationId, sub)`, answers which copy applies to one side of one negotiation, with its name, body, guardrails and version as read in the same statement. T21's after-deal rule uses it; T22's guardrail check, its round count and its doorway read of a strategy must use it too, and never a strategy ID sent by the assistant, and never an original (2.9).

1. The caller must be a party to the negotiation; otherwise there is none.
2. That side's live copy on the negotiation applies (question 1 (a): the more specific one wins).
3. Otherwise, if that side owns the negotiation's listing, its live copy on the listing applies. A listing copy whose owner is no longer the listing's owner is ignored.
4. Otherwise none applies.

It is one SQL statement (the live copies of that side on the negotiation and on its listing, joined to the listing's owner), so on PostgreSQL it reads one consistent picture; the choice between the two rows is made in code. It does not read `Strategies` at all, so nothing done to an original changes its answer. A copy edited or detached after that statement does not change the answer already given (2.8). It does not filter on the negotiation's or the listing's status: the after-deal rule calls it after the move to Agreed, and each caller checks the statuses it needs (T22 its own).

### 2.6 The stricter after-deal rule (E3.6, E5.1, PRD decision 61)

- **The rule** (`StrategyAfterDealRule`, replacing `NoStricterRule` in the container) answers yes exactly when the copy that applies to the **listing owner's side** of the agreed negotiation (2.5) has `stricterAfterDeal` true (question 2 (a)): their copy on that negotiation, or else their copy on the listing. The other party's copy never decides what happens to the owner's listing.
- **Only stricter.** T13 asks the hook only for a repeatable listing (`OfferEndpoints.cs:293-301`), so nothing a strategy says can make a single item repeatable. T21 keeps that: the rule is never consulted for a single item.
- **Where it runs.** Inside the accept's transaction, on the accept's own database context, after the listing claim and the negotiation's move to Agreed, as T13 placed the hook. It reads and writes nothing else; a yes takes T13's single path (reservation with `ReservationReason.AfterDealRule`, the other live negotiations paused with their events, T17).
- **Whoever accepts.** It applies to every accept, by a person with a full key, a pass or (from T22) the doorway: it is a rule about the owner's listing, not a limit on an assistant.

### 2.7 Who may do what

| Caller (T20's list) | Originals and their guardrails | Copies: attach, edit, detach | The copy that applies |
|---------------------|--------------------------------|------------------------------|-----------------------|
| A participant key, or its token | Its own: create, read, edit, delete | Its own, made from its own originals, on its own listings and its side of its negotiations | Its own side, through `GET /negotiations/{id}/strategy` |
| A `full` bot key, or its token | As its owner (S6: a full key acts as its owner) | As its owner | As its owner |
| An `assistant` bot key, or its token | Refused, 403, by T20's `CallerScopeGate`: none of T21's routes is marked `AllowAssistantScope` | Refused, 403 | Only through the doorway, from T22 |
| The Platform with a pass for participant P | As P (the website's strategy pages, HLS P4.3) | As P | As P |
| The Platform alone | None (T20: 404 or 401; no strategy power, E6.1 "nothing else") | None | None |
| The operator | None: the console shows no strategy (`CoreOwner` denied), as today | None; the owner move detaches (2.4) | None |

The privacy rules gain two field classes (3.6): `StrategyGuardrails` (the guardrails of an original or a copy) and `StrategyAttachment` (a copy as such: its target, its times and `copiedFrom`). A copy's name is read with it; its body stays in `StrategyBody`. `User` reads and writes the new classes; `OwnAgent` reads them and never writes them; every other caller type, `Platform` and `CoreOwner` included, is denied. On `main` no strategy route asks the policy before a write (`StrategyEndpoints` only reads the owner and asks the policy for reading the body), so a denied write would protect nothing. T21 therefore asks it: every T21 write evaluates `FieldAction.Write` for the caller's principal, `FieldPrincipal.User(sub)` on the API routes, with the owner as the resource's owner (`FieldResourceContext.ForSelfProfile`, as the mapper does for the body): `StrategyGuardrails` for creating, editing and deleting an original and for editing a copy; `StrategyAttachment` for attaching, editing and detaching a copy. It answers 404, as for a strategy or copy that is not the caller's (a create, which has nothing to find, 403), when either is denied. On the API routes the caller is always that owner, so `User` is always allowed and no existing caller's answer changes: a full bot key and a pass act as `User` (T20), and only the doorway acts as `OwnAgent`. So even if a later route, or T22's doorway acting as `OwnAgent`, called the same code, the rulebook would still refuse an assistant any change to its own limits. `StrategyBody` keeps its rule as built (5.5, item 9).

### 2.8 Concurrency

Every write of T21 runs in one `EngineUnitOfWork` transaction, read committed on PostgreSQL, and takes its rows in this order:

| Path | Rows taken, in order |
|------|----------------------|
| Create an original | The caller's participant row (the hold a new listing takes, `ClaimForNewListingAsync`: active and not deleted; matching nothing answers 401, as T18's start does), then the count of its originals not deleted (question 5), then the insert |
| Edit an original (`PUT`, `PATCH`) | The strategy row, by a save that checks `Version` (a concurrency token, as `Artifacts.Version`) and moves it: the `version` sent, or, when none is sent, the one the engine read. A save that loses changes nothing and reads the row again: 404 when the strategy is now deleted, else 409 |
| Delete an original | The strategy row only (a conditional update where owner and not deleted, `IsActive` false, `Version` moved; it does not check the version read, so a delete is never refused because an edit landed first, as on `main`; matching nothing is 404). No copy is touched (question 3) |
| Attach to a listing | The original's row (hold: `Version` set to itself, where owner and not deleted), then its content read in the same transaction, after the hold, so the copy is exactly one committed state of the original; then the listing row (hold: `Version` set to itself, where owner, not removed, not Completed; a hold that matches nothing is followed by a read that tells 404 from 409); then that side's live copy on the listing (kept as it is in the exception of 2.4, else detached as `replaced`) and the highest version of that side's copies there; then the insert |
| Attach to a negotiation | The original's row (hold) and its content, then the negotiation row (hold, where the caller is a party, not soft-deleted, the status is Open or Paused, and `EndsAt` is null or later than the time of the request; a hold that matches nothing is followed by a read that tells 404 (not a party, unknown) from 409 (ended or past its end time)), then the old copy and the highest version, then the insert |
| Edit a copy (`PATCH`) | The copy is read and the body validated first. Then the target row (the hold of the attach on that kind of target, with its 404 and 409), then the copy, by a save that checks the copy's ID, that it is not detached, and its `Version` (the `version` sent, or the one read). A save that matches nothing changes nothing and reads again: 404 `No strategy is attached here.` when that side has no live copy there, else 409 |
| Detach | The target row (hold: the listing where owner, removed or not; the negotiation where party, any status, soft-deleted or not), then the copy |
| The operator's owner move (T13, changed) | Its rows as built, listing first; then the old owner's live copy on that listing |
| The accept (T13, unchanged order) | T16's key, the listing, the negotiation; then the rule's one read (2.5) of copies, **with no lock**; then T13's reservation, the other negotiations, the offers, the grants, T17's events |

**Why there is no deadlock.** The order across every path in the engine stays: request key (T16), participant (T18, T20), strategy (T21), listing, negotiations, offers (T13's R6), with copy rows only ever taken last. No path takes a listing or negotiation row and then a strategy row; editing a copy takes no strategy row at all, and deleting an original takes no other row. The accept reads copies without locking them. T20's bot and pass rows, and T18's counter rows (written by the counting step before the endpoint runs, in their own statement), are never taken together with a strategy or copy row.

**The races, and what each ends in:**

| Race | Result |
|------|--------|
| Two attaches by one owner to one listing (or one side of one negotiation), different originals | Both hold their own original's row, then queue on the target row. The second, after the first commits, detaches the first's copy and makes its own. Never two live copies; no 409 |
| Two attaches of the same original to one target, unchanged since | The second finds the first's copy (same original, same version, not edited) and changes nothing. One copy |
| Attach and detach on one target | Queue on the target row; the end state is that of the commit order |
| Attach and the original's delete | Both take the original's row first. Delete first: the attach finds it deleted, 404. Attach first: the copy is made; the delete then hides the original, and the copy stays live (question 3), its `copiedFrom.state` `deleted`. A copy is never made from an original after its delete has answered 204 |
| Attach and an edit of the original | Queue on the original's row (the hold does not move `Version`, so the edit is not refused because of it). The copy holds the original as committed before the edit or after it, never a mix |
| Two edits of one original, or two edits of one copy (for example one `PATCH` raising `lowestValue`, another lowering `highestValue`, each read from the same version) | The version check lets one commit; the other gets 409 and changes nothing, so neither edit silently overwrites the other (question 7 (a)). `guardrails`, when sent, replaces the whole set and is validated as one body, so `lowestValue` is never above `highestValue` in any case |
| An edit of a copy and a replace or a detach on the same target | Queue on the target row. Replace first: the edit's save matches nothing (its copy is detached), and the new copy's version is higher, so 409; detach first: 404 `No strategy is attached here.`. Edit first: the replace detaches the edited copy; the new copy is the original's |
| An edit of a copy and anything done to its original | Different rows; nothing waits and neither changes the other (question 3) |
| An edit of an original and the original's delete | Both write the original's row. Delete first: the edit's save matches nothing, re-reads, 404. Edit first: the delete deletes the edited original, 204 |
| Attach, detach, an edit of a copy, or the original's delete, against an accept on a repeatable listing | The accept's rule reads once, after its negotiation write. A copy change committed before that statement is seen; one committed after is not. The result is always that of one order of the two, and the deal record (T17) holds what was agreed. With the target holds, an attach to the negotiation, or an edit of the negotiation's copy, that wins the negotiation row is always seen by the accept; one that loses it finds the negotiation Agreed and gets 409. The original's delete has no effect on the rule at all |
| The operator's owner move and an attach or a copy edit on that listing | Queue on the listing row. Move first: the old owner's attach or edit matches nothing, 404. Attach or edit first: the move detaches the copy |
| Two creates at the cap | Queue on the participant row; exactly one makes the last allowed original, the other 409 |
| A doorway move (T22) and an edit of the copy that applies | T22 reads the copy that applies in its own transaction; an edit committed after that read does not change that move. T22's document says which rows it takes; it must take none of T21's before a listing or negotiation row |

SQLite runs one writer at a time, so these races are proved on PostgreSQL (section 6).

### 2.9 Where T21 touches other steps

| Step | Touch point |
|------|-------------|
| T13 | `IAfterDealRule` is given its strategy answer (2.6); `NoStricterRule` stays in the code for tests and for an engine that wants none, but is no longer registered. The owner move detaches the old owner's listing copy (2.4). `NegotiationDealAcceptTests` asserts the registered rule's type and changes |
| T16 | No request keys on strategy routes (T16's known limit stays): `PUT` and `DELETE` on a target are safe to repeat by their nature (2.4); a `PATCH` of a copy repeated with the same `version` is refused the second time (409), and one without `version` applies the same members again; `POST /strategies` is not safe to repeat (5.5, item 3) |
| T17 | No new event. Attaching, detaching or editing an original or a copy tells no one. The reservation a stricter rule makes sends T17's existing `listing-reserved` and `negotiation-paused`, which name no reason |
| T18 | Every new route is counted as T18 counts any change or read; the listing-size and page budgets do not apply. A strategy's or copy's body stays under T18's 1 MB request cap |
| T19 | The exit run's step 5 (`POST`, `PUT`, `GET`, another participant's `GET` with 404, `DELETE`, then `GET` with 404) keeps working unchanged: a `PUT` with only a name and a body still answers 200 and leaves the guardrails at their defaults; new members in the answer are additions. Its clean-up's `DELETE /strategies/{id}` behaves as on `main` (no copies are made in the run) |
| T20 | Relies on T20's `CallerScopeGate` (assistant keys refused on T21's routes by default, because none is marked), its pass (acts as `User`), its caller type `Platform` (denied by the new field classes), migration 23 (T21's is 24), and T20-13's walk of every endpoint, which then covers T21's routes. T20's verified-email rule does not apply to strategies |
| T53 | The safety and quality sets name guardrails in their cases; they must use T21's member names (`currency`, not the 13 Dec draft's `valueCurrency`), the meanings of 2.2, the round of 2.3, and test against the copy that applies, not the original |
| T22 | (1) Find the copy that applies only with `IStrategyResolver.ForSideAsync`, never from a `strategyId` the assistant sends (today's `AssistantInvokeRequest.StrategyId`), and never an original; the doorway's strategy read gives the copy's name and body. (2) With no copy applying, refuse every doorway change and let every doorway accept wait: E5.1 says an accept needs the owner unless the strategy says otherwise, and P5.2 lets the assistant act only where a strategy is attached (the 13 Dec draft of T22 let an accept go through with no strategy). (3) Use 2.2's meanings and `AcceptedTerms.Lists`. (4) Count rounds as 2.3 defines, with what 2.3 says T22 must add: the record of the assistant on each doorway history row, the count under the negotiation's lock, and the two platform limits as engine settings, each counted per side and changeable by the operator (question 4; questions 8 to 10, each (a)). (5) Consider making `StrategyBody` read-only for `OwnAgent` (AST-7; 5.5, item 9). (6) Decide whether the doorway's accept and decline can carry the mark of 2.3, item 2 |
| T38 | The Stage 2 exit run tests T21's channels for S7 (HLS version 15, S7): the strategy and copy answers, `GET /negotiations/{id}/strategy` by each party, and the pause a stricter rule causes |
| T24, T52 | A suspended participant's originals and copies stay as they are (T24 stops the participant acting). Account deletion deletes strategies (GA section 7's table), their copies with them; originals and copies are kept until T52 sets retention |
| T34 (website) | The strategy pages show each original with its guardrails and accepted terms and where copies of it are attached, and, on each listing and negotiation, its copy, editable there alone, with whether the original has changed or been deleted since (`copiedFrom.state`) and the way to update it (attach the original again, which drops the copy's own edits). They say that every accept will ask while "every accept waits" is on (HLS P4.3). They send the `version` they read with every edit, since only that protects a page left open (3.1) |

### 2.10 Release and rollback

- **What changes for callers on release:** the strategy answers gain `version`, `guardrails` and `copies`; `PUT` and `PATCH` on `/strategies/{id}` accept `guardrails` and an optional `version`; eight new routes (`GET`, `PUT`, `PATCH` and `DELETE` on `/artifacts/{id}/strategy` and on `/negotiations/{id}/strategy`); an edit that names an out-of-date `version`, or loses to an edit committed during its own save, gets 409 where the later one used to win, and an edit without `version` is accepted as before (question 7 (a)); a delete is never refused for a version and, as on `main`, only hides the original; the 101st original is refused (question 5 (a)); a name over 500 or a body over 10,000 characters is 400 (on `main` PostgreSQL refuses it and the caller gets 500). Before T22 nothing reads the guardrails except the stricter after-deal rule.
- **Migration 24** only adds (3.7). The new columns of `Strategies` have database defaults, so the previous release, which does not name them, still inserts valid strategies. Its migrate step refuses a database holding tables it does not know, so a rollback skips that step, as for T13 to T20. The previous release does not know copies; a strategy it deletes leaves its copies live, which is what T21 does too (question 3).
- **A rollback past T21** loses the stricter after-deal rule (a repeatable listing is again never reserved) and the copy routes; the copies stay in the database untouched and apply again when T21 is back. Nothing else changes, because nothing enforces guardrails before T22. After T22, a rollback past T21 would leave T22's code without its tables; T22's document carries that rule.

### 2.11 Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| A copy is its own row, holding everything the engine uses, with the original's ID for display only (question 3) | The owner's answer: a copy is adjusted on its target alone, and nothing done to the original alters an open negotiation. A row that holds all it needs makes that true by construction: no read of the original anywhere in the resolver, the rule or T22 | A link to the original with per-target overrides (an edit of the original would still reach every target); copies as rows of `Strategies` (the strategy list, the cap and T19's routes would each have to tell copies apart) |
| Copies addressed by their target (`/artifacts/{id}/strategy`, `/negotiations/{id}/strategy`): `PUT` attaches, `PATCH` edits, `DELETE` detaches | One copy per side and target is the rule; `PUT` replaces in one step and is safe to repeat without a request key; the owner can always find, edit and clear what is on a listing, whatever became of the original | Copies as children of the original with their own IDs (the 13 Dec draft's attachments), which loses the way to them once the original is deleted |
| Attaching the same original again makes a new copy, unless nothing changed | The owner's follow-up: copies never change on their own, and the person re-attaches to update. The exception keeps a retried `PUT` from growing the table | Always a new copy (retries grow the table); never a new copy for the same original (no way to update but editing by hand) |
| A copy's version one more than the last on its target | A page left open on a replaced copy is refused, never edits the new copy by chance | Version 0 for every new copy (a stale page's 0 matches the new copy); the copy's ID required with the version (a second member every caller must send) |
| Holds on the original's row and on the target row | Every race of 2.8 ends in one order, with no deadlock and no 409 for an ordinary replace; the copy is exactly one committed state of the original | Only the unique index (the 13 Dec draft): a 409 for a second attach, and a copy read from an original being changed |
| `Version` on originals and copies (question 7), optional in the request | An edit that names the version it read is refused when that read is stale, never silently overwrites the one before it (the rule E1.2 gives listings), so a person never loosens limits that someone else, or another of their own pages, has just tightened; optional, so today's callers keep working | Last write wins (`main`); the version required, as `If-Match` is for listings, which would refuse every edit by today's callers |
| The accepted terms as a list, checked as offer terms are | E5.5 compares an offer's whole terms with each listed one; a list matches that, and a term no offer could carry is a mistake worth refusing | One text with a term per line (the 13 Dec draft) |
| The guardrails in one nested object, the same in requests and answers, on originals and copies | One shape to learn; `PUT` replaces the whole set, `PATCH` with `guardrails` replaces the whole set | A nested request and a flat answer (the 13 Dec draft) |
| One resolver, one statement, copies only | T21's rule and T22's check can never disagree about which guardrails apply | Two lookups written twice (the 13 Dec draft: the after-deal rule took any of the two, T22's draft the more specific) |
| No event for strategy or copy changes | Strategies are the owner's private data; the Platform reads them with the user's pass when it needs to | An event per attach (it would reach the Platform's whole event feed and add a type T17's receivers must ignore) |
| `TargetKind` and `TargetId` columns | One unique index covers both kinds; no row can name both a listing and a negotiation | Two nullable columns (the 13 Dec draft), which nothing stops from both being set |
| Copies not counted in the cap of 100 (a reading, confirmed: 5.3, point C) | Live copies are already bounded by targets; counting them would refuse attaching to a person with 100 originals | Counting live copies too |

## 3. Specification

### 3.1 Routes

All need a participant credential (key, token, or T20's pass on a signed call). An assistant key is refused by T20's gate (3.4). Every answer about an original or a copy goes only to its owner.

| Route | Body | Answer |
|-------|------|--------|
| `POST /strategies` | `{"name"?,"strategyBody"?,"guardrails"?}` | 201 with the strategy (3.2) |
| `GET /strategies` | — | 200 with the caller's originals not deleted, newest change first, each with its live copies |
| `GET /strategies/{id}` | — | 200 with the strategy |
| `PUT /strategies/{id}` | `{"name"?,"strategyBody"?,"guardrails"?,"version"?}` | 200. Replaces name, body and guardrails; an absent member takes its default (null, or 2.2's defaults), as `PUT` treats name and body on `main`. No copy changes |
| `PATCH /strategies/{id}` | The same members | 200. Changes only the members given; `guardrails`, when given, replaces the whole set. No copy changes |
| `DELETE /strategies/{id}` | — | 204. Hides the original, as on `main`. No copy changes (question 3) |
| `GET /artifacts/{id}/strategy` | — | 200 with the owner's live copy on the listing, or `copy` null |
| `PUT /artifacts/{id}/strategy` | `{"strategyId"}` | 200, the same shape, with the new copy (2.4) |
| `PATCH /artifacts/{id}/strategy` | `{"name"?,"strategyBody"?,"guardrails"?,"version"?}` | 200, the same shape, with the edited copy |
| `DELETE /artifacts/{id}/strategy` | — | 204, also when nothing was attached |
| `GET /negotiations/{id}/strategy` | — | 200 with the caller's side: its own copy on the negotiation and which copy applies (2.5) |
| `PUT /negotiations/{id}/strategy` | `{"strategyId"}` | 200, the same shape |
| `PATCH /negotiations/{id}/strategy` | As for the listing | 200, the same shape |
| `DELETE /negotiations/{id}/strategy` | — | 204, also when nothing was attached |

`version`, when given on a `PUT` or `PATCH` of an original or a `PATCH` of a copy, must equal the stored one (the website's guard against an edit made from a stale page); when absent, the engine checks against the version it read. So a caller that sends no `version`, as every caller built today (T19's tool among them), is never refused for leaving it out; it is protected only against an edit that commits between the engine's own read and save, not against a page it read earlier. Listing edits differ: there `If-Match` is required (428 without it, `ArtifactEndpoints.IfMatchRequired`); requiring `version` here would refuse every edit made by today's callers, so it stays optional (question 7 (a)). `DELETE /strategies/{id}` takes no `version` and is never refused for one (2.8).

### 3.2 Shapes

```json
// POST /strategies → 201 (and every strategy answer)
{ "id": "5b1e…", "ownerParticipantId": "participant:3f0c…", "name": "TEST bikes",
  "strategyBody": "Open at the asking price.", "includesStrategyBody": true,
  "createdAt": "2027-01-05T14:00:00Z", "updatedAt": "2027-01-05T14:00:00Z", "version": 0,
  "guardrails": { "lowestValue": 80.00, "highestValue": 120.00, "currency": "USD", "maxRounds": 6,
                  "latestEndAt": "2027-01-31T00:00:00Z", "acceptNeedsOwner": true,
                  "acceptedTerms": ["Pick-up only", "Cash on collection"], "stricterAfterDeal": false },
  "copies": [ { "copyId": "e2f0…", "listingId": "9a7c…", "attachedAt": "2027-01-05T14:02:00Z", "updatedAt": null },
              { "copyId": "71b3…", "negotiationId": "c41d…", "attachedAt": "2027-01-06T09:00:00Z",
                "updatedAt": "2027-01-06T10:30:00Z" } ] }
// "copies": the live copies made from this original; "updatedAt" not null when the copy was edited

// A strategy made with no guardrails: every member present, with its default
"guardrails": { "lowestValue": null, "highestValue": null, "currency": null, "maxRounds": null,
                "latestEndAt": null, "acceptNeedsOwner": true, "acceptedTerms": [], "stricterAfterDeal": false }

// A copy, as it appears in the answers below
{ "copyId": "e2f0…", "name": "TEST bikes", "strategyBody": "Open at the asking price.",
  "includesStrategyBody": true, "version": 0,
  "attachedAt": "2027-01-05T14:02:00Z", "updatedAt": null,
  "copiedFrom": { "strategyId": "5b1e…", "version": 0, "state": "same" },
  "guardrails": { … the eight members, as on a strategy … } }
// "copiedFrom.version": the original's version when copied;
// "state": "same" (the original is unchanged since), "changed" (edited since) or "deleted"

// GET, PUT, PATCH /artifacts/{id}/strategy → 200
{ "listingId": "9a7c…", "copy": { … a copy … } }   // "copy" null when nothing is attached

// GET, PUT, PATCH /negotiations/{id}/strategy → 200 (the caller's side only)
{ "negotiationId": "c41d…",
  "attached": { … the caller's copy on the negotiation … },
  "applies": { "copyId": "71b3…", "from": "negotiation" } }
// "attached" null when the caller has no copy on the negotiation;
// "applies" null when no copy applies; "from" is "negotiation" or "listing"
```

Inside `guardrails`, a member sent as `null` or left out takes its default. The answer always carries all eight. `copiedFrom.state` is read in the same query as the copy (a join to the caller's own original, deleted or not); it is the owner's own data.

### 3.3 Validation

A wrong body is 400 in the validation shape `main` uses (`ValidationProblem`, key `errors`), listing every fault found. The same rules apply to an original and to a `PATCH` of a copy; attaching copies stored values without checking them again (2.4).

| Member | Refused when |
|--------|--------------|
| `name`, `strategyBody` | Over 500 and over 10,000 characters, the columns' sizes (`StrategyEntityConfiguration`, and the same sizes on copies), counted as PostgreSQL counts them (Unicode characters, not .NET's UTF-16 units), on the value as stored, so everything PostgreSQL accepts today still passes. `main` does not check them: SQLite stores a longer one and PostgreSQL refuses it, which the caller sees as 500 |
| `lowestValue`, `highestValue` | Below 0; more than two decimal places; 10^16 or more; `lowestValue` above `highestValue` |
| `currency` | Not three letters; missing while a value is set |
| `maxRounds` | Not 1 to 100 |
| `latestEndAt` | Not after the time of the request (checked only when `guardrails` is in the request and the value is another instant than the stored one, whatever offset it is written with, so a later `PATCH` of the name alone, or a `PUT` that sends back the guardrails it read, does not fail on an end time that has since passed) |
| `acceptedTerms` | More than 20 entries (question 5); an entry empty after trimming, over 2,000 characters, or with contact details (the messages of `OfferTerms`, with the entry's position); two entries the same after normalising |
| `strategyId` (attach) | Missing or not a GUID |
| `version` | Not a whole number from 0 up |

### 3.4 Errors

| Where | Case | Answer |
|-------|------|--------|
| Every T21 route | No credential, or one that fails | 401, as today |
| Every T21 route | An `assistant` key or its token (T20) | 403 `{"error":"An assistant key works only at the assistant doorway."}` (T20's text) |
| `/strategies/{id}...` | Unknown, deleted (also when deleted between the edit's read and its save, 2.8), or another participant's | 404, no body, as today |
| `PUT`, `PATCH /strategies/{id}`; `PATCH .../strategy` | `version` given and not the stored one; or another edit committed first; or, for a copy, the copy was replaced after it was read | 409 `{"error":"The strategy was changed by another request. Read it again.","version":<stored>}` (for a copy, the live copy's version) |
| `DELETE /strategies/{id}` | — | Never 409: a delete does not check the version (2.8) |
| `POST /strategies` | The caller already has 100 originals not deleted (question 5 (a)); copies do not count | 409 `{"error":"You have the most strategies allowed. Delete one first."}` |
| `/artifacts/{id}/strategy` | Listing unknown or not the caller's; for `GET`, `PUT` and `PATCH`, also removed (`DELETE` on the owner's removed listing detaches, 204) | 404, no body |
| `/negotiations/{id}/strategy` | Negotiation unknown or the caller not a party; for `GET`, `PUT` and `PATCH`, also soft-deleted (`DELETE` by a party of a soft-deleted negotiation detaches, 204) | 404, no body |
| `PUT .../strategy` | `strategyId` unknown, deleted or another participant's | 404 `{"error":"Strategy not found."}` |
| `PATCH .../strategy` | The caller has no live copy on that target (never attached, detached, or detached while the edit ran) | 404 `{"error":"No strategy is attached here."}` |
| `PUT`, `PATCH /artifacts/{id}/strategy` | Listing Completed | 409 `{"error":"A completed listing takes no strategy."}` |
| `PUT`, `PATCH /negotiations/{id}/strategy` | Negotiation Agreed, Closed or Expired, or Open or Paused past its end time (2.4) | 409 `{"error":"The negotiation has ended; it takes no strategy."}` |
| `PUT .../strategy` | Both the target and `strategyId` refused | The strategy's answer: the original's row is taken first (2.8). Neither order tells a caller anything about another's listing or negotiation, because each answer is the same for "not yours" and "does not exist" |
| Any route | T18's limits | 429 and 503 as T18 |

A refused request changes nothing.

### 3.5 Changes to existing routes and answers

- The strategy answers: `version`, `guardrails`, `copies` added; nothing removed or renamed. `GET /strategies` reads the caller's live copies in one more query, not one per strategy, and sorts in the database.
- `PUT /strategies/{id}`: the guardrails are replaced too (defaults when absent); the version check (409).
- `DELETE /strategies/{id}`: unchanged (it hides the original; no copy changes).
- The accept: the after-deal rule is the strategy's (2.6). Its answer is unchanged.
- The operator's owner move: also detaches the old owner's listing copy (2.4). Its answer and audit row are unchanged.
- No answer of a negotiation, offer, listing, search, event, history or connector changes.
- The README gains a section on strategies, guardrails, copies and attaching; the Postman collection gains the new routes and members.

### 3.6 Data model and privacy rules

| Table | Columns | Keys and indexes |
|-------|---------|------------------|
| `Strategies` (changed) | `LowestValue` decimal(18,2) null; `HighestValue` decimal(18,2) null; `Currency` text ≤ 3 null; `MaxRounds` int null; `LatestEndAt` null; `AcceptNeedsOwner` bool, default true; `AcceptedTerms` text null (a JSON array of strings; null means none); `StricterAfterDeal` bool, default false; `Version` (as `Artifacts.Version`: concurrency token, default 0) | As today |
| `AttachedStrategies` (new; one row per copy) | `Id` Guid; `OwnerParticipantId` text ≤ 256; `TargetKind` int (1 listing, 2 negotiation); `TargetId` Guid; `SourceStrategyId` Guid, no foreign key; `SourceVersion` (the original's `Version` when copied); `Name` text ≤ 500 null; `StrategyBody` text ≤ 10,000 null; the eight guardrail columns, as on `Strategies`; `Version` (concurrency token); `AttachedAt`; `UpdatedAt` null (set by each edit of the copy); `DetachedAt` null; `DetachReason` text ≤ 24 null (`detached`, `replaced`, `owner-moved`) | Primary key `Id`; `IX_AttachedStrategies_Live` unique on (`OwnerParticipantId`, `TargetKind`, `TargetId`) where `DetachedAt` is null; `IX_AttachedStrategies_Side` on (`OwnerParticipantId`, `TargetKind`, `TargetId`, `Version`), for a new copy's version; `IX_AttachedStrategies_Source_Live` on `SourceStrategyId` where `DetachedAt` is null, for a strategy's `copies` |

The unique index also serves the resolver (2.5), which always knows the side's sub. Both databases support filtered indexes. `SourceStrategyId` has no foreign key on purpose: the copy stands alone (question 3), and an original's removal, by T52's account deletion, must not be held up by its copies, which T52 deletes with the account.

The privacy rules gain two field classes, registered in `FieldPolicy`:

| Class | `User` | `OwnAgent` | `Counterparty`, `Stranger`, `Unauthenticated` | `Platform` (T20) | `CoreOwner` |
|-------|--------|-----------|------------------------------------------------|------------------|-------------|
| `StrategyGuardrails` (originals and copies) | Read, write, list | Read, list | Deny | Deny | Deny |
| `StrategyAttachment` (a copy as such) | Read, write, list | Read, list | Deny | Deny | Deny |

`StrategyMapper` gives the guardrails, the copies and their bodies only where the policy allows reading them, as it does for the body today.

### 3.7 Migration 24

`20261213204731_T21StrategyGuardrails`, the 13 Dec ID, in `main`'s style (as T15 to T20 kept theirs). After T20's `20261213175511_T20PlatformCaller` it is the 24th (`main` has 22 with T18; T19 adds none; T20 makes 23). Additions only: the nine columns of `Strategies`, the table `AttachedStrategies` and its three indexes. No raw SQL and no trigger. Detached copies are kept with their reason, but the table is not append-only: an edit and a detach update their row.

The lists that follow the schema:

- `DatabaseTableGrants`: `AttachedStrategies` in `MayChange`. The list has two kinds only (`DatabaseTableGrants.cs`: `MayChange` reads, adds, changes and removes; `ReadAndAddOnly` never changes), and an edit or a detach changes its row, so `MayChange` it is; that the engine never deletes a copy is kept by the code, and by `DatabaseCheckCommandTests`' scan for deletes (`HardDeleteTables` stays without it).
- `DatabaseCheck.CreatedColumns`: `AttachedStrategies` `AttachedAt`. `ChangedColumns`: `AttachedStrategies` `UpdatedAt` and `DetachedAt`; `Strategies` stays `UpdatedAt`, which every edit and the delete move (an attach does not move it: copying an original is not an edit of it).
- `SqliteDateTimeOffsetRewrite`: `Strategies.LatestEndAt`, `AttachedStrategies.LatestEndAt`, `AttachedAt`, `UpdatedAt` and `DetachedAt`.
- The migration pins: 24.

## 4. Security analysis

### 4.1 Who may attach, edit or detach a copy

Only the owner of the original, to their own listing or their own side of a negotiation they are a party to; and only the copy's owner edits or detaches it (2.4, 2.7). The checks are made at write time on held rows (2.8), so a listing that changed owner or a negotiation that ended between the read and the write is refused. Every other caller gets 404, the answer for a target that does not exist. A buyer cannot attach anything to the seller's listing, and cannot see or affect the seller's side of their negotiation. A copy cannot be made or edited for another participant: the original, the target, the side and the copy are all the caller's.

### 4.2 The assistant's limits

- **An assistant cannot change its own limits.** Every T21 route refuses an assistant key and its token (T20's gate, deny by default); the new field classes deny `OwnAgent` any write, and every T21 write asks the policy for its principal before it writes (2.7), so this second wall holds wherever the same code is called, independent of routes. An assistant cannot create, edit or delete an original, nor attach, edit or detach a copy.
- **An assistant cannot choose which limits apply.** The copy that applies is found by the engine from the database (2.5). T22 must use it and ignore any strategy the assistant names (2.9).
- **An assistant cannot outrun its round limit by changing copies.** The round count belongs to the negotiation, not to the copy (2.3, item 7), and only the owner can replace or edit a copy.
- **Limits are enforced by the engine, not by the model** (GA section 1, fact 2; AST-6). T21 stores and validates them; T22 checks every doorway move against them inside the engine. Until T22 the doorway is a stub that changes nothing (2.1), so no assistant can make a move that a guardrail would have to stop.
- **A full key is not bound** by guardrails (S6): it acts as its owner, as a person does, and its moves are not rounds (2.3, item 5). Only the stricter after-deal rule applies to every accept (2.6).
- **Text from the other side cannot reach the guardrails.** Offer terms are matched against the owner's list by exact normalised comparison (2.2), never interpreted.

### 4.3 What the engine refuses whatever is sent

A value outside 2.2's rules, an end time already passed, a listed term with contact details, an edit of an original or a copy that names a version no longer stored, or loses to an edit committed during its own save (409), a copy for someone else's listing or side (404), a copy attached to or edited on an ended negotiation, one past its end time, or a completed listing (409), a copy made from an original after its delete answered (prevented by the hold of 2.8), a strategy making a single item repeatable (the hook is never asked).

### 4.4 No identity before accept (S7)

- Originals, copies, guardrails and where copies are attached are shown only to their owner (the policy denies `Counterparty`, `Stranger`, `Unauthenticated`, `Platform` and `CoreOwner`). The other side never sees a copy, nor whether one exists.
- `GET /negotiations/{id}/strategy` answers only the caller's side; whether the other side has a copy, and what it says, is never shown, before or after an accept. The resolver is asked for the caller's own sub only.
- No answer of a negotiation, offer, history, search, listing or connector gains a member; no event is added; the reservation's reason is not in any answer or event (2.1).
- An original's and a copy's answers name only the owner's own sub, listings and negotiations.
- The only effect the other side can observe is the one the plan prescribes: when a stricter rule reserves a repeatable listing, the other live negotiations on it are paused and their parties told (E3.6). That tells them the item is taken, not who took it or why.

### 4.5 Logs

No strategy or copy body, guardrail value, listed term or target of a copy is written to logs. Errors name the route and the status, as today.

## 5. The 13 Dec draft, reviews, deviations, limits and questions

### 5.1 Where the 13 Dec draft falls short

| No. | What the draft does | On `main` now, or in the plan | In T21 |
|-----|---------------------|-------------------------------|--------|
| F1 | The unit (`ValueCurrency`) is any 1 to 8 characters | Offers take exactly three characters (`OfferPayload.cs:51`), so a strategy in `US$` or `DOLLAR` could never match a move (AST-2) | Three letters, upper-cased (2.2) |
| F2 | A unit without a value bound is refused | AST-2: moves in another unit are refused; that is useful on its own | Allowed alone (2.2) |
| F3 | No check that values are not negative, no limit on decimal places, an end time in the past accepted | Offer amounts are not negative and kept at two places; PostgreSQL rounds silently | Checked (3.3) |
| F4 | Accepted terms are one text "one per line", with no length per term, no contact check, no duplicate check, no normalising function; the answer gives it back as one string | E5.5 compares an offer's terms with each listed term, ignoring case and spacing; E3.12 checks every term an offer carries | A list, each entry checked as offer terms are, `AcceptedTerms.Lists` (2.2) |
| F5 | The request has a nested `guardrails` object; the answer has the same fields flat at the top level | — | One nested shape in both (3.2) |
| F6 | `DELETE /strategies/{id}` leaves its attachments live. The strategy then answers 404, so its attachment IDs cannot be read, and the detach route needs them: the listing is held by a strategy no one can see, and the unique index refuses any new strategy there (409). The owner cannot clear it | AST-1: a strategy can be deleted; E5.2: it can be detached | Under question 3, attaching makes a copy that stands alone: deleting the original changes no copy, and each copy is addressed by its target, so it can always be read, edited and cleared (2.4, 2.11) |
| F7 | The after-deal rule takes the stricter rule from any live attachment of the owner (listing or negotiation); T22's draft takes the negotiation's first. The two disagree when both exist | E5.2 does not say which applies when both exist | One resolver for both, reading copies only (2.5), question 1 |
| F8 | Attach takes any negotiation status (Agreed, Closed, Expired) and a Completed listing; it loads the listing's full content to check the owner; nothing holds the strategy or the target | Agreed and ended negotiations move no more (E3.5, E3.11) | Statuses checked on held rows (2.4, 2.8) |
| F9 | Attach and the strategy's delete race: the attach reads the strategy as live, the delete commits, the attach inserts, leaving a live attachment of a deleted strategy | — | Both hold the original's row first; the copy is made from one committed state, or not at all (2.8) |
| F10 | A second attach to the same target is 409 "already attached"; replacing needs a detach first, with its attachment ID | — | `PUT` on the target replaces in one step (2.4) |
| F11 | No version on strategies: two `PATCH`es can leave `lowestValue` above `highestValue`; `PUT` keeps the guardrails when absent while it clears name and body when absent | E1.2's rule for listings (a stale edit is refused, never overwritten) is the engine's way | `Version` on originals and copies, 409 (2.8); `PUT` replaces all (3.1) |
| F12 | No field class for guardrails or attachments: the mapper returns them with no policy check | GA C2: one rulebook; S6: an assistant is bound by guardrails | `StrategyGuardrails` and `StrategyAttachment`, `OwnAgent` read-only (3.6) |
| F13 | Assistant keys meet the strategy routes only through T20's draft gate on the path prefix `/assistant` (T20's F7); no test shows that an assistant key cannot change guardrails or attach | S6, AST-6 | T20's metadata gate, plus the policy, plus tests (T21-17, T21-18) |
| F14 | No cap on strategies; nothing on `main` caps them either | T18 bounds rate, not total | 100 originals, copies not counted (question 5, 2.4) |
| F15 | Two nullable columns for the target (`ArtifactId`, `NegotiationId`); nothing stops a row naming both or neither | — | `TargetKind` and `TargetId` (3.6) |
| F16 | `AcceptNeedsOwner` and `StricterAfterDeal` nullable, defaults only in code | The previous release inserts strategies without these columns | Not null with database defaults (3.6) |
| F17 | The owner move leaves the old owner's listing attachment live (the draft's rule ignores it, but the old owner's strategy still lists the listing) | T13's owner move | Detached as `owner-moved` (2.4) |
| F18 | Four tests on SQLite (store, attach and detach, two stricter-rule cases); none for races, PostgreSQL, the policy, assistant keys, the other side's view, the precedence, or T19's calls | — | Section 6 |
| F19 | Interleaved with T22 (`DoorwayToolExecutor`, `WaitingAccept`), T20 and T53 on one branch; T53's sets use the draft's member names | One task, one scope (General Plan rule 3) | T21 alone; T53 uses T21's names (2.9) |

What the draft gets right and T21 keeps: the eight guardrails as stored fields with "accept needs the owner" on by default; the stricter rule taken only from the listing owner's strategy and only asked for a repeatable listing; one live attachment (now a copy) per owner and target under a filtered unique index; attaching only one's own strategy to one's own listing or negotiation, 404 for everyone else; detached rows kept with their time; the 13 Dec migration ID.

### 5.2 The review of this document

The review and its re-check below read the document before the owner's answers of 22 December 2026, and are kept as they were made. Their section numbers are those of the versions they read (`2c0d834`, `f72bb50`): their 2.3 is now 2.4, 2.4 is 2.5, 2.5 is 2.6, 2.6 is 2.7, 2.7 is 2.8, 2.8 is 2.9, 2.9 is 2.10 and 2.10 is 2.11; their T21-14 (the delete detaching) is gone, T21-14 and T21-15 are now the copies' tests, and their T21-15 to T21-30 are now T21-16 to T21-31. Where the rework changed what they checked (the delete detaching, reason `strategy-deleted`, the attachment rows, question 7 as a question), the sections above and 5.3 govern. The review of the rework follows them.

**Independent review, 21 December 2026**, of `2c0d834`, against `main` (`c3fd9cc`), T20's task document (`claude/t20-platform-caller`, `57d2e0b`), T19's document and tool (`claude/t19-exit-run`, `bda8ece`), the 13 Dec draft (`2e21a4f`) and the plan items (PRD version 15, GA versions 14 and 15, HLS versions 14 and 15, General Plan version 13 and its tracker). Verdict: **accept after fixes**; the fixes below are made in this document.

| No. | Grade | Where | Finding, with evidence | Fix |
|-----|-------|-------|------------------------|-----|
| R1 | BLOCKING | 2.7, 2.9, 2.10, 5.4 | The version check changes built behaviour (two crossing edits: the last one wins on `main`, `StrategyEndpoints.cs:171-241` with no version, `Strategy.cs` with none) yet was listed under "not deviations". General Plan rule 2 sends every departure from what is built to the owner, and this document already does so for D3 and D5 | D7 and question 7; the version's reason stated as E1.2's "a stale edit is refused", not as combining (see R7) |
| R2 | SHOULD FIX | 2.3, 2.7, 3.4, T21-12 | The negotiation hold matched "Open or Paused" only. A negotiation past its end time keeps its stored status until a read or the pass expires it (`ExpiryOnRead.cs:40`, `NegotiationExpiryPass`), so an attach to it answered 200 although the document says an Expired one takes none; the accept's own write checks the end time (`NegotiationRepository.cs:114-122`). Soft-deleted rows were not excluded either | The hold also needs not soft-deleted and `EndsAt` null or later than now; past it, 409 with the ended message; a read after an empty hold tells 404 from 409; T21-12 tests both statuses past their end time |
| R3 | SHOULD FIX | 2.6, 4.2, T21-17 | "A second wall, independent of routes": no strategy route asks the policy before a write (`StrategyEndpoints.cs`: the policy is asked only for reading the body), so denying `OwnAgent` a write would protect nothing unless the code asks | Every T21 write asks `FieldAction.Write` for its principal; T21-17 proves a denied write changes nothing |
| R4 | SHOULD FIX | 3.3, T21-04 | `latestEndAt` was checked whenever `guardrails` was sent, so a `PUT` that sends back what it read (the website's edit page renaming a strategy) failed once the end time had passed, or had to drop the end time | Checked only when the value differs from the stored one; T21-04 extended |
| R5 | SHOULD FIX | 3.3, 2.9, 5.4, T21-03 | `name` (column of 500) and `strategyBody` (10,000) are not checked on `main` (`Strategy.Create` checks only the owner; `20261005000000_Baseline.cs:140-141`): PostgreSQL refuses a longer one and the caller gets 500, SQLite stores it. T21 rewrites the validation and promises every fault listed | Both checked with 400; recorded as a fault fixed, not a deviation; T21-03 on both databases |
| R6 | SHOULD FIX | 6 | T21-30 missed T20's `PlatformMigrationTests`, which T20-28 makes pin migration 23 as the last; the resolver's single statement (2.4), whose point is PostgreSQL's one picture, was proved on SQLite only | `PlatformMigrationTests` added to T21-30; `StrategyResolverTests` runs on both and is added to CI's PostgreSQL list; T21-15 counts the statements |
| R7 | NIT | 2.7, 2.10, T21-24 | With `guardrails` replaced whole on `PUT` and `PATCH`, two edits can never combine into lowest above highest; the version's real effect is that a stale edit is refused | Reasons reworded; T21-24 asserts the stored set is exactly the winner's |
| R8 | NIT | 3.7 | "`StrategyAttachments` may change (read, add, update; nothing deletes)": the grants have two lists only, and `MayChange` also removes (`DatabaseTableGrants.cs:13-14`) | `MayChange`, with the no-delete rule kept by code and by the delete scan |
| R9 | NIT | 5.6, question 2 | E3.6 says "a strategy attached to the agreed negotiation"; option (a) counted the owner's listing strategy in passing, without saying it is part of the reading | Option (a) says so, with the reason (E5.2) |
| R10 | NIT | 2.3, 5.4 | E3.11 allows no action in a Paused negotiation but closing, and E1.2 forbids editing a Reserved listing; attaching to either needed saying why neither is touched | Stated: attaching changes neither row; listed as not a deviation; T21-12 checks the rows are unchanged |
| R11 | NIT | Header, 1, 4.2 | S6 (T20's row) and S7 (T19's row) sat in the scope table as if built here; the General Plan's row lists E5.1 and E5.2 only; GA section 1 calls its points "facts", not "principles"; HLS version 15 was not mentioned | Marked as constraints T21 keeps, with the E5.1 reading of the stricter rule; "fact 2"; HLS version 15 checked and named in the short names |
| R12 | NIT | 2.2, 2.4, 2.7, 2.9, 5.5 | Small gaps: the comparison named both "ordinal" and "invariant"; a participant hold matching nothing had no answer; a rollback's delete leaves live attachments of a deleted strategy; replaces grow the table with no bound but T18's rate; a removed or completed listing's attachment stays live; a `PUT` without `guardrails` clears the stricter rule | `OrdinalIgnoreCase`; 401 as T18's start; such attachments ignored everywhere and replaced by the next attach (T21-15); known limits 7, 11 and 14 |

Checked and found true: every file and line `main` is cited at (`FieldPolicy.cs:82-88` and `:224-235`, `OfferEndpoints.cs:293-301`, `DependencyInjection.cs:116`, `AssistantService.cs:53-77`, `OfferPayload.cs:45-61` and `:51`, `OfferTerms` with 2,000 characters and its contact check, `ArtifactValue`, `StrategyRepository.GetByOwnerAsync` sorting in memory, `ClaimForNewListingAsync`, T18's 120 changes a minute for `POST`, `PUT`, `PATCH` and `DELETE` and its 1 MB cap, `AssistantInvokeRequest.StrategyId`); 22 migrations on `main`, T20's `20261213175511` after T18's `20261213171329`, and T21's `20261213204731` after both and before every later 13 Dec ID; the existing classes T21-30 names, and the migration pins in them; T19's step 5 and its clean-up (`ExitRunner.cs`: `POST`, `PUT` with name and body, `GET`, the others' 404, `DELETE`, `GET` 404) keep working; T20's gate (deny by default on endpoint metadata, the 403 text), a bot key and a pass acting as `User`, the Platform alone acting for no one; E5.1, E5.2, E3.6, S6 and S7 unchanged in HLS version 15; the 13 Dec draft's shortcomings F1, F6, F7, F10 and F16 as described. The lock order was walked for every pair of T21's paths with the accept, the owner move, the listing removal, the expiry and pause passes, T18's participant hold and T20's bot rows: no path takes a listing or negotiation row before a strategy row, the strategy delete and the owner move meet only on attachment rows and hold nothing the other waits for, so there is no cycle. The accept's unlocked read is safe: attaches and detaches queue on the listing or negotiation row the accept takes first, and an edit or delete that commits after the read is the same as one made after the accept. On the questions: a `full` bot attaching and editing is right by S6 ("a full key acts as its owner and is bound by neither"), so no question is needed; a buyer cannot reach the after-deal rule under question 2 (a), because the rule asks only for the listing owner's side and a buyer can attach nothing to the listing.

**Re-check, 21 December 2026**, of `f72bb50` by a second independent reviewer, against the same sources and the plan versions written on 21 December (HLS 15, GA 15, PRD 16, General Plan 14). Verdict: **accept after fixes**; the fixes below are made in this document. R1 to R12 are confirmed as right and consistent with the sections, tests, migration, limits and questions. On R1: `Strategy` has no version and `UpdateStrategy` and `PatchStrategy` save what they are sent, so the 409 is a change to built behaviour and belongs with the owner; a caller that sends no `version` is accepted (3.1), so T19's tool and every caller of today keep working. On R2: the accept's own write checks the end time and soft deletion (`NegotiationRepository.AgreeAsync`); a party learns nothing from the 409 it could not read in the negotiation itself, and a non-party gets 404 before any status is told. On R3: `FieldAction.Write` exists and `FieldPolicy` evaluates it for registered classes; the API routes pass `User` with the owner as the resource's owner, and T20 makes a full bot and a pass `User`, so no existing answer changes. On R5: the baseline makes the columns `varchar(500)` and `varchar(10000)` on PostgreSQL and no handler catches the refusal, so the 500 is real and 400 fixes a fault.

| No. | Grade | Where | Finding, with evidence | Fix |
|-----|-------|-------|------------------------|-----|
| C1 | SHOULD FIX | 3.1, 2.9, 2.10, 4.3, 5.4, question 7 | With `version` optional, only a caller that sends it is protected from a page opened earlier; question 7 promised that protection to everyone. "This is how listing edits already work" left out that a listing edit must send `If-Match` (428 without, `ArtifactEndpoints.IfMatchRequired`). "Changes that do not overlap work as today" read as "touch different members", but two changes that cross are refused even then, where `main` saves both | 3.1 says who is protected and why `version` stays optional; question 7 (a), D7, 2.9, 2.10, 4.3 and T34's row reworded; T21-06 extended |
| C2 | SHOULD FIX | 2.7, 3.4, T21-06 | The delete used the version-checked save, so a delete crossing an edit answered 409, which 3.4, 2.9 and question 7 did not say and `main` never does; an edit that lost to a delete answered 409 for a strategy that no longer exists | The delete is a conditional update that does not check the version (never 409); an edit that loses re-reads, 404 when deleted; a race row added |
| C3 | NIT | Short names, 2.8 | HLS version 15 was said to leave S7 as version 14 has it (repeated in the checks above); version 15 adds that the channels T19 does not test are tested by the Stage 2 exit run (T38). The other 21 December versions were not named | Short names corrected; a T38 row in 2.8 |
| C4 | NIT | 3.3, T21-03 | The length check did not say how characters are counted: .NET's `Length` counts UTF-16 units, PostgreSQL counts characters, so a name PostgreSQL stores today could have been refused | Counted as PostgreSQL counts; T21-03 extended |
| C5 | NIT | 2.3, 2.6, 2.7, 3.3, 3.4, T21-13, T21-17 | A detach on a negotiation the operator deleted answered 404, although 2.3 lets a detach work whatever the target's status, as for a removed listing; the listing hold had no read telling 404 from 409; `latestEndAt`'s "differs" did not say "another instant"; `version` could be negative; a denied create answered 404 | Each stated; T21-13 and T21-17 extended |

Also checked and found true: the 21 December plan versions leave T21's items, the AST items, decisions 30, 61, 65 and 67 and the General Plan's row T21 unchanged; the operator's owner move claims the listing at its `Version` and `UpdatedAt` (`AdminEditEndpoints.cs`), which an attach's hold leaves as they are, so an attach never makes the move fail; the lock order walked again with the delete as a conditional update: unchanged, no cycle; on a repeatable listing that a stricter rule has reserved, every other negotiation is paused, so no accept can reach the rule again until the owner reopens, and one that did would meet T13's "agreed elsewhere" refusal; every change to built behaviour is now among the questions (D3, D5, D7), and the 400 for an over-long name or body and the policy asked on every write change no answer a caller gets today other than the 500, which becomes 400.

**Review of the rework, 22 December 2026**, of `58411df` and the proposed private plan changes, by an independent reviewer, against the owner's answers and follow-ups, `main` (`3d60645`), and the accepted plan versions (HLS 15, GA 15, PRD 16, General Plan 14). Verdict: **accept after fixes**; the fixes below are made in this document, and in the proposals kept outside it.

| No. | Grade | Where | Finding | Fix |
|-----|-------|-------|---------|-----|
| W1 | SHOULD FIX | 5.3 rows 5 and 7, 2.4 | "Copies do not count toward the 100" and "the version check applies to copies" were shown as the owner's answers; they are this document's readings. The quotes corrected the owner's spelling without saying so | Marked as readings; points C and D in 5.6; D5 and D7 name them; "(spelling corrected)" after each quote |
| W2 | SHOULD FIX | 2.3, D4 | The follow-up said a plain yes or no is not a round "unless the assistant marks it as one"; 2.3 said never. A close not being a round, and the count not reset by a new copy, are readings too | 2.3 item 2 follows the follow-up's words, with no such mark today and T22 deciding whether to add one; points A and B; D4 lists them |
| W3 | SHOULD FIX | 2.3, the proposals | Counting both sides' rounds together under E5.7 was a reading presented as plan text | Taken out of the proposed plan text; question 10 |
| W4 | SHOULD FIX | 5.6, question 8 | The question did not name E6.4's safety limit per participant, nor offer per side against both sides together, whose risk is that one side's cheap reads lock the honest side out | Rewritten: per side or together, with the risk; per side recommended |
| W5 | SHOULD FIX | 7, T21-31 | Pieces did not each keep CI green: the migration pins, the repository fakes, the registered rule and the CI list were left to the last piece | Each change in the piece that needs it; each class added to CI's list by the piece that adds it; T21b split into T21b (copies and routes) and T21c (the resolver and the owner move) |
| W6 | SHOULD FIX | T21-10 | Attaching the same unchanged original after its copy was edited was not tested | T21-10 extended |
| W7 | SHOULD FIX | 5.4, the proposals | The cap (D5) and the version check (D7) change built strategy routes, so the GA's labelling rule needs a **Changed** item; the GA was not listed | 5.4 lists the GA (section 3, and section 6's two lines) |
| W8 | SHOULD FIX | The proposals | The cap was called task detail in one place and written into the HLS in another | Made consistent |
| W9 | NIT | 2.1, 2.3, 2.5, 5.4, line on E5.7 | The doorway already evaluates the policy as the owner's agent (`AssistantService.cs:51`), and the point is that nothing is stored with a move; T20's bot is not on `main`; the resolver's status rule was not stated; row T22 of the General Plan had two descriptions; E5.7 was quoted word for word | Each stated or corrected; E5.7 cited by number only; row T22 unchanged, with a note |

**Re-check of the rework's fixes, 22 December 2026**, of `8b5cd19`: W1 to W9 confirmed; left open and now fixed: T21a also adds the copy's entity and database configuration with migration 24, so the pending-model check passes from T21a; the check that copies do not count moves from T21-09 to T21-10 (T21b), and that a copy of a deleted original still applies from T21-14 to T21-16 (T21c); question 10 says what happens past the limit and cites E5.7 by number; 5.3 quotes the option the owner chose in the follow-up to question 3.

### 5.3 The owner's decisions

Given on 22 December 2026, between about 06:35 and 06:42 ET, to the seven questions of the first version of 5.6 (questions 1 to 7 there), with three follow-ups asked and answered the same morning. Two answers are new designs in the owner's own words; the rest chose the recommended option. Where this document reads more into an answer than the owner said, the row says so; those readings were put to the owner as points A to D (5.6) and confirmed. Questions 8 to 10 and the points were answered on 22 December 2026 at about 07:43 ET, all as recommended, in the owner's words: "all recommended for T21 questions 8 to 10 and points".

| No. | Question | The owner's answer | Applied in |
|-----|----------|--------------------|------------|
| 1 | A person has a strategy on a listing and another on one of its negotiations: which applies there? | (a): the one on the negotiation applies there; the listing's applies to the listing's other negotiations | 2.5; D1 |
| 2 | Whose strategy can make a deal on a repeatable listing hold the item like a single one? | (a): only the listing owner's, whether on that negotiation or on the listing | 2.6; D2 |
| 3 | What happens when a person deletes a strategy that is attached somewhere? | **A new design.** In the owner's words: "Listing must have a copy of strategy, which user can adjust (not breaking other listings strategies, which originated from the same strategy). So, deletion of strategy does not delete or alter in any way open negotiations." (spelling corrected). Follow-up: when the person later edits the original, the copies already attached **stay as they are**; the option the owner chose read: "Copies never change on their own; the person re-attaches or edits a copy to update it. Nothing changes under a running negotiation by surprise." So attaching puts a separate copy on the listing or negotiation, which can be adjusted there alone, and deleting the original changes no copy and no open negotiation | 2.4, 2.5, 2.8, 2.11, 3.1 to 3.7, 4; D3 |
| 4 | What counts as a round, for a strategy's maximum number of rounds? | **A new definition.** In the owner's words: "Each information message from agent to other side agent, which agent decide can count for one round. For example every message with offer - definitely a round. Message which is simple Yes/No answer - not a round. Note: There must be global restriction on number of rounds between agents (or on number of LLM calls) to avoid infinite loops and unnecessary LLM spends." (spelling corrected). Follow-ups: a round is a message the person's assistant sends to the other side that carries a move; every offer or counter is a round; a plain yes or no (accept, decline, a short reply) is not, unless the assistant marks it as one; only what the person's assistant sends counts; offers made by hand do not use up the limit. The global restriction lives in T22, both of them: a platform-wide limit on assistant rounds per negotiation **and** a limit on assistant model calls per negotiation per day, as engine settings, on top of each strategy's own limit | 2.2, 2.3, 2.9 (T22), 4.2; D4; questions 8 and 10; points A and B |
| 5 | How many strategies may one person keep, and how many accepted terms may one strategy list? | (a): at most 100 strategies not deleted and 20 accepted terms per strategy, fixed in the engine. This document's reading, confirmed by the owner (point C below): copies do not count toward the 100 (2.4, with the reason), and the 20 applies to copies too | 2.2, 2.4, 3.3, 3.4; D5 |
| 6 | What should a strategy's latest end time stop? | (a): the assistant only; the negotiation goes on and the person can still act by hand | 2.2; D6 |
| 7 | What happens when a strategy is changed from an out-of-date page? | (a): the version check, optional in the request, never on a delete. This document's reading, confirmed by the owner (point D below): it applies to copies too | 2.4, 2.8, 3.1, 3.4; D7 |
| 8 | Should the daily limit on an assistant's calls in a negotiation count each side on its own, or both sides together? | (a), each side on its own: each side's assistant may make up to the limit of doorway calls on that negotiation each day (UTC), reads and refused moves included; past it, that side's assistant is refused there until the next day and its owner is told; the other side's assistant is not affected | 2.3 (what T22 must add, item 3), 2.9 (T22); D4 |
| 9 | Can the operator change the two new limits in the admin console? | (a): yes, on the admin console's settings page, every change recorded, as for the other settings (HLS A6) | 2.3 (what T22 must add, item 3), 2.9 (T22); D4 |
| 10 | Should the platform limit on assistant rounds in a negotiation count each side on its own, or both sides together? | (a), each side on its own: each side's assistant may make up to the limit of rounds in that negotiation; past it, that side's assistant's moves there are refused and both owners are told | 2.3, 2.9 (T22); D4 |

**Points A to D**, confirmed with questions 8 to 10: **A**, a close is not a round (2.3, item 3); **B**, replacing or editing a copy does not reset the round count (2.3, item 7); **C**, the limit of 100 counts only the originals a person keeps, not their copies, and the limit of 20 accepted terms applies to copies too (2.4); **D**, the version check of question 7 applies to copies too (2.4).

### 5.4 Deviations from the plan

Each was answered by the owner (5.3). Where an answer completes or changes an HLS item, the HLS is written first, as General Plan rule 2 and the HLS's own rule 2 ask, before that piece is built. **Questions 3 and 4 change HLS version 15** (accepted 22 December 2026), and questions 1, 2, 5, 6 and 8 to 10 and points A to D complete it; together they are written as HLS version 16, with General Plan version 15 and GA version 16, before T21a starts (section 7). The items, by number only:

- **HLS:** E5.1 (the round, the latest end time, the two caps of question 5), E5.2 (attaching makes a copy; the copy that applies; originals and copies independent), E3.6 (the listing owner's copy decides the stricter rule), E5.7 (the two platform limits: assistant rounds per negotiation, assistant calls per negotiation per day, as engine settings, on top of each strategy's limit; each counted per side, questions 10 (a) and 8 (a)), S6 (an assistant key is bound by E5.7's limits, both of them), P4.3 (the website's strategy pages show and edit copies), section 6 (the sizes of E5.7's two limits left to T22). A6 (question 9 (a): the operator changes both limits on the settings page, each change recorded).
- **General Plan:** row T22 is unchanged (its HLS items, E5.3 to E5.7, E6.4 and A6, already hold the limits), with a note under the Stage 2 engine table saying that its "limit on rounds" means E5.7's two platform limits and the count of each side's rounds; row T21 also names E3.6, the strategy's part, which it builds (rule 3); the status line and the change notes.
- **GA:** a new entry in section 3 with two **Changed** items, because the cap of 100 (D5) and the version check (D7) change the built strategy routes (AST-1 is built), and the GA's labelling rule puts every change to what is built in section 3; in section 6, the line on attaching (now a copy) and the line on the platform limit on rounds (now two limits).

| No. | Deviation or gap filled | Plan item | Question |
|-----|-------------------------|-----------|----------|
| D1 | When a person has a copy on both a listing and one of its negotiations, the negotiation's applies (a gap: the item does not say) | E5.2 | 1 |
| D2 | Only the listing owner's copy can make the after-deal rule stricter (a reading of "a strategy attached to the agreed negotiation") | E3.6, E5.1 | 2 |
| D3 | Attaching puts a copy of the strategy on the target, which its owner edits there alone; editing or deleting the original changes no copy and no negotiation (a change to E5.2's words, "a strategy can be attached"; nothing built changes: on `main` strategies are linked to nothing, and the delete stays as built) | E5.2, P4.3, AST-4, GA section 6 | 3 |
| D4 | What a round is: each offer or counter the side's assistant sends; an accept, a decline or any other message only when the assistant marks it as one (no such mark exists today, and T22 decides whether to add one); moves by hand never (a gap). Two readings, confirmed by the owner: a close is not a round (2.3, item 3; point A), and the count is not reset when the copy is replaced or edited (2.3, item 7; point B). The two platform limits of T22, one of them new (assistant calls per negotiation per day), each counted per side (questions 10 (a) and 8 (a)) and changeable by the operator in the admin console (question 9 (a)) | E5.1, E5.7, S6, A6, GA section 6 | 4; 8, 9, 10; points A, B |
| D5 | At most 100 strategies per participant (a new limit on built behaviour, so a GA **Changed** item) and at most 20 accepted terms per strategy. A reading, confirmed by the owner: copies do not count toward the 100, and the 20 applies to copies (point C) | AST-1, E5.1, GA section 3 | 5; point C |
| D6 | The latest end time stops the assistant only (a gap) | E5.1 | 6 |
| D7 | An edit of an original or a copy that names an out-of-date version, or that loses to an edit committed during its own save, is refused (409) where every edit is saved and the later one wins today (a change to built behaviour, so a GA **Changed** item); an edit that names no version is still accepted. A reading, confirmed by the owner: the same check on copies (point D) | AST-1, GA section 3 | 7; point D |

Not deviations, recorded so the review can check them: `PUT` replacing the guardrails as it already replaces name and body; a name or body longer than its column refused with 400 (today PostgreSQL refuses it and the caller gets 500, a fault, not a behaviour); attaching to, or editing a copy on, a Paused negotiation or a Reserved listing (neither row changes, 2.4, so E3.11 and E1.2 are not touched); the unit allowed alone (AST-2); listed terms refused when no offer could carry them (E3.12); copies addressed by target; no event for strategy or copy changes; the operator still sees no strategy (`CoreOwner` denied, as for the body today); every T21 write asking the privacy rules for `Write` (2.7: on the API routes the caller is always `User`, so no answer changes for any caller of today); the delete of an original, which stays as built.

### 5.5 Known limits

1. **Guardrails bind nothing until T22**, except the stricter after-deal rule. The doorway stays a stub until then (2.1), and no round is counted before T22.
2. **A full key is not bound** by guardrails (S6). A person, or a full bot, can always act outside their own copy, and their moves are not rounds.
3. **Creating a strategy is not retry-safe** (T16's known limit): a create whose answer is lost and is sent again makes a second strategy. The caller can read `GET /strategies` first, as T19's tool does.
4. **No check that a copy's currency matches the listing's values.** A listing may have several values or none (`ArtifactValue`). A copy in EUR on a USD listing makes T22 refuse every doorway move there; the website (T34) can warn.
5. **A copy's edits take effect at once** wherever it applies: a listing copy in every negotiation on that listing that has no copy of its own, loosening as well as tightening. A doorway move already past its read uses what it read (2.8). Editing an original takes effect nowhere until it is attached again.
6. **Copies do not follow their original.** A person who changes an original and wants it on their listings attaches it again on each, which drops each copy's own edits. The answers say which copies are behind (`copiedFrom.state`), so the website can offer it; the engine has no "update every copy" call.
7. **Retention and growth.** Deleted originals and detached copies are kept with no end date, until T52 sets retention and account deletion. Each replace or detach leaves one more copy row, of up to about 60 KB (a body of 10,000 characters and 20 terms of 2,000), so a participant who keeps re-attaching different originals grows the table at the pace of T18's changes a minute (120), as offers grow the offer history; attaching the same unchanged original again adds nothing (2.4). Nothing else bounds it before T52.
8. **The body is not checked** for contact details. It is shown only to its owner and their assistant; what reaches an AI model is T32's fixed field list (S4).
9. **`StrategyBody` stays writable by `OwnAgent`** in the policy, as built. No route lets an assistant write it, every T21 write also asks for `StrategyGuardrails` or `StrategyAttachment`, which deny it, and T20's gate refuses assistant keys on the strategy routes. AST-7 (an assistant's instructions cannot be changed through it) argues for read-only; left to T22, which builds the doorway's strategy read (2.9).
10. **The list of strategies is not paged**; with question 5 (a) it holds at most 100. **There is no list of all of a person's copies**: copies are listed under their original, and a copy whose original is deleted is found on its listing or negotiation (`GET .../strategy`), which the website reads for the pages it shows.
11. **Inert copies stay live**: a listing copy while the listing is paused, held, completed or removed, a negotiation copy after the negotiation ends. They do nothing, still show among the original's `copies`, and can be detached at any time.
12. **The operator cannot read strategies or copies**, so support cannot see a user's guardrails.
13. **Postman** is updated in piece T21e, after the routes settle.
14. **A `PUT` without `guardrails` clears them** on the original (2.2's defaults: no bounds, `stricterAfterDeal` false), as `PUT` already clears an absent name and body. It is the owner's own call; a client that only means to rename sends `PATCH`, or sends back the guardrails it read. No copy changes.

### 5.6 Questions and points for the owner

**All answered (5.3).** Questions 1 to 7 on 22 December 2026 at about 06:35 to 06:42 ET; questions 8 to 10 and points A to D at about 07:43 ET the same day, each as recommended. They are kept below as they were asked. Three questions came from the answer to question 4; the four points were this document's readings of the answers, beyond what the owner said.

**Question 8. Should the daily limit on an assistant's calls in a negotiation count each side on its own, or both sides together?** You asked for a limit on model calls, so that two assistants cannot loop and run up costs. The engine never sees a model call: an assistant asks its model somewhere else, then calls the engine's assistant doorway to read or to act. So the engine counts the doorway calls made on that negotiation in each day (UTC), reads and refused moves included. The plan already has a separate safety limit on all of one person's doorway actions in a period (HLS E6.4, also built in T22); this new limit is per negotiation and per day.

- (a) Each side on its own: each side's assistant may make up to the limit of calls on that negotiation each day. Past it, that side's assistant is refused there until the next day, and its owner is told. The other side's assistant is not affected.
- (b) Both sides together: the two assistants share one count. Past it, both are refused there until the next day, and both owners are told. The risk: one side's assistant could use up the day's calls with cheap reads and lock the honest side's assistant out of that negotiation.

Recommended: (a). A loop between two assistants still stops, after at most twice the limit, and no one can use up the other side's allowance.

**Question 9. Can the operator change the two new limits in the admin console?** The plan already lets the operator change the pause limit and the safety limit there (HLS A6).

- (a) Yes: both limits are on the admin console's settings page, and every change is recorded, as for the other settings.
- (b) No: they are engine settings changed only by a new release.

Recommended: (a). If two assistants are found looping, or a limit stops honest negotiations, the operator can change it at once; T22 already builds A6's settings.

**Question 10. Should the platform limit on assistant rounds in a negotiation count each side on its own, or both sides together?** HLS E5.7 sets this limit but does not say whose rounds are counted. Each person's strategy also has its own limit, which counts only that person's side.

- (a) Each side on its own: each side's assistant may make up to the limit of rounds in that negotiation. Past it, that side's assistant's moves there are refused, and both owners are told. A loop stops after at most twice the limit.
- (b) Both sides together: the negotiation gets that many assistant rounds in all, and then every assistant move there is refused. One side's assistant, by offering quickly, could use up most of them.

Recommended: (a), the same rule as question 8 and as each strategy's own limit, so the number means the same thing everywhere.

**Points to confirm:**

- **Point A. A close is not a round.** Closing a negotiation carries no offer and ends it, so it does not use up a round (2.3, item 3). Recommended: confirm.
- **Point B. Replacing or editing a strategy's copy does not reset the round count.** The count belongs to the negotiation: if the person attaches a new copy or lowers the limit, the assistant's rounds so far still count, and a limit already passed stops it at its next offer (2.3, item 7). Recommended: confirm; otherwise attaching again would give an assistant a fresh set of rounds in the same negotiation.
- **Point C. The limit of 100 counts only the strategies a person keeps, not the copies on their listings and negotiations; the limit of 20 accepted terms applies to copies too.** Each listing or negotiation holds at most one copy per person, so copies are already limited (2.4). Recommended: confirm; counting copies would stop a person with 100 strategies from attaching any.
- **Point D. The version check of question 7 applies to copies too.** A change to a copy made from an out-of-date page is refused, as for a strategy (2.4). Recommended: confirm; it keeps an older page from undoing a limit just tightened on one listing.

## 6. Tests

Each class runs on SQLite unless its name ends `PostgresTests`; the classes marked "both" run on SQLite and in CI's PostgreSQL job. CI's PostgreSQL job runs an explicit list (`.github/workflows/ci.yml`); each piece of section 7 adds by name the classes it brings, so CI runs them from that piece on: `StrategyGuardrailTests`, `StrategyAttachTests`, `StrategyCopyTests`, `StrategyResolverTests`, `StrategyAfterDealRuleTests`, `StrategyRacePostgresTests`, `StrategyAfterDealRacePostgresTests` and `StrategyMigrationTests`. `NegotiationDealAcceptTests` is already in it (the filter `NegotiationDeal`).

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T21-01 | Create with all eight guardrails: stored and answered in the nested shape; `currency` upper-cased; terms kept as sent; `version` 0; `copies` empty | `StrategyGuardrailTests` (both) |
| T21-02 | Create with none, and a strategy made before T21 (a row written without the new columns): every member at its default, `acceptNeedsOwner` true, `stricterAfterDeal` false, `acceptedTerms` empty | `StrategyGuardrailTests` (both) |
| T21-03 | Each refusal of 3.3, each with its message, and all faults of one body listed together; nothing stored; a name of 501 and a body of 10,001 characters are 400 on both databases (no 500 on PostgreSQL), and 500 and 10,000 pass, also when written in characters outside the Basic Multilingual Plane (two UTF-16 units each); the same refusals on a `PATCH` of a copy | `StrategyGuardrailTests` (both), `StrategyCopyTests` |
| T21-04 | `latestEndAt` in the past refused only when `guardrails` is sent with a value other than the stored one; after the end time has passed, a `PATCH` of the name alone and a `PUT` that sends back the guardrails it read both succeed, and a `PUT` with another past time is 400; the same on a copy; attaching an original whose end time has passed makes a copy with it (no 400) | `StrategyGuardrailTests`, `StrategyCopyTests` |
| T21-05 | `PUT` without `guardrails` resets them to their defaults; `PATCH` without `guardrails` keeps them; `PATCH` with `guardrails` replaces the whole set; the same `PATCH` rules on a copy | `StrategyGuardrailTests`, `StrategyCopyTests` |
| T21-06 | `version` on an original (question 7 (a)): a stale one is 409 with the stored version, nothing changed; the right one passes and moves it; an edit without `version` from a fresh read is 200 (today's callers); an edit without `version` whose read is overtaken by another edit's commit (a hook between its read and its save) is 409; one overtaken by the strategy's delete is 404; a delete after an edit it did not read is 204, never 409 | `StrategyGuardrailTests` |
| T21-07 | Accepted terms: normalising (case, inner and outer spaces, line breaks); a duplicate after normalising refused; an entry with an email, a link or a phone run refused with `OfferTerms`' message; 2,001 characters refused; 21 entries refused; `AcceptedTerms.Lists` true for terms that differ from an entry only in case and spacing, false for near misses (one letter, one extra word) and for empty terms (empty terms need no list, E5.5) | `StrategyAcceptedTermsTests` (unit) |
| T21-08 | T19's calls unchanged: `POST`, `PUT` with name and body only, `GET`, another participant's `GET` 404, `DELETE`, `GET` 404 | `StrategyCrudTests` (existing, extended) |
| T21-09 | The cap (question 5 (a)): the 101st original 409; after one delete, a new one is made (that copies do not count is T21-10's, in T21b) | `StrategyGuardrailTests` |
| T21-10 | Attach to one's own listing (Active, Paused, Held, Reserved): 200 with a copy whose name, body and guardrails equal the original's, `version` 0, `copiedFrom` with the original's ID and version and `state` `same`; shown by `GET /artifacts/{id}/strategy` and in the original's `copies`. Again with the same unchanged original: 200, the same copy, no new row. After the copy is edited, again with the same unchanged original: a new copy with the original's content and a higher version, the edited one `replaced`, its edits dropped (2.4). After the original is edited, again: a new copy with the new content and a higher version, the old one `replaced`. With another original: the first `replaced`, one live. A participant with 100 originals can still attach copies to five listings and two negotiations (copies do not count; point C) | `StrategyAttachTests` (both) |
| T21-11 | Attach to a listing: another's listing, a removed one, an unknown one 404 with no body; a Completed one 409; another's original or a deleted one 404 `Strategy not found.` | `StrategyAttachTests` |
| T21-12 | Attach to a negotiation by each party, Open and Paused: 200; Agreed, Closed, Expired: 409; Open and Paused past their end time but not yet marked Expired (clock moved): 409, and the negotiation's stored row unchanged; a non-party: 404; the two parties' copies are independent; attaching changes no column of the negotiation or the listing (E3.11, E1.2) | `StrategyAttachTests` |
| T21-13 | Detach: 204, `DetachedAt` and reason `detached` set; again 204; on an ended negotiation, a negotiation the operator deleted and a removed listing 204; a non-owner 404 | `StrategyAttachTests` |
| T21-14 | Originals and copies are independent (question 3): one original copied to two listings and a negotiation; editing the original changes none of the three (their `copiedFrom.state` becomes `changed`); editing the copy on one listing changes neither the original nor the other two; deleting the original leaves all three live, unchanged, editable and detachable (`state` `deleted`; that they still apply is T21-16's, in T21c), and changes no column, offer or event of the open negotiations; no row of `AttachedStrategies` is changed by the delete | `StrategyCopyTests` (both) |
| T21-15 | Editing a copy: `PATCH` on a listing copy and a negotiation copy changes only the members given and answers the edited copy with `updatedAt` set; `version` stale 409 with the live copy's version, right 200, absent 200; no live copy 404 `No strategy is attached here.`; on a Completed listing or an ended negotiation, or one past its end time, 409; another's listing or a non-party 404; after a replace, a `PATCH` naming the old copy's version is 409 (the new copy's version is higher); after a detach and a new attach, the same | `StrategyCopyTests` (both) |
| T21-16 | The copy that applies (2.5): the negotiation's over the listing's (question 1 (a)); the listing's when only it; none for the buyer from the seller's listing copy; none after detach; still the copy after the original is edited or deleted (the copy of an original deleted after it was attached still applies; the resolver never reads `Strategies`: its statement names no other table than copies and the negotiation and listing rows); a listing copy of a former owner ignored; the operator's owner move detaches it as `owner-moved`; the resolver sends one statement (counted by a command interceptor) | `StrategyResolverTests` (both) |
| T21-17 | An `assistant` key and a token from it: 403 on every T21 route (the fourteen of 3.1), nothing changed; a `full` bot key and a signed pass act as the owner; the Platform alone has no strategy route | `StrategyScopeTests` (needs T20) |
| T21-18 | The privacy rules: `StrategyGuardrails` and `StrategyAttachment` for every caller type as 3.6, `OwnAgent` never writes; both registered; the mapper omits them, and a copy's body, where reading is denied; each T21 write asks the policy for `Write` with its principal before it writes (a policy fake that denies `Write` makes create, edit and delete of an original, and attach, edit and detach of a copy, change nothing, create answering 403 and the others 404; with the real policy, a key, a full bot and a pass are allowed on every one) | `StrategyFieldPolicyTests` (unit), `StrategyAttachTests`, `StrategyCopyTests` |
| T21-19 | The stricter rule: a repeatable listing whose owner's copy (on the listing, then on the negotiation) says `stricterAfterDeal` is reserved at the accept with reason `AfterDealRule`, the other live negotiations paused with their events; with the copy's flag false, after detach: not reserved; with the original's flag edited to false after the copy was made: still reserved (the copy decides); with the copy's flag edited to false: not reserved; after the original is deleted: still reserved | `StrategyAfterDealRuleTests` (both) |
| T21-20 | The stricter rule ignores the buyer's copy (question 2 (a)); is never asked for a single listing; applies whichever party accepts, by key, bot or pass; under question 1 (a) a negotiation copy with the flag false overrides a listing copy with it true, and the reverse | `StrategyAfterDealRuleTests` (both) |
| T21-21 | The registered `IAfterDealRule` is `StrategyAfterDealRule`; it runs inside the accept's transaction (a fault forced at the commit leaves no reservation and no copy change) | `NegotiationDealAcceptTests` (existing, changed) |
| T21-22 | S7: no answer of a negotiation, offer, history, list, search, listing or connector, and no event, before or after an accept, holds the other side's original or copy ID, guardrails, terms, body, or whether it has one; `GET /negotiations/{id}/strategy` by each party shows only its own side | `StrategyPrivacyTests`, `IdentitySealTests` extended |
| T21-23 | PostgreSQL: 10 attaches at once by one owner to one listing with 10 originals: one live copy, nine `replaced`, no 409, no deadlock, versions all different; the same on one side of a negotiation; 10 attaches at once of the same unchanged original: one copy | `StrategyRacePostgresTests` |
| T21-24 | PostgreSQL: attach against the original's delete, both orders and together: either 404 and no copy, or a live copy that equals the original as it was before the delete, and the delete 204; attach against an edit of the original, both orders and together: the copy equals exactly one committed state of the original | `StrategyRacePostgresTests` |
| T21-25 | PostgreSQL: two `PATCH`es with `guardrails`, read from the same version, together (one raising `lowestValue`, one lowering `highestValue` below the other's lowest), on an original and on a copy: one 200, one 409, the stored set is exactly the winner's, never lowest above highest; an edit of an original and an attach of it together: both succeed; a `PATCH` of a copy against a replace and against a detach on that target, both orders: 409 or 404 as 2.8 says, never an edit of the new copy | `StrategyRacePostgresTests` |
| T21-26 | PostgreSQL: five creates at once at 99 originals: exactly one made, four 409 | `StrategyRacePostgresTests` |
| T21-27 | PostgreSQL: attach, detach, a flag edit of the copy and the original's delete, each against an accept on a repeatable listing, both orders (hooks) and together: the reservation matches the copies committed before the rule's read, no deadlock, no lost answer; an attach or a copy edit on the negotiation that loses the negotiation row to the accept gets 409 | `StrategyAfterDealRacePostgresTests` |
| T21-28 | PostgreSQL: the operator's owner move against an attach and against a copy edit on that listing, both orders: no live copy of the old owner remains | `StrategyRacePostgresTests` |
| T21-29 | Speed: `PUT`, `PATCH` and `DELETE` on a target count as changes (the 121st change in a minute is 429) | `StrategyAttachTests` |
| T21-30 | The migration is 24th and last in every pinned list; no pending model change; the release check passes; the database check's lists hold the new table and columns; the grants list holds the new table in `MayChange` (`DatabaseTableGrantsTests`, in `DatabaseRolesCommandTests.cs`); the previous release's insert into `Strategies` (without the new columns) succeeds and reads back the defaults | `StrategyMigrationTests` (both), `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests`, `DatabaseCheckCommandTests`, `DatabaseTableGrantsTests`, `DatabaseMigrationBaselineTests` |
| T21-31 | Existing tests that change, each in the piece whose change needs it (section 7): the migration pins (23 → 24, in T21a with the migration: `DatabaseMigrationBaselineTests`, `DatabaseCheckPostgresTests`, `EventsMigrationTests`, `ListingSearchSchemaTests`, `ListingSearchWordStatisticsTests`, `NegotiationDealMigrationTests`, and T20's `PlatformMigrationTests`, which T20-28 makes pin migration 23 as the last), the `IStrategyRepository` fakes in `StageCThinAssistantTests` (T21a, which changes the repository), `NegotiationDealAcceptTests` (the registered rule, T21d); none loosened | The existing classes |

Not tested in T21: the round count and the two platform limits (2.3), which T22 builds and tests; T21 stores `maxRounds` on originals and copies (T21-01, T21-10) and gives the definition.

## 7. Implementation plan

One pull request per piece, each with its tests and an independent review, merged in order on `main` after T20. The whole migration goes in T21a, so the schema lands once. No piece is released alone, so a member added in a later piece (`applies`, in T21c) changes no released answer.

| Piece | What it builds | Tests and CI | Size |
|-------|----------------|--------------|------|
| T21a | Migration 24 and the schema lists, with the `AttachedStrategy` entity and its database configuration (so the model and the migration agree from T21a on; the entity has no behaviour yet); one guardrails value and validator for originals and copies; the guardrail fields, `Version` and the cap on `Strategy`; `AcceptedTerms` with `Lists`; the field classes and the mapper; `POST`, `PUT`, `PATCH`, `DELETE` and the lists with guardrails, the version check and the participant hold | T21-01 to T21-09, T21-18 (originals), T21-25 (originals), T21-26, T21-30; of T21-31, the migration pins (23 → 24) and the `IStrategyRepository` fakes. Adds to CI's PostgreSQL list: `StrategyGuardrailTests`, `StrategyRacePostgresTests`, `StrategyMigrationTests` | Medium |
| T21b | The copy's behaviour and its repository; the eight target routes with their holds: attach (copy, replace, the same-original exception, the version rule), edit with its version, detach; the original's `copies`. `GET /negotiations/{id}/strategy` answers `attached` only | T21-03 to T21-05 (copies), T21-10 to T21-15, T21-17, T21-18 (copies), T21-23 to T21-25 (copies), T21-29. Adds: `StrategyAttachTests`, `StrategyCopyTests` | Medium |
| T21c | `IStrategyResolver`; the `applies` member of `GET /negotiations/{id}/strategy`; the owner move's detach | T21-16, T21-22, T21-28. Adds: `StrategyResolverTests` | Small |
| T21d | `StrategyAfterDealRule` registered in place of `NoStricterRule` | T21-19 to T21-21, T21-27; of T21-31, `NegotiationDealAcceptTests`' registered rule. Adds: `StrategyAfterDealRuleTests`, `StrategyAfterDealRacePostgresTests` | Small |
| T21e | README, Postman; the closing record | The whole suite on both databases | Small |

Order inside the step: the re-review of this rework, with its fixes; the owner's answers to questions 8 to 10 and points A to D (given 22 December 2026, 5.3); HLS version 16, General Plan version 15 and GA version 16 written and accepted (5.4); T19 closed and T20 merged (the General Plan's order, and T21's routes rely on T20's gate); then T21a to T21e. Each piece keeps the suite green on SQLite and in CI's PostgreSQL job on its own: it changes the existing tests its change breaks, and adds its new test classes to CI's PostgreSQL list. No release is part of T21's close: T21's release is its own, with the owner's OK and a passing restore test.

## 8. What T21 does not include

| Left out | Step |
|----------|------|
| The guardrail check on doorway moves, counting rounds (2.3), the two platform limits on assistant rounds and on assistant calls per negotiation per day, the waiting accept, "every accept waits", the doorway's real actions and its strategy read | T22 |
| The assistant test sets that try to push past the guardrails | T53 |
| The strategy and copy pages of the website | T34 |
| The assistant itself, its decisions and what it sends to a model | T32 and the Platform's steps |
| Retention of deleted originals and detached copies; account deletion | T52 |
| A check that a copy's currency matches the listing | 5.5, item 4 |
| An "update every copy" call, and a list of all of a person's copies | 5.5, items 6 and 10 |
| `StrategyBody` read-only for the assistant | 5.5, item 9; T22 |
