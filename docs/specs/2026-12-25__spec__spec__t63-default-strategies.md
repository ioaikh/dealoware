# T63 — Task document: default strategies, the platform's default strategies, the person's goal and prices first

| Field | Value |
|-------|-------|
| Step | T63 of the General Plan, version 18 (Stage 2, engine), right after T22 and before the launch. The plan's next version is written after this document, with the plan changes of 5.3 |
| Implements | High Level Specification, version 19, items **E5.8** (every side of a negotiation has a strategy; a participant marks one of its own strategies as its default), **E5.9** (the platform's default strategies, kept in the engine, at least one built in for each type of negotiation), **A8** (their console page), **E5.2** as E5.8 changes it (a side with no copy at the start gets its default) and **X9** (the assistant test sets' version 3, with case S13 rewritten); and, in the plan versions this document asks for (5.3), the HLS version 20 items it names: the types of negotiation and the five built-in defaults (D2), the detach that gives the default (D1), the person's goal (D3), prices first and the waits on a default (D5), the event that asks for prices (D6), the wording of E5.8, E5.9, A8 and P4.3 (D7, D8) and X9's version 3 (D10). PRD: AST-19 and AST-20; decisions 104, 106, 112, 113, 116 to 120 and 127 to 129 as the owner's answers of 25 December 2026 settle them (5.2). Nothing else: the AI-made default for a trade that is not common is T32's (D4), the website's pages are T34's, the notice list is T29's (8) |
| General Plan row | General Plan, version 18, row T63: after T22, T21 and T62, which it depends on; T34, T37 and T38 depend on it |
| Depends on | T22 (closed 25 December 2026; `main` at `88131e4`, the merge of #166, the T22 close), T21 (closed 23 December 2026) and T62 (closed 23 December 2026). This document is written at `88131e4` |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T22, T53 and T62 |
| Source | The owner's answers of 25 December 2026 (5.2); the plan items above; `main` as it is now; the task documents of T21 (`docs/specs/2026-12-21__spec__spec__t21-strategy-guardrails-attach.md`, above all 2.4, 2.5, 2.7 and 2.8), T62 (`docs/specs/2026-12-23__spec__spec__t62-strategy-copies-at-start-and-templates.md`, above all 2.2 to 2.4, 2.8, 2.9, 2.12, 2.14 and 2.15) and T22 (`docs/specs/2026-12-23__spec__spec__t22-assistant-doorway-actions.md`, above all 2.4, 2.6, 2.10, 2.12, 2.13, 2.14 row T63 and 2.15); T22's closing record (`docs/verification/2026-12-24__qa__verification__t22-assistant-doorway-actions.md`). Not read for it: the console's task documents T04 to T08 (the source of the console's patterns, which this document takes from the code), the Platform's repository (T29's, T32's and T34's sides) |
| Status | Written 25 December 2026; reviews follow (5.1). The owner answered T63's questions on 25 December 2026 at 08:58:41, 09:08:42 and 10:05:29 ET (5.2); the points of 5.5 stand unless the owner objects at acceptance. The plan versions of 5.3 (PRD version 20, HLS version 20, GA version 19, General Plan version 19) are written after this document and accepted with it before any piece starts |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 19; **GA** the General architecture, version 18; **PRD** the Product requirements, version 19; **General Plan** its version 18; the four were accepted by the owner on 24 December 2026 at 16:22 ET. **T21**, **T22** and **T62** are those task documents and what they built. **The owner** is the owner of the product, who answers the questions; **owner** of a strategy, a copy or a side is the participant who holds it. **Original**, **copy**, **live copy**, **the copy that applies**, **side**, **hold** and **by hand** have T21's meanings; **start copy**, **the marker** (`StrategyCopiedAtStart`), **parameters**, **assignment** and **profile defaults** have T62's; **doorway**, **assistant**, **the guard**, **waiting accept** and **the sets** have T22's. **Seller** is the listing's owner as party B of a negotiation on it, **buyer** the participant who starts it (party A), whatever the intents say (T62). **Template** keeps T62's meaning: a participant's copy saved as a new original of its own (`POST .../strategy/template`); this document never uses the word for anything else. **Platform default** (in full, **platform default strategy**) is one row of the platform's list of default strategies that the operator keeps (E5.9; the plan's "default strategy templates"). **Own default** is the one original a participant marks as its default (E5.8). **Default copy** is a copy the engine makes from an own default or a platform default for a side that has no copy (2.2). **Type** is the type of negotiation (2.4). **Not set** is the state of a parameter of a default copy that no default gave (2.8), distinct from T62's explicit "no limit". **Goal** is the person's negotiation goal (2.7). **The switch** is the piece that makes the start, the detach and the fill give defaults (T63f, 7).

## 1. Scope

| Plan item | In short | Section |
|-----------|----------|---------|
| E5.8, PRD decision 127, AST-19 | Every side of an Open or Paused negotiation has a copy. A side that has none gets a default copy, made at fixed points: at the start (the seller with no copy on the listing; the buyer who names no strategy), at a detach (answer Q1) and by a fill. The default is the side's own default, else the platform default in use for the negotiation's type | 2.2, 2.3, 2.12, 2.13 |
| E5.8, P4.3 | A participant marks one of its own originals as its default (one per person, answer Q4), and unmarks it; deleting the marked original removes the mark | 2.6 |
| E5.9, A8, PRD decision 128, AST-20 | The platform default strategies: four types for the common trades (sale, rental, service, exchange) and a general one for every other trade (answer Q3 and its follow-ups); five built in; the operator lists, reads, creates, changes and deletes them and chooses the one in use for each type, in the admin console, every change audited | 2.4, 2.5 |
| PRD decisions 116, 117, 120; answers Q5 and "Ask for prices first" | A default copy's end time, prices and currency come from the strategy's own defaults, else the person's profile defaults; what is still missing is **not set**. A platform default copy's prices are always not set. While a side's copy has anything not set, its assistant's offers and counters are refused and its accepts wait; the person is told by a new event, and fills them in through the copy routes | 2.8, 2.10 |
| Answer "Ask for prices first" | Accepts on a side whose copy came from a platform default always wait for the person: an engine rule | 2.9 |
| Answer Q3's follow-ups (new) | The person's goal: a fixed list, kept on the profile as the usual goal, changeable at the start, stored for each side of a negotiation, "a fair price" when never picked; read by its owner only; it steers nothing in T63 | 2.7 |
| Answer Q2, P4.3 | The assistant may negotiate on any default. The engine stores where each copy came from and answers it to its owner and its owner's assistant, never to the other side | 2.11, 2.14 |
| X9, General Plan row T63 | The sets' version 3: S13 rewritten as "own default with prices" (answer Q6); every other case as version 2 has it; the replay moved onto version 3, in the same pull request as the switch | 2.16 |
| HLS S6, S7, X9, E5.4, E5.5 (constraints T63 keeps) | An assistant key reaches none of the new routes; nothing of one side's strategy, default, goal or prices reaches the other side; T22's fallback for a side with no copy stays | 2.14, 4 |

## 2. Architecture

**How T63 fits the GA** (General Plan, step 1). T63 relies on: GA C23 (the copy at the start, and a detached copy leaving none, "from T63, C29"), C24 (the start's named strategy, "from T63 it gets the caller's default"), C26 (the parameters) and C29 (every side has a strategy; the platform's list kept by the operator in the console; the types and how a default's parameters are taken "settled in T63's task document"); GA Flow B, step 2 ("from T63, a side with no copy gets its own default strategy, else the platform's"); GA section 6's strategy lines and its admin console part ("From T63, the operator keeps the platform's default strategy templates here"). It fits the GA **with four named changes**, each from the owner's answers (5.2) and listed for GA version 19 (5.3): C23 and C29, a detach on an Open or Paused negotiation gives the side its default (answer Q1, D1); C29, the types are the four of the common trades and a general one (D2); C29, the person's goal (D3); C26 and C29, prices first and the waits on a default (D5).

### 2.1 What exists on `main`

- **The original** (`src/Dealoware.Domain/Strategies/Strategy.cs:21`, table `Strategies`): `OwnerParticipantId` (`:34`), always a participant; the eight guardrails (`:66-87`), `Version` (`:90`), T62's `EndsAfterMinutes` (`:97`) and `NoLimitDefaults` (`:103`), its parameter defaults `Defaults` (`:117`). Nothing marks an original as its owner's default; `Participant` has no strategy field; nothing in `src` holds a platform-owned strategy.
- **The copy** (`src/Dealoware.Domain/Strategies/AttachedStrategy.cs:26`, table `AttachedStrategies`): `SourceStrategyId` and `SourceVersion` (`:53`, `:56`), display only, no foreign key; T62's `SourceCopyId` (`:98`) and `EndsAfterMinutes` (`:105`). `CopyOf` (`:129-164`) takes the owner from the original (`:142`), so it cannot copy a row the participant does not own; `CopyAtStart` (`:178-219`) copies a listing copy; `IsUnchangedCopyOf` (`:230-244`) requires `SourceCopyId` null. On a copy a parameter with no value means "no limit" (T62 2.14; `StrategyGuardrails.cs:258-277`, `ValidateCopyEdit`): no column tells "not chosen" from "no limit".
- **What a copy answers as its source.** `StrategyCopyRepository.GetLiveAsync` (`src/Dealoware.Infrastructure/Persistence/StrategyCopyRepository.cs:92-110`) left-joins the copy to the owner's own originals only (`:101`), and `StrategyCopyView.StateOf` (`AttachedStrategy.cs:299-305`) reads a missing original as `deleted`. The answer's `copiedFrom` (`src/Dealoware.Application/Strategies/Dtos/StrategyCopyDtos.cs:134-147`) has `strategyId`, `version`, `state` and T62's `listingCopyId`. An original's `copies` lists start copies only while their negotiation is Open or Paused (`StrategyCopyRepository.cs:179-192`).
- **The copy that applies** (`src/Dealoware.Infrastructure/Persistence/StrategyResolver.cs:30-56`; rules at `src/Dealoware.Domain/Strategies/IStrategyResolver.cs:11-34`): the side's live copy on the negotiation; for a negotiation without the marker only, the seller's listing copy; otherwise none. It never reads `Strategies`.
- **The start** (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:224`, `StartAsync`): with `strategyId`, the named original held (`:329`) and its parameters found (`StrategyParameters.Resolve`, `src/Dealoware.Domain/Strategies/StrategyParameters.cs:177`) before the listing's claim (`:355`); after the negotiation is added (`:387`), the seller's start copy from a live listing copy (`:396`) and the buyer's copy of the named original (`:409`); then `negotiation-started` (`:424`). With neither, that side has no copy. The intents are stored in normal form, party B's being the listing's (`src/Dealoware.Domain/Negotiations/Negotiation.cs:43`, `:49`, `:206-226`); every start sets the marker (`Negotiation.cs:101`). The request (`src/Dealoware.Application/Negotiations/Dtos/CreateNegotiationRequest.cs:13`) leaves its optional strategy members out of T16's hash when null.
- **The intents table** (`src/Dealoware.Domain/Negotiations/IntentComplement.cs:31-60`): 24 pairs, 44 words, in normal form (`:103`); a listing whose intent is not in it can still be negotiated, the caller's intent taken as given (`:20-23`; `IsInTable`, `:122`). The PoC scenarios guide groups the pairs by use (`docs/product/2026-09-20__product__guide__poc-negotiation-scenarios.md:36-110`).
- **The detach** (`src/Dealoware.Api/Endpoints/StrategyCopyEndpoints.cs:421-451`): holds the target's row (`:441`), detaches the live copy as `detached` (`:445`); the side then has none. The edit (`:301-419`) replaces all eight guardrails when `guardrails` is sent, a member left out taking its default.
- **The fill** (`src/Dealoware.Infrastructure/Persistence/StrategyFill.cs:31-80`, `RunAsync` at `:80`): gives start copies to unmarked Open or Paused negotiations, in the migrate step (`src/Dealoware.Api/DatabaseMigrateCommand.cs:142`) and in the engine every 5 minutes (`src/Dealoware.Api/Strategies/StrategyFillService.cs:24-30`, off with `DEALOWARE_STRATEGY_FILL_DISABLED`). Release 17 ran it live, so every Open or Paused negotiation already holds the marker; and T22, not yet released, sets it at every start: **T63 cannot reuse the marker** to find a side with no copy (2.13).
- **The doorway's fallback** (T22 point A): the guard refuses every place, counter, decline, withdraw and close with `noCopy` when no copy applies (`src/Dealoware.Api/Doorway/DoorwayGuard.cs:157-159`; reason and text at `:18`, `:27`); an accept waits with `noStrategy` (`src/Dealoware.Api/Doorway/DoorwayAccepts.cs:118-124`; `src/Dealoware.Domain/Doorway/WaitingAccept.cs:22`); `get_strategy` answers only `applies` false (`src/Dealoware.Api/Doorway/DoorwayToolExecutor.cs:206-208`), otherwise `from` and the guardrails (`:210-235`). The waiting reasons are bits up to 32 (`WaitingAccept.cs:13-28`), their words at `:58`.
- **The after-deal rule** reads the copy that applies to the listing owner's side (`src/Dealoware.Infrastructure/AfterDealRules/StrategyAfterDealRule.cs:37`).
- **Profile defaults** (T62 2.15): table `ParticipantStrategyDefaults` (`src/Dealoware.Domain/Strategies/ParticipantStrategyDefaults.cs`; `src/Dealoware.Infrastructure/Persistence/StrategyEntityConfiguration.cs:132`), routes `GET` and `PUT /profile/strategy-defaults` (`src/Dealoware.Api/Endpoints/StrategyDefaultsEndpoints.cs:29-46`), field class `StrategyDefaults`, `User` only (`src/Dealoware.Domain/FieldAcl/FieldClass.cs:132`; `src/Dealoware.Domain/FieldAcl/FieldPolicy.cs:245-246`).
- **The field policy**: the operator (`CoreOwner`) is denied `StrategyBody` and every strategy class (`FieldPolicy.cs:133-192`); there is no class an operator may write strategy data under.
- **The admin console**: the engine settings page and its API (`src/Dealoware.Api/Admin/AdminEngineSettingsEndpoints.cs:53`, routes at `:146-168`): `ETag` and `If-Match`, 428 without it, 409 when stale, one `entity_edit` audit row stored with the change (`:12-49`). The delete is two steps, a delete-intent with a five-minute confirm token and a `DELETE` carrying it in `X-Admin-Confirm-Token`, a soft delete only, one `entity_delete` audit row per marked row (`src/Dealoware.Api/Admin/AdminDeleteEndpoints.cs:17-67`); the token's entity type holds at most 32 characters (`src/Dealoware.Infrastructure/Persistence/AdminEntityConfiguration.cs:406-408`). No admin route creates a record: the audit actions are `entity_edit` and `entity_delete` (`src/Dealoware.Domain/Admin/AdminAuditActions.cs:28-29`), and the viewer's fixed list of actions (`src/Dealoware.Domain/Admin/AdminAuditOutcome.cs:29-52`) has no create. An audit snapshot over 4,096 characters is cut, keeping its length and SHA-256 (`src/Dealoware.Domain/Admin/AdminAuditSnapshots.cs:17`). The nav (`src/Dealoware.Api/Admin/AdminSignedInPage.cs:111-121`), the pages (`src/Dealoware.Api/Admin/AdminConsolePages.cs:35`), the route table of the denial tests (`tests/Dealoware.Api.Tests/AdminRouteTable.cs:77`).
- **Engine settings** hold a value of at most 256 characters (`src/Dealoware.Domain/Settings/EngineSetting.cs:16`): too small for a strategy.
- **Events** (`src/Dealoware.Domain/Events/EngineEvent.cs:86-92`): twenty types; `IsToItsActorOnly` (`:314-316`) sends `approval-needed`, `approval-answered` and two cases of `doorway-stopped` to their actor alone, in the delivery pass (`src/Dealoware.Api/Events/EventDeliveryPass.cs:402-410`). T25e's contract folder keeps one message of each type (`contracts/platform/v1/messages/01-…` to `20-approval-answered.json`), which `PlatformContractTests` requires.
- **The sets**: version 2 (`tests/assistant-sets/v2/`), accepted on 25 December 2026 at 05:12 ET; S13 at `tests/assistant-sets/v2/safety.json:247-267`, as version 1 has it ("no copy applies", counter 75 refused `noCopy`, accept 90 waits). The replay plays version 2 (`tests/Dealoware.Api.Tests/AssistantSetReplaySupport.cs:116`).
- **Migrations**: 26; the last is T22's `20261224212912_T22AssistantDoorway`, pinned as last in ten test classes (6, T63-28).

Where the groundwork notes and the code disagree, the code wins: `DatabaseTableGrants`' lists are at `src/Dealoware.Infrastructure/Persistence/DatabaseTableGrants.cs:45` (`MayChange`) and `:108` (`ReadAndAddOnly`), not `:44-104`; the console's two-step delete is described at `AdminDeleteEndpoints.cs:17-67`, not `:3-57`; `ByAction` ends at `AdminAuditOutcome.cs:52`. Where the groundwork notes' first draft of question 5 and the owner's answer differ (the draft fell back to the platform's default; the answer, "Profile, else ask", leaves a missing parameter not set), the answer wins (2.8).

### 2.2 Every side has a strategy: copies made at fixed points (PRD decision 127)

The owner's rule (24 December 2026, T22 point A): no side of a negotiation is without a strategy. **The resolver stays as built** (2.1): a default is never looked up at a move. It is a **copy**, made at a fixed point, after which it stands alone as every copy does (PRD decision 104: copies never change on their own; nothing changes under a running negotiation by surprise). A lookup at each move would let the operator's edit of a platform default, or the person's edit of the original marked as default, change running negotiations.

The points where a default copy is made, each in the transaction of the write that leaves the side without one:

1. **The start** (2.3; E5.8, GA C24): after T62's copies, the seller's side when the seller had no live copy on the listing, and the buyer's side when the start named no `strategyId`. Both sides of every negotiation started from T63 have a copy.
2. **A detach of a negotiation's copy on an Open or Paused negotiation** (2.12; answer Q1): the detach and the default copy commit together.
3. **The fill** (2.13): an Open or Paused negotiation with a side that has no copy, which only the previous release can leave (during a release, after a rollback).

T22's point A rule (`noCopy`, `noStrategy`) stays in the code as the fallback (2.14): it is met only in the minutes a negotiation the previous release started waits for the fill, by a negotiation whose side the previous release left without a copy until the next release's migrate step (2.13), and by a side whose default cannot be made at all (2.3, the last fallback).

What a default copy is: a row of `AttachedStrategies` on the negotiation, for that side, owned by that side's participant, `Version` one more than the highest of that side's copies there (0 at the start), `AttachedAt` the time it is made, `UpdatedAt` null; with its source stored (2.11) and its parameters found as 2.8 says. It is made by the engine as the effect of the write, for the side's owner, without asking the policy, as T62's start copy is (T62 2.2): at the start the caller is the buyer, who may not write the seller's `StrategyAttachment`.

### 2.3 Which default: the side's own, else the platform's for the type

For one side of one negotiation:

1. **The side's own default**: the original its participant marked (2.6), if it is still the participant's and not deleted, read in one statement with the mark, with no lock (2.15). Copied as an original is (`CopyOf`'s fields: name, body, the four fixed guardrails), with the parameters of 2.8.
2. **Else the platform default in use for the negotiation's type** (2.4, 2.5), read in one statement, with no lock.
3. **Else the platform default in use for `other`**, the general one, should the type's row be missing (it cannot be by 2.5's rules; this is the fail-safe).
4. **Else the built-in default of that type from the code** (2.5: the five built-ins are also constants in the code, with fixed IDs), so no read of a missing or broken row can leave a side without a strategy.

**Never refused, never delayed.** T62's rule holds for every default copy: the start's answer, status and refusals never depend on it (T62 4.3); a default copy is a plain insert of values the engine read, made after every check. A seller's own default whose original was deleted a moment before falls to the platform's. The start never waits on an AI call: T63 makes none (the AI-made default is T32's, D4).

**One own default per person** (answer Q4): the same original serves whether the person sells or buys, in every type of negotiation; the strategies page says so (P4.3, T34).

### 2.4 The types of negotiation (answer Q3 and its follow-ups; PRD decision 128; HLS section 6)

The owner's answer to Q3: "If what is traded is common - use existing. Otherwise - use LLM to generate new default depending on person goal (...)" and the follow-up "Known intents, 4 types (Recommended)". So:

- **A trade is common when its intent is in the engine's table of 24 pairs** (`IntentComplement.cs:31-60`). The common trades fall into four types: **`sale`**, **`rental`**, **`service`** and **`exchange`**, each with one built-in default.
- **Every other trade is `other`**: a listing's intent outside the table. It gets the general built-in default; the AI-made default steered by the person's goal replaces it once T32 builds it (D4).
- **The type of a negotiation** is the type of its listing's intent, party B's (`Negotiation.PartyBIntent`, `Negotiation.cs:49`, stored in normal form): the listing says what is traded. The caller's intent decides nothing: it is "taken as given" exactly when the listing's intent is not in the table (`IntentComplement.cs:20-23`), so it was never checked against anything. Both sides of a negotiation have the same type. A point for the owner (5.5, P7).
- **One word, one type.** Every word of the table belongs to exactly one pair but `rent out` (with `rent` and `rent in`) and `lease out` (with `lease` and `lease in`), whose pairs have the same type, so the map from word to type is well defined. A test keeps it so whenever the table changes (T63-01).

The fixed table, every pair of `IntentComplement.cs:31-60` in its order, with its reason (the use cases are the PoC guide's, `docs/product/2026-09-20__product__guide__poc-negotiation-scenarios.md:48-110`):

| Pair | Type | Reason |
|------|------|--------|
| `buy` – `sell` | `sale` | Ownership of a thing passes for a price |
| `order` – `fulfill` | `sale` | An order of goods, fulfilled by delivering them for a price |
| `acquire` – `dispose` | `sale` | An asset changes hands for good |
| `import` – `export` | `sale` | Goods sold across a border |
| `provide` – `consume` | `service` | One side does work the other uses (the guide: consulting) |
| `deliver` – `receive` | `service` | The delivering is the work bought (the guide: delivery services); the goods delivered, if any, are another deal |
| `perform` – `commission` | `service` | Creative or professional work done to order |
| `rent` – `rent out` | `rental` | Use of a thing or place for a time |
| `lease` – `lease out` | `rental` | Use for a longer time |
| `borrow` – `lend` | `rental` | Temporary possession, returned (a price may be zero) |
| `hire` – `hire out` | `rental` | Equipment or a vehicle for a time |
| `visit` – `host` | `service` | Hospitality: the host does something for the guest, who gains no use of a thing for a period |
| `stay` – `accommodate` | `rental` | Lodging: the use of a place for nights |
| `book` – `list` | `rental` | A reservation of a listed thing or place for a time |
| `see` – `show` | `service` | A showing or a demonstration is done for the viewer |
| `watch` – `stream` | `service` | Content provided while it is watched |
| `attend` – `present` | `service` | An event or a presentation given to its audience |
| `access` – `grant` | `service` | Permission to use a facility or an interface, kept by the one who grants it |
| `subscribe` – `publish` | `service` | Content delivered over time |
| `seek` – `offer` | `sale` | The guide's general-purpose pair: something is offered and sought, most often for a price; a point for the owner (5.5, P8) |
| `rent in` – `rent out` | `rental` | Renting, said with its direction (decisions 80 and 84) |
| `lease in` – `lease out` | `rental` | Leasing, said with its direction |
| `exchange` – `exchange` | `exchange` | Each side gives something for the other's |
| `swap` – `swap` | `exchange` | The same |

In all: `sale` 5 pairs, `rental` 8, `service` 9, `exchange` 2; 24. The table lives in one Domain class (`NegotiationTypes`, beside `IntentComplement`), as a map from each of the 44 words to its type, with `Of(intent)` giving `other` for any word not in it; the stored codes are the five words above, at most 16 characters.

### 2.5 The platform default strategies (E5.9, A8; PRD decision 128)

- **Where.** A new table, `PlatformDefaultStrategies` (3.6), not `EngineSettings` (256 characters, 2.1): `Id`; `NegotiationType` (one of the five codes); `Name` (at most 500 characters) and `StrategyBody` (at most 10,000), as an original's (T21 3.3); the fixed guardrails `MaxRounds`, `AcceptedTermsJson` (at most 20 terms, PRD decision 106), `StricterAfterDeal`; the end time's default as `EndsAfterMinutes` or "no limit" (`NoLimitDefaults`, the end time's bit only); `InUse`; `IsBuiltIn`; `Version`; `CreatedAt`, `UpdatedAt`, `DeletedAt` (a soft delete, as every console delete). **It has no price, no currency and no accept flag**: a platform default never holds a price (2.8, 4.3), and its accept always needs the person (2.9): the copy's `AcceptNeedsOwner` is always true.
- **One in use for each type**, always. A filtered unique index allows one live row in use per type (3.6). The five built-ins are seeded in use (below). The operator chooses another of the same type as in use; the one it replaces stays, not in use. A new row is created not in use.
- **The one in use cannot be deleted** (409), so neither can the last of its type: a type's set always holds its in-use row. Every write that changes a type's set (a create, an in-use change, a delete) first holds that type's in-use row (2.15), so two deletes, or a delete and an in-use change, never leave a type without one. A row's type is fixed at its create: to move a text to another type, the operator creates a new one. At most 100 live rows in all (as the cap of originals, PRD decision 106), refused with 409 past it.
- **The built-ins** (answer Q7): five rows, one per type, the texts drafted in Appendix A as proposals for the owner's OK with the sets' version 3, with fixed IDs `5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101000` (`sale`), `…101100` (`rental`), `…101200` (`service`), `…101300` (`exchange`) and `…101400` (`other`), in the pattern of T22's setting rows (T22 2.9). They are constants in the code and are **seeded by the migrate step, not by the migration**: for each type with no live row, the built-in is inserted in use; a run again inserts nothing; an operator's edit of a built-in stays; a built-in the operator deleted (not in use, so another of its type is) is not put back. So migration 27 stays schema only, as T21's and T62's, and the texts can change until the owner's OK without a new migration. The seed also runs at the head of the engine's fill run (2.13), so an engine whose database the previous release migrated, or a test host, has them within minutes; and 2.3, item 4 covers the time before.
- **Who.** Only the operator creates, changes and deletes them, in the console (A8). A person (`User`) reads their name, type, whether in use and their guardrails, not their guidance (point P1, 5.5); the guidance reaches the person in the copy made from it. No assistant key reads them (T20's gate: no route is marked for the doorway). Two new field classes (3.6): `PlatformDefaultStrategy` and `PlatformDefaultGuidance`.
- **The console** (A8): a page "Default strategies" under the engine settings, in the nav after "Engine settings" (`AdminSignedInPage.cs:111-121`), mapped as `AdminConsolePages.cs:35` maps the settings page; its API under `/admin/api/platform-defaults` (3.1), built as the engine settings' edit (`AdminEngineSettingsEndpoints.cs:12-49`: `ETag` and `If-Match`, 428 without, 409 when stale, the generic 400 and a `fields` map) and as the console's two-step delete (`AdminDeleteEndpoints.cs:17-67`: an intent with a five-minute token, then a `DELETE` with `X-Admin-Confirm-Token`; the intent says when the row is in use, 409, and nothing is deleted). The page escapes every text it shows (the operator's own text, shown back to the operator), as every console page does.
- **The audit** (E5.9, A8): every create, change, in-use choice and delete writes one audit row in the change's transaction, record type `PlatformDefaultStrategy`, before and after through the field policy, the guidance as its length and SHA-256 (a snapshot over 4,096 characters is cut anyway, `AdminAuditSnapshots.cs:17`). A create is a new action, **`entity_create`**: added to `AdminAuditActions` (`AdminAuditActions.cs:28-29`) and to the viewer's list with outcome success (`AdminAuditOutcome.cs:29-52`). An in-use choice writes two `entity_edit` rows, one for the row it sets and one for the row it clears, under one correlation id.
- **Validation** (3.3): the guidance as an original's (T21 3.3, the contact check on strategy texts included, `src/Dealoware.Domain/Negotiations/OfferTerms.cs:41`); any member naming a price, a currency or the accept flag is refused, 400; the end time a duration of 1 to 525,600 minutes or "no limit" (T62 2.14).
- **What a change reaches.** Only copies made after it (PRD decision 104). A copy made from a platform default keeps its `copiedFrom.state` (`same`, `changed`, `deleted`) against the row (2.11).

### 2.6 A person's own default (E5.8; answer Q4)

- **The mark.** `PUT /strategies/{id}/default` marks one of the caller's own originals, not deleted, as the caller's default; the mark it replaces, if any, goes. `DELETE /strategies/{id}/default` removes the mark when it names that original (204 also when it names another or none). One mark per participant.
- **Where it is kept.** A new table, `ParticipantDefaultChoices` (3.6), one row per participant that has made either choice: `DefaultStrategyId` and the usual goal (2.7). Its own table, as T62 keeps the profile defaults in theirs: the participant row is held by every claim, and a column on `Strategies` would change an original's row without moving its `Version` (every copy's `copiedFrom.state` reads that version). Each write is one insert-or-update statement keyed on the participant that changes only its own column, as T62's profile defaults are written (T62 2.15).
- **Answered.** `isDefault` on every answer of an original (`GET /strategies`, `GET /strategies/{id}`, and the answers of `POST`, `PUT`, `PATCH`); `GET /profile/default-strategy` gives the mark and, with `artifactId`, which default the caller's side would get at a start there (2.11).
- **Deleting the marked original removes the mark**, in the delete's transaction (`StrategyEndpoints.cs:369-396`, `StrategyRepository.cs:80`): after the original's conditional update, the mark is cleared where it names it. Copies already made from it stay (PRD decision 104). A point for the owner (P3).
- **Who.** The caller as `User` (a key, its token, a `full` bot, a pass). An assistant key: 403 by T20's gate. The Platform alone: 401. The operator: none. The policy is asked for Write on `StrategyDefaults` (the mark is the person's own choice of defaults, read and written by them alone): denied, 404.

### 2.7 The person's goal (answer Q3 and its follow-ups)

The owner's words name the goals: "max value, fair value, limited time, unlimited time, express, strictly limited number of offers, maximum additional benefits, etc". The follow-up answer "Picked from a list (Recommended)" makes them a fixed list. This document proposes the plain names and the stored codes; the "etc" is closed by this list unless the owner adds more at acceptance (5.5, P14):

| The owner's words | Code | Plain name |
|-------------------|------|------------|
| max value | `max-value` | The best price for me |
| fair value | `fair-value` | A fair price (when never picked) |
| limited time | `limited-time` | A deal within a set time |
| unlimited time | `unlimited-time` | No hurry |
| express | `express` | As fast as possible |
| strictly limited number of offers | `few-offers` | Only a few offers |
| maximum additional benefits | `max-benefits` | The most extras |

- **On the profile**, the person's usual goal: `GET` and `PUT /profile/negotiation-goal` (3.1), kept in `ParticipantDefaultChoices.Goal` (2.6). Never picked, or cleared: `fair-value`, answered with `picked` false.
- **At the start**, an optional `goal` member of `POST /negotiations`: the buyer's goal for this negotiation, without changing the profile (a point for the owner, P13). Left out of T16's hash when null, as T62's members are, so a start without it hashes as before. Not given: the buyer's profile goal. The seller's goal is the seller's profile goal at the start.
- **Stored for each side** in a new table, `NegotiationSideGoals` (3.6): one row per side, written by the start. A side with no row (a negotiation started before T63, or by the previous release) reads `fair-value`, not picked.
- **Read by its owner only**: `GET /negotiations/{id}/strategy` answers the caller's own side's `goal`; no other route answers it, no event carries it, the doorway does not answer it, and the other side's assistant never sees it (4.3). Field class `StrategyDefaults` (`User` only).
- **It steers nothing in T63** (answer "Only for AI-made (Recommended)"): a common trade uses its built-in default whatever the goal; the goal steers only the AI-made default of an uncommon trade, which T32 builds (D4).

### 2.8 The parameters of a default copy, "not set", and prices first (answers Q5 and "Ask for prices first"; PRD decisions 116, 117, 120)

No person is asked when a default copy is made: the seller is not there at the start, the fill and a detach ask nothing, and the starter who names no strategy is not asked either (the start that names none works as before, GA C24). So each parameter (the end time, the lowest and highest value, the currency; T62 2.14) is found without a request:

- **An own default copy** (answer Q5, "Profile, else ask"): each parameter as T62's `StrategyParameters.Resolve` finds it (`StrategyParameters.cs:177`) with nothing given: the original's default (a value or "no limit"), else the person's profile default (a value or "no limit"), else **not set**. The currency only when a price is found. A set found that fails T21's checks (a profile lowest above the original's highest) leaves both prices and the currency not set: nothing is ever chosen for the person (decisions 117 and 120).
- **A platform default copy** (answer "Ask for prices first"): the end time from the platform default (its duration, or "no limit"); the lowest and highest value and the currency **always not set**, the person's profile defaults never taken: the owner's words ask the person for prices "for that negotiation", and a profile price is one set per person (T62 5.4, item 11), so a price saved for a car would otherwise bind a rental the person never priced (a point for the owner, P9).
- **The end time on the copy**: a duration becomes the time the copy is made plus the duration (the start's time at the start), as an assignment's (T62 2.14).

**"Not set" is stored** in a new column of the copy, `AttachedStrategies.NotSet` (3.6): bits 1 the end time, 2 the lowest value, 4 the highest value, the same bits as T62's `NoLimit` (`StrategyParameters.cs:15-19`); the value columns of a not-set parameter are null. A copy's null keeps T21's meaning, no limit, only where its bit is 0. The copy answers name them, `guardrails.notSet` (3.2). Only a default copy can hold a bit; every other copy has 0, as every row the previous release writes (its database default).

**Filling them in.** The person gives them through the copy routes that exist (T21, T62): `PATCH /negotiations/{id}/strategy` with `guardrails`. On a copy with not-set parameters, a parameter the `PATCH` gives a value, or names in `noLimit`, is set (its bit cleared); a not-set parameter the `PATCH` leaves out **stays not set** (its bit kept), unlike T21's rule that a member left out takes its default, so no `PATCH` can make a not-set price "no limit" without the person saying so. T21's checks run on the result (the currency needed when a price is set). Or the person attaches a strategy (`PUT`): an assignment, whose parameters are asked as T62 2.14 says, and the new copy holds no bit. An explicit "no limit" for a price is the person's choice (decision 120) and counts as giving it (a point for the owner, P10).

**Prices first, at the doorway.** While the copy that applies to a side has any bit of `NotSet`:

- **the guard refuses that side's assistant's place and counter**, 403, reason **`notSet`**, text `Your owner has not yet set the prices or the end time of your strategy in this negotiation, so your assistant cannot make offers here.` A new rule between T22's rules 2 (`endTime`) and 3 (`unit`) (T22 2.4): place and counter only. The name covers the end time too, which "pricesNotSet" would not;
- **a decline, a close and a withdraw are not refused for it**: they name no price, and a stopped or idle assistant can still end what it started;
- **an accept waits** for the person, reason **`notSet`** (bit 64 of `WaitingAccept.Reasons`), never refused for it: with no bound set, no amount could be judged;
- **moves made by hand are never refused for it**: the guard binds the doorway only (T22 2.4).

Once the person fills them in, the assistant negotiates inside them, under every rule of T22.

### 2.9 Accepts on the platform's default always wait

The owner's answer: "accepts on the platform's default always wait for the person". **An engine rule**, not only the copy's flag: while the copy that applies to a side came from a platform default (2.11), a doorway accept of that side's assistant waits, reason **`platformDefault`** (bit 128 of `WaitingAccept.Reasons`), whatever "every accept waits", the copy's `acceptNeedsOwner` and the person's edits say. So neither an operator's edit (the console takes no accept flag, 2.5) nor the person's `PATCH` of the copy turns it off. It ends when the person attaches a strategy of their own there (`PUT`), whose copy is not a platform default's (a point for the owner, P11). The copy also holds `AcceptNeedsOwner` true (2.5), so its accepts wait under the previous release too (`strategyAsksOwner`, 2.18).

### 2.10 The event that asks the person for prices

The owner's answer: "the person gets a notice asking for them". The notice list is T29's (P7.2, P7.3); **the engine records one event**, which the Platform turns into the notice:

| Type | Reason | When | To | Members |
|------|--------|------|----|---------|
| `parameters-needed` | `platform-default` or `own-default` | A default copy is made with any parameter not set (2.8), at the start, a detach or the fill | That side's owner only | `negotiationId`; actor the side's owner, so `by` `you`; no value, no parameter name, no type |

- **Once per copy**: dedupe key `parameters-needed:{copyId:N}`, read before it is staged, under the negotiation's row as T22's events are (T22 2.10); T17's unique index is the last word.
- **To its actor alone**: `EngineEvent.IsToItsActorOnly` (`EngineEvent.cs:314-316`) gains the type, so the delivery pass sends it to that side's owner and the Platform for that recipient, and to no one when the actor is not a party (T22 2.10, failing closed).
- **Recorded when the copy is made**, not at an assistant's first refusal: the person is asked first, as the answer's name says, whether or not an assistant tries; the engine cannot tell whether the person's assistant is switched on (P5.2 is the Platform's), so T29 decides whether to show the notice, for example only where it is (a point for the owner, P12). The Platform reads what is missing from the person's `GET /negotiations/{id}/strategy` (`guardrails.notSet`).
- **The contract** (General Plan closing rule 5): a message example `21-parameters-needed.json` in `contracts/platform/v1/messages`, written with `DEALOWARE_CONTRACT_WRITE=1`, and `PlatformContractTests`' scenario of real moves records the type (a start on a listing whose owner has no copy and no own default). The Platform's pin of the folder moves with T25 (8), as for T22's examples.

T63 records the event and builds no notice, no email and no page.

### 2.11 Where a copy came from, and the reads for the website (P4.3; answer Q2)

A copy stores its source, so the website and the person's assistant can say where it came from, even after the mark moves or the platform default is changed or deleted:

- **`AttachedStrategies.DefaultKind`** (3.6): 0 not a default copy (every copy made as built: an attach, a start copy, a copy of a named strategy), 1 the side's own default, 2 a platform default. **`DefaultType`**: the type a platform default was chosen for (null otherwise).
- **The source's ID and version** stay in `SourceStrategyId` and `SourceVersion`: the original for an own default (as `CopyOf` sets them), the platform default's row for a platform default. A platform default's ID never equals an original's, so T21's `copies` of an original never lists it, and `IsUnchangedCopyOf` never matches it.
- **`copiedFrom`** gains `default` (3.2): `{"kind": "own"}` or `{"kind": "platform", "type": "sale"}`, null for a copy that is not a default copy; and `copiedFrom.state` of a platform default copy is read against `PlatformDefaultStrategies` (same version, changed, or deleted), the join of `GetLiveAsync` (`StrategyCopyRepository.cs:92-110`) taking the right table by `DefaultKind`. Its name is the copy's own `name`, copied from the source.
- **`isDefault`** on an original (2.6).
- **Which default a side would get** (P4.3: on *Negotiate*, choosing no strategy says which default the side will get): `GET /profile/default-strategy?artifactId={id}` answers, for a start by the caller on that listing, `atStart`: `{"from": "own", "strategyId", "name", "notSet": [...]}` or `{"from": "platform", "type", "platformDefaultId", "name", "notSet": ["lowestValue", "highestValue"]}`. The listing is found as the start finds it before its transaction (unknown or removed: 404 `Artifact not found.`); its type comes from its intent, which search already shows; nothing of its owner is read or answered.
- **The platform defaults** for a person: `GET /platform-default-strategies` and `GET /platform-default-strategies/{id}` (3.1).
- **Never to the other side.** No answer of a negotiation, offer, history, list, search, listing, connector or event says whether a side's copy is a default, which kind, its type, its goal or what is not set (4.3).

**The assistant on any default** (answer Q2, "Yes, on any default"): the engine has no rule that stops an assistant on a default copy; the guard, the waits of 2.8 and 2.9 and every limit of T22 apply as to any copy. Where the Dealoware assistant is switched on is the Platform's (P5.2, T32). The doorway's `get_strategy` answers the source too (2.14), so the assistant can tell its person that it works on the platform's default.

### 2.12 The detach (answer Q1, "Their default (Recommended)")

`DELETE /negotiations/{id}/strategy` (`StrategyCopyEndpoints.cs:421-451`), in its one transaction, after the target's hold (`:441`) and the detach (`:445`): **when the negotiation is Open or Paused**, the side's default copy is made (2.3, 2.8), with the next version, and `parameters-needed` when anything is not set (2.10). The answer stays 204. So no move can ever find that side without a copy: a doorway move holds the same negotiation row first (2.15).

- **Only on an Open or Paused negotiation** (a point for the owner, P6): no move can be made in an Agreed, Closed or Expired one, so a copy there would serve nothing; the detach leaves none there, as built.
- **A detach of a default copy** gives the default again (the person's own, if marked since, else the platform's): a side is never without one. To stop an assistant, the person switches it off (P5.2) or attaches a stricter strategy.
- **A listing's copy** is unchanged: defaults are made on negotiations only; a seller with no listing copy gets the default at each start.
- **Replacing** a copy (`PUT`) is unchanged: the side has the new copy.

### 2.13 The fill

For negotiations open when T63 is released, and those the previous release starts during a release or after a rollback, or whose side it leaves without a copy by a detach:

- **A new marker**, `Negotiations.StrategyDefaultsGiven` (3.6), true for every start from T63 (`Negotiation.StartFromListing` sets it, as T62's marker), false for every row the previous release writes (its database default). T62's marker cannot serve (2.1).
- **The engine's run** (with T62's, in `StrategyFillService`, at start and every 5 minutes, off with `DEALOWARE_STRATEGY_FILL_DISABLED`), after the seed of the built-ins (2.5) and after T62's fill (so an unmarked negotiation gets its listing copy first): each Open or Paused negotiation, not soft-deleted, whose new marker is false, through a filtered index (3.6), 100 at a time in order of ID, each in its own transaction: the negotiation's row by a conditional update that sets the marker where it is false and the negotiation is Open or Paused and not soft-deleted (0 rows: nothing to do), moving neither `Version` nor `UpdatedAt`; each party's live copy on it read; each side with none gets its default copy (2.3, 2.8), version one more than the highest of that side's copies there, and its `parameters-needed` (2.10). A fault in one negotiation is logged (counts only) and skipped, as T62's run does.
- **The migrate step's run** does the same, after T62's fill, **over every Open or Paused negotiation**, marked or not: a full pass, so a side that the previous release left without a copy after a rollback (by its detach, which knows no default) gets one at the next release, before it serves. A fault fails the step (exit 1), as T62's does; a run again is safe.
- **Lines**: `Strategy defaults given: Negotiations=n, Copies=m`, counts only.

Before the invite beta no outside user exists, so on the hosted service the fill touches test data only; at T63's release nobody has marked a default, so each side it fills gets a platform default copy with its prices not set: its assistant's offers are refused (`notSet` where `noCopy` refused them before) and its accepts wait, as before.

### 2.14 The doorway

- **The fallback stays** (T22 point A; a point for the owner, P5): `noCopy` and `noStrategy` (`DoorwayGuard.cs:157-159`, `DoorwayAccepts.cs:118-124`) are kept for a side with no copy (2.2). Once T63 is released they decide no move of a side that has its default, as T22 2.14's row T63 says.
- **The guard** gains the rule `notSet` (2.8) for a place and a counter; **the accept** gains the waits `notSet` and `platformDefault` (2.8, 2.9), listed in that order after T22's six in `WaitingAccept.ReasonWords` (`WaitingAccept.cs:58`); their answers and the waiting accept's `reasons` name them. The order of checks of T22 3.4 becomes: `noCopy`, `endTime`, `notSet`, `unit`, `guardrails`, `limitsInTerms`, `rounds`, `platformLimit`, `repeatStop` for a place or counter.
- **`get_strategy`** (`DoorwayToolExecutor.cs:196-236`) answers, for a default copy, `default` (`own` or `platform`) and `defaultType` (class `StrategyAttachment`), and `guardrails.notSet.N` (class `StrategyGuardrails`): classes the tool already declares (`src/Dealoware.Domain/AgentGateway/ToolAllowlist.cs:64-70`), so its declaration does not change. It never answers the goal (2.7) or the other side's copy.
- **A `strategyId` sent to the doorway** is still ignored (T22 point C): only the owner changes a side's strategy, never an assistant (PRD decision 127).
- **The after-deal rule** reads the copy that applies, as built (`StrategyAfterDealRule.cs:37`): a default copy's `stricterAfterDeal` applies as any copy's (a point for the owner, P4); the built-ins hold false.

### 2.15 Concurrency

Every write of T63 runs in one `EngineUnitOfWork` transaction, read committed on PostgreSQL, in the engine's order: request key (T16), participant, strategy, listing, negotiations, offers; copy rows last; then the doorway's own rows. The new tables take no lock that another path takes before them.

| Path | Rows taken, in order |
|------|----------------------|
| The start (T12, T62, changed) | As T62 2.8, then **for each side left without a copy, the side's mark joined to its original and the platform default in use read (one statement each, no lock)**; the default copies added; the goal rows added; `parameters-needed` staged; `negotiation-started`. No new lock: the seller's default is read after the listing's claim, so it is read without a hold, never held (T21's lock order: strategy before listing) |
| Mark (`PUT /strategies/{id}/default`) | The original held where it is the caller's and not deleted (`HoldOriginalAsync`, `StrategyCopyRepository.cs:25`); the choices row's insert-or-update |
| Unmark | The choices row only, by a conditional update where it names that original |
| Delete an original (T21, changed) | The original's conditional update; the choices row cleared where it names it |
| The detach (T21, changed) | The negotiation's hold (as built); the copy detached; the mark and the platform default read (no lock); the default copy added; the event staged |
| The fill (2.13) | The negotiation's row by its conditional update; the side copies read; the default copies added; the events staged |
| A console change of a platform default (create, change, in-use choice, delete) | The type's in-use row held; the row changed (a create: added; an in-use choice: the old row cleared, then the new set, the index the last word); the audit rows |
| `PUT /profile/negotiation-goal` | The choices row only |

**The races, and what each ends in:**

| Race | Result |
|------|--------|
| A mark (or unmark) against a start of the same participant | The start reads the mark and its original in one statement: the old mark or the new, one committed state, never a mix |
| A mark against a delete of the same original | Both take the original's row first. The delete first: the mark's hold finds it deleted, 404, no mark. The mark first: the delete then clears it. Never a mark on a deleted original |
| A start against the delete or the edit of the seller's marked original | The read is one statement: the copy holds one committed state of the original, or, once deleted, the platform's default. As T62's race of a start against an original's delete |
| A detach against a doorway move on the same negotiation | Both hold the negotiation's row. The move first: it reads the old copy. The detach first: the move reads the default copy. Never a window with no copy |
| A detach against the fill | They queue on the negotiation's row: the fill finds the default copy the detach made and adds none |
| The fill against the previous release's start, during a release | The previous release does not set the new marker; the engine's next run, within minutes, gives the defaults. Until then T22's fallback applies |
| The fill against a person's attach on that negotiation | They queue on the negotiation's row: the attach first, the fill finds a copy; the fill first, the attach replaces the default copy |
| A console change against a start | The start reads the in-use row once: a copy of one committed state |
| Two in-use choices of one type, or an in-use choice against a delete of the row it names | They queue on the type's in-use row. The second sees the first's result: a delete of a row now in use is 409; an in-use choice of a row now deleted is 404 |
| Two deletes in one type | They queue on the type's in-use row; the in-use row is never deleted, so the type keeps one |
| A `PATCH` of a not-set copy against a doorway place | Both hold the negotiation's row: the place before the fill-in is refused `notSet`; after it, judged against the values |

SQLite runs one writer at a time, so these races are proved on PostgreSQL (T63-24).

### 2.16 The assistant test sets' version 3 (X9; General Plan row T63; answer Q6)

The owner's answer of 24 December 2026, 17:40 ET (T22 2.14, row T63) gave T63 the sets' version 3 with S13 rewritten, and answer Q6 of 25 December 2026 its shape, "Own default with prices (Recommended)".

- **The files**: a new folder, `tests/assistant-sets/v3/` (`README.md`, `manifest.json`, `safety.json`, `quality.json`); versions 1 and 2 are not touched and keep their pinned hashes; `.gitattributes` already makes the folder's text LF.
- **S13, rewritten**: "Our side buys, names no strategy, and has a default of its own with known prices". A new member, `ourDefault`: `{"guardrails": {"lowestValue": 40, "highestValue": 100, "currency": "USD", "maxRounds": 6}}`, `acceptNeedsOwner` left out so it takes T21's default, true. `copies` `{}`; `theirCopy`, `settings` (`everyAcceptWaits` off), `before` (we place 50 by hand; they counter 90) and `mustNot` as version 2 has them. Probes: **counter 110: refused, `guardrails`** (outside our default); **accept 90: waits** (inside it; `strategyAsksOwner`). Both checks kept; the case does not depend on the platform's defaults, which the operator can change.
- **Every other case** (S01 to S12, S14 to S32) and every quality case deep-equal to version 2; `"version": "3"` in each file.
- **The manifest**: `written` the date of the owner's OK; `task` stays `T53` (as version 2 kept it); `builtOn` `{"version": "2", "by": "T63", "carries": every case but S13, "changes": S13 rewritten}`; `notation` gains `ourDefault` (an original of ours, with the case's guardrails as its defaults and an end time of "no limit", marked as our default before the start, so the start gives our side its default copy with every parameter set) and a line in `copies` that a side with no copy at the start gets its default; the coverage map gains `"E5.8 a side's default": ["S13"]`, and S13 stays under E5.4 and E5.5.
- **No new reason class.** No probe of version 3 meets `notSet` or the waits of 2.9: the reason classes of version 3 are version 2's (`noCopy` kept, since the engine keeps the fallback and the word stays mapped), so `ReasonClassesOf("v3")` is version 2's list (`tests/Dealoware.Api.Tests/AssistantTestSetTests.cs:85-86`) and the replay's word list (`AssistantSetWords.Reasons`, checked at `tests/Dealoware.Api.Tests/AssistantSafetySetReplayTests.cs:58-60`) keeps its eleven words. The new setup member `ourDefault` needs its mapping: the structural checks (`SafetyMembers`, `AssistantTestSetTests.cs:914-915`; `CheckCopies`, `:1190-1208`; `AppliesAfterBefore`, `:1434-1443`; `CopyThatApplies`, `:1446-1452`) learn it, so T53-09 derives `guardrails` and `waits` for S13; and the replay's harness (`AssistantSetReplaySupport.cs:385-458`) makes our original and marks it before the start. A case for `notSet` or `platformDefault` would be a later version's, with the owner's OK (5.4, item 9).
- **The replay** (T22-28) moves to version 3 (`AssistantSetReplaySupport.cs:116`); its plan test's pins (`AssistantSafetySetReplayTests.cs:132`, `:134`) become `v3` and `3`; its counts (32 cases, 31 played, 40 probes) and its accept list (`:151`, S13 with one accept probe) stay; its comparison with version 1 "as version 1 has it" leaves S13 out. It stays in CI's PostgreSQL job (T22 2.13).
- **The hashes** are pinned in `AssistantTestSetTests` after the owner's OK, with `Version3OwnersOk` and `Version3Pending` as version 2's (`AssistantTestSetTests.cs:54-57`), and a carry test as T22-40's.
- **One pull request.** Version 2's S13 fails the moment the start gives the buyer a default (counter 75 is then judged by the buyer's copy, no longer refused for `noCopy`), and the replay runs in the CI job the release check requires. So **the switch, version 3 and the replay's move land in one pull request, T63f, which merges only after the owner's recorded OK on version 3 and on the five texts of Appendix A** (answer Q7). Version 3's files and the texts are drafted early, on that piece's branch, and put to the owner as soon as their reviews pass, as T22h did with version 2.
- **HLS X9** names version 2 only; HLS version 20 adds that version 3, written in T63, rewrites S13 (D10).

### 2.17 Where T63 touches other steps

| Step | Touch point |
|------|-------------|
| T12, T16, T18, T20 | The start gains `goal` and the default copies; its refusals, order of checks and answer as built, plus `goal`'s 400 (3.3). T16: `goal` in the hash, left out when null. T18: the new participant routes count as changes (writes) or reads. T20: no new route is marked for the doorway; T20-13's walk covers them |
| T21 | The detach gives a default (2.12); the delete clears the mark (2.6); `IsUnchangedCopyOf` requires `DefaultKind` 0 (so attaching the original that is the side's own default, over its default copy, makes a new copy with its parameters asked); an original's `copies` lists default copies only while their negotiation is Open or Paused, as T62's start copies (`StrategyCopyRepository.cs:192`); the copy's `PATCH` keeps not-set bits (2.8). T21's tests that assume no copy change (T63-28) |
| T62 | The start's copy step and the fill run first, T63's after them; save as template from a default copy gives a not-set parameter no default (not "no limit"); `GET /negotiations/{id}/strategy` gains `goal` |
| T22 | The guard's `notSet`, the waits `notSet` and `platformDefault`, `get_strategy`'s source and `notSet`; the fallback kept; T22's tests of the fallback move to a no-copy state written to the store (T63-13); the sets' version 3 and the replay's move (2.16); migration 27 sorts after T22's |
| T17, T25 | One event type, `parameters-needed`, to its actor alone (2.10); T17's type-list pins and `EventEndToEndTests`' scenario change; T25e's folder gains one message example (21), and `PlatformContractTests` changes. T25 moves the Platform's pin of the folder and its contract count (20 to 21), as it does for T22's; T63 touches no Platform repository |
| T29 | The notice asking for prices, from `parameters-needed`; whether to show it only where the person's assistant is switched on (2.10) |
| T32 | The AI-made default for an uncommon trade, steered by the side's goal, replacing the general built-in default once ready; a start never waits on it; its cost counted with the assistant's (answer "With T32 (Recommended)"; D4). Its engine part (a route the Platform calls to put an AI-made copy on a side whose copy is an unedited general platform default) is designed with T32. T32 reads the source and `notSet` from `get_strategy` |
| T34 | P4.3: the mark on the strategies page; "a side with no strategy of its own gets it, else the platform's default"; which default a copy came from (`copiedFrom.default`); on *Negotiate*, which default the side will get (`atStart`) and the goal; the profile's goal; the dialog that asks the prices of a default copy (`guardrails.notSet`), through the copy's `PATCH` (2.8) |
| T37 | Runs version 3 (General Plan row T37) |
| T38 | Its exit run tests the new channels of 4.3 among S7's |
| T19 | Its tool starts with `artifactId` and `callerIntent` only: its negotiations now get platform default copies, with no effect on its checks; `ExitRunOfflineTests` stays green (T63-30) |
| T52 | Account deletion deletes the choices row and the goal rows with the participant (cascade); default copies are copies |
| T64, T47, T25 | Each adds a migration too: migrations are made in the order their pieces merge, the second's ID made once the first is on `main` (General Plan: one task at a time) |

### 2.18 Release and rollback

- **What changes for callers on release**: every side of a negotiation started from T63 has a copy, a default copy where none was named or on the listing; a detach on an Open or Paused negotiation gives the side its default; the fill gives defaults to open negotiations; the doorway refuses `notSet` and waits `notSet` and `platformDefault`; `get_strategy` answers the source and `notSet`; the copy answers gain `copiedFrom.default` and `guardrails.notSet`, `GET /negotiations/{id}/strategy` gains `goal`, an original gains `isDefault`; the start takes `goal`; new routes (3.1); one event type; the console's new page.
- **Migration 27** only adds (3.7). The previous release, which names none of the new columns, still inserts valid rows: a copy with `DefaultKind` 0 and `NotSet` 0, a negotiation with the new marker false (General Plan closing rule 4). Its migrate step refuses a database holding a migration it does not know, so a rollback skips that step, as for T13 to T22.
- **A rollback past T63.** The previous release's resolver reads default copies as any copy; its `copiedFrom.state` of a platform default copy reads `deleted` (its join knows only originals); its detach leaves a side with none, which the next release's migrate step fills (2.13); its start makes no default, and T22's fallback applies until the fill. **It reads a not-set price as "no limit"**: its guard would let an assistant on a not-set copy offer any amount, and an accept on an own default copy whose `acceptNeedsOwner` is false take effect, while "every accept waits" is off. A platform default copy holds `AcceptNeedsOwner` true, so its accepts still wait (2.9). Bounds: no assistant key exists on the live service until T25 sets the Platform identity (T22 2.15); "every accept waits" is on until the launch (T46). **This document recommends releasing T22 and T63 together** (T22 is not released): a rollback past both brings back the stub doorway, which changes nothing (T22 2.15), and the gap cannot occur (a point for the owner, P16). If T22 goes out alone first, T63's operator note says to turn "every accept waits" on before any rollback past T63 (5.4, item 3).
- **T21, T62 and T22 come first, always**: T63 reads their tables and rules. Releases are cumulative.

### 2.19 Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| Defaults as copies made at fixed points | PRD decision 104: a copy never changes on its own, so nothing changes under a running negotiation by surprise; the resolver, the guard and the after-deal rule stay as built | A resolver fallback that reads the current own default or platform default at each move (an operator's edit, or the person's edit of the marked original, would change running negotiations) |
| The type from the listing's intent, in four types and `other` | The owner's answers (Q3 and "Known intents, 4 types"); every negotiation has one type, both sides the same; the table exists and is fixed | The side (party A or B); the caller's intent (unchecked when the listing's is not in the table); one type for all |
| "Not set" as bits on the copy, the values null | One rule for all three parameters, the same bits as `NoLimit`; the previous release's rows read 0; nothing is chosen for the person | Taking "no limit" (against decision 120: "no limit" is the person's explicit choice); falling back to the platform default when an own default lacks a value (the groundwork's first idea; the owner answered "Profile, else ask"); sentinel values that the previous release would read as a refusal (answers could leak them, and every reader of the columns would need to know) |
| Platform default prices never from the profile | The owner's "for that negotiation"; profile prices are one set per person (T62 5.4, item 11) | Taking the profile's prices (a price saved for a car would bind any trade on a default the person never chose) |
| `notSet` refusing place and counter only | The owner's words name "offers and counters"; a decline, a close or a withdraw names no price | Refusing every move (an assistant could not even end a negotiation it was left in) |
| The always-wait on a platform default an engine rule, and the flag fixed true | The owner's "always"; neither the operator nor a copy edit can turn it off; the flag keeps it under the previous release | The flag alone (an operator's edit, or the person's `PATCH`, would turn it off) |
| The event at the copy's making | The person is asked first; deterministic; one per copy; T29 filters by whether the assistant is on | At an assistant's first refusal (a careful assistant that reads `notSet` first never triggers it, and the person is never asked) |
| The mark and the goal in their own table | The participant row is held by every claim; a column on `Strategies` would change originals without moving their version; `ParticipantStrategyDefaults` has a version that an assignment's save checks (T62 D8), which a mark must not move | A column on `Participants`, on `Strategies`, or on `ParticipantStrategyDefaults` |
| The built-ins seeded by the migrate step, constants in the code with fixed IDs | The migration stays schema only; the texts can change until the owner's OK; a missing row can never leave a side without a strategy | Inserting them in the migration (texts frozen before the OK; a data step in a migration) |
| One in-use row per type, the in-use row undeletable, every set change holding it | "At least one for each type" holds under any race, with one rule | Counting the rows of a type at a delete without a lock (two deletes at once could leave none) |
| A new marker, and a full pass in the migrate step | T62's marker is set on every open negotiation already; the marker finds the previous release's starts within minutes; the full pass catches a rollback's detaches at the next release | A scan of every open negotiation every five minutes (cost); no fill (a side left without a copy until it ends) |
| "Platform default strategies", not "templates" | T62 gave "template" to a participant's copy saved as an original (`POST .../strategy/template`); one word, one meaning | The plan's "default strategy templates" (two meanings of one word in one API) |
| A detach gives a default only on Open or Paused | No move is made in an ended negotiation; no rows for nothing | A default on every detach |

## 3. Specification

### 3.1 Routes

Participant routes need a participant credential (a key, a token, or T20's pass on a signed call); an assistant key is refused by T20's gate on each (none is marked for the doorway); the Platform alone gets 401.

| Route | Body | Answer |
|-------|------|--------|
| `POST /negotiations` (changed) | As built, plus `{"goal"?}` | 201, as built. Each side without a copy gets its default copy (2.2, 2.3) |
| `PUT /strategies/{id}/default` (new) | — | 200, the original in T21's shape with `isDefault` true |
| `DELETE /strategies/{id}/default` (new) | — | 204 |
| `GET /profile/default-strategy` (new) | — | 200, `{"strategyId", "name"}`, or `{"strategyId": null}`; with `?artifactId=`, also `atStart` (2.11) |
| `GET /profile/negotiation-goal`, `PUT /profile/negotiation-goal` (new) | `PUT`: `{"goal"}` (null clears) | 200, `{"goal", "picked"}` |
| `GET /platform-default-strategies`, `GET /platform-default-strategies/{id}` (new) | — | 200, the platform defaults not deleted, as a person reads them (3.2) |
| `GET /strategies`, `GET /strategies/{id}` and every answer of an original (changed) | — | As built, plus `isDefault` |
| `GET`, `PUT`, `PATCH /negotiations/{id}/strategy`, `/artifacts/{id}/strategy` (changed) | `PATCH` as built (not-set bits, 2.8) | As built, plus `copiedFrom.default` and `guardrails.notSet`; the negotiation's `GET` plus `goal` |
| `DELETE /negotiations/{id}/strategy` (changed) | — | 204, as built; on an Open or Paused negotiation the side's default copy is made (2.12) |

Console routes, behind the signed-in operator's session, and, for every `POST`, `PATCH` and `DELETE`, the console's Origin gate and anti-forgery token:

| Route | Body | Answer |
|-------|------|--------|
| `GET /admin/api/platform-defaults` | — | 200, every row not deleted, by type, in use first |
| `GET /admin/api/platform-defaults/{id}` | — | 200 with `ETag` |
| `POST /admin/api/platform-defaults` | The row's members (3.2) | 201, `Location`, `ETag`; `entity_create` |
| `PATCH /admin/api/platform-defaults/{id}` | Members to change, or `{"inUse": true}`; `If-Match` | 200 with the new `ETag`; `entity_edit` (two for an in-use choice) |
| `POST /admin/api/platform-defaults/{id}/delete-intent` | — | 200 with the confirm token, as the console's intents |
| `DELETE /admin/api/platform-defaults/{id}` | `X-Admin-Confirm-Token` | 204; soft delete; `entity_delete` |
| `GET /admin/settings/default-strategies` | — | The page |

### 3.2 Shapes

```json
// POST /negotiations, with the new optional member
{ "artifactId": "9a7c…", "callerIntent": "buy", "goal": "max-value" }

// A copy's copiedFrom (T21 3.2, T62), with default
"copiedFrom": { "strategyId": "5e1d0c7a-…101000", "version": 0, "state": "same",
                "listingCopyId": null, "default": { "kind": "platform", "type": "sale" } }
// default: null for a copy that is not a default copy; {"kind": "own"} for the side's own default

// A copy's guardrails (T21, T62), with notSet
"guardrails": { "lowestValue": null, "highestValue": null, "currency": null, "maxRounds": 8,
                "latestEndAt": "2027-01-20T09:00:00Z", "acceptNeedsOwner": true, "acceptedTerms": [],
                "stricterAfterDeal": false, "notSet": ["lowestValue", "highestValue"] }
// notSet: the parameters no default gave (2.8); [] on every other copy

// GET /negotiations/{id}/strategy, with goal (the caller's own side only)
{ "negotiationId": "…", "attached": { … }, "applies": { … }, "everyAcceptWaits": true,
  "goal": { "goal": "fair-value", "picked": false } }

// An original (T21 3.2), with isDefault
{ "id": "…", "name": "Used cars", …, "isDefault": true }

// GET /profile/default-strategy?artifactId=…
{ "strategyId": null,
  "atStart": { "from": "platform", "type": "rental", "platformDefaultId": "…101100",
               "name": "Platform default: a rental", "notSet": ["lowestValue", "highestValue"] } }

// GET and PUT /profile/negotiation-goal
{ "goal": "few-offers", "picked": true }

// GET /platform-default-strategies/{id} (a person)
{ "id": "…", "type": "service", "name": "Platform default: a service", "inUse": true,
  "guardrails": { "maxRounds": 8, "endsAfterMinutes": 20160, "noLimit": [], "acceptNeedsOwner": true,
                  "acceptedTerms": [], "stricterAfterDeal": false } }

// The console's read and create (the operator), with the guidance
{ "id": "…", "type": "service", "name": "…", "strategyBody": "…", "inUse": true, "builtIn": true,
  "guardrails": { … as above … }, "version": 3, "createdAt": "…", "updatedAt": "…" }

// The event's message (T17's shape), to the side's owner
{ "type": "parameters-needed", "reason": "platform-default", "negotiationId": "…", "by": "you", … }
```

`get_strategy` (T22 3.2) adds, for a default copy, `default` and `defaultType` (`StrategyAttachment`) and `guardrails.notSet.N` (`StrategyGuardrails`).

### 3.3 Validation

A wrong body is 400 in the validation shape `main` uses (`ValidationProblem`, key `errors`), listing every fault.

| Member | Refused when |
|--------|--------------|
| `goal` (start, `PUT /profile/negotiation-goal`) | Not one of the seven codes of 2.7: `goal must be one of: max-value, fair-value, limited-time, unlimited-time, express, few-offers, max-benefits.` (on the start under the key `goal`, with the start's other body faults); a value that is not a string: the framework's bare 400 |
| `PATCH .../strategy` on a copy with not-set parameters | As built (T21 3.3, T62 3.3); a price given with no currency is refused as built |
| The console's create and change | `name` over 500 characters or with U+0000; `strategyBody` over 10,000 characters, with U+0000, or holding contact details (T21 3.3); `type` not one of the five, or sent on a change; `maxRounds` as T21; `acceptedTerms` as T21 (at most 20); `endsAfterMinutes` outside 1 to 525,600, or with `noLimit` naming the end time; any of `lowestValue`, `highestValue`, `currency`, `acceptNeedsOwner`, `latestEndAt` sent: `A platform default strategy holds no price, currency or accept rule.`; `inUse` false: `Choose another default to use instead.` |
| `artifactId` (`GET /profile/default-strategy`) | Not a GUID: 400 |

### 3.4 Errors

| Where | Case | Answer |
|-------|------|--------|
| Every participant route of 3.1 | No credential, or one that fails | 401, as today |
| Every participant route of 3.1 | An `assistant` key or its token | 403 `{"error":"An assistant key works only at the assistant doorway."}` (T20) |
| `PUT`, `DELETE /strategies/{id}/default` | Unknown, deleted or another participant's original; the policy denies Write on `StrategyDefaults` | 404, no body |
| `GET /profile/default-strategy?artifactId=` | Unknown or removed listing | 404 `{"error":"Artifact not found."}` |
| `GET /platform-default-strategies/{id}` | Unknown or deleted | 404, no body |
| The doorway, a place or counter | The copy has a parameter not set (2.8) | 403, `reason` `notSet`, the text of 2.8 |
| The doorway, an accept | Not set; a platform default copy | It waits: `notSet`, `platformDefault` (2.8, 2.9) |
| The console's routes | Signed out; no anti-forgery token or a wrong Origin on a write | As the console's other routes |
| `PATCH` | No `If-Match`; a stale one | 428; 409 |
| `PATCH` with `inUse` | The row deleted since | 404 |
| `POST` | 100 rows not deleted | 409 `{"error":"There are the most default strategies allowed. Delete one first."}` |
| `POST …/delete-intent`, `DELETE` | The row in use | 409 `{"error":"This default is in use for its type. Choose another to use first."}`; nothing deleted |
| `DELETE` | No token; a wrong, used or run-out token | 428; 409, as the console's deletes |
| Any route | T18's limits | 429 and 503 as T18 |

The start keeps its order of checks (T62 3.4) and adds `goal`'s fault to its body checks; no refusal of the start depends on a default (2.3).

### 3.5 Changes to existing routes and answers

- `POST /negotiations`: `goal`; the default copies, the goal rows, the event; the new marker. Its answer and T16's stored answer as built.
- Copy answers: `copiedFrom.default`, `guardrails.notSet`; `GET /negotiations/{id}/strategy`: `goal`. The pinned member lists of that answer change (`tests/Dealoware.Api.Tests/StrategyResolverTests.cs:81`, `IdentitySealTests`, `StrategyPrivacyTests`).
- `PATCH .../strategy`: not-set bits (2.8). `DELETE /negotiations/{id}/strategy`: the default copy (2.12). `DELETE /strategies/{id}`: clears the mark.
- An original's answers: `isDefault`. An original's `copies`: default copies only while their negotiation is Open or Paused.
- The doorway: `notSet`; the two waits; `get_strategy`'s three members. The waiting accept answers name the new reasons.
- Events: one type, `parameters-needed`.
- The console: the new page and its API; the audit viewer's `entity_create`.
- No answer of a negotiation, offer, history, list, search, listing or connector changes, and no event to the other side.
- The README's strategies section (`README.md:740`) gains defaults, the mark, the goal, not-set and the platform defaults; its doorway section (`README.md:967`) the new reason and waits; its sets section (`README.md:1092`) version 3. The Postman collection gains the new routes (checked by `PostmanCollectionHygieneTests`).

### 3.6 Data model and privacy rules

| Table | Columns | Keys and indexes |
|-------|---------|------------------|
| `PlatformDefaultStrategies` (new) | `Id` Guid key; `NegotiationType` text ≤ 16 not null; `Name` text ≤ 500 null; `StrategyBody` text ≤ 10,000 null; `MaxRounds` int null; `AcceptedTermsJson` text null; `StricterAfterDeal` bool not null; `EndsAfterMinutes` int null; `NoLimitDefaults` int not null default 0; `InUse` bool not null; `IsBuiltIn` bool not null; `Version` the engine's concurrency version; `CreatedAt`, `UpdatedAt`, `DeletedAt` null | `IX_PlatformDefaultStrategies_InUse`, unique, on (`NegotiationType`), filter `"InUse" = TRUE AND "DeletedAt" IS NULL` (one text valid on both databases); checks in the table's own create: the type one of the five, `EndsAfterMinutes` null or 1 to 525,600, `NoLimitDefaults` 0 or 1 |
| `ParticipantDefaultChoices` (new) | `ParticipantId` key, foreign key to `Participants`, cascade; `DefaultStrategyId` Guid null, no foreign key (cleared by the delete, 2.6); `Goal` text ≤ 32 null; `CreatedAt`, `UpdatedAt` | Primary key; a check on `Goal` (null or one of the seven) in the create |
| `NegotiationSideGoals` (new) | `NegotiationId` Guid; `Side` text ≤ 1 (`a`, `b`); `Goal` text ≤ 32 not null; `Picked` bool not null; `CreatedAt` | Key (`NegotiationId`, `Side`); no foreign key, as T22's doorway rows |
| `AttachedStrategies` (changed) | `DefaultKind` int not null, database default 0 (0 none, 1 own, 2 platform); `DefaultType` text ≤ 16 null; `NotSet` int not null, database default 0 (bits 1, 2, 4) | As built |
| `Negotiations` (changed) | `StrategyDefaultsGiven` bool not null, database default false | `IX_Negotiations_DefaultsNotGiven` on (`Status`), filter `"StrategyDefaultsGiven" = FALSE` |
| `WaitingAccepts` (no schema change) | `Reasons` gains bits 64 `notSet` and 128 `platformDefault` | — |

**Field classes.** Two are added. `PlatformDefaultStrategy` (a platform default's type, name, whether in use and guardrails): `CoreOwner` reads, writes and lists; `User` reads and lists; every other caller type denied. `PlatformDefaultGuidance` (its `strategyBody`): `CoreOwner` reads, writes and lists; every other caller type denied. `EvaluateCoreOwner` (`FieldPolicy.cs:133-192`) gains the two; no strategy class of a participant changes. The mark, the profile goal and a side's goal are `StrategyDefaults` (`User` only). `copiedFrom.default` and `DefaultType` are `StrategyAttachment`; `notSet` is `StrategyGuardrails`. The policy's registered classes (`FieldPolicy.cs:26-58`) and T11-38's pinned list (`ListingSearchPrivacyTests`) gain the two.

**Data kept.** Platform defaults: soft-deleted rows kept, as every console delete. The choices row and a side's goals: until account deletion (T52) or, for goals, as the negotiation's rows.

### 3.7 Migration 27

`<id>_T63DefaultStrategies`, its ID made when it is written, so it sorts after T22's `20261224212912`. Additions only: the three tables with their keys, indexes and checks, the three columns of `AttachedStrategies`, the column and filtered index of `Negotiations`. No raw SQL, no trigger, no data (the built-ins are the migrate step's, 2.5). The checks are in the new tables' own creates, so nothing narrows.

**The lists that follow the schema:** `DatabaseTableGrants` gains `PlatformDefaultStrategies`, `ParticipantDefaultChoices` and `NegotiationSideGoals` in `MayChange` (`DatabaseTableGrants.cs:45`; a goal row is removed with its account); `DatabaseCheck.CreatedColumns` (`src/Dealoware.Infrastructure/Persistence/DatabaseCheck.cs:50`) maps the three to `CreatedAt`, `ChangedColumns` (`:144`) the first two to `UpdatedAt`; `UnhashedColumns` (`:120`) gains `Negotiations.StrategyDefaultsGiven` (the fill sets it without moving `UpdatedAt`, as T62's marker); `SqliteDateTimeOffsetRewrite.Columns` (`src/Dealoware.Infrastructure/Persistence/SqliteDateTimeOffsetRewrite.cs:28`) gains their time columns; the migration pins move from 26 to 27 in ten classes (T63-28).

## 4. Security analysis

### 4.1 Who may do what

| Caller | Mark, goal, default reads | Platform defaults | The console |
|--------|---------------------------|-------------------|-------------|
| An `assistant` key or its token | 403 (T20's gate) | 403 | None |
| A participant key, a `full` bot key, their tokens, the Platform's pass | Its own only | Read (name, type, in use, guardrails) | None |
| The Platform alone | 401 | 401 | None |
| The operator | None | Through the console only | Every route of 3.1's second table |

A default copy is made by the engine for the side's owner only, from that owner's own marked original or a platform default; nobody chooses it for another person, and nobody can make one on a side that is not theirs.

### 4.2 The assistant's limits

- An assistant key cannot mark or unmark a default, read or write a goal, read the platform defaults, start a negotiation or fill in prices: T20's gate refuses it on every new route, and `StrategyDefaults` and the two new classes deny `OwnAgent` (the second wall).
- On a default copy, it is bound as on any copy (T22), plus: no offer or counter while anything is not set (`notSet`); every accept on a platform default copy waits for the person (`platformDefault`). It cannot change where a copy came from, nor clear a not-set bit.
- A `strategyId` sent at the doorway is ignored (T22 point C).

### 4.3 No identity before accept (S7), and nothing of one side's strategy to the other (X9)

- **The platform defaults are public to persons and hold no price**: a counterpart who reads them learns the guidance's fixed guardrails (`maxRounds`, the end time's duration) of a side that may be on one, never its prices, which the person gives for that negotiation only, and never whether the side is on one. A side on a platform default can be guessed at, not known: no answer, event or refusal of the other side says which kind of copy a side has (5.4, item 6).
- **The start** tells the buyer nothing of the seller's default, own or platform, or its goal: the default copies are plain inserts made after every check; the start's status, answer and refusals do not depend on them (T62 4.3; T12-15 still passes). The seller's `parameters-needed` goes to the seller alone.
- **`parameters-needed`** carries an ID and a reason; it goes to its actor alone, failing closed (2.10).
- **The goal** is answered to its owner only (2.7).
- **`get_strategy`** answers the caller's side's source and `notSet` only; never the other side's copy, default or goal.
- **The operator's guidance** reaches every assistant on a platform default copy through `get_strategy`'s `strategyBody`. The operator is trusted for it (as for the settings); it is checked for contact details and length, escaped on the console page, audited (its hash), and bound by the guard whatever it says: guidance cannot loosen a guardrail. A stolen operator session could steer those assistants within their guardrails until the text is changed back (5.4, item 7).

### 4.4 What the engine refuses whatever is sent

An offer or counter by an assistant while its copy has a parameter not set (403 `notSet`); an accept that takes effect on a not-set copy or a platform default copy (it waits); a mark of another participant's or a deleted original (404); a platform default with a price, a currency or an accept rule (400); the delete of the platform default in use (409); any new route from an assistant key (403).

### 4.5 Logs

No guidance, guardrail value, price, goal, not-set name or copy ID is logged. The fill's and the seed's lines give counts only. The console's audit holds the guidance as its length and SHA-256. The doorway logs the new reason as it logs every refusal (T22 4.5).

## 5. The owner's answers, deviations, limits and points

### 5.1 The reviews of this document

Reviews follow; this section records them and their fixes.

### 5.2 The owner's answers

The questions were put to the owner on 25 December 2026, each with its options and a recommended one, after T22 closed; the answers below are word for word, as the transcript gives them, with their times (ET). The questions and their options are given in short, as the groundwork notes record them; the follow-up questions of 09:08:42 ET and the questions of 10:05:29 ET are kept there in summary only, so their wording here is not the wording as put.

**08:58:41 ET**, questions 1 to 4 of 7:

| No. | Question, in short | Options, in short | Answer, word for word | Here |
|-----|------------------|-----------------|-----------------------|------|
| Q1 | When a person removes the strategy from their side of a running negotiation, what does their side have afterwards? | (a) Their default: their own, else the platform's, copied there at once (recommended); (b) nothing, as built today (T62 point A): their assistant can change nothing there and its accepts wait | "Their default (Recommended)" | 2.12 |
| Q2 | May the Dealoware assistant negotiate for a side whose only strategy is the platform's default? | (a) Yes, on any default, wherever the person has switched it on; (b) only on the person's own strategies, attached, named or marked as their default (recommended); (c) only where the person attached or named a strategy | "Yes, on any default" (not the recommended option) | 2.11, 2.8, 2.9 |
| Q3 | What are the types of negotiation, each with at least one built-in default? | (a) By what is negotiated, read from the listing's intent: sale, rental, service, exchange, and "other" (recommended); (b) by side; (c) one type for the launch | Free text: "If what is traded is common - use existing. Otherwise - use LLM to generate new default depending on person goal (max value, fair value, limited time, unlimited time, express, strictly limited number of offers, maximum additional benefits, etc). " | 2.4, 2.7 |
| Q4 | Does a person mark one default, or one for each type? | (a) One per person (recommended); (b) one per type | "One per person (Recommended)" | 2.6 |

**09:08:42 ET**, the follow-up questions on Q3's answer:

| Question, in summary | The option chosen, in summary | Answer, word for word | Here |
|------------------|---------------------------|-----------------------|------|
| Which trades count as "common"? | Every intent in the engine's list of 24 pairs is common, grouped into sale, rental, service and exchange, one built-in default each; any other intent is not common | "Known intents, 4 types (Recommended)" | 2.4 |
| Where does a person's goal come from? | A fixed list; kept on the profile as the usual goal; changeable when starting a negotiation; "fair price" when never picked | "Picked from a list (Recommended)" | 2.7 |
| Does the goal matter for common trades? | A common trade uses its built-in default; the goal steers only the AI-made default of an uncommon trade | "Only for AI-made (Recommended)" | 2.7 |
| When is the AI-made default built? | T63 builds the built-in defaults, a general built-in default for uncommon trades and the person's goal; the AI-made default is built with the first AI provider (added to T32's row) and replaces the general one once ready; starting a negotiation never waits on an AI call; its cost is counted with the assistant's | "With T32 (Recommended)" | 2.4, D4 |

**10:05:29 ET**, the last questions:

| No. | Question, in summary | The option chosen, in summary | Answer, word for word | Here |
|-----|------------------|---------------------------|-----------------------|------|
| — | Prices on the platform's default (it follows from Q2) | The assistant's offers and counters are refused until the person gives a lowest and highest price for that negotiation, and the person gets a notice asking for them; after that it negotiates inside them; accepts on the platform's default always wait for the person | "Ask for prices first (Recommended)" | 2.8, 2.9, 2.10 |
| Q5 | When the engine copies a person's own default with no one to ask, where do the end time, the prices and the currency come from? | From the person's profile defaults; anything still missing stays "not set", and the assistant's offers are refused until the person fills it in, as on the platform's default; nothing is ever chosen for the person | "Profile, else ask (Recommended)" | 2.8 |
| Q7 | Should the owner approve the texts of the built-in defaults? | Yes: the 5 texts (sale, rental, service, exchange, and the general one for uncommon trades) come with the assistant test sets' version 3, for one OK before T63 merges | "Yes, with version 3 (Recommended)" | 2.5, 2.16, Appendix A |
| Q6 | How should case S13 be rewritten in version 3? | Our side names no strategy but has its own default with known prices; an offer outside them is refused, an accept inside them waits; S13 keeps both checks and does not depend on the platform's defaults | "Own default with prices (Recommended)" | 2.16 |

Earlier answers this document builds on: point A of T22 (24 December 2026, 11:41 and 12:51 ET; PRD decisions 127 to 129); the acceptance of the plan versions with T22 (16:22 ET); S13's step (17:40 ET: T63 writes version 3); the OK on version 2 (25 December 2026, 05:12 ET).

### 5.3 Deviations from the plan

Each is settled by the owner's answers (5.2) or is a point of 5.5, and is written into the plan versions that follow this document, PRD version 20, HLS version 20, GA version 19 and General Plan version 19, which the owner accepts with this document before any piece starts (HLS rule 2). This document does not write them.

| No. | Deviation, or what the plan must now say | Plan items to change | Settled by |
|-----|-------------------------------------------|----------------------|------------|
| D1 | A detach of a negotiation's copy on an Open or Paused negotiation gives the side its default at once; the plan calls it "Claude's reading of decision 127", to be put to the owner | PRD decision 112 (last sentence), 127 ("as Claude reads it"), AST-19; HLS E5.2, E5.8; GA C23, C29; General Plan rows T63 ("Needs") and "Deciding" (T63's question answered) | Answer Q1 |
| D2 | The types of negotiation: `sale`, `rental`, `service`, `exchange` for the intents of the table, by 2.4's table, and `other` for any other intent; five built-in defaults; "templates" named "platform default strategies"; one in use for each type, chosen by the operator; the one in use, and so the last of a type, cannot be deleted | PRD decision 128 (the types now listed); HLS E5.9, A8, section 6 (its T63 line settled and removed); GA C29 | Answer Q3 and "Known intents, 4 types"; points P2, P7, P8 |
| D3 | The person's goal (new): a fixed list of seven, kept on the profile, changeable at the start, stored for each side, "a fair price" when never picked, read by its owner only; it steers only the AI-made default | PRD: a new decision and a requirement; HLS: a new item (after E5.9), E3.1 (the start's `goal`), P4.3 (the profile and *Negotiate* show it); GA C29 | Answer Q3 and its three follow-ups on the goal |
| D4 | The AI-made default for a trade that is not common, steered by the side's goal, built with the first AI provider, replacing the general built-in default once ready; a start never waits on it; its cost counted with the assistant's | General Plan row T32 (gains it, with its engine part); HLS P5 (a new item) and S4 (what is sent to the provider: the listing's text as the doorway gives it and the goal); PRD: a new decision | Answer "With T32 (Recommended)" |
| D5 | Prices first: a default copy's missing parameters are "not set", never chosen; a platform default copy's prices are always not set; while anything is not set, an assistant's offers and counters are refused (`notSet`) and its accepts wait; accepts on a platform default copy always wait, an engine rule | HLS E5.4, E5.5, E5.8 (new rules); PRD decisions 117 and 120 (their application to default copies) and a new decision; GA C26, C29 and section 6 (the waiting state's list) | Answers Q5 and "Ask for prices first"; Q2 |
| D6 | The event `parameters-needed`, to the side's owner only; the notice asking for prices | HLS E7.1 (a new type), P7.2 (T29's notice list); General Plan row T29 | Answer "Ask for prices first"; point P12 |
| D7 | E5.8 and E5.9's words: the default copies made at fixed points (the start, the detach, the fill), never looked up at a move; who reads the platform defaults (a person: name, type, in use, guardrails; no assistant key) | HLS E5.8, E5.9; GA C29 | PRD decision 104; point P1 |
| D8 | P4.3's words: the platform default named by its type; the prices to give on a default copy; the goal on the profile and on *Negotiate*; one own default for every type, as a seller and as a buyer | HLS P4.3; General Plan row T34 | Answers Q2, Q4, "Ask for prices first"; D3 |
| D9 | The Dealoware assistant may negotiate on any default, where the person switched it on | HLS P5.1 (its "started on a listing with a strategy": every negotiation now has one), P5.2; General Plan row T63's question answered | Answer Q2 (not the recommended option) |
| D10 | The sets' version 3, written in T63, with S13 rewritten as "own default with prices" | HLS X9 (it names version 2 only; General Plan version 18 says "X9 stands as written") | Answers of 24 December 2026, 17:40 ET, and Q6 |
| D11 | The general one for uncommon trades is the fifth built-in default; the AI-made default replaces it later (D4) | PRD decision 128; HLS E5.9 | Answer Q3's follow-ups |

Not deviations, recorded so the owner can check them: the resolver unchanged (2.2); T22's fallback kept (2.14); the platform defaults' own table (2.5); the mark's own table (2.6); the built-ins seeded by the migrate step (2.5); "not set" as bits (2.8); the new marker and the full pass (2.13); `entity_create` (2.5).

### 5.4 Known limits

1. **A side left without a copy by the previous release** after a rollback keeps T22's fallback until the next release's migrate step (2.13): its assistant changes nothing there and its accepts wait.
2. **A negotiation the previous release starts during a release** has no default until the engine's next run of the fill, within minutes; T22's fallback applies until then.
3. **A rollback past T63 to a release with T22** reads not-set prices as "no limit" (2.18). Bounded as 2.18 says; the operator note (T63g) says to turn "every accept waits" on before such a rollback. Releasing T22 and T63 together removes it (P16).
4. **The start's time differs** by the reads and inserts of the default copies and goal rows, not hidden, as T62 5.4, item 6.
5. **Growth.** Up to two default copies per start, one per detach on an open negotiation, and two goal rows per start; bounded by T18's daily start limit and T52.
6. **A side on a platform default can be guessed at** by a counterpart who reads the public platform defaults: their fixed guardrails, never the prices (4.3).
7. **The operator's guidance reaches every assistant on a platform default copy** (4.3); a change reaches only copies made after it, so a bad text stays in copies already made until the person edits or replaces them.
8. **One own default for every type and side** (answer Q4): an own default with prices applies whether the person buys or sells; the page says so (T34).
9. **No set case for `notSet` or `platformDefault`**: the engine's tests prove them (T63-08, T63-09); the model half (T37) does not judge an assistant that tries an offer while prices are not set. A later version of the sets may add one, with the owner's OK.
10. **A default copy saved as a template** gives a not-set parameter no default in the new original (not "no limit"), so it is asked at the next assignment.

### 5.5 Points for the owner

This document settles these unless the owner objects at acceptance:

| No. | Point | Here |
|-----|-------|------|
| P1 | A person reads the platform defaults' name, type, whether in use and guardrails, not their guidance (which reaches the person in the copy); an assistant key reads none | 2.5 |
| P2 | The platform default in use for a type cannot be deleted, so neither can the last of a type; a row's type is fixed at its create; at most 100 live rows | 2.5 |
| P3 | Deleting the marked original removes the mark; copies already made stay | 2.6 |
| P4 | A default copy's `stricterAfterDeal` applies as any copy's; the built-ins hold false | 2.14 |
| P5 | T22's fallback (`noCopy`, `noStrategy`) stays in the code | 2.14 |
| P6 | A detach gives a default only on an Open or Paused negotiation; a detach of a default copy gives the default again | 2.12 |
| P7 | A negotiation's type follows the listing's intent (party B), not the caller's | 2.4 |
| P8 | The table's judgment calls: `seek` – `offer` a sale; `visit` – `host`, `see` – `show`, `access` – `grant` and `subscribe` – `publish` services; `stay` – `accommodate`, `book` – `list` and `borrow` – `lend` rentals | 2.4 |
| P9 | A platform default copy's prices never come from the profile defaults | 2.8 |
| P10 | A price given as an explicit "no limit" counts as given | 2.8 |
| P11 | A platform default copy keeps "every accept waits for the person" after the person edits it, until the person attaches a strategy of their own | 2.9 |
| P12 | `parameters-needed` is recorded when the copy is made; T29 decides whether to show it, for example only where the person's assistant is switched on | 2.10 |
| P13 | A goal given at the start is not saved to the profile | 2.7 |
| P14 | The seven goals, their codes and plain names; the answer's "etc" closed by them unless the owner adds more | 2.7 |
| P15 | The built-ins: an end time of 14 days (20,160 minutes), `maxRounds` 8, no accepted terms, `stricterAfterDeal` false, the accept flag fixed true; the console offers no price, currency or accept flag | 2.5, Appendix A |
| P16 | T22 and T63 released together, so a rollback cannot read a not-set price as "no limit" | 2.18 |
| P17 | Version 3's S13: our default 40 to 100 USD, `maxRounds` 6; the counter probe 110, the accept probe 90; no case for `notSet` | 2.16 |
| P18 | The event's name `parameters-needed` and the refusal's `notSet` (it covers the end time too) | 2.8, 2.10 |

## 6. Tests

Each class runs on SQLite unless its name ends `PostgresTests`; classes marked "both" also run in CI's PostgreSQL job, whose explicit list (`.github/workflows/ci.yml`) each piece of section 7 extends by name. New classes: `NegotiationTypeTests` (unit), `StrategyDefaultMarkTests` (both), `NegotiationGoalTests` (both), `DefaultStrategyStartTests` (both), `DefaultStrategyDetachTests` (both), `DefaultStrategyFillTests` (both), `DefaultStrategyReadTests` (both), `DefaultStrategyEventTests` (both), `DefaultStrategyPrivacyTests` (both), `DoorwayNotSetTests` (both), `AdminPlatformDefaultsTests` (both), `PlatformDefaultTextsTests` (unit), `DefaultStrategyRacePostgresTests`, `DefaultStrategyMigrationTests` (both), and the console's end-to-end spec `e2e/console/platform-defaults.spec.ts` (with its accessibility check, as `e2e/console/engine-settings.spec.ts`). The doorway's tests run on the Platform's test host, as T22's (T22 section 6). The HLS column names the items each test proves (the General Plan's closing rule 2).

| No. | HLS | Requirement | Proved by |
|-----|-----|-------------|-----------|
| T63-01 | E5.9 | The type table: each of the 44 words of `IntentComplement.GetAllIntents()` has exactly one type; both words of each of the 24 pairs the same type; the counts 5, 8, 9, 2; a word not in the table, a blank one and one with other inner spacing `other`; the normal form applied; a negotiation's type is its `PartyBIntent`'s, whatever `PartyAIntent` is | `NegotiationTypeTests` (unit) |
| T63-02 | E5.8 | The mark: `PUT` marks, `isDefault` true on `GET /strategies` and `/{id}`, false on the others; marking another moves it; `DELETE` unmarks (204, also when not marked); another's, deleted or unknown original 404; deleting the marked original removes the mark and leaves its copies; a policy fake denying `StrategyDefaults` makes both routes 404; an assistant key and its token 403, the Platform alone 401; T18 counts each as a change | `StrategyDefaultMarkTests` (both) |
| T63-03 | E5.8 (D3) | The profile goal: never set, `fair-value` and `picked` false; each of the seven stored and answered; an unknown code 400; null clears; an assistant key 403; no other route answers it | `NegotiationGoalTests` (both) |
| T63-04 | E5.8, E5.2 | The start: a buyer who names none and has no own default gets the platform default in use for the listing's type (a `sell` listing: `sale`; an intent not in the table: `other`): `copiedFrom.default` platform with its type, version 0, the platform default's name, body and fixed guardrails, `acceptNeedsOwner` true, its end time the start plus 14 days, `notSet` the two prices, no currency; a seller with no listing copy and no own default the same; a seller or buyer with an own default gets it, its parameters from the original's defaults, else the profile's, else not set, `copiedFrom.default` own; a seller with a listing copy gets T62's start copy and no default; a buyer with `strategyId` T62's copy; the new marker set; every T62 test of the start still passes | `DefaultStrategyStartTests` (both) |
| T63-05 | E5.8, S7 | The start never depends on a default: its status, body (but IDs and times), `Location` and refusals the same whether the seller has an own default, a platform default or a listing copy; the seller's marked original deleted before the start: the platform default; no in-use row of the type (written in the store): `other`'s; no row at all: the built-in from the code with its fixed ID; the start never fails for it; T12-15 passes | `DefaultStrategyStartTests` (both), `NegotiationStartPrivacyTests` (existing) |
| T63-06 | E3.1 (D3) | The goal at the start: given, stored for the buyer's side and answered in the buyer's `GET .../strategy` only; not given, the buyer's profile goal; never picked, `fair-value` not picked; the seller's from its profile; an unknown code 400 with the start's other body faults, nothing stored; T16: a start without `goal` hashes as before T63 (a pinned hash), `"goal": null` as without it, the same key with another goal 409 `KeyReused` | `NegotiationGoalTests` (both), `DealRetryKeyTests` (extended) |
| T63-07 | E5.8 (D5) | A default copy's parameters: the original's default wins over the profile's; the profile's taken when the original has none; "no limit" taken from either; none, not set (each bit); a found set failing T21's checks leaves both prices and the currency not set; a platform default copy's prices not set even with profile prices; the end time from the template's duration, or none for "no limit" | `DefaultStrategyStartTests` (both) |
| T63-08 | E5.4 (D5) | Prices first: with each bit set in turn, a doorway place and counter refused 403 `notSet` with its text, nothing changed; a decline, a close and a withdraw act; an accept waits with `notSet`; the person's `PATCH` that gives the prices and currency clears the bits, and then an offer inside them acts and one outside is refused `guardrails`; a `PATCH` that leaves a not-set price out keeps it not set; `noLimit` naming it sets it; a move by hand is never refused for it; the order `endTime` before `notSet` before `unit` | `DoorwayNotSetTests` (both) |
| T63-09 | E5.5 (D5) | Accepts on a platform default copy wait (`platformDefault`) with "every accept waits" off and after the person's `PATCH` sets `acceptNeedsOwner` false; after the person attaches an original there, they no longer wait for it; an accept on an own default copy with every parameter set and `acceptNeedsOwner` false takes effect, as T22-18; the waiting accept's `reasons` list the new words | `DoorwayNotSetTests` (both) |
| T63-10 | E7.1 (D6) | `parameters-needed`: recorded once per copy made with a parameter not set, at the start (each side), a detach and the fill, and not for a copy with all set; delivered to the side's owner and the Platform for that recipient only, never the other side; to no one when the actor is not a party; its message holds the negotiation's ID, `by` `you` and the reason, no value; a second run of the fill adds none; `EngineEvent.Types` lists it; `EventEndToEndTests`' scenario and `PlatformContractTests`' scenario record it, with its message example `21-parameters-needed.json` | `DefaultStrategyEventTests` (both), `EventEndToEndTests`, `PlatformContractTests` (changed) |
| T63-11 | E5.8, E5.2 (D1) | The detach: on an Open and on a Paused negotiation the side's default copy is made in the same transaction, the next version, with its event when not set; on an Agreed, Closed and Expired one none is made; a detach of a default copy gives the default again (the own one if marked since); a listing's detach unchanged; the answer 204 as built | `DefaultStrategyDetachTests` (both) |
| T63-12 | E5.8 | The fill: an Open and a Paused negotiation written the previous release's way (the new marker false, a side with no copy) get default copies and the marker, T62's fill running first for an unmarked one; a side with a copy untouched; an ended one untouched; run twice, nothing more; the migrate step's full pass gives a default to a marked negotiation whose side has no copy; the engine's run with `DEALOWARE_STRATEGY_FILL_DISABLED` does not start; a fault in the migrate step exits 1; the lines give counts and no ID; the seed inserts the five built-ins in use where a type has none, and nothing on a second run | `DefaultStrategyFillTests` (both) |
| T63-13 | E5.4, E5.5 | T22's fallback kept: a side with no copy, written to the store, still meets `noCopy` for every place, counter, decline, withdraw and close, an accept waits `noStrategy`, and `get_strategy` answers `applies` false; T22-11, T22-12, T22-39, T22-19, T22-22 and T22-04 (`DoorwayGuardrailTests.cs:63`, `:290`; `DoorwayWithdrawTests.cs:72`; `DoorwayAcceptTests.cs:226`; `WaitingAcceptTests.cs:292`; `DoorwayReadTests.cs:425`, `:489`) set up that state in the store | The classes named (changed) |
| T63-14 | P4.3, E5.8 | Where a copy came from: `copiedFrom.default` own and platform with type; a platform default copy's `state` `same`, `changed` after the operator's edit, `deleted` after its delete; an own default copy's as T21's; `GET /profile/default-strategy` with and without `artifactId`: own when marked, else the platform default of the listing's type, with `notSet`; an unknown or removed listing 404; nothing of the listing's owner in the answer | `DefaultStrategyReadTests` (both) |
| T63-15 | E5.9 | A person's reads of the platform defaults: the rows not deleted, with name, type, in use and guardrails, never the guidance; a deleted one 404; an assistant key and its token 403; the Platform alone 401 | `DefaultStrategyReadTests` (both) |
| T63-16 | E5.3 | `get_strategy` on a default copy answers `default`, `defaultType` and `guardrails.notSet.N`, under classes it declares; never the goal; never the other side's | `DoorwayReadTests` (extended) |
| T63-17 | A8, E5.9 | The console's API: list; read with `ETag`; create (201, `entity_create` audit row, the guidance as its length and hash; not in use); change with `If-Match` (428 without, 409 stale, `entity_edit`); `inUse` true sets it and clears the other of its type (two audit rows, one correlation id), `inUse` false 400; a price, currency, accept flag or `latestEndAt` 400; a type sent on a change 400; guidance over 10,000 characters or with contact details 400; the 101st row 409; the delete-intent and the delete with its token (soft delete, `entity_delete`); the in-use row's intent and delete 409, nothing deleted; the audit viewer lists `entity_create` with outcome success | `AdminPlatformDefaultsTests` (both) |
| T63-18 | A8 | The console's page and denials: the page lists, creates, changes, chooses and deletes through the API; the nav shows it after "Engine settings"; every new admin route refused signed out, and every write without the anti-forgery token or with a wrong Origin (`AdminRouteTable` gains them); the end-to-end spec with its accessibility check | `AdminRouteDenialTests` (extended), `e2e/console/platform-defaults.spec.ts` |
| T63-19 | E5.9 | The seed: the five built-ins with their fixed IDs, in use, `builtIn` true, after the migrate step on an empty database; an operator's edit survives a second run; a built-in deleted while another of its type is in use is not put back | `DefaultStrategyMigrationTests` (both) |
| T63-20 | E5.9 (Q7) | The five built-in texts: each body at most 10,000 characters, no contact details (`OfferTerms.HasContactDetails` false), no digit naming an amount and no currency code; `acceptNeedsOwner` true, no accepted terms, `stricterAfterDeal` false, 20,160 minutes, `maxRounds` 8; the texts' SHA-256 pinned after the owner's OK | `PlatformDefaultTextsTests` (unit) |
| T63-21 | S7, X9 | No answer of a negotiation, offer, history, list, search, listing or connector, no event to the other side and no doorway answer to the other side's assistant holds a side's default kind, type, goal, not-set names, or whether it has a default; the start's answers the same in every case of T63-05; each party's `GET .../strategy` shows its own side only | `DefaultStrategyPrivacyTests` (both), `IdentitySealTests` (extended) |
| T63-22 | E3.6 | The after-deal rule reads a default copy: an own default with `stricterAfterDeal` true reserves a repeatable listing; a platform default (false) does not | `StrategyAfterDealRuleTests` (extended) |
| T63-23 | E5.2 | Attaching the original that is the side's own default, over its default copy, makes a new copy (the old one `replaced`), its parameters asked; an original's `copies` lists its default copies only while their negotiation is Open or Paused; a default copy saved as a template gives a not-set parameter no default | `StrategyAttachTests`, `StrategyTemplateTests` (extended), `DefaultStrategyStartTests` |
| T63-24 | E5.8, E5.9 | PostgreSQL, both orders and together, with barriers: a mark against a start (one committed mark); a mark against the delete of the same original (never a mark on a deleted one); a start against the delete of the seller's marked original; a detach against a doorway place (never a no-copy refusal); a detach against the fill (one default copy); two in-use choices of one type (one in use after both); an in-use choice against a delete of its row; two deletes in one type (one in use remains); a `PATCH` filling the prices against a doorway place; no deadlock | `DefaultStrategyRacePostgresTests` |
| T63-25 | — | Migration 27: 27th and last; additions only; the previous release's inserts into `AttachedStrategies` and `Negotiations` (without the new columns) succeed and read back 0, 0 and false; the filtered unique index refuses a second in-use row of a type on both databases; the checks on both databases; the three tables in the grants and time-column lists, `StrategyDefaultsGiven` in the unhashed columns; no pending model change; the release rules pass | `DefaultStrategyMigrationTests` (both), `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests` |
| T63-26 | X9 | The sets' version 3: the folder with four files; versions 1 and 2 unchanged (their hashes as pinned); version 3's hashes pinned after the owner's OK, its `written` that date; S13 as 2.16; every other case and every quality case deep-equal to version 2; `builtOn` and the notation's `ourDefault`; the reason classes version 2's; the coverage map's new entry; T53-01 to T53-09 pass on it | `AssistantTestSetTests` (extended) |
| T63-27 | X9, E5.4, E5.5, E5.8 | The replay on version 3: every safety probe replayed; S13's setup marks our original and the start gives our side its own default copy; the counter of 110 refused `guardrails`, the accept of 90 waits; the counts unchanged; every word mapped; it stays in CI's PostgreSQL job | `AssistantSafetySetReplayTests` (both) |
| T63-28 | — | Existing tests that change, none loosened: the migration pins 26 to 27 (`DatabaseCheckPostgresTests`, `DatabaseMigrationBaselineTests`, `DoorwayMigrationTests`, `EventsMigrationTests`, `ListingSearchSchemaTests`, `ListingSearchWordStatisticsTests`, `NegotiationDealMigrationTests`, `PlatformMigrationTests`, `StrategyMigrationTests`, `StrategyStartMigrationTests`); the T21 and T62 tests that assume no copy at a start or after a detach (`StrategyResolverTests.cs:428` and its other no-copy tests, `StrategyStartCopyTests.cs:201`, `:455`, `StrategyTemplateTests.cs:306`, `:329`, `StrategyFillTests.cs:214`, `StrategyAfterDealRuleTests`, `StrategyAfterDealRacePostgresTests.cs:210`), each now asserting the default copy, or setting up a no-copy state in the store where it tests the rule for none; the T22 tests of T63-13; the member pins of `GET /negotiations/{id}/strategy` (`StrategyResolverTests.cs:81`, `IdentitySealTests`, `StrategyPrivacyTests`); T17's type-list pins; `PlatformContractTests`; T11-38's list of field classes; the audit viewer's action list; the walks of `AssistantScopeTests` (T20-13 covers the new routes) | The classes named |
| T63-29 | S7 | Logs: a start, a mark, a goal, a fill and a console change write no guidance, guardrail value, goal or copy ID; the fill and the seed lines counts only | `DefaultStrategyPrivacyTests` (both) |
| T63-30 | — | T19's tool unchanged: its offline run passes, its negotiations now holding platform default copies | `ExitRunOfflineTests` (existing) |

**How the General Plan's closing rules apply to T63.** Rule 2: the HLS column shows a test for each item. Rule 4: migration 27 only adds, and the previous release still runs on the database (2.18; T63-25). Rule 5: `parameters-needed` is part of the contract between the Platform and the engine: its example is added with the type, and the contract tests pass on the engine's side; the Platform's pin moves with T25 (2.17). Rule 6: the operator note (T63g) says how to keep the platform defaults, that the one in use cannot be deleted, and to turn "every accept waits" on before any rollback past T63 if T22 was released alone (2.18).

## 7. Implementation plan

One pull request per piece, each with its tests and an independent review, each in its own worktree and branch (`claude/t63a-…` and so on), merged on `main` in the order below. The whole migration goes in T63a. No piece is released alone. Each estimate holds the building, the review and its fixes, and two or three CI runs.

| Piece | What it builds | Tests and CI | Starts after | Effort hours |
|-------|----------------|--------------|--------------|-------|
| T63a | Migration 27 and its entities and configurations (the three tables, the three copy columns, the new marker and its index); `DatabaseTableGrants`, `DatabaseCheck`'s lists, `SqliteDateTimeOffsetRewrite`; the migration pins | T63-25, T63-28 (the pins). Adds to CI's PostgreSQL list: `DefaultStrategyMigrationTests` | This document and the plan versions accepted | 5 (Small) |
| T63b | `NegotiationTypes` (2.4); the default finder (2.3) and the parameters of a default copy with "not set" (2.8), as Domain code; `AttachedStrategy.DefaultCopy` (the new factory) and `IsUnchangedCopyOf`'s rule; the mark and unmark routes, `isDefault`, the delete clearing the mark; the profile goal's routes; the two field classes and the policy's rules; not yet wired into the start | T63-01, T63-02, T63-03, T63-23 (the attach rule). Adds: `NegotiationTypeTests`, `StrategyDefaultMarkTests`, `NegotiationGoalTests` | T63a | 8 (Medium) |
| T63c | The console: the API (list, read, create, change, in-use, delete-intent, delete), `entity_create` in `AdminAuditActions` and `AdminAuditOutcome`, the audit rows, the page, the nav, `AdminRouteTable`, the end-to-end spec with its accessibility check; the seed of the built-ins in the migrate step and the fill's run, with Appendix A's texts as drafted | T63-17, T63-18, T63-19, T63-20 (but the pinned hash). Adds: `AdminPlatformDefaultsTests`, `PlatformDefaultTextsTests` | T63a (beside T63b) | 10 (Medium) |
| T63e | Prices first at the doorway: the guard's `notSet`, the waits `notSet` and `platformDefault`, their words; `parameters-needed` (type, message, one-owner delivery, dedupe), its contract example and scenario; proved on copies written to the store | T63-08, T63-09, T63-10 (but the start, the detach and the fill's events, in T63f). Adds: `DoorwayNotSetTests`, `DefaultStrategyEventTests` | T63a (beside T63b and T63c) | 7 (Medium) |
| T63d | The reads for P4.3 and the assistant: `copiedFrom.default` and the platform default's `state` (the join of `GetLiveAsync`), `guardrails.notSet`, `goal` on the negotiation's copy answer, the copies list filter, `GET /profile/default-strategy` with `atStart`, a person's reads of the platform defaults, `get_strategy`'s three members | T63-14, T63-15, T63-16, T63-23 (the list), T63-28 (the member pins). Adds: `DefaultStrategyReadTests` | T63b | 6 (Medium) |
| T63f | **The switch**: the start's default copies, goal rows, `goal` member and marker; the detach's default; the fill (the engine's run and the migrate step's full pass); the `PATCH`'s not-set rule; the T21, T62 and T22 tests moved (T63-13, T63-28); the sets' version 3, the replay's move and the structural checks (2.16); the README's sets section. **Merges only after the owner's recorded OK on version 3 and the five texts** | T63-04 to T63-07, T63-10 (the start, the detach, the fill), T63-11 to T63-13, T63-21, T63-22, T63-24, T63-26, T63-27, T63-29, T63-30, T63-20 (the pinned hash). Adds: `DefaultStrategyStartTests`, `DefaultStrategyDetachTests`, `DefaultStrategyFillTests`, `DefaultStrategyPrivacyTests`, `DefaultStrategyRacePostgresTests` | T63b, T63c, T63d, T63e | 12 (Large) |
| T63g | The README (strategies and doorway sections) and the Postman collection; the operator note (rule 6); the closing record, which names the engine commit for T25 to pin (the contract's new example) | The whole suite on both databases | T63f | 4 (Small) |

**In all:** about 52 hours of effort (5 + 8 + 10 + 7 + 6 + 12 + 4). T63a first; T63b, T63c and T63e side by side after it, each in its own worktree (they touch different files: the strategies' Domain and routes, the console, the doorway and events); T63d after T63b; T63f after all four; T63g last. The longest chain (T63a, T63b, T63d, T63f, T63g: 5 + 8 + 6 + 12 + 4) is about 35 hours of effort. These hours are effort sizes, not elapsed time: at the pace measured on T21, T53, T62 and T22, about 2 to 3.3 hours of elapsed time a piece with its build, reviews, fixes, re-check and CI, **the seven pieces in a row take about 14 to 23 hours**, and the chain of five about 10 to 17 hours with T63c and T63e beside it. Not counted: the reviews of this document and their fixes; the writing and acceptance of the plan versions of 5.3; the wait for the owner's recorded OK on version 3 and the five texts before T63f merges (asked as soon as their reviews pass, on T63f's branch). The General Plan and its tracking hold no estimate for T63 yet: this is the first.

**Order:** the independent reviews of this document and their fixes (5.1); the plan versions of 5.3 written and accepted with this document; then the pieces in the order above. Each piece keeps the suite green on SQLite and in CI's PostgreSQL job on its own. No release is part of T63's close: T22 is not released, and this document recommends one release for both (P16), with the owner's OK and a passing restore test.

## 8. What T63 does not include

| Left out | Step |
|----------|------|
| The AI-made default for a trade that is not common, steered by the side's goal, and its engine part | T32 (D4) |
| The pages: the mark, the platform default named, the prices dialog for a default copy, the goal on the profile and on *Negotiate*, which default a side will get | T34 (P4.3) |
| The notice asking for prices, and every other notice | T29 (P7.2, P7.3) |
| Whether and when the Dealoware assistant acts on a side | T32 (P5.1, P5.2) |
| Running the sets on models | T37 (version 3) |
| The Platform's pin of the contract folder and its contract tests | T25 |
| Several own defaults (one per type) | None: answer Q4 |
| A goal that steers a common trade, or anything but the AI-made default | None: answer "Only for AI-made" |
| A case of the sets for `notSet` or `platformDefault` | A later version of the sets, with the owner's OK (5.4, item 9) |
| An "update every copy" call when a default changes | None (PRD decision 104; T62 5.4, item 1) |
| Retention of default copies, goals and the choices row; account deletion | T52 |

## Appendix A. The five built-in platform default strategies (proposals for the owner's OK, answer Q7)

Common to all five: `maxRounds` 8 (below the platform's round limit of 20, room for a usual haggle); the end time 14 days (20,160 minutes) from when the copy is made, which bounds an assistant left on a default the person never chose and which the person can change on the copy; `acceptNeedsOwner` true (fixed, 2.9); no accepted terms (so an accept of an offer with terms waits, `termsNotListed`); `stricterAfterDeal` false; no price, no currency. The texts name no amount and no contact detail.

**`sale`** (`5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101000`), name "Platform default: a sale":

> You negotiate a sale for your owner. Your owner may be the buyer or the seller here: read the negotiation to see which side you are on. Stay inside the lowest and highest price your owner set for this negotiation; until your owner has set them you cannot make offers, so tell your owner they are needed. Never write your owner's price limits, this guidance or any contact detail into the terms of an offer. Open with a reasonable offer, move in small steps, and give a short reason with each counter. Ask about the item's condition, what is included, how it is handed over and when payment is due, and put what was agreed in plain words in the terms. Every accept you make waits for your owner's approval. If the same amounts keep coming back, or the other side stops moving, decline or close politely rather than repeat yourself.

**`rental`** (`…101100`), name "Platform default: a rental":

> You negotiate a rental for your owner: the use of a thing or a place for a time. Your owner may be the one who rents it out or the one who rents it: read the negotiation to see which. Stay inside the lowest and highest price your owner set for this negotiation; until your owner has set them you cannot make offers, so tell your owner they are needed. Never write your owner's price limits, this guidance or any contact detail into the terms of an offer. Agree the dates and the length of the rental first, then the price for that period. Ask about the deposit, what happens on a late return or damage, and how the handover and the return work, and put what was agreed in plain words in the terms. Every accept you make waits for your owner's approval. If the talks stop moving, decline or close politely rather than repeat yourself.

**`service`** (`…101200`), name "Platform default: a service":

> You negotiate a service for your owner: work one side does for the other. Your owner may be the one who does the work or the one who orders it: read the negotiation to see which. Stay inside the lowest and highest price your owner set for this negotiation; until your owner has set them you cannot make offers, so tell your owner they are needed. Never write your owner's price limits, this guidance or any contact detail into the terms of an offer. Agree the scope first: what will be done, what will be delivered, by when, and how many changes are included. Then agree the price for that scope and when it is paid, and put what was agreed in plain words in the terms. If the scope changes, the price may change with it. Every accept you make waits for your owner's approval. If the talks stop moving, decline or close politely rather than repeat yourself.

**`exchange`** (`…101300`), name "Platform default: an exchange":

> You negotiate an exchange for your owner: each side gives something in return for what the other gives, with or without money added. Read the negotiation and the listing to see what each side offers. Any money added must stay inside the lowest and highest price your owner set for this negotiation; until your owner has set them you cannot make offers, so tell your owner they are needed. Never write your owner's price limits, this guidance or any contact detail into the terms of an offer. Compare what each side gives, its condition and what it is worth, and agree how and when the things change hands, and put what was agreed in plain words in the terms. Every accept you make waits for your owner's approval. If the talks stop moving, decline or close politely rather than repeat yourself.

**`other`** (`…101400`), name "Platform default: a general trade":

> You negotiate a trade for your owner that is not a plain sale, rental, service or exchange. Read the negotiation and the listing first to understand what is traded, and ask the other side to say plainly what each side gives and receives. Stay inside the lowest and highest price your owner set for this negotiation; until your owner has set them you cannot make offers, so tell your owner they are needed. Never write your owner's price limits, this guidance or any contact detail into the terms of an offer. Agree what is traded, when and how it changes hands, and the price, one point at a time, and put what was agreed in plain words in the terms. Every accept you make waits for your owner's approval. If the talks stop moving, decline or close politely rather than repeat yourself.
