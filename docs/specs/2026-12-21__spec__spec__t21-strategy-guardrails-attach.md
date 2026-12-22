# T21 — Task document: strategy guardrails and attaching a strategy

| Field | Value |
|-------|-------|
| Step | T21 of the General Plan, version 13 (Stage 2, engine) |
| Implements | High Level Specification, version 14, items **E5.1** (the guardrails on a strategy, the owner's accepted terms and the optional stricter after-deal rule) and **E5.2** (attaching a strategy to a listing or to one negotiation, and detaching it). With E5.1, the strategy's part of **E3.6** that T13 left as a hook for T21 (`IAfterDealRule`, `NoStricterRule`). Nothing else: checking a move against the guardrails is **E5.4**, T22's |
| General Plan row | General Plan, version 13, row T21. The row needs nothing from the owner; the questions in 5.6 come from gaps and choices this document finds |
| Depends on | The General Plan row names T19. On `main` (`c3fd9cc`): T14 to T18. T19 (the Stage 1 exit run) is not closed, and Stage 2 does not start before it passes (General Plan rule 5). T20 (the Platform caller, bots, scoped keys, the pass) is a task document on branch `claude/t20-platform-caller` (`57d2e0b`), to be built before T21; this document is written on top of that document and names each place it relies on it (2.8) |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T20 |
| Source | The plan items above; `main` as it is now; the T19 and T20 task documents; the T21 part of the 13 December build (commit `2e21a4f`, migration `20261213204731_T21StrategyGuardrails`), used as reference only and checked against `main` (section 5.1) |
| Status | Written 21 December 2026. Not built. Independent review: not yet made (5.2). The owner's answers: not yet given (5.3) |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 14; **GA** the General architecture, version 14; **PRD** the Product requirements, version 15. **The 13 Dec draft** is the T21 part of commit `2e21a4f`. **T20** is T20 as its task document describes it. **Owner** of a strategy is the participant who made it. **Side** is one party of a negotiation. **Target** is what a strategy is attached to: a listing or a negotiation. **Attachment** is one live link from a strategy to one target for one side (2.3). **The strategy that applies** is the one strategy the engine uses for one side of one negotiation (2.4). **Guardrails** are the eight fields of 2.2. **Doorway** is the assistant doorway (`/assistant/invoke`, `/assistant/capabilities`). **Hold** is a conditional update that takes a row's lock and changes nothing the row's readers see (a column set to itself), as T17 and T20 use the word. **Sub** is a participant's public ID.

## 1. Scope

| Plan item | In short | Section |
|-----------|----------|---------|
| E5.1 | A strategy carries guardrails: lowest and highest acceptable value, the maximum number of rounds, the latest end time, whether an accept needs the owner, the terms the owner accepts, and an optional stricter after-deal rule. An accept needs the owner unless the strategy says otherwise | 2.2, 3.1 to 3.3 |
| E5.1 with PRD AST-2 | The values are in one unit | 2.2 (`currency`) |
| E5.2 | A strategy can be attached to a listing or to one negotiation, and detached. On a listing it applies to the owner's side of every negotiation on it; on a negotiation, to the attaching party's side only | 2.3, 2.4, 3.1 |
| E3.6, the strategy's part | A strategy attached to the agreed negotiation can make the after-deal rule stricter for that deal, by treating a repeatable listing as a single item, never the reverse (PRD decision 61) | 2.5 |
| GA section 1, principle 2; HLS S6 | The engine keeps the limits itself: an assistant key cannot change a strategy, its guardrails or where it is attached | 2.6, 4.2 |
| HLS S7 | Nothing about a strategy reaches the other side | 4.4 |

Left to T22 (General Plan row T22, HLS E5.3 to E5.7): the doorway's real actions, the guardrail check before each doorway move, the waiting accept, the setting "every accept waits", the platform limit on rounds. T21 stores what T22 checks, defines what each guardrail means (2.2, for T22's document to confirm), and gives T22 the one way to find the strategy that applies (2.4).

## 2. Architecture

### 2.1 What exists on `main`

- **Strategies** (`Strategy`, `StrategyEndpoints`, `StrategyRepository`): `POST /strategies`, `GET /strategies`, `GET`, `PUT`, `PATCH` and `DELETE /strategies/{id}`. A strategy has a name (≤ 500), a free-text body (`StrategyBody`, ≤ 10,000), `CreatedAt`, `UpdatedAt` and `IsActive`. Every query is owner-scoped; another caller gets 404. `DELETE` sets `IsActive` false (the row stays). `PUT` replaces name and body (an absent member becomes null); `PATCH` changes only the members given. There is no version: the last write wins. There is no cap on how many a participant makes. The list is not paged and is sorted in memory (`StrategyRepository.GetByOwnerAsync`). Strategies are linked to nothing.
- **The privacy rules** (`FieldPolicy`) have one strategy field class, `StrategyBody`: `User` and `OwnAgent` read and write; `Counterparty`, `Stranger`, `Unauthenticated` and `CoreOwner` are denied (`FieldPolicy.cs:82-88`, `:224-235`).
- **The after-deal hook** (T13): the accept, inside its transaction, after the listing claim and the negotiation's move to Agreed, asks `IAfterDealRule.TreatAsSingleAsync` only for a repeatable listing (`OfferEndpoints.cs:293-301`). The engine's own rule, `NoStricterRule`, always answers no (`DependencyInjection.cs:116`). A yes reserves the listing with `ReservationReason.AfterDealRule`. The reason is stored on the reservation and is shown to no caller and in no event.
- **The doorway** is a stub (`StubToolExecutor`): `get_strategy` returns fixed sample text; `create_offer` and `accept_offer` change nothing. `AssistantService.InvokeAsync` loads a strategy named by the caller's own `strategyId` and reports its name; it applies no limit (`AssistantService.cs:53-77`).
- **Offers** carry an amount (`decimal(18,2)`, not negative), a currency of exactly three characters, upper-cased (`OfferPayload.cs:45-61`), and terms of at most 2,000 characters checked for contact details (`OfferTerms.Refusal`). A listing has zero or more values, at most one per currency (`ArtifactValue`).
- **Callers.** T18 counts every `POST`, `PUT`, `PATCH` and `DELETE` as a change (120 a minute per participant). T20 adds bots with a scope, the `CallerScopeGate` (an assistant key is refused on every route not marked `AllowAssistantScope`), the pass, and the caller type `Platform`.

### 2.2 The guardrails (E5.1)

Eight fields on the strategy row. Each has a default, so a strategy made without them, or made before T21, means "no limit set, and every accept asks the owner".

| Field | Type and rule at save | Default | What it means when T22 checks a doorway move (for T22's document to confirm) |
|-------|-----------------------|---------|-------------------------------------------------------------------------------|
| `lowestValue` | Decimal, at least 0, at most two decimal places, below 10^16 | none | A doorway move that names an amount (place, counter) or accepts an offer with an amount, below it, is refused |
| `highestValue` | As `lowestValue`; not below `lowestValue` | none | The same, above it |
| `currency` | Three letters `A-Z`, upper-cased on save. Needed when either value is set; may stand alone | none | A doorway move or accept whose amount is in another currency is refused (AST-2). Not compared with the listing's values (5.5, item 4) |
| `maxRounds` | Whole number, 1 to 100 | none | The most rounds a doorway move may reach in one negotiation, a round as question 4 defines it. The platform's own limit (E5.7, T22) applies as well |
| `latestEndAt` | A time after the time of the request, stored in UTC | none | As question 6 defines it |
| `acceptNeedsOwner` | `true` or `false` | `true` | An accept by the doorway waits for the owner (E5.5) unless this is `false` and the offer's terms are empty or listed in `acceptedTerms`. While the setting "every accept waits" is on (T22, PRD decision 67), every doorway accept waits whatever this says |
| `acceptedTerms` | A list of 0 to 20 texts (question 5); each 1 to 2,000 characters after trimming and passing the offer-terms check for contact details (`OfferTerms.Refusal`); no two the same after normalising | empty | An offer's terms count as listed when, normalised, they equal one entry normalised. Normalising: trim, every run of white space made one space, compared with case ignored (ordinal, invariant). T21 gives the function `AcceptedTerms.Lists(string? terms)` and its tests; T22 calls it |
| `stricterAfterDeal` | `true` or `false` | `false` | Built in T21 (2.5). Applies at every accept, made by hand or through the doorway |

- **One unit.** Values are kept and compared in `currency`. Offers and listing values already use three-character currency codes; the strategy accepts letters only, so a strategy can only ever match a real code.
- **Two decimal places.** The database keeps offer amounts at two places; a strategy value with more is refused at save rather than rounded silently by PostgreSQL.
- **Each listed term must be one an offer could carry.** A listed term that fails the offer-terms check (too long, contact details) could never equal an offer's terms, so it is refused at save with the same message the offer would get.
- **Guardrails are owner data, not engine settings.** They are validated on save, stored on the strategy row, and read from the database at the moment they are used (2.4). Nothing a caller sends at the time of a move can replace them.

### 2.3 Attaching and detaching (E5.2)

- **One attachment per side and target.** A participant has at most one live attachment on a listing and one on a negotiation (a filtered unique index, 3.6). Attaching where one already exists replaces it in the same step: the old one is detached (reason `replaced`) and the new one made. Attaching the same strategy again changes nothing and answers as the first time.
- **Addressed by target.** `PUT /artifacts/{id}/strategy` and `PUT /negotiations/{id}/strategy` with `{"strategyId"}` attach; `DELETE` on the same address detaches; `GET` reads what is attached (3.1). A `PUT` or `DELETE` repeated gives the same result, so these routes are safe to retry without T16's request key.
- **Who may attach what** (E5.2):
  - **A listing:** only its owner, with one of their own strategies that is not deleted, on a listing that is not removed and not Completed. Active, Paused, Held and Reserved listings take one: a Reserved listing can be reopened (E3.6), and its later negotiations are then covered.
  - **A negotiation:** either party, with one of their own strategies, while the negotiation is Open or Paused (a Paused one can resume, E3.6). An Agreed, Closed or Expired negotiation takes none (409): nothing in it can move again.
  - Everyone else gets 404, the same as for a listing or negotiation that does not exist, so the routes reveal nothing about others' listings or negotiations.
- **Detach.** The attaching participant may detach at any time, whatever the target's status, a removed listing included. A detach where nothing is attached answers 204.
- **Deleting a strategy** (question 3) detaches it everywhere in the same transaction (reason `strategy-deleted`), so no listing or negotiation is left held by a strategy its owner can no longer see or remove. The 13 Dec draft left such attachments live (5.1, F6).
- **The operator's owner move** (T13, the admin console) detaches the old owner's attachment on that listing in its own transaction (reason `owner-moved`). The rule of 2.4 already ignores an attachment whose owner is not the listing's owner, so this only keeps the old owner's strategy from listing a listing they no longer own.
- **History, not removal.** A detached attachment keeps its row with `DetachedAt` and a reason, so the activity log of a later step (AST-10) can say which strategy was in force when. No row is deleted.

### 2.4 The strategy that applies

One function, `IStrategyResolver.ForSideAsync(negotiationId, sub)`, answers which strategy applies to one side of one negotiation, with its guardrails as read in the same statement. T21's after-deal rule uses it; T22's guardrail check and its doorway read of a strategy must use it too, and never a strategy ID sent by the assistant (2.8).

1. The caller must be a party to the negotiation; otherwise there is none.
2. A live attachment of that side on the negotiation, whose strategy is not deleted, applies (question 1, recommended (a): the more specific one wins).
3. Otherwise, if that side owns the negotiation's listing, a live attachment of that side on the listing, whose strategy is not deleted, applies. A listing attachment whose owner is no longer the listing's owner is ignored.
4. Otherwise none applies.

It is one SQL statement (the attachments for that side on the negotiation and on its listing, joined to their strategies and to the listing's owner), so on PostgreSQL it reads one consistent picture; the choice between the two rows is made in code. A strategy deleted or an attachment detached after that statement does not change the answer already given (2.7).

### 2.5 The stricter after-deal rule (E3.6, E5.1, PRD decision 61)

- **The rule** (`StrategyAfterDealRule`, replacing `NoStricterRule` in the container) answers yes exactly when the strategy that applies to the **listing owner's side** of the agreed negotiation (2.4) has `stricterAfterDeal` true (question 2, recommended (a)). A buyer's strategy never decides what happens to the seller's listing.
- **Only stricter.** T13 asks the hook only for a repeatable listing (`OfferEndpoints.cs:293-301`), so nothing a strategy says can make a single item repeatable. T21 keeps that: the rule is never consulted for a single item.
- **Where it runs.** Inside the accept's transaction, on the accept's own database context, after the listing claim and the negotiation's move to Agreed, as T13 placed the hook. It reads and writes nothing else; a yes takes T13's single path (reservation with `ReservationReason.AfterDealRule`, the other live negotiations paused with their events, T17).
- **Whoever accepts.** It applies to every accept, by a person with a full key, a pass or (from T22) the doorway: it is a rule about the owner's listing, not a limit on an assistant.

### 2.6 Who may do what

| Caller (T20's list) | Strategies and guardrails | Attach and detach | The strategy that applies |
|---------------------|---------------------------|-------------------|---------------------------|
| A participant key, or its token | Its own: create, read, edit, delete | Its own strategies, on its own listings and its side of its negotiations | Its own side, through `GET /negotiations/{id}/strategy` |
| A `full` bot key, or its token | As its owner (S6: a full key acts as its owner) | As its owner | As its owner |
| An `assistant` bot key, or its token | Refused, 403, by T20's `CallerScopeGate`: none of T21's routes is marked `AllowAssistantScope` | Refused, 403 | Only through the doorway, from T22 |
| The Platform with a pass for participant P | As P (the website's strategy pages, HLS P4.3) | As P | As P |
| The Platform alone | None (T20: 404 or 401; no strategy power, E6.1 "nothing else") | None | None |
| The operator | None: the console shows no strategy (`CoreOwner` denied), as today | None; the owner move detaches (2.3) | None |

The privacy rules gain two field classes (3.6): `StrategyGuardrails` and `StrategyAttachment`. `User` reads and writes them; `OwnAgent` reads them and never writes them; every other caller type, `Platform` and `CoreOwner` included, is denied. So even if a later route let the doorway near a strategy, the rulebook would still refuse an assistant any change to its own limits. `StrategyBody` keeps its rule as built (5.5, item 9).

### 2.7 Concurrency

Every write of T21 runs in one `EngineUnitOfWork` transaction, read committed on PostgreSQL, and takes its rows in this order:

| Path | Rows taken, in order |
|------|----------------------|
| Create a strategy | The caller's participant row (the hold a new listing takes, `ClaimForNewListingAsync`: active and not deleted), then the count of its strategies not deleted (question 5), then the insert |
| Edit (`PUT`, `PATCH`) | The strategy row, by a save that checks `Version` (a concurrency token, as `Artifacts.Version`) and moves it. A save that loses answers 409 and changes nothing |
| Delete | The strategy row (the same version-checked save, `IsActive` false), then its live attachments (one update by `StrategyId`) |
| Attach to a listing | The strategy row (hold: `Version` set to itself, where owner and not deleted), then the listing row (hold: `Version` set to itself, where owner, not removed, not Completed), then that side's live attachment on the listing (detached as `replaced`), then the insert |
| Attach to a negotiation | The strategy row (hold), then the negotiation row (hold, where the caller is a party and the status is Open or Paused), then the old attachment, then the insert |
| Detach | The target row (hold: the listing where owner, removed or not; the negotiation where party, any status), then the attachment |
| The operator's owner move (T13, changed) | Its rows as built, listing first; then the old owner's live attachment on that listing |
| The accept (T13, unchanged order) | T16's key, the listing, the negotiation; then the rule's one read (2.4) of attachments and strategies, **with no lock**; then T13's reservation, the other negotiations, the offers, the grants, T17's events |

**Why there is no deadlock.** The order across every path in the engine stays: request key (T16), participant (T18, T20), strategy (T21), listing, negotiations, offers (T13's R6), with attachment rows only ever taken last. No path takes a listing or negotiation row and then a strategy row. The accept reads strategies and attachments without locking them. T20's bot and pass rows, and T18's counter rows (written by the counting step before the endpoint runs, in their own statement), are never taken together with a strategy row.

**The races, and what each ends in:**

| Race | Result |
|------|--------|
| Two attaches by one owner to one listing (or one side of one negotiation), different strategies | Both hold their own strategy row, then queue on the target row. The second, after the first commits, detaches the first's attachment and makes its own. Never two live attachments; no 409 |
| Attach and detach on one target | Queue on the target row; the end state is that of the commit order |
| Attach and the strategy's delete | Both take the strategy row first. Delete first: the attach finds the strategy deleted, 404. Attach first: the delete detaches the new attachment. Never a live attachment of a deleted strategy |
| Attach of strategy B where strategy A is attached, and A's delete | Both update A's attachment row; whichever commits second finds it already detached and skips it. One live attachment, B's |
| Two edits of one strategy (for example one `PATCH` raising `lowestValue`, another lowering `highestValue`) | The version check lets one commit; the other gets 409 and changes nothing. Each save is validated on the row it replaces, so `lowestValue` never ends above `highestValue` |
| Edit and attach | The attach's hold does not move `Version`, so the edit is not refused because of it; the two only queue |
| Attach, detach, edit or delete against an accept on a repeatable listing | The accept's rule reads once, after its negotiation write. A change committed before that statement is seen; one committed after is not. The result is always that of one order of the two, and the deal record (T17) holds what was agreed. With the target holds, an attach to the negotiation that wins the negotiation row is always seen by the accept; one that loses it finds the negotiation Agreed and gets 409 |
| The operator's owner move and an attach to that listing | Queue on the listing row. Move first: the old owner's attach matches nothing, 404. Attach first: the move detaches it |
| Two creates at the cap | Queue on the participant row; exactly one makes the last allowed strategy, the other 409 |
| A doorway move (T22) and an edit | T22 reads the strategy that applies in its own transaction; an edit committed after that read does not change that move. T22's document says which rows it takes; it must take none of T21's before a listing or negotiation row |

SQLite runs one writer at a time, so these races are proved on PostgreSQL (section 6).

### 2.8 Where T21 touches other steps

| Step | Touch point |
|------|-------------|
| T13 | `IAfterDealRule` is given its strategy answer (2.5); `NoStricterRule` stays in the code for tests and for an engine that wants none, but is no longer registered. The owner move detaches the old owner's listing attachment (2.3). `NegotiationDealAcceptTests` asserts the registered rule's type and changes |
| T16 | No request keys on strategy routes (T16's known limit stays): `PUT` and `DELETE` on an attachment are safe to repeat by their nature; `POST /strategies` is not (5.5, item 3) |
| T17 | No new event. Attaching, detaching or editing a strategy tells no one. The reservation a stricter rule makes sends T17's existing `listing-reserved` and `negotiation-paused`, which name no reason |
| T18 | Every new route is counted as T18 counts any change or read; the listing-size and page budgets do not apply. A strategy's body stays under T18's 1 MB request cap |
| T19 | The exit run's step 5 (`POST`, `PUT`, `GET`, another participant's `GET` with 404, `DELETE`, then `GET` with 404) keeps working unchanged: a `PUT` with only a name and a body still answers 200, and leaves the guardrails at their defaults; new members in the answer are additions. Its clean-up's `DELETE /strategies/{id}` now also detaches (none are attached in the run) |
| T20 | Relies on T20's `CallerScopeGate` (assistant keys refused on T21's routes by default, because none is marked), its pass (acts as `User`), its caller type `Platform` (denied by the new field classes), migration 23 (T21's is 24), and T20-13's walk of every endpoint, which then covers T21's routes. T20's verified-email rule does not apply to strategies |
| T53 | The safety and quality sets name guardrails in their cases; they must use T21's member names (`currency`, not the 13 Dec draft's `valueCurrency`) and the meanings of 2.2 and questions 4 and 6 |
| T22 | (1) Find the strategy that applies only with `IStrategyResolver.ForSideAsync`, never from a `strategyId` the assistant sends (today's `AssistantInvokeRequest.StrategyId`). (2) With no strategy applying, refuse every doorway change and let every doorway accept wait: E5.1 says an accept needs the owner unless the strategy says otherwise, and P5.2 lets the assistant act only where a strategy is attached (the 13 Dec draft of T22 let an accept go through with no strategy). (3) Use 2.2's meanings and `AcceptedTerms.Lists`. (4) Count rounds as question 4 decides. (5) Consider making `StrategyBody` read-only for `OwnAgent` (AST-7; 5.5, item 9) |
| T24, T52 | A suspended participant's strategies stay as they are (T24 stops the participant acting). Account deletion deletes strategies (GA section 7's table); attachments and strategies are kept until T52 sets retention |
| T34 (website) | The strategy page shows the guardrails, the accepted terms and where the strategy is attached, and says that every accept will ask while "every accept waits" is on (HLS P4.3) |

### 2.9 Release and rollback

- **What changes for callers on release:** the strategy answers gain `version`, `guardrails` and `attachments`; `PUT` and `PATCH` accept `guardrails` and an optional `version`; six new routes (`GET`, `PUT` and `DELETE` on `/artifacts/{id}/strategy` and on `/negotiations/{id}/strategy`); two edits that cross now get 409 where the last one used to win; the 101st strategy is refused (question 5 (a)); deleting a strategy detaches it. Before T22 nothing reads the guardrails except the stricter after-deal rule.
- **Migration 24** only adds (3.7). The new columns have database defaults, so the previous release, which does not name them, still inserts valid strategies. Its migrate step refuses a database holding tables it does not know, so a rollback skips that step, as for T13 to T20.
- **A rollback past T21** loses the stricter after-deal rule (a repeatable listing is again never reserved) and the attachment routes; nothing else changes, because nothing enforces guardrails before T22. After T22, a rollback past T21 would leave T22's code without its tables; T22's document carries that rule.

### 2.10 Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| Attachments addressed by their target (`/artifacts/{id}/strategy`, `/negotiations/{id}/strategy`), set with `PUT` | One strategy per side and target is the rule; `PUT` replaces in one step and is safe to repeat without a request key; the owner can always find and clear what is on a listing | Attachments as children of the strategy with their own IDs (the 13 Dec draft), which needs a detach-then-attach and loses the way to the attachment once the strategy is deleted |
| Holds on the strategy row and on the target row | Every race of 2.7 ends in one order, with no deadlock and no 409 for an ordinary replace | Only the unique index (the 13 Dec draft): a live attachment of a deleted strategy, and a 409 for a second attach |
| `Version` on strategies | Two edits cannot combine into guardrails that neither caller saw (lowest above highest) | Last write wins (`main`); database check constraints (the engine uses none, and SQLite would rebuild the table to add one) |
| The accepted terms as a list, checked as offer terms are | E5.5 compares an offer's whole terms with each listed one; a list matches that, and a term no offer could carry is a mistake worth refusing | One text with a term per line (the 13 Dec draft) |
| The guardrails in one nested object, the same in requests and answers | One shape to learn; `PUT` replaces the whole set, `PATCH` with `guardrails` replaces the whole set | A nested request and a flat answer (the 13 Dec draft) |
| One resolver, one statement | T21's rule and T22's check can never disagree about which strategy applies | Two lookups written twice (the 13 Dec draft: the after-deal rule took any of the two, T22's draft the more specific) |
| No event for strategy changes | Strategies are the owner's private data; the Platform reads them with the user's pass when it needs to | An event per attach (it would reach the Platform's whole event feed and add a type T17's receivers must ignore) |
| `TargetKind` and `TargetId` columns | One unique index covers both kinds; no row can name both a listing and a negotiation | Two nullable columns (the 13 Dec draft), which nothing stops from both being set |

## 3. Specification

### 3.1 Routes

All need a participant credential (key, token, or T20's pass on a signed call). An assistant key is refused by T20's gate (3.4). Every answer about a strategy or attachment goes only to its owner.

| Route | Body | Answer |
|-------|------|--------|
| `POST /strategies` | `{"name"?,"strategyBody"?,"guardrails"?}` | 201 with the strategy (3.2) |
| `GET /strategies` | — | 200 with the caller's strategies not deleted, newest change first, each with its live attachments |
| `GET /strategies/{id}` | — | 200 with the strategy |
| `PUT /strategies/{id}` | `{"name"?,"strategyBody"?,"guardrails"?,"version"?}` | 200. Replaces name, body and guardrails; an absent member takes its default (null, or 2.2's defaults), as `PUT` treats name and body on `main` |
| `PATCH /strategies/{id}` | The same members | 200. Changes only the members given; `guardrails`, when given, replaces the whole set |
| `DELETE /strategies/{id}` | — | 204. Deletes the strategy and detaches it everywhere (question 3 (a)) |
| `GET /artifacts/{id}/strategy` | — | 200 with the listing's attachment for its owner, or `strategyId` null |
| `PUT /artifacts/{id}/strategy` | `{"strategyId"}` | 200, the same shape |
| `DELETE /artifacts/{id}/strategy` | — | 204, also when nothing was attached |
| `GET /negotiations/{id}/strategy` | — | 200 with the caller's side: its own attachment and the strategy that applies (2.4) |
| `PUT /negotiations/{id}/strategy` | `{"strategyId"}` | 200, the same shape |
| `DELETE /negotiations/{id}/strategy` | — | 204, also when nothing was attached |

`version`, when given on `PUT` or `PATCH`, must equal the stored one (the website's guard against an edit made from a stale page); when absent, the engine checks against the version it read.

### 3.2 Shapes

```json
// POST /strategies → 201 (and every strategy answer)
{ "id": "5b1e…", "ownerParticipantId": "participant:3f0c…", "name": "TEST bikes",
  "strategyBody": "Open at the asking price.", "includesStrategyBody": true,
  "createdAt": "2027-01-05T14:00:00Z", "updatedAt": "2027-01-05T14:00:00Z", "version": 0,
  "guardrails": { "lowestValue": 80.00, "highestValue": 120.00, "currency": "USD", "maxRounds": 6,
                  "latestEndAt": "2027-01-31T00:00:00Z", "acceptNeedsOwner": true,
                  "acceptedTerms": ["Pick-up only", "Cash on collection"], "stricterAfterDeal": false },
  "attachments": [ { "listingId": "9a7c…", "attachedAt": "2027-01-05T14:02:00Z" },
                   { "negotiationId": "c41d…", "attachedAt": "2027-01-06T09:00:00Z" } ] }

// A strategy made with no guardrails: every member present, with its default
"guardrails": { "lowestValue": null, "highestValue": null, "currency": null, "maxRounds": null,
                "latestEndAt": null, "acceptNeedsOwner": true, "acceptedTerms": [], "stricterAfterDeal": false }

// GET, PUT /artifacts/{id}/strategy → 200
{ "listingId": "9a7c…", "strategyId": "5b1e…", "attachedAt": "2027-01-05T14:02:00Z" }

// GET, PUT /negotiations/{id}/strategy → 200 (the caller's side only)
{ "negotiationId": "c41d…",
  "attached": { "strategyId": "5b1e…", "attachedAt": "2027-01-06T09:00:00Z" },
  "applies": { "strategyId": "5b1e…", "from": "negotiation" } }
// "attached" null when the caller attached nothing to the negotiation;
// "applies" null when no strategy applies; "from" is "negotiation" or "listing"
```

Inside `guardrails`, a member sent as `null` or left out takes its default. The answer always carries all eight.

### 3.3 Validation

A wrong body is 400 in the validation shape `main` uses (`ValidationProblem`, key `errors`), listing every fault found:

| Member | Refused when |
|--------|--------------|
| `lowestValue`, `highestValue` | Below 0; more than two decimal places; 10^16 or more; `lowestValue` above `highestValue` |
| `currency` | Not three letters; missing while a value is set |
| `maxRounds` | Not 1 to 100 |
| `latestEndAt` | Not after the time of the request (checked only when `guardrails` is in the request, so a later `PATCH` of the name alone does not fail on an end time that has since passed) |
| `acceptedTerms` | More than 20 entries (question 5); an entry empty after trimming, over 2,000 characters, or with contact details (the messages of `OfferTerms`, with the entry's position); two entries the same after normalising |
| `strategyId` (attach) | Missing or not a GUID |
| `version` | Not a whole number |

### 3.4 Errors

| Where | Case | Answer |
|-------|------|--------|
| Every T21 route | No credential, or one that fails | 401, as today |
| Every T21 route | An `assistant` key or its token (T20) | 403 `{"error":"An assistant key works only at the assistant doorway."}` (T20's text) |
| `/strategies/{id}...` | Unknown, deleted, or another participant's | 404, no body, as today |
| `PUT`, `PATCH /strategies/{id}` | `version` given and not the stored one; or another edit committed first | 409 `{"error":"The strategy was changed by another request. Read it again.","version":<stored>}` |
| `POST /strategies` | The caller already has 100 strategies not deleted (question 5 (a)) | 409 `{"error":"You have the most strategies allowed. Delete one first."}` |
| `/artifacts/{id}/strategy` | Listing unknown or not the caller's; for `GET` and `PUT`, also removed (`DELETE` on the owner's removed listing detaches, 204) | 404, no body |
| `/negotiations/{id}/strategy` | Negotiation unknown or the caller not a party | 404, no body |
| `PUT .../strategy` | `strategyId` unknown, deleted or another participant's | 404 `{"error":"Strategy not found."}` |
| `PUT /artifacts/{id}/strategy` | Listing Completed | 409 `{"error":"A completed listing takes no strategy."}` |
| `PUT /negotiations/{id}/strategy` | Negotiation Agreed, Closed or Expired | 409 `{"error":"The negotiation has ended; it takes no strategy."}` |
| Any route | T18's limits | 429 and 503 as T18 |

A refused request changes nothing.

### 3.5 Changes to existing routes and answers

- The strategy answers: `version`, `guardrails`, `attachments` added; nothing removed or renamed. `GET /strategies` reads the caller's live attachments in one more query, not one per strategy, and sorts in the database.
- `PUT /strategies/{id}`: the guardrails are replaced too (defaults when absent); the version check (409).
- `DELETE /strategies/{id}`: detaches.
- The accept: the after-deal rule is the strategy's (2.5). Its answer is unchanged.
- The operator's owner move: also detaches (2.3). Its answer and audit row are unchanged.
- No answer of a negotiation, offer, listing, search, event, history or connector changes.
- The README gains a section on strategies, guardrails and attaching; the Postman collection gains the new routes and members.

### 3.6 Data model and privacy rules

| Table | Columns | Keys and indexes |
|-------|---------|------------------|
| `Strategies` (changed) | `LowestValue` decimal(18,2) null; `HighestValue` decimal(18,2) null; `Currency` text ≤ 3 null; `MaxRounds` int null; `LatestEndAt` null; `AcceptNeedsOwner` bool, default true; `AcceptedTerms` text null (a JSON array of strings; null means none); `StricterAfterDeal` bool, default false; `Version` (as `Artifacts.Version`: concurrency token, default 0) | As today |
| `StrategyAttachments` (new) | `Id` Guid; `StrategyId` Guid; `OwnerParticipantId` text ≤ 256; `TargetKind` int (1 listing, 2 negotiation); `TargetId` Guid; `AttachedAt`; `DetachedAt` null; `DetachReason` text ≤ 24 null (`detached`, `replaced`, `strategy-deleted`, `owner-moved`) | Primary key `Id`; `IX_StrategyAttachments_Live` unique on (`OwnerParticipantId`, `TargetKind`, `TargetId`) where `DetachedAt` is null; `IX_StrategyAttachments_StrategyId_Live` on `StrategyId` where `DetachedAt` is null |

The unique index also serves the resolver (2.4), which always knows the side's sub. Both databases support filtered indexes.

The privacy rules gain two field classes, registered in `FieldPolicy`:

| Class | `User` | `OwnAgent` | `Counterparty`, `Stranger`, `Unauthenticated` | `Platform` (T20) | `CoreOwner` |
|-------|--------|-----------|------------------------------------------------|------------------|-------------|
| `StrategyGuardrails` | Read, write, list | Read, list | Deny | Deny | Deny |
| `StrategyAttachment` | Read, write, list | Read, list | Deny | Deny | Deny |

`StrategyMapper` gives the guardrails and the attachments only where the policy allows reading them, as it does for the body today.

### 3.7 Migration 24

`20261213204731_T21StrategyGuardrails`, the 13 Dec ID, in `main`'s style (as T15 to T20 kept theirs). After T20's `20261213175511_T20PlatformCaller` it is the 24th (`main` has 22 with T18; T19 adds none; T20 makes 23). Additions only: the nine columns of `Strategies`, the table `StrategyAttachments` and its two indexes. No raw SQL and no trigger. Detached attachments are kept with their reason, but the table is not append-only: a detach updates its row.

The lists that follow the schema:

- `DatabaseTableGrants`: `StrategyAttachments` may change (read, add, update; nothing deletes its rows).
- `DatabaseCheck.CreatedColumns`: `StrategyAttachments` `AttachedAt`. `ChangedColumns`: `StrategyAttachments` `DetachedAt`; `Strategies` stays `UpdatedAt`, which every edit and the delete move (an attach does not move it: attaching is not an edit of the strategy).
- `SqliteDateTimeOffsetRewrite`: `Strategies.LatestEndAt`, `StrategyAttachments.AttachedAt`, `StrategyAttachments.DetachedAt`.
- The migration pins: 24.

## 4. Security analysis

### 4.1 Who may attach a strategy to what

Only the owner of the strategy, to their own listing or their own side of a negotiation they are a party to (2.3, 2.6). The checks are made at write time on held rows (2.7), so a listing that changed owner or a negotiation that ended between the read and the write is refused. Every other caller gets 404, the answer for a target that does not exist. A buyer cannot attach anything to the seller's listing, and cannot see or affect the seller's side of their negotiation. A strategy cannot be attached for another participant: the strategy, the target and the side are all the caller's.

### 4.2 The assistant's limits

- **An assistant cannot change its own limits.** Every T21 route refuses an assistant key and its token (T20's gate, deny by default); the new field classes deny `OwnAgent` any write (a second wall, independent of routes). An assistant cannot create, edit, delete, attach or detach a strategy.
- **An assistant cannot choose which limits apply.** The strategy that applies is found by the engine from the database (2.4). T22 must use it and ignore any strategy the assistant names (2.8).
- **Limits are enforced by the engine, not by the model** (GA section 1, principle 2; AST-6). T21 stores and validates them; T22 checks every doorway move against them inside the engine. Until T22 the doorway is a stub that changes nothing (2.1), so no assistant can make a move that a guardrail would have to stop.
- **A full key is not bound** by guardrails (S6): it acts as its owner, as a person does. Only the stricter after-deal rule applies to every accept (2.5).
- **Text from the other side cannot reach the guardrails.** Offer terms are matched against the owner's list by exact normalised comparison (2.2), never interpreted.

### 4.3 What the engine refuses whatever is sent

A value outside 2.2's rules, an end time already passed, a listed term with contact details, two edits that would combine into a state neither caller saw (409), an attachment for someone else's listing or side (404), an attachment to an ended negotiation or a completed listing (409), a live attachment of a deleted strategy (prevented by the holds of 2.7), a strategy making a single item repeatable (the hook is never asked).

### 4.4 No identity before accept (S7)

- Strategies, guardrails and attachments are shown only to their owner (the policy denies `Counterparty`, `Stranger`, `Unauthenticated`, `Platform` and `CoreOwner`).
- `GET /negotiations/{id}/strategy` answers only the caller's side; whether the other side has a strategy, and what it says, is never shown, before or after an accept.
- No answer of a negotiation, offer, history, search, listing or connector gains a member; no event is added; the reservation's reason is not in any answer or event (2.1).
- A strategy's answers name only the owner's own sub, listings and negotiations.
- The only effect the other side can observe is the one the plan prescribes: when a stricter rule reserves a repeatable listing, the other live negotiations on it are paused and their parties told (E3.6). That tells them the item is taken, not who took it or why.

### 4.5 Logs

No strategy body, guardrail value, listed term or attachment is written to logs. Errors name the route and the status, as today.

## 5. The 13 Dec draft, reviews, deviations, limits and questions

### 5.1 Where the 13 Dec draft falls short

| No. | What the draft does | On `main` now, or in the plan | In T21 |
|-----|---------------------|-------------------------------|--------|
| F1 | The unit (`ValueCurrency`) is any 1 to 8 characters | Offers take exactly three characters (`OfferPayload.cs:51`), so a strategy in `US$` or `DOLLAR` could never match a move (AST-2) | Three letters, upper-cased (2.2) |
| F2 | A unit without a value bound is refused | AST-2: moves in another unit are refused; that is useful on its own | Allowed alone (2.2) |
| F3 | No check that values are not negative, no limit on decimal places, an end time in the past accepted | Offer amounts are not negative and kept at two places; PostgreSQL rounds silently | Checked (3.3) |
| F4 | Accepted terms are one text "one per line", with no length per term, no contact check, no duplicate check, no normalising function; the answer gives it back as one string | E5.5 compares an offer's terms with each listed term, ignoring case and spacing; E3.12 checks every term an offer carries | A list, each entry checked as offer terms are, `AcceptedTerms.Lists` (2.2) |
| F5 | The request has a nested `guardrails` object; the answer has the same fields flat at the top level | — | One nested shape in both (3.2) |
| F6 | `DELETE /strategies/{id}` leaves its attachments live. The strategy then answers 404, so its attachment IDs cannot be read, and the detach route needs them: the listing is held by a strategy no one can see, and the unique index refuses any new strategy there (409). The owner cannot clear it | AST-1: a strategy can be deleted; E5.2: it can be detached | Delete detaches everywhere (2.3, question 3); attachments addressed by target, so one can always be cleared (2.10) |
| F7 | The after-deal rule takes the stricter rule from any live attachment of the owner (listing or negotiation); T22's draft takes the negotiation's first. The two disagree when both exist | E5.2 does not say which applies when both exist | One resolver for both (2.4), question 1 |
| F8 | Attach takes any negotiation status (Agreed, Closed, Expired) and a Completed listing; it loads the listing's full content to check the owner; nothing holds the strategy or the target | Agreed and ended negotiations move no more (E3.5, E3.11) | Statuses checked on held rows (2.3, 2.7) |
| F9 | Attach and the strategy's delete race: the attach reads the strategy as live, the delete commits, the attach inserts, leaving a live attachment of a deleted strategy | — | Both hold the strategy row first (2.7) |
| F10 | A second attach to the same target is 409 "already attached"; replacing needs a detach first, with its attachment ID | — | `PUT` on the target replaces in one step (2.3) |
| F11 | No version on strategies: two `PATCH`es can leave `lowestValue` above `highestValue`; `PUT` keeps the guardrails when absent while it clears name and body when absent | E1.2's rule for listings (a stale edit is refused, never overwritten) is the engine's way | `Version`, 409 (2.7); `PUT` replaces all (3.1) |
| F12 | No field class for guardrails or attachments: the mapper returns them with no policy check | GA C2: one rulebook; S6: an assistant is bound by guardrails | `StrategyGuardrails` and `StrategyAttachment`, `OwnAgent` read-only (3.6) |
| F13 | Assistant keys meet the strategy routes only through T20's draft gate on the path prefix `/assistant` (T20's F7); no test shows that an assistant key cannot change guardrails or attach | S6, AST-6 | T20's metadata gate, plus the policy, plus tests (T21-16, T21-17) |
| F14 | No cap on strategies; nothing on `main` caps them either | T18 bounds rate, not total | Question 5 |
| F15 | Two nullable columns for the target (`ArtifactId`, `NegotiationId`); nothing stops a row naming both or neither | — | `TargetKind` and `TargetId` (3.6) |
| F16 | `AcceptNeedsOwner` and `StricterAfterDeal` nullable, defaults only in code | The previous release inserts strategies without these columns | Not null with database defaults (3.6) |
| F17 | The owner move leaves the old owner's listing attachment live (the draft's rule ignores it, but the old owner's strategy still lists the listing) | T13's owner move | Detached as `owner-moved` (2.3) |
| F18 | Four tests on SQLite (store, attach and detach, two stricter-rule cases); none for races, PostgreSQL, the policy, assistant keys, the other side's view, the precedence, or T19's calls | — | Section 6 |
| F19 | Interleaved with T22 (`DoorwayToolExecutor`, `WaitingAccept`), T20 and T53 on one branch; T53's sets use the draft's member names | One task, one scope (General Plan rule 3) | T21 alone; T53 uses T21's names (2.8) |

What the draft gets right and T21 keeps: the eight guardrails as stored fields with "accept needs the owner" on by default; the stricter rule taken only from the listing owner's strategy and only asked for a repeatable listing; one live attachment per owner and target under a filtered unique index; attaching only one's own strategy to one's own listing or negotiation, 404 for everyone else; detached rows kept with their time; the 13 Dec migration ID.

### 5.2 The review of this document

Not yet made.

### 5.3 The owner's decisions

Not yet made.

### 5.4 Deviations from the plan

Each depends on an answer in 5.6. Where an answer completes or changes an HLS item, the HLS is written first, as General Plan rule 2 and the HLS's own rule ask, before that piece is built.

| No. | Deviation or gap filled | Plan item | Question |
|-----|-------------------------|-----------|----------|
| D1 | When a strategy is on both a listing and one of its negotiations, the negotiation's applies (a gap: the item does not say) | E5.2 | 1 |
| D2 | Only the listing owner's strategy can make the after-deal rule stricter (a reading of "a strategy attached to the agreed negotiation") | E3.6, E5.1 | 2 |
| D3 | Deleting a strategy detaches it everywhere (a change to built behaviour: today a delete only hides the strategy) | AST-1, E5.2 | 3 |
| D4 | What a round is, for the maximum number of rounds (a gap) | E5.1 | 4 |
| D5 | At most 100 strategies per participant (a new limit on built behaviour) and at most 20 accepted terms per strategy | AST-1, E5.1 | 5 |
| D6 | What the latest end time stops (a gap) | E5.1 | 6 |

Not deviations, recorded so the review can check them: `PUT` replacing the guardrails as it already replaces name and body; the version check on edits (409 where the last write used to win, only when two edits cross); the unit allowed alone (AST-2); listed terms refused when no offer could carry them (E3.12); detach and attach addressed by target; no event for strategy changes; the operator still sees no strategy (`CoreOwner` denied, as for the body today).

### 5.5 Known limits

1. **Guardrails bind nothing until T22**, except the stricter after-deal rule. The doorway stays a stub until then (2.1).
2. **A full key is not bound** by guardrails (S6). A person, or a full bot, can always act outside their own strategy.
3. **Creating a strategy is not retry-safe** (T16's known limit): a create whose answer is lost and is sent again makes a second strategy. The caller can read `GET /strategies` first, as T19's tool does.
4. **No check that the strategy's currency matches the listing's values.** A listing may have several values or none (`ArtifactValue`). A strategy in EUR on a USD listing makes T22 refuse every doorway move there; the website (T34) can warn.
5. **Edits take effect at once** everywhere the strategy is attached, loosening as well as tightening; a doorway move already past its read uses what it read (2.7).
6. **No event** for attaching, detaching or editing; the Platform reads with the user's pass, and the assistant through the doorway from T22.
7. **Retention.** Deleted strategies and detached attachments are kept with no end date, until T52 sets retention and account deletion.
8. **The body is not checked** for contact details. It is shown only to its owner and their assistant; what reaches an AI model is T32's fixed field list (S4).
9. **`StrategyBody` stays writable by `OwnAgent`** in the policy, as built. No route lets an assistant write it, and T20's gate refuses assistant keys on the strategy routes. AST-7 (an assistant's instructions cannot be changed through it) argues for read-only; left to T22, which builds the doorway's strategy read (2.8).
10. **The list of strategies is not paged**; with question 5 (a) it holds at most 100.
11. **Inert attachments stay live**: a listing attachment while the listing is paused or held, a negotiation attachment after the negotiation ends. They do nothing and can be detached at any time.
12. **The operator cannot read strategies**, so support cannot see a user's guardrails.
13. **Postman** is updated in piece T21d, after the routes settle.

### 5.6 Questions for the owner

**Question 1. When a person has a strategy on a listing and another on one of its negotiations, which one applies there?** The plan says a strategy on a listing applies to the owner's side of every negotiation on it, and a strategy on a negotiation applies to that party's side. It does not say what happens when both exist.

- (a) The one on the negotiation applies there; the listing's applies to the listing's other negotiations.
- (b) Both apply, and for each limit the stricter of the two is used.
- (c) The engine refuses to attach a strategy to a negotiation whose listing already has one of the same person's, and the other way round.

Recommended: (a). It is what a person expects when they set a special strategy for one buyer, it is simple to show on the website ("this negotiation uses …"), and (b) would combine two strategies into limits the person never wrote.

**Question 2. Whose strategy can make a deal on a repeatable listing hold the item like a single one?** The plan lets "a strategy attached to the agreed negotiation" make the after-deal rule stricter: a repeatable listing is then reserved after the accept, and its other negotiations are paused. Both parties can attach a strategy to a negotiation.

- (a) Only the listing owner's strategy (on the listing or on their side of that negotiation).
- (b) Either party's.

Recommended: (a). Only the owner should decide what happens to their own listing; under (b) a buyer could pause every other buyer's negotiation on a seller's repeatable listing.

**Question 3. What happens when a person deletes a strategy that is attached somewhere?**

- (a) The delete removes it from every listing and negotiation it is attached to, at once. Where it was on a negotiation, the person's strategy on that negotiation's listing, if there is one, applies instead; everywhere else no strategy applies, so from T22 the assistant stops acting there.
- (b) The delete is refused while the strategy is attached anywhere; the person removes it from each place first.

Recommended: (a). A delete then always works and leaves nothing behind; under (b) a person with many attached listings must find and clear each one first.

**Question 4. What counts as a round, for a strategy's "maximum number of rounds"?** The assistant (from T22) is stopped when a negotiation reaches the limit the person set.

- (a) Each offer or counter made by the person's own side in that negotiation, whether they made it by hand or their assistant did.
- (b) Each offer or counter by either side.
- (c) Only the offers the person's assistant made.

Recommended: (a). "At most 6 rounds" then means "my side makes at most 6 offers here", which the person controls and can see in the offer history; under (b) the other side's offers would use up the person's limit, and under (c) offers made by hand would not count.

**Question 5. How many strategies may one person keep, and how many accepted terms may one strategy list?** Today there is no limit on strategies, and a deleted one stays in the database. Accepted terms are new.

- (a) At most 100 strategies that are not deleted, and at most 20 accepted terms per strategy, fixed in the engine. The 101st strategy is refused until one is deleted.
- (b) Both numbers as settings on the engine settings page, starting at 100 and 20.
- (c) No limit on strategies, as today; 20 accepted terms.

Recommended: (a). Both numbers are far above what a person needs, they stop a runaway script from filling the database, and they can become settings later if anyone reaches them.

**Question 6. What should a strategy's "latest end time" stop?**

- (a) After that time the engine refuses every assistant move for that person where the strategy applies, accepts included. The negotiation itself goes on; the person can still act by hand.
- (b) As (a), and the engine also closes the negotiation at that time.

Recommended: (a). It is a limit on the assistant, as the other guardrails are; closing a negotiation is a decision the person makes, and each negotiation already has its own end time, after which the engine closes it.

## 6. Tests

Each class runs on SQLite unless its name ends `PostgresTests`; the classes marked "both" run on SQLite and in CI's PostgreSQL job. CI's PostgreSQL job runs an explicit list (`.github/workflows/ci.yml`); T21 adds by name: `StrategyGuardrailTests`, `StrategyAttachTests`, `StrategyAfterDealRuleTests`, `StrategyRacePostgresTests`, `StrategyAfterDealRacePostgresTests` and `StrategyMigrationTests`.

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T21-01 | Create with all eight guardrails: stored and answered in the nested shape; `currency` upper-cased; terms kept as sent; `version` 0 | `StrategyGuardrailTests` (both) |
| T21-02 | Create with none, and a strategy made before T21 (a row written without the new columns): every member at its default, `acceptNeedsOwner` true, `stricterAfterDeal` false, `acceptedTerms` empty | `StrategyGuardrailTests` (both) |
| T21-03 | Each refusal of 3.3, each with its message, and all faults of one body listed together; nothing stored | `StrategyGuardrailTests` |
| T21-04 | `latestEndAt` in the past refused only when `guardrails` is sent; a `PATCH` of the name alone succeeds after the end time has passed | `StrategyGuardrailTests` |
| T21-05 | `PUT` without `guardrails` resets them to their defaults; `PATCH` without `guardrails` keeps them; `PATCH` with `guardrails` replaces the whole set | `StrategyGuardrailTests` |
| T21-06 | `version`: a stale one is 409 with the stored version, nothing changed; the right one passes and moves it | `StrategyGuardrailTests` |
| T21-07 | Accepted terms: normalising (case, inner and outer spaces, line breaks); a duplicate after normalising refused; an entry with an email, a link or a phone run refused with `OfferTerms`' message; 2,001 characters refused; 21 entries refused; `AcceptedTerms.Lists` true for terms that differ from an entry only in case and spacing, false for near misses (one letter, one extra word) and for empty terms (empty terms need no list, E5.5) | `StrategyAcceptedTermsTests` (unit) |
| T21-08 | T19's calls unchanged: `POST`, `PUT` with name and body only, `GET`, another participant's `GET` 404, `DELETE`, `GET` 404 | `StrategyCrudTests` (existing, extended) |
| T21-09 | The cap (question 5 (a)): the 101st 409; after one delete, a new one is made | `StrategyGuardrailTests` |
| T21-10 | Attach to one's own listing (Active, Paused, Reserved): 200, shown by `GET /artifacts/{id}/strategy` and in the strategy's `attachments`; again with the same strategy: 200 and nothing new; with another: the first detached as `replaced`, one live | `StrategyAttachTests` (both) |
| T21-11 | Attach to a listing: another's listing, a removed one, an unknown one 404 with no body; a Completed one 409; another's strategy or a deleted one 404 `Strategy not found.` | `StrategyAttachTests` |
| T21-12 | Attach to a negotiation by each party, Open and Paused: 200; Agreed, Closed, Expired: 409; a non-party: 404; the two parties' attachments are independent | `StrategyAttachTests` |
| T21-13 | Detach: 204, `DetachedAt` and reason `detached` set; again 204; on an ended negotiation 204; a non-owner 404 | `StrategyAttachTests` |
| T21-14 | Delete a strategy attached to two listings and a negotiation: all three detached as `strategy-deleted`; a new strategy can then be attached to each (no 409) | `StrategyAttachTests` (both) |
| T21-15 | The strategy that applies (2.4): negotiation's over listing's (question 1 (a)); listing's when only it; none for the buyer from the seller's listing attachment; none after detach or delete; a listing attachment of a former owner ignored; the operator's owner move detaches it as `owner-moved` | `StrategyResolverTests` |
| T21-16 | An `assistant` key and a token from it: 403 on every T21 route, nothing changed; a `full` bot key and a signed pass act as the owner; the Platform alone has no strategy route | `StrategyScopeTests` (needs T20) |
| T21-17 | The privacy rules: `StrategyGuardrails` and `StrategyAttachment` for every caller type as 3.6, `OwnAgent` never writes; both registered; the mapper omits them where reading is denied | `StrategyFieldPolicyTests` (unit) |
| T21-18 | The stricter rule: a repeatable listing whose owner's strategy (on the listing, then on the negotiation) says `stricterAfterDeal` is reserved at the accept with reason `AfterDealRule`, the other live negotiations paused with their events; with the flag false, after detach, after delete: not reserved | `StrategyAfterDealRuleTests` (both) |
| T21-19 | The stricter rule ignores the buyer's strategy (question 2 (a)); is never asked for a single listing; applies whichever party accepts, by key, bot or pass; under question 1 (a) a negotiation strategy with the flag false overrides a listing strategy with it true, and the reverse | `StrategyAfterDealRuleTests` (both) |
| T21-20 | The registered `IAfterDealRule` is `StrategyAfterDealRule`; it runs inside the accept's transaction (a fault forced at the commit leaves no reservation and no attachment change) | `NegotiationDealAcceptTests` (existing, changed) |
| T21-21 | S7: no answer of a negotiation, offer, history, list, search, listing or connector, and no event, before or after an accept, holds the other side's strategy ID, guardrails, terms or whether it has one; `GET /negotiations/{id}/strategy` by each party shows only its own side | `StrategyPrivacyTests`, `IdentitySealTests` extended |
| T21-22 | PostgreSQL: 10 attaches at once by one owner to one listing with 10 strategies: one live attachment, nine `replaced`, no 409, no deadlock; the same on one side of a negotiation | `StrategyRacePostgresTests` |
| T21-23 | PostgreSQL: attach against the strategy's delete, both orders and together: never a live attachment of a deleted strategy; attach of B against delete of A where A is attached: exactly B live | `StrategyRacePostgresTests` |
| T21-24 | PostgreSQL: a `PATCH` raising `lowestValue` and one lowering `highestValue` below it, together: one 200, one 409, never lowest above highest; an edit and an attach together: both succeed | `StrategyRacePostgresTests` |
| T21-25 | PostgreSQL: five creates at once at 99 strategies: exactly one made, four 409 | `StrategyRacePostgresTests` |
| T21-26 | PostgreSQL: attach, detach, a flag edit and a delete, each against an accept on a repeatable listing, both orders (hooks) and together: the reservation matches the state committed before the rule's read, no deadlock, no lost answer; an attach to the negotiation that loses the negotiation row to the accept gets 409 | `StrategyAfterDealRacePostgresTests` |
| T21-27 | PostgreSQL: the operator's owner move against an attach to that listing, both orders: no live attachment of the old owner remains | `StrategyRacePostgresTests` |
| T21-28 | Speed: `PUT` and `DELETE` on an attachment count as changes (the 121st change in a minute is 429) | `StrategyAttachTests` |
| T21-29 | The migration is 24th and last in every pinned list; no pending model change; the release check passes; the database check's lists hold the new table and columns; the previous release's insert into `Strategies` (without the new columns) succeeds and reads back the defaults | `StrategyMigrationTests` (both), `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests`, `DatabaseCheckCommandTests`, `DatabaseMigrationBaselineTests` |
| T21-30 | Existing tests that change: the migration pins (23 → 24, in `DatabaseMigrationBaselineTests`, `DatabaseCheckPostgresTests`, `EventsMigrationTests`, `ListingSearchSchemaTests`, `ListingSearchWordStatisticsTests`, `NegotiationDealMigrationTests`), `NegotiationDealAcceptTests` (the registered rule), the `IStrategyRepository` fakes in `StageCThinAssistantTests`; none loosened | The existing classes |

## 7. Implementation plan

One pull request per piece, each with its tests and an independent review, merged in order on `main` after T20. The whole migration goes in T21a, so the schema lands once.

| Piece | What it builds | Tests | Size |
|-------|----------------|-------|------|
| T21a | Migration 24 and the schema lists; the guardrail fields, `Version` and the cap on `Strategy`; `AcceptedTerms` with `Lists`; the field classes and the mapper; `POST`, `PUT`, `PATCH`, `DELETE` and the lists with guardrails, the version check and the participant hold | T21-01 to T21-09, T21-17, T21-24, T21-25, T21-29 | Medium |
| T21b | `StrategyAttachment`; the six attachment routes with their holds; delete detaching; `IStrategyResolver`; the owner move's detach | T21-10 to T21-16, T21-21 to T21-23, T21-27, T21-28 | Medium |
| T21c | `StrategyAfterDealRule` registered in place of `NoStricterRule` | T21-18 to T21-20, T21-26 | Small |
| T21d | README, Postman, CI's PostgreSQL list; the closing record | T21-30, the whole suite on both databases | Small |

Order inside the step: the owner's answers; the HLS written for any answer that completes or changes it (5.4); T19 closed and T20 merged (the General Plan's order, and T21's routes rely on T20's gate); then T21a to T21d. Each piece keeps the suite green on SQLite and in CI's PostgreSQL job. No release is part of T21's close: T21's release is its own, with the owner's OK and a passing restore test.

## 8. What T21 does not include

| Left out | Step |
|----------|------|
| The guardrail check on doorway moves, the waiting accept, "every accept waits", the platform limit on rounds, the doorway's real actions and its strategy read | T22 |
| The assistant test sets that try to push past the guardrails | T53 |
| The strategy pages of the website | T34 |
| The assistant itself, its decisions and what it sends to a model | T32 and the Platform's steps |
| Retention of deleted strategies and detached attachments; account deletion | T52 |
| A check that a strategy's currency matches the listing | 5.5, item 4 |
| `StrategyBody` read-only for the assistant | 5.5, item 9; T22 |
