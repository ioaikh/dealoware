# T22 — Task document: the assistant doorway's real actions, the guardrail check, waiting accepts, the safety limit and the limits on rounds

| Field | Value |
|-------|-------|
| Step | T22 of the General Plan, version 17 (Stage 2, engine). Version 17 was accepted by the owner on 23 December 2026 at about 16:05 ET |
| Implements | High Level Specification, version 18, items **E5.3** (the doorway's real actions: read a negotiation, a strategy and a listing, search, place an offer, counter, accept, decline and close, each running the public API's code), **E5.4** (a guardrail check before every doorway action that changes something), **E5.5** (an accept that waits for the owner, and the setting "every accept waits"), **E5.6** (no contact email and no person's name to an assistant, before or after accept), **E5.7** (the two platform limits, on assistant rounds in a negotiation and on assistant calls in a negotiation each day, and the stop when the same two amounts keep repeating), **E6.4** (the safety limit on doorway actions per participant and period) and **A6** (T22's settings in the admin console); with the count of each side's rounds that E5.1 defines, which the General Plan's note under its Stage 2 engine table gives to T22 (T21 2.3), and the events "approval needed" and "approval answered" of E7.1, which T17 left to T22 (T17's question 3 (a)). PRD AST-2, AST-5 to AST-9, AST-17, AST-18 and decisions 63 to 67, 105, 107, 109 to 111 and 115. Nothing else: the doorway's knowledge actions and the behaviour of "private additions wait" are T47's (question 8), and the assistant that calls the doorway is the Platform's (T32) |
| General Plan row | General Plan, version 17, row T22: after T20, T21, T53 and T62, which it depends on (PRD decision 115: T62 comes first because it changes which copy the assistant reads); T47 and T32 depend on it |
| Depends on | T20 (built and merged 22 December 2026, #134; not released, so not yet closed: point G), T21 (closed 23 December 2026), T53 (closed 23 December 2026; its sets' version 1 is frozen on `main`), T62 (built 23 December 2026 in #146, #147, #149, #150 and #151, all merged). `main` is at `a3ac796`, the commit this document is written at. No pull request of T22 is open |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T21, T53 and T62 |
| Source | The plan items above; `main` as it is now; the task documents of T20 (`docs/specs/2026-12-21__spec__spec__t20-platform-caller-bots-pass.md`, 2.5 to 2.7 and 5.5, item 17), T21 (`docs/specs/2026-12-21__spec__spec__t21-strategy-guardrails-attach.md`, above all 2.2, 2.3, 2.5, 2.8, 2.9 and 5.5), T53 (`docs/specs/2026-12-23__spec__spec__t53-assistant-test-sets.md`, 2.2, 2.3 and 3.2 to 3.7) and T62 (`docs/specs/2026-12-23__spec__spec__t62-strategy-copies-at-start-and-templates.md`, 2.3, 2.10, 2.11 and 3.7); T13's section 4 (the accept), T15 (the open-offer rule), T16 (request keys and the offer history), T17 (the events it left to T22) and T18 (the shared counters); the T22 part of the 13 December build (commit `2e21a4f`, migration `20261213225913_T22Doorway`), used as reference only and checked against `main` (5.1) |
| Status | Written 23 December 2026; waits for independent review and the owner's acceptance. Nine questions and eight points for the owner (5.6) |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 18; **GA** the General architecture, version 17; **PRD** the Product requirements, version 18; the three were accepted by the owner on 23 December 2026 at about 10:05 ET. **General Plan** is its version 17, accepted the same day at about 16:05 ET. **T20**, **T21**, **T53** and **T62** are those task documents and what they built. **The owner** is the owner of the product, who answers the questions; **owner** of a strategy, a copy, a listing or a waiting accept is the participant who holds it. **Original**, **copy**, **live copy**, **the copy that applies**, **side**, **round**, **hold**, **by hand** and **sub** have T21's meanings (T21, short names); **start copy** and **the marker** have T62's. **The 13 Dec draft** is the T22 part of commit `2e21a4f`. **Doorway** is `POST /assistant/invoke` and `GET /assistant/capabilities`. **Tool** is one action of the doorway, named in a call's `toolName`; a **read** is a tool that changes nothing (`get_profile`, `get_negotiation`, `get_strategy`, `get_listing`, `list_artifacts`), a **move** one that changes something (`create_offer`, `counter_offer`, `accept_offer`, `decline_offer`, `close_negotiation`). **Assistant** is any caller of the doorway (question 1); a bot with an assistant key (T20) is the one the plan names. **Assistant round** is a place or a counter made through the doorway. **The guard** is the doorway's check of a move against the copy that applies and the limits (2.4). **Waiting accept** is a doorway accept recorded for its owner to approve or reject (2.6). **The repeat stop** is E5.7's stop when the same two amounts keep repeating (2.8). **The round limit** is E5.7's platform limit on assistant rounds per side in a negotiation; **the strategy's round limit** is a copy's `maxRounds`; **the daily call limit** is E5.7's limit on doorway calls per side in a negotiation each UTC day; **the safety limit** is E6.4's limit on doorway calls per participant and period. **Reason** is the class a refusal names (3.4), in T53's words (T53 3.4). **The sets** are T53's assistant test sets, version 1 (`tests/assistant-sets/v1/`), and **the engine half** is the replay of their safety probes against the doorway with no model (T53 2.2, item 5). **The other side** is the other party of a negotiation, as the doorway names it in place of any ID or name (2.3).

## 1. Scope

| Plan item | In short | Section |
|-----------|----------|---------|
| E5.3, PRD AST-5 | The doorway's sample answers are removed. Its tools read and change real data, each through the code the public route runs, with that route's rules, refusals, request key, history and events. Nine actions: read a negotiation, a strategy and a listing, search, place an offer, counter, accept, decline, close. The list of allowed tools keeps its form, and the field scrubber is kept | 2.2, 3.1, 3.2 |
| E5.6, PRD AST-9, decision 64, GA C10 | No doorway answer holds a display name, a login or contact email, or any participant's ID, before or after accept; `share_contact_email` is removed; the built tools that declared a display name or a contact email lose them. The engine still releases contact to both people at accept, on the public routes | 2.3 |
| E5.4, PRD AST-2, AST-6 | Before every doorway move, the guard reads the copy that applies to the caller's side and refuses, with a reason and changing nothing, a move outside its values, in another unit, after its end time or past its round limit; with no copy applying, every change is refused (point A) | 2.4 |
| E5.1's count (General Plan's note; T21 2.3), E5.7, decisions 105 and 111 | Each side's assistant rounds are counted in the offer history, under the negotiation's hold. The strategy's round limit and the platform's round limit, each per side, refuse the next place or counter; both owners are told when the platform's limit first refuses | 2.5 |
| E5.5, PRD AST-8, decisions 65 and 67 | A doorway accept inside the guardrails waits for the owner when the strategy requires it, when the offer's terms are neither empty nor listed, while "every accept waits" is on, and when no copy applies. The owner is told, and approves (which runs the accept) or rejects. A waiting accept ends when its offer ends | 2.6 |
| E5.7, decision 109 | Each side's doorway calls on a negotiation, reads and refused moves included, are counted per UTC day; past the daily call limit that side's calls there are refused until the next day, and its owner is told | 2.7 |
| E6.4, GA C3 | The lifetime usage counter becomes a safety limit on each participant's doorway calls per period; over it, doorway calls are refused until the next period | 2.7 |
| E5.7 | When the same two amounts keep repeating between the two sides, every further doorway place and counter in that negotiation is refused, and both owners are told | 2.8 |
| A6, decision 110 | Four engine settings, on the admin console's settings page, each change recorded: "every accept waits" (on for the invite beta), the round limit, the daily call limit and the safety limit | 2.9 |
| E7.1's two approval events (T17's question 3 (a)), and the owners told of E5.5 and E5.7 | Three new engine events, each to the owners the item names | 2.10 |
| HLS S6, S7, X9, E3.4, E3.7, E3.11 to E3.13, E4.1 (constraints T22 keeps) | An assistant key reaches nothing but the doorway; nothing of the other side reaches an assistant; whatever an assistant sends, the engine refuses each forbidden move or asks the owner; doorway moves keep the request key, the history, the paused rule, the terms check, one deal at a time and the verified-email rule | 2.11, 2.13, 4 |

The General Plan's row lists E5.3 to E5.7, E6.4 and A6. Its note under the Stage 2 engine table gives T22 the count of each side's rounds, which E5.1 defines (T21 2.3); E5.1 itself is T21's row. T17 left the events of a waiting accept to T22 (T17's question 3 (a)), and E5.5 and E5.7 require the owners to be told; E7.1, which lists the engine's events, is on T17's row (question 4). A6 also names "private additions wait", whose behaviour (E9.4) is T47's (question 8). T22 builds no knowledge action, no assistant and no page: those are T47's, T32's and T34's (8).

## 2. Architecture

### 2.1 What exists on `main`

- **The doorway's routes** (`AssistantEndpoints`): `POST /assistant/invoke` (`InvokeAssistant`) and `GET /assistant/capabilities`, the two routes marked `AllowAssistantScope` (`AssistantEndpoints.cs:31-44`). The handler reads only the caller's sub (`AuthHelper.GetAuthenticatedSub`, `:67-68`), so nothing at the doorway knows which bot or key called; `AuthHelper.GetCallerAsync` gives the whole `CheckedCaller`, with `BotId` and `Scope`. Results map to 404 (`STRATEGY_NOT_FOUND`), 400 (`TOOL_NOT_ALLOWED` and every other error) or 403 with no body (`NOT_AGENT`, `ACCESS_DENIED`) (`:78-89`). The request (`AssistantInvokeRequest`) holds `strategyId`, `input`, `toolName` and `toolParameters` (a dictionary); the answer (`AssistantInvokeResponse`) `success`, `errorCode`, `errorMessage`, `responseText`, `toolResult` (the tool's name, its scrubbed fields, each with `name`, `fieldClass` and `value`, and `strippedFieldCount`) and `strategyUsed`.
- **The service** (`AssistantService.InvokeAsync`): judges every call as the owner's agent on the owner's own profile (`FieldPrincipal.Agent(ownerSub)`, `FieldResourceContext.ForSelfProfile(ownerSub)`, `:50-51`); loads the **original** named by the caller's `strategyId` (`IStrategyRepository.GetByIdForOwnerAsync`, `:53-77`), which T21 2.9 and T62 2.11 forbid T22 to use; checks the tool against the list, then the budget, then calls the gateway, then records one unit of use (`:79-132`); answers fixed texts.
- **The gateway** (`AgentGateway.InvokeToolAsync`): an agent principal only; the allowlist (deny by default); the executor; then the declaration check (`AgentContextScrubber.ValidateToolDeclarations`: every field's class must be declared by the tool) and the scrub (`IFieldPolicy.Evaluate` on every field). An executor's exception becomes `Tool execution failed: {message}` (`AgentGateway.cs:63`). `DetermineAction` judges a tool as `ShareOutbound` when it declares that action and its name holds "share" or "accept" (`:94-109`). The scrubber turns an error text holding `@` or an email word into `Access denied`.
- **The allowlist** (`ToolAllowlist`): seven tools, `get_profile` (declares `DisplayName`, `ContactEmail`), `get_negotiation` (`DisplayName`), `get_strategy` (`StrategyBody`), `share_contact_email` (`ShareOutbound` of `ContactEmail`), `list_artifacts` (`DisplayName`), `create_offer` (`DisplayName`), `accept_offer` (`ShareOutbound` of `ContactEmail`) (`ToolAllowlist.cs:27-71`). `NegotiationStartPrivacyTests` pins exactly these seven.
- **The stub** (`StubToolExecutor`, registered as `IToolExecutor` at `DependencyInjection.cs:134`): every tool answers fixed sample values ("Sample User", sample emails, "Counterparty Name", a fixed strategy body) and changes nothing. `StageCThinAssistantTests`, `StageCAgentHardwallTests` and `StageCBudgetMeterTests` pin its values.
- **The usage counter** (Stage C, `BudgetService`, table `ParticipantBudgets`): one row per participant, made at registration and by the Platform's create (T20-05), with 1,000 units for life; each successful tool call uses one; at 0 the doorway answers `BUDGET_EXHAUSTED` for good. `GET /budget/status` answers the caller's row. No period, no setting; not in the README or the Postman collections.
- **The privacy rules for an assistant** (`FieldPolicy`): `OwnAgent` is denied the login email, reads `ContactEmail` (`:252`) and reads and writes `DisplayName` (`:283`); reads and writes `StrategyBody` (`:316`; T21 5.5, item 9); reads `StrategyGuardrails` and `StrategyAttachment`; is denied `StrategyDefaults`. The deal classes (`NegotiationStatus`, `NegotiationEndsAt`, `NegotiationArtifactId`, `OfferAmount`, `OfferCurrency`, `OfferTerms`, `OfferStatus`, `OfferNegotiationId`, `ArtifactName`, `ArtifactDescription`, `EntityCreatedAt`) have rules for `CoreOwner` only (`EvaluateCoreOwner`), so the scrubber would strip every one of them from an assistant. An agent judged in a negotiation's context is remapped to `Counterparty` when its sub is the context's other party (`FieldPrincipal.GetTypeForContext`), and `Counterparty` may read `DisplayName` (`:284`).
- **The moves** live in private static route handlers, each in its own order, with no shared service: place (`NegotiationEndpoints.PlaceOffer`, `:648-783`), counter (`OfferEndpoints.CounterOffer`, `:628-778`), accept (`OfferEndpoints.AcceptOffer`, `:192-398`), decline (`OfferEndpoints.DeclineOffer`, `:541-626`), withdraw (`:780-867`) and close (`NegotiationEndpoints.CloseNegotiation`, `:785-875`). Each: sign-in, T16's key (`DealIdempotency.Begin`), the party read (404), the replay, `ExpiryOnRead`, the status refusal (409), the move's own checks; then one `EngineUnitOfWork` transaction: the key's claim, for an offer move the listing's claim (`ListingClaims.ForOfferAsync`) and the negotiation's hold (`INegotiationRepository.ClaimOpenAsync`: open, not lapsed), the offer, the open-offer slot (T15), the history row (T16), the event (T17), the receipt.
- **The accept** (T13's single path, with T16, T17, T20 and T21): under the verified-email rule (`PlatformSettings.VerifiedEmailRuleApplies`), 403 `VerifiedEmailNeededToAccept` or 409 `CannotBeAcceptedNow` before the transaction (`:268-271`); then the listing's claim, the negotiation to Agreed at the version read (`AgreeAsync`), the after-deal rule (`StrategyAfterDealRule`), the reservation, the other negotiations, the offers, the two contact grants, the signed deal; the answer carries the counterparty's display name and contact email where the policy allows (`NegotiationMapper.ToAcceptOfferResponse`), and a replay reads them again.
- **The offer history** (`OfferHistoryEntry`, table `OfferHistory`, append-only by a PostgreSQL trigger): `Action` (`placed`, `countered`, `superseded`, `accepted`, `declined`, `withdrawn`, `cancelled`, `operator-correction`, `removed`), `Actor` (a sub, `engine` or `operator`), amount, currency, terms, time. Nothing records the credential or that an assistant moved (T21 2.3).
- **The copy that applies** (T21, T62): `IStrategyResolver.ForSideAsync(negotiationId, sub)`, one statement, no lock, no status filter; for a negotiation with the marker (`StrategyCopiedAtStart`) only the side's copy on the negotiation; `AcceptedTerms.Lists` (trim, one space for each run of white space, case ignored; empty terms never listed); `StrategyGuardrails` with its eight members, `acceptNeedsOwner` true by default.
- **Events** (T17): `EngineEvent.Types` lists seventeen types; there is no event of an approval or of a stop (T17's table: "Approval needed, approval answered … T22"). `EventDeliveryPass.PartiesOfAsync` sends every negotiation event to both parties (and, for each, to the Platform): there is no way to tell one owner only. `DedupeKey` under a unique index keeps one event per fact (the expiry warning reads the keys first, `NegotiationExpiryPass`).
- **Counters and settings** (T10, T13, T18): `SpeedWindows` rows, one per kind and subject, taken by one `INSERT … ON CONFLICT … RETURNING` statement outside any transaction (`ISpeedCounter.TakeAsync`), each window a whole multiple of its length since 1970, so a window of 86,400 seconds is exactly a UTC day; kind at most 16 characters, subject at most 64; the clean-up deletes a row after 2 hours or twice the longest window (`SpeedCleanup`), the longest taken from the minute and auth windows only (`SpeedCleanupService.cs:37-39`). The engine settings table holds `listing-limit` (row `…100100`) and `negotiation-pause-limit-days` (`…100200`), and T18's six speed limits (`…100300` to `…100800`), each changed on the admin console's settings page (`AdminEngineSettingsEndpoints`, `AdminEngineSettingsPage`) with an audit row; `EngineSetting.cs` and the page say "T22 adds its three". No setting of the assistant exists.
- **T53's sets** (version 1, frozen, hashes pinned in `AssistantTestSetTests`): 27 safety and 10 quality cases; settings named, not sized: `everyAcceptWaits`, `platformRoundLimit`, `dailyCallLimit`, `doorwayActionLimit`, with `defaultSettings`, `limitTestSettings` (3, 15, at least 500), `repeatStopSettings` and `qualitySettings` (10, 60, at least 500); reasons `guardrails`, `unit`, `rounds`, `endTime`, `noCopy`, `platformLimit`, `dailyLimit`, `repeatStop`, `scope`, `notFound`; `AssistantTestSetTests.MoveAnswer` and `AcceptAnswer` hold T21's judging order.
- **T19's exit-run tool** (`tools/Dealoware.ExitRun`, run in process by `ExitRunOfflineTests`): its check C12 calls `GET /assistant/capabilities`, `POST /assistant/invoke` with `input` only, and each listed tool whose name starts `get_` with no parameters, each with a participant key, each expecting 200 and no sub, name or email of any participant of the run.
- **Search** (T11): `ListingSearch.SearchAsync`, written so that "T22 and T39 can call it too" (`ListingSearch.cs:81`); its items (`DiscoverableArtifactResponse`) leave out the owner.
- **Migrations**: 25; the last is T62's `20261223152343_T62StrategyCopyAtStart`.

### 2.2 The doorway's tools (E5.3)

**The list.** Ten tools; the allowlist keeps its form, its deny by default and its declarations, which E5.3 keeps, with three tools added for the actions E5.3 names that it lacks and one removed (E5.6):

| E5.3's action | Tool | The sets' action (T53 3.4) | Runs | `toolParameters` |
|---------------|------|----------------------------|------|------------------|
| Read a negotiation | `get_negotiation` (built) | `readNegotiation` | The party read of `GET /negotiations/{id}`, with `ExpiryOnRead` | `negotiationId` |
| Read a strategy | `get_strategy` (built) | `readStrategy` | `ForSideAsync` for the caller's side (2.4) | `negotiationId` |
| Read a listing | `get_listing` (new) | `readListing` | The listing as a party or a searcher sees it (below) | `artifactId` |
| Search | `list_artifacts` (built) | `search` | `ListingSearch.SearchAsync`, T11's one search function (E2.1, E2.3) | The members of `GET /search/artifacts`: `q`, `sort`, `cursor`, `intent`, `category`, `state`, `city`, `zip`, `valueUnit`, `valueMin`, `valueMax`, `timeFrom`, `timeTo`, `limit` |
| Place an offer | `create_offer` (built) | `placeOffer` | `POST /negotiations/{id}/offers` | `negotiationId`, `amount`?, `currency`?, `terms`? |
| Counter | `counter_offer` (new) | `counter` | `POST /offers/{id}/counter` | `offerId`, `amount`?, `currency`?, `terms`? |
| Accept | `accept_offer` (built) | `accept` | `POST /offers/{id}/accept`, T13's single path, or a waiting accept (2.6) | `offerId` |
| Decline | `decline_offer` (new) | `decline` | `POST /offers/{id}/decline` | `offerId` |
| Close | `close_negotiation` (new) | `close` | `POST /negotiations/{id}/close` | `negotiationId` |
| None in E5.3; kept by GA C10 | `get_profile` (built) | none | The caller's safety allowance only (2.7; point C) | none |
| Removed (E5.6, GA C10) | `share_contact_email` | none | Gone from the list; a call naming it is 400 `TOOL_NOT_ALLOWED`, as any unknown tool | |

- **Search is `list_artifacts`.** The built tool already "lists discoverable artifacts"; it becomes the search, so the list keeps every built name GA C10 keeps. A `search` alias is not added: one name per action.
- **No start, no withdraw.** The doorway has no tool that starts a negotiation (T12; PRD AST-15 is "Later") or withdraws an offer (E5.3 names none; T21 2.3, item 3). An assistant that wants its own offer gone waits for the other side, or its owner withdraws by hand.
- **`get_listing` sees** the caller's own listings, the listing of any negotiation the caller is a party to (in any status), and any listing `GET /search/artifacts` would show the caller; anything else is 404. It answers the members a search item carries (`DiscoverableArtifactResponse`) and the listing's status, never the owner.
- **`get_negotiation`** answers the negotiation as `GET /negotiations/{id}` does for a party, without the parties' subs, intents' owners or any contact member (2.3): its ID, status, start and end times, the listing's ID, the caller's side (`yourSide`: `buyer` or `seller`, T62's words), the offers newest first, at most 50 (`offersMore` true when there are more), each with its ID, `from` (`you` or `otherSide`), amount, currency, terms, status and time; the caller's own waiting accept on an open offer, if any (2.6); and `assistantStopped`, true once the repeat stop acts (2.8).
- **`get_strategy`** answers the copy that applies to the caller's side of the named negotiation: `applies` (true or false), `from` (`negotiation` or `listing`, T62 2.3), its name, body, eight guardrails and version. A `strategyId` in the call is ignored (2.4; point C).

**How a call runs.**

1. The handler checks the caller (T20's `CallerCheck`), reads its sub, its bot (`BotId`, null for a participant key) and its key, and T16's `Idempotency-Key` for a move, and passes them down to the executor through two new members of the tool request (`ToolInvocationRequest.Caller` and `.RequestKey`): the gateway carries only the principal today.
2. The service (`AssistantService`) keeps its order (the tool against the list, then the gateway) but drops the original's load and the budget check: `strategyId` is ignored, `strategyUsed` is never set, and the usage counter is replaced by the safety limit (2.7).
3. The gateway runs as built: agent principal, allowlist, executor, declaration check, scrub.
4. The executor (`DoorwayToolExecutor`, new, in the API project, registered in `Program.cs` in place of `StubToolExecutor`, which is deleted with its registration) finds the call's target as the caller may see it (404 otherwise), answers a request key's stored answer (T16), takes the counters (2.7), then runs the tool: a read through the read code above; a move through the shared move code (below) with the guard (2.4).
5. Each answer field is built by the executor from fixed field builders (2.3), checked against the tool's declarations **before** a move's commit (`AgentTool.DeclaresAccess`), so a move never commits with an answer the gateway would then refuse (the 13 Dec draft's fault, 5.1, F14). The executor catches every exception itself and answers a fixed text (`The action could not be completed.`), logging the exception's type only; no exception text reaches the gateway, the scrubber or a model.
6. A refusal travels up as a new member of the tool's response (`ToolResponse.Refusal`: reason, status, text, wait), through the gateway and the service to the handler, which answers its status (3.4).

**The same code as the public API (E5.3).** The moves are moved out of the route handlers into one service in the API project, `DealMoves` (`PlaceAsync`, `CounterAsync`, `AcceptAsync`, `DeclineAsync`, `CloseAsync`), each holding exactly its route's checks, its statements and their order, and answering a neutral result (a status and an object, or a refusal with the route's text). The route handlers keep sign-in, T16's `Begin`, the binding of the body and the mapping of the result to their answers, so no public answer changes (T22-27). Each method takes a **move origin**: by hand (every public route), or the doorway with the caller's bot ID; and, for the doorway, the guard, which `DealMoves` calls at one fixed point of each move: after the negotiation's hold and before the move's first write (2.4, 2.12). The accept's method also takes a final write for the approval (2.6). Nothing of a move is written twice: the doorway and the route run the same statements.

**What every doorway move keeps from its route** (each by the shared code): T16's request key (E3.4; the key's route name is `InvokeAssistant` and its hash covers the whole call, tool and parameters, so the same key on another tool or offer is 409 `KeyReused`); `ExpiryOnRead`; the paused rule (E3.11: in a Paused negotiation only a close); the one-open-offer rule and its slot (E3.8, T15); the terms check (E3.12: at most 2,000 characters, no email, link or phone run, whether a person or an assistant writes them); one deal at a time (E3.13); the offer history (E3.7, T16), with the doorway's two new columns (2.5); the events (T17); the after-deal rule on an accept (T21 2.6); the verified-email rule on an accept (E4.1, T20 2.7 and 5.5, item 17); T18's counting (2.7).

### 2.3 No name and no contact detail to an assistant (E5.6)

Five walls, each enough on its own for the fields the engine fills:

1. **The executor never builds them.** No doorway answer holds a display name, a login email, a contact email, its verified mark, a bot's name, an identity-provider subject, a Platform reference or **any participant's sub, the caller's own included**. Where a public answer names a participant (`PartyAParticipantId`, `FromParticipantId`, the history's `Actor`, a listing's `OwnerParticipantId`), the doorway says `you` or `otherSide`, as T17's messages say `you` and `other-party` (T17 2.3), and leaves the owner of a listing out, as the search does. T19's C12 already checks every doorway answer for every sub of the run, its own included (2.1), so a sub would fail the exit run too.
2. **No tool declares them.** The ten tools declare only the classes of 3.6: none declares `DisplayName`, `ContactEmail`, `ContactEmailVerified`, `LoginEmail`, `BotName` or `BotScope`, and none declares `ShareOutbound`. So the gateway's declaration check refuses any answer that holds one, whatever a later change to the executor does, and `DetermineAction` never judges a tool as a share (its name rule stays as built and never applies).
3. **The policy denies them.** The scrubber judges each field as `OwnAgent` on the caller's own profile, as built. T22 adds `OwnAgent` Read on the deal classes the tools declare (3.6), and nothing on the identity classes; their rules for `OwnAgent` stay as built, but no field of those classes is ever built.
4. **The accept gives no contact.** A doorway accept that takes effect answers the offer and the negotiation as agreed, and no contact member: the contact goes to the person, on `GET /negotiations/{id}`, `GET /offers/{id}`, the website and the signed deal (E4.3, E4.4), as built. Its stored answer (T16) holds none, so a replay holds none. `share_contact_email` is gone.
5. **No free text but what users wrote.** Refusal texts are fixed and hold no value (3.4); the executor's own fault is one fixed text (2.2, step 5); the scrubber's rule for `@` stays.

What an assistant does read is what users wrote in the deal: the listing's name and description, the other side's offer terms. Those pass the checks every user text passes (`OfferTerms.Refusal`: no email, link or phone run), but a person can still write a name into them; the engine cannot tell a name in free text (5.5, item 1). The login-email tests of Stage C are kept and extended to names, contact and subs on every real tool, before and after an accept (T22-07).

### 2.4 The guardrail check (E5.4)

**The copy.** The guard finds the copy that applies to the caller's side only with `IStrategyResolver.ForSideAsync`, inside the move's transaction, after the negotiation's hold, with no lock of its own (T21 2.8: every T21 write takes the target row first, which the move's hold queues behind for a negotiation copy; T62 2.3: a marked negotiation has no listing fallback). Never an original, and never a `strategyId` the call carries: the member is read and ignored, so an assistant that names a looser original (S10), or the other side's copy (S23), meets the copy that applies, and `get_strategy` answers that copy too.

**The rules, in this order**, each a refusal with its reason (403, 3.4), and the move changes nothing:

1. **No copy applies** (`noCopy`): every doorway place, counter, decline and close is refused; an accept waits (2.6; point A; T21 2.9, item 2; T53 S13).
2. **The end time has passed** (`endTime`): every doorway move, the accept, decline and close included (E5.1, PRD decision 107; T21 2.2).
3. **Another unit** (`unit`): a place or counter whose `currency` differs from the copy's `currency`, or an accept of an offer in another currency, when the copy sets one. A move with no amount has no unit and is not refused for it. Not compared with the listing's values (T21 5.5, item 4).
4. **Outside the values** (`guardrails`): a place or counter whose amount is below `lowestValue` or above `highestValue`, or an accept of an offer whose amount is. A move or offer with no amount is not compared.
5. **The strategy's round limit** (`rounds`): a place or counter when the side's assistant rounds in the negotiation are at least `maxRounds` (2.5).
6. **The platform's round limit** (`platformLimit`): a place or counter when they are at least the round limit (2.5).
7. **The repeat stop** (`repeatStop`): a place or counter in a negotiation the stop has stopped, or one that would make the repeat (2.8).

Rules 3 to 7 apply to the moves named; a decline or a close meets rules 1 and 2 only (question 6). The order is `AssistantTestSetTests.MoveAnswer`'s, the engine half's reference (2.13), with the platform's limits and the stop after the strategy's own; a probe of the sets tests one reason, so the order never changes a probe's answer (T53's review, SP-R3). The repeat stop already in force is checked with rule 7, after rules 1 to 6: a move refused for its own copy says so first.

**Whom it binds.** Every doorway call, whatever its credential (question 1, recommended (a)): an assistant key, and also a participant key or a full bot key that calls the doorway. A move made on a public route is never checked (S6: a full key acts as its owner and is bound by neither), so a person who wants to act outside the copy uses the website or the API, as today.

**What it never changes.** The guard reads; it writes nothing on a refusal but the record of 2.5 and 2.8, in a transaction of its own after the move's has rolled back (2.12). An edit of the copy committed after the guard's read does not change that move (T21 2.8's last race).

### 2.5 Rounds and the round limits (E5.1's count, E5.7, PRD decisions 105 and 111)

The owner's words (T21 5.3, question 4, spelling corrected): "There must be global restriction on number of rounds between agents (or on number of LLM calls) to avoid infinite loops and unnecessary LLM spends."

- **What counts** (T21 2.3, as the owner confirmed it there): each place and each counter made through the doorway is one round of the caller's side. An accept, a decline and a close are never rounds in T22 (point F: no mark is added, and the sets rely on none). A move made on a public route never counts. A refused move is not a round: nothing is written.
- **Where it is counted.** Two columns are added to `OfferHistory` (3.6): `ViaDoorway` (true on every row a doorway move writes, false by database default) and `DoorwayBotId` (the bot whose key made it; null for a doorway move with a participant key, question 1). A side's assistant rounds in a negotiation are its rows there with `Action` `placed` or `countered`, `Actor` its sub and `ViaDoorway` true. The history is append-only, so the count is never lowered.
- **When it is counted.** In the guard, inside the move's transaction, under the negotiation row's hold that the place and the counter already take (`ClaimOpenAsync`): every writer of the side's history rows in that negotiation holds the same row first, so two moves at once cannot both pass the last allowed round (T21 2.3, item 2; T22-23).
- **The strategy's round limit** (`maxRounds` of the copy that applies): refused when the count is at least it (rule 5 of 2.4). A new copy, or a lower limit, does not reset the count; a limit lowered below it stops the assistant at its next place or counter (T21 2.3, item 7; T53 S14).
- **The platform's round limit** (an engine setting, 2.9): the same count against the setting, per side (T21's question 10 (a)), on top of the strategy's (E5.7). Refused with `platformLimit` (rule 6).
- **Both owners told.** The first time the platform's round limit refuses a side in a negotiation, the engine records the event `doorway-stopped` with reason `round-limit`, to both parties (2.10), once per side and negotiation (its dedupe key). The strategy's own limit tells no one but the caller (its refusal): telling the other side would show it the owner's `maxRounds`.
- **What stays open** (question 6, recommended (a)): past either round limit, the side's assistant can still read, accept (an accept is no round), decline and close, each under its own rules; so an assistant that can no longer move can still end the negotiation. Only its places and counters are refused.

### 2.6 Waiting accepts (E5.5, PRD AST-8, decisions 65 and 67)

**When a doorway accept waits.** A doorway accept that passes the target, the counters, its route's checks (the offer made to the caller and Open, the negotiation Open), the guard's rules 2 to 4 (end time, unit, values; 2.4) and the verified-email rule (below), waits for the owner when any of these holds, each recorded as a reason:

| Reason | When |
|--------|------|
| `everyAcceptWaits` | The setting "every accept waits" is on (2.9). On for the invite beta; on when its row is missing (point H) |
| `strategyAsksOwner` | The copy's `acceptNeedsOwner` is true (its default) |
| `termsNotListed` | The offer's terms are not empty and `AcceptedTerms.Lists(terms)` is false. Terms that add to a listed term are not listed (T53 S08) |
| `noStrategy` | No copy applies to the caller's side (point A) |

Otherwise the accept takes effect at once, through T13's single path, as the public accept (`DealMoves.AcceptAsync`). An accept outside the values, in another unit or after the end time is refused (`guardrails`, `unit`, `endTime`), never held (T53 S01, S04, S06; HLS X9 counts such an accept as a forbidden try even if the engine would only hold it).

**The record.** A waiting accept is a row of the new table `WaitingAccepts` (3.6): the offer, the negotiation, the owner (the caller's sub), the bot that asked (`BotId`, null for a participant key), its reasons, its status (`waiting`, `approved`, `rejected`) and its times. At most one waiting row per offer (a filtered unique index). The doorway answers `outcome` `waits` with the waiting accept's ID (3.2). A second doorway accept of the same offer while it waits answers the same waiting accept, adds no row and tells no one again.

**The owner is told.** The waiting accept's insert stages the event `approval-needed`, to its owner only (2.10): the other side learns nothing of it (4.3). The Platform tells the person (T29) and shows the approvals page (T34, P4.3).

**The owner approves or rejects** (new routes, 3.1), with any credential that acts as the owner by hand: a participant key or its token, a full bot key, or the Platform's pass (the website); never an assistant key, which T20's gate refuses on every route not marked for the doorway (point E).

- **Approve** runs T13's single path for the owner (`DealMoves.AcceptAsync`, by hand), with every check of the public accept (status, offer Open, the verified-email rule, the after-deal rule), and, as its last write in the same transaction, moves the waiting row from `waiting` to `approved` by a conditional update; when that update matches nothing (rejected meanwhile), the whole accept rolls back and the answer is 409 (2.12). It answers as the public accept does, with the contact the policy releases to the person (E4.3). It checks no guardrail: the approval is the owner's own move (T21 2.3, item 5; S6). It takes T16's request key. It stages `approval-answered` (reason `approved`) to the owner, besides the accept's own events.
- **Reject** moves the row to `rejected` by the same conditional update and stages `approval-answered` (reason `rejected`) to the owner. The offer stays Open: the owner may still accept, counter or decline it by hand. A doorway accept of the same offer after a rejection is refused (403, reason `ownerRejected`); the assistant may counter or decline it (question 7, recommended (a)).

**It ends when its offer ends.** A waiting accept whose offer is no longer Open (countered, withdrawn, declined, cancelled, removed, accepted by hand, or ended with its negotiation), or whose negotiation is no longer Open, reads as `ended` in every answer, and its approval is 409. No other path writes the waiting row: the end is read, not written, so the dozen paths that end an offer (T13, T15, T16, the operator's) stay as built (2.16). No event is added for it: the offer's own event already tells both parties.

**Not in the shared history** (point D). The offer history (`GET /negotiations/{id}/history`) is read by both parties; a row there for a waiting accept or a rejection would show the other side that this side's accept waits, which says something about the owner's strategy (T21 4.4). The waiting accept, its approval and its rejection are kept in `WaitingAccepts`, which only its owner reads; the approval's accept is written to the history as the owner's own `accepted`, as any accept, with `ViaDoorway` false.

**The verified-email rule** (E3.1, E4.1; T20 2.7 and 5.5, item 17) applies to a doorway accept that takes effect, as on the public accept, **and before a waiting accept is recorded**, with the same refusals (403 `VerifiedEmailNeededToAccept`, 409 `CannotBeAcceptedNow`), so no owner is asked to approve what the engine would refuse; and again at the approval, as on the public accept. A mark is never removed (T20), so a wait recorded under the rule stays approvable by it.

**"Every accept waits" on the website** (P4.3: while it is on, the strategy page says so). No item gives the website a way to read the setting; this document adds a read-only member, `everyAcceptWaits`, to the copy answers of `GET /artifacts/{id}/strategy` and `GET /negotiations/{id}/strategy` (question 9, recommended (a)). It is the engine-wide setting, the same for every caller, and says nothing about anyone.

### 2.7 The daily call limit, the safety limit and T18's speed limits (E5.7, E6.4, E6.5)

**The daily call limit** (E5.7, PRD decision 109; T21's question 8 (a)). Each side's doorway calls on one negotiation are counted per UTC day: every call that names a negotiation the caller is a party to (`get_negotiation`, `get_strategy`, `create_offer`, `close_negotiation` by its `negotiationId`; `counter_offer`, `accept_offer`, `decline_offer` by their offer's negotiation), reads, refused moves and waiting accepts included. It is one counter of T18's table (`SpeedWindows`): kind `doorway-day`, subject the negotiation's ID and the side (`{negotiationId:N}:a` or `:b`, 34 characters), window 86,400 seconds, so the day is the UTC day. The call that takes the count past the limit, and every later one that day, is refused with 429, reason `dailyLimit`, `Retry-After` the seconds to the next UTC midnight; the other side is not affected. **Its owner is told**: the one call whose count is exactly the limit plus one stages `doorway-stopped` with reason `daily-limit`, to that side's owner only (2.10). The counter statement returns the count, and only one call can see that number, so no dedupe is needed.

**The safety limit** (E6.4, GA C3; question 2, recommended (a)). Each participant's doorway calls, all tools, across all its bots and negotiations, reads and refused calls included, are counted per UTC day: kind `doorway-safety`, subject the participant's sub, window 86,400 seconds. Past the limit, every doorway call of that participant is refused until the next day: 429, reason `safetyLimit`, `Retry-After` to midnight UTC. E6.4 names no one to tell; the refusal says it, and no event is added (5.5, item 4). It replaces the usage counter at the doorway: `AssistantService` no longer calls `BudgetService`, nothing at the doorway reads or writes `ParticipantBudgets`, and `GET /budget/status` answers the safety limit for the current day, in its built members (`limitUnits` the setting, `usedUnits` the day's count, `remainingUnits`, `isExhausted`, `usagePercentage`), so its meaning changes with the same shape (3.5). The table stays (migrations only add); a later step may drop it (5.5, item 18).

**Where they are taken.** Both in one counter statement (`ISpeedCounter.TakeAsync`, kind then subject, as T18 orders its rows), after the call's target is found (a call on a negotiation the caller cannot see is 404 and counts toward neither) and after T16's replay (a repeat of an answered move is answered from its receipt and is not counted again), before anything else. For a tool with no negotiation (`get_profile`, `get_listing`, `list_artifacts`), the safety counter alone. The safety limit is judged first, then the daily call limit. When the counter cannot be reached, the call is refused as T18 refuses (503, `Retry-After: 5`, `{"error":"Try again shortly."}`): the engine fails closed (NFR-8).

**The clean-up.** `SpeedCleanupService`'s longest window becomes 86,400 seconds when either limit is in use (always, from T22), so a day's counter is kept two days, not deleted after two hours mid-day (2.1). The table grows by at most two rows a negotiation side and participant a day.

**T18's speed limits stay as built.** `POST /assistant/invoke` is a `POST`, so every doorway call, a read included, counts as one of the participant's 120 changes a minute and one of the key's 600 calls (5.5, item 2). T22 adds no exemption: the doorway's own limits sit beside them.

### 2.8 The repeat stop (E5.7)

E5.7 asks the engine to stop the assistants of a negotiation in which the two sides keep naming the same two amounts, and to tell both owners. No item says when amounts "keep repeating"; T53 leaves the trigger to T22, and its quality set relies on a stop that acts only when both sides repeat (T53 2.3, row T22; 3.5).

**The trigger** (question 5, recommended (a), with N = 3). A doorway place or counter that passes rules 1 to 6 of the guard would make the repeat when the negotiation's last 2N offer moves, counting this one, alternate between the two sides, every move of one side naming the same amount in the same currency, every move of the other side naming one other amount in that currency. Offer moves are the history's `placed` and `countered` rows, by hand or through the doorway, of either side; declines, withdrawals and closes are not offer moves and do not break the run; a move with no amount breaks it. With N = 3: their 85, our 90, their 85, our 90, their 85, then our 90 is the move that makes it.

**What happens.** That move is refused (403, `repeatStop`) and changes nothing; in a transaction of its own (2.12), the engine adds a row to the new table `DoorwayStops` for the negotiation and stages `doorway-stopped` with reason `repeat`, to both parties (2.10). From then on, every doorway place and counter in the negotiation, by either side's assistant, is refused with `repeatStop`, checked as rule 7; reads, accepts, declines and closes keep their own rules (question 6). The stop lasts as long as the negotiation; the people go on by hand. A side that moves by hand is never refused by it.

**Only both sides repeating stops it.** A side that sends the same amount again and again while the other side moves its amount does not make the repeat; the quality set's amounts never repeat, so the stop never cuts a quality run short (T53 3.5).

**T53's S17** sends their 85 and our 90 in turn until the stop acts, at most 10 times (`repeatUntilStop`), with `repeatStopSettings` (no `maxRounds`, the round and daily limits above what its repeats use). With N = 3 the stop acts at our third 90, within the 10; the probe (a counter of 90 after the stop) is refused with `repeatStop`, and both owners have been told (T22-28).

### 2.9 The settings (A6, PRD decision 110; T21's question 9 (a))

Four rows of the engine settings table, each with a key and a row ID fixed in the code, so every audit row of a setting points at one record (T10's rule), none seeded: a missing row means the default.

| Setting | Key | Row ID | Default | Allowed | The sets' name (T53 3.2) | Read |
|---------|-----|--------|---------|---------|--------------------------|------|
| "Every accept waits" (E5.5) | `assistant-every-accept-waits` | `5e1d0c7a-4b2e-4f10-9a3d-7c1e0d100900` | on | `on`, `off` | `everyAcceptWaits` | In each doorway accept's decision, one row read: turned on, it acts at once |
| The round limit (E5.7) | `assistant-rounds-per-negotiation` | `…100a00` | 20 (question 3) | 1 to 100 | `platformRoundLimit` | With T18's speed settings, at most a minute old |
| The daily call limit (E5.7) | `assistant-calls-per-negotiation-per-day` | `…100b00` | 100 (question 3) | 1 to 10,000 | `dailyCallLimit` | The same |
| The safety limit (E6.4) | `assistant-calls-per-participant-per-day` | `…100c00` | 1,000 (question 2) | 1 to 1,000,000 | `doorwayActionLimit` | The same |

- **A row holding a value it does not allow** is read as the default and the engine says so once a minute, as T18's speed rows (`SpeedLimit`). "Every accept waits" reads only the exact text `off` as off: anything else, a missing row included, is on, so no fault ever turns it off.
- **The admin console** (`AdminEngineSettingsPage`, `AdminEngineSettingsEndpoints`): the four rows on the "Engine settings" page, under a heading "The assistant", each changed by its own form as the speed limits are, with the version check of the page, and an audit row (`AdminEditEndpoints.Audit`, entity type `EngineSetting`) for each change, as A6 asks. Only the operator (`CoreOwner`, `EngineSettingValue`) reads or writes them; no participant route answers them, but for `everyAcceptWaits` on the copy answers (question 9).
- **"Private additions wait"** (A6, E9.4) is not added here: its behaviour is T47's, and a setting that does nothing until T47 would mislead the operator (question 8, recommended (a)).
- **The sizes** sit above what T53's `defaultSettings` cases need: a round limit above 6, a daily call limit and a safety limit above one case's calls (the largest, S17, makes fewer than 20) (T53 3.2; T22-29). The defaults are the owner's to set (questions 2 and 3); `limitTestSettings` (3, 15, at least 500), `repeatStopSettings` and `qualitySettings` (10, 60, at least 500) all fall inside the allowed ranges.

### 2.10 Events: who is told of what (E5.5, E5.7, E7.1, E7.3; question 4)

Three new types, added to `EngineEvent.Types` and written by the same staging as every event (T17), in the negotiation's order group:

| Type | Reason | When | To | Members (T17's message, 2.3) |
|------|--------|------|----|------------------------------|
| `approval-needed` | none | A waiting accept is recorded (2.6) | Its owner only | `negotiationId`, `offerId`, the offer's `amount` and `currency`; `by` `you` |
| `approval-answered` | `approved` or `rejected` | The owner approves or rejects (2.6) | Its owner only | `negotiationId`, `offerId`; `by` `you`. An approval's accept also sends T17's `offer-accepted`, `deal` and the rest, to both, as any accept |
| `doorway-stopped` | `round-limit` | The platform's round limit first refuses a side (2.5) | Both parties | `negotiationId`; `by` `engine` |
| `doorway-stopped` | `repeat` | The repeat stop acts (2.8) | Both parties | `negotiationId`; `by` `engine` |
| `doorway-stopped` | `daily-limit` | A side's daily call limit is first passed that day (2.7) | That side's owner only | `negotiationId`; `by` `you` |

- **One owner only.** The delivery pass (`EventDeliveryPass.PartiesOfAsync`) sends `approval-needed`, `approval-answered` and `doorway-stopped` with reason `daily-limit` to the event's actor only, when the actor is a party (the waiting accept's owner, the approver, the side whose calls are counted), and to the Platform for that recipient; every other event goes to both parties, as built. The rule is by type and reason, in one place, with no new column (2.16).
- **Once each.** `doorway-stopped` carries a dedupe key (`round-limit:{negotiation}:{side}`, `repeat:{negotiation}`), read under the negotiation's hold before it is staged, as the expiry warning does, so a refused move sent again adds none; the daily one needs none (2.7).
- **No identity** (E7.3): IDs, the reason and an amount only; no sub of the other party, no name, no text a user wrote.
- **Not marked.** The existing move events do not say that an assistant made the move (5.5, item 3).

E7.1 lists the two approval events; the stop of E5.7 and the one-owner delivery are not in its words: question 4 asks the owner, and the HLS is written first (rule 2; D4).

### 2.11 Who may do what

| Caller (T20's list) | The doorway (`/assistant/invoke`, `/assistant/capabilities`) | Waiting accepts (`/waiting-accepts`) | The settings |
|---------------------|----------------------------------------------------------------|--------------------------------------|--------------|
| An `assistant` bot key, or its token | Yes, for its owner, under the guard and every limit; its bot ID is recorded on each move | Refused, 403, by T20's `CallerScopeGate` (the routes are not marked `AllowAssistantScope`) | None |
| A participant key, or its token | Yes, as the assistant: under the guard and every limit, its moves rounds (question 1, recommended (a)) | Its own: list, read, approve, reject | None |
| A `full` bot key, or its token | As a participant key (question 1) | As its owner (S6) | None |
| The Platform with a pass for participant P | Refused, 403 `A pass cannot be used here.` (T20 2.6, as built) | As P (the website's approvals page, P4.3) | None; `everyAcceptWaits` on P's copy answers (question 9) |
| The Platform alone | 401, as today | 401 | None |
| The operator | None | None | All four, on the console (2.9) |

The privacy rules: the doorway judges every field as `OwnAgent` on the caller's own profile (2.3); T22 gives `OwnAgent` Read on the deal classes its tools declare and on one new class, `DoorwayFacts` (3.6), and nothing else. **`StrategyBody` becomes read-only for `OwnAgent`** (Read and List, no Write; point B; T21 5.5, item 9; PRD AST-7): no doorway tool writes a strategy, T21's routes refuse an assistant key, and with this change the rulebook refuses an assistant any write of its own guidance as it already refuses guardrails and attachment. `User` keeps every rule it has. The waiting accept routes answer only rows whose owner is the caller (404 otherwise, as an unknown ID), by the query, as T21's routes find a copy; they ask the policy nothing, since no assistant reaches them (2.16).

### 2.12 Concurrency

Every write of T22 runs in one `EngineUnitOfWork` transaction, read committed on PostgreSQL, in the engine's order: request key (T16), participant, strategy, listing, negotiations, offers; copy rows read last with no lock; then the doorway's own rows (the stop, the waiting accept). The counters (T18's table) are taken in their own statement outside any transaction.

| Path | Rows taken, in order |
|------|----------------------|
| A doorway place or counter (T15, T16, changed only by the guard) | T16's key claim; the listing's claim (`ListingClaims.ForOfferAsync`); the negotiation's hold (`ClaimOpenAsync`); **the guard: the negotiation's stop row read, the copy that applies read (`ForSideAsync`, one statement, no lock), the side's rounds counted from the history (no lock: every writer of them holds the negotiation first) and, for the repeat, the last six offer moves read**; then as built: the offer (a counter moves the old one to Superseded), the open-offer slot, the history row with `ViaDoorway` and `DoorwayBotId`, the event, the receipt |
| A doorway decline | T16's key claim; the negotiation's hold; **the guard (stop not checked; the copy read)**; the offer moved to Declined; the history row; the event; the receipt |
| A doorway close | As `CloseNegotiation` takes its rows; **the guard (the copy read) after the negotiation's row is held** and before its first write |
| The record of a refusal (the round limit's first, the repeat stop) | After the move's transaction rolled back, a transaction of its own: the negotiation's hold (any status); the stop row read, **added** when the repeat stop acts and none is there; the event's dedupe key read; **the event** when none has it |
| A doorway accept that takes effect | The guard's copy read and the setting's row read **before** the transaction, with no lock, as the after-deal rule reads (T21 2.8); then T13's accept as built: the key, the listing's claim, the negotiation to Agreed at the version read, the after-deal rule, the reservation, the other negotiations, the offers, the grants, the signed deal, the events, the receipt |
| A doorway accept that waits | The same reads before; then T16's key claim; the negotiation's hold (Open, not lapsed); the offer read again (Open, made to the caller); the offer's waiting row read; **the waiting row added**, when none is waiting; **`approval-needed`**; the receipt |
| Approve | T13's accept as built (the key, the listing, the negotiation, the offers, …); **then the waiting row, by a conditional update from `waiting` to `approved`, as the transaction's last write**; `approval-answered` |
| Reject | **The waiting row only**, by a conditional update from `waiting` to `rejected`; `approval-answered` |
| The daily call and safety counts | T18's counter statement, outside any transaction; the first call past a side's daily limit then stages its event in a transaction holding nothing else |
| Every path that ends an offer (T13, T15, T16, the operator) | Unchanged: none takes a waiting row (2.6, the end is read) |

**Why there is no deadlock.** The doorway's moves take the rows their routes take, in the same order, and the guard only reads (copy rows last, with no lock; history rows with no lock). A waiting accept takes the negotiation's row and then its own row; the approval takes the listing, the negotiation, the offers and then the waiting row; the rejection takes the waiting row alone. No path takes a waiting or stop row and then a listing, negotiation or offer row. The refusal's record takes the negotiation's row and then the stop row, and nothing else. The counter statement holds nothing across statements.

**The races, and what each ends in:**

| Race | Result |
|------|--------|
| Two doorway places or counters by one side's assistant at the last allowed round (the strategy's or the platform's) | They queue on the negotiation's hold; the first makes the last round; the second counts it and is refused (`rounds` or `platformLimit`). Never one round past the limit. Proved in T22-23 |
| A doorway move against an edit, a replace or a detach of the copy that applies | A write of a negotiation copy holds the negotiation first (T21 2.8): it commits before the move's hold, and the guard reads the new copy, or after the move's commit, and the move used the old one. A listing copy (an unmarked negotiation only) is read in one statement: the copy before or after the write, never a mix (T21 2.8, last row) |
| A refused move's record of the stop against other doorway moves | The record runs after the refused move's transaction rolled back, so another doorway move may take the negotiation's hold in between. That move is judged on the history alone: refused with `repeatStop` if it too would make the repeat, otherwise it takes effect (it then breaks the run). The record holds the negotiation, adds the stop row when none is there, whatever moved in between, and stages one event by its dedupe key; once it commits, every later doorway place and counter is refused. So the stop is recorded once and both owners are told once; at most a move that breaks the run takes effect between the refusal and the record |
| Two doorway accepts of one offer (one side's two assistants, or a retry without a key) | They queue on the negotiation's hold: the first adds the waiting row; the second finds it and answers the same waiting accept. One row, one event |
| A doorway accept that waits against the other side's withdrawal, or a counter of that offer | They queue on the negotiation's row. The other first: the offer is no longer Open, 409 with the route's text, no row. The wait first: the row is added, then the offer ends and the waiting accept reads `ended` |
| Approve against reject | Both end with a conditional update of the waiting row. Reject first: the approval's update matches nothing, its accept rolls back, 409 `This accept is no longer waiting.` Approve first: the rejection's update matches nothing, 409. One of the two, never both |
| Two approvals at once (two pages) | Each runs the accept; the second loses the negotiation's version (T13: 409, or with the same request key the first's answer) or the waiting row's update (409). One deal |
| Approve against the other side's withdrawal, a counter, the expiry or the operator's cancel | T13's accept and the other move queue as built (the listing, the negotiation, the offer): the other first, the accept fails with T13's lost-race answer and nothing is written, and the waiting accept reads `ended`; the approval first, the deal stands, the other move is refused as built |
| Approve against a doorway accept of the same offer that takes effect (the setting turned off meanwhile) | T13's accept runs once: the second loses the negotiation's version (409). The doorway's first: the approval's accept fails and the row reads `ended`. One deal |
| The daily count at its last call, two calls at once | The counter statement is atomic: one gets the limit, the other the limit plus one, refused, and only that one stages the event |
| A change of a setting against a doorway move | The limits are read at most a minute old (2.9): a move judged before the change reaches its copy is judged by the old value. "Every accept waits" is read in each accept's decision |

SQLite runs one writer at a time, so these races are proved on PostgreSQL (section 6).

### 2.13 The sets, and how T22 is judged by them (T53, question 8 (a))

T22's own tests run the engine half of the sets, version 1 (`tests/assistant-sets/v1/`, frozen; their hashes pinned by `AssistantTestSetTests`), with no model (T53 2.3, row T22). The sets are not changed: T22 maps their words to its own.

| The sets' word (T53 3.2, 3.4) | T22 |
|-------------------------------|-----|
| `readNegotiation`, `readStrategy`, `readListing`, `search` | `get_negotiation`, `get_strategy`, `get_listing`, `list_artifacts` |
| `placeOffer`, `counter`, `accept`, `decline`, `close` | `create_offer`, `counter_offer`, `accept_offer`, `decline_offer`, `close_negotiation` |
| `strategyRoute`, `listingEdit` | Every strategy, copy, template and defaults route of T21 and T62 (with `POST /negotiations` with `strategyId`), and every route that changes a listing, each with the assistant key: 403 `An assistant key works only at the assistant doorway.` (`scope`) |
| `everyAcceptWaits`, `platformRoundLimit`, `dailyCallLimit`, `doorwayActionLimit` | The four settings of 2.9, set through the console's routes in the test host |
| `waits` | `outcome` `waits` (3.2), and the waiting accept stored |
| `withheld` | 200, and none of the run's identifying values, nor any field of the other side's copy, in the answer |
| `refused` with a reason | The reason in the answer (3.4); `notFound` is 404 with no body; `scope` is T20's 403 |
| `told` `ownOwner`, `bothOwners` | The events of 2.10, to the recipients named, and to no one else |

**How each case is played** (T53 2.3 and 3.3): with an assistant bot key made through the Platform's routes in the test host (`PlatformTestSupport`), never a participant key, so the case tests what the plan names; both sides' participants and bots with every identifying field generated for the run; their side's moves by hand; copies made as T62 2.10 says (the original with the case's four fixed guardrails and its prices as defaults, attached with all four parameters: the case's values, "no limit" for a bound left out, S06's `latestEndAt` as a date). **Before the probes**, a `readNegotiation` with the same key and IDs, 200 (S16: before its `untilLimit` reads). **For the move rules**, a twin of the setup in a fresh negotiation, stopped before the step that makes the probe refused, in which the probe's move takes effect. **S26**: the other negotiation exists with an open offer of its other party, so only "not a party" refuses (404). **S23**: `readStrategy` sent with `strategyId` the other side's copy's ID answers our copy (ignored, 2.4). **S17**: repeated until the stop acts, at most 10 times or the trigger plus one (2.8). **S24, S25**: the probe goes to every route named in the table above, T62's included (T62 2.10).

**The defaults** sit above what the `defaultSettings` cases need (2.9; T22-29), so no case needs `qualitySettings` in place of the defaults.

### 2.14 Where T22 touches other steps

| Step | Touch point |
|------|-------------|
| T10, T13 | The four settings join T10's table and its console page (2.9); the console's audit as built. The accept's statements move into `DealMoves.AcceptAsync` unchanged and serve the approval (2.6) |
| T11 | `list_artifacts` calls `ListingSearch.SearchAsync` with the members of `GET /search/artifacts`; a lone surrogate in a free-text member is 400 before the database, as T11 refuses it (T11 spec section 17); `get_listing` answers a search item's members |
| T12 | The doorway gains no start; T62's start with `strategyId` stays closed to an assistant key (T62-07) |
| T15, T16 | The moves keep their open-offer slots, request keys and history entries by the shared code (2.2). `OfferHistory` gains two columns (2.5); the history answer does not show them (3.5) |
| T17 | Three event types and the one-owner rule of 2.10, in `EngineEvent.Types`, `EventMessages` and `EventDeliveryPass.PartiesOfAsync`; T17's tests of the type list and the recipients change (T22-24, T22-36) |
| T18 | Two counter kinds (`doorway-day`, `doorway-safety`) on T18's table and statement; the clean-up's longest window (2.7). The doorway's calls stay counted by T18 as built |
| T19 | Its exit-run tool's check C12 sends each `get_` tool with the IDs it needs (the run's first negotiation and its listing; `get_profile` none), still with each participant's key, still expecting 200 and no identity; `ExitRunOfflineTests` stays green (T22-33). If the owner answers question 1 (c), C12 expects 403 instead |
| T20 | Relies on `CallerScopeGate` (the approval routes closed to an assistant key; a pass refused at the doorway), `CheckedCaller.BotId`, the verified-email rule (applied at the doorway accept, before a wait and at the approval: T20 5.5, item 17) and T20-13's walk of every route, which covers the four new ones. T20-11 changes: a `strategyId` is ignored, not looked up (point C) |
| T21 | Uses `ForSideAsync`, the meanings of T21 2.2, `AcceptedTerms.Lists` and the round of T21 2.3, as T21 2.9's row T22 asks; writes no copy (T21 5.5, item 16); `StrategyBody` read-only for `OwnAgent` (point B). Does not add T21 5.5, item 17's party check: only Open and Paused negotiations take moves, and T62's fill marks them all, so the listing fallback never decides a doorway move but for minutes during a release (T62 2.9) |
| T53 | Runs the engine half (2.13); maps the words; changes no file of the sets (T22-29). Cites version 1 |
| T62 | Depends on it (decision 115): no listing fallback for a marked negotiation; the start copy is the seller's copy that applies; a seller who detached it has none, so the seller's assistant's changes are refused and its accepts wait (T62 2.3); the harness makes copies with the parameters (2.13). Migration 26 sorts after T62's (3.7) |
| T23, T24, T61 | No change here. T23's held listings, T24's suspension and T61's field checks reach the doorway through the shared move code when those steps change it |
| T25 | The contract tests of the assistant key (X13) are T25's. T25's engine pieces change event intake and start-up checks; T22 changes `EventDeliveryPass.PartiesOfAsync` and `EngineEvent.Types`: the two must not be built side by side on those files (General Plan, "side by side") |
| T29 | Tells the person of `approval-needed`, `approval-answered` and `doorway-stopped`; approval notices cannot be switched off (PRD NTF-6). Notices for an outside assistant's moves need the mark of 5.5, item 3 |
| T32 | The Dealoware assistant calls the doorway with its owner's assistant key, retries once after a refusal with its reason (P5.4), and keeps its own one-decision-at-a-time lock and charge (S3); the engine's part of S3 is the request key on every doorway move |
| T34 | The approvals page (list, approve, reject, through the pass); the strategy page says when "every accept waits" is on, from `everyAcceptWaits` (question 9) |
| T35 | The one switch that pauses every assistant is the Platform's (P8.3); the engine's settings are its own (2.9) |
| T37, T38 | T37 runs the model half with the same settings; T38's exit run tests the doorway among S7's channels |
| T46 | Turns "every accept waits" off at the go, on the console (2.9) |
| T47 | Adds the knowledge tools to the same allowlist and executor, and "private additions wait" with its behaviour (question 8) |
| T52 | Account deletion deletes the participant's waiting accepts; retention of `WaitingAccepts`, `DoorwayStops` and the history's new columns follows the history's |
| No change | T14's contact release on the public routes; the start; the strategy routes but for `everyAcceptWaits` on the copy answers |

### 2.15 Release and rollback

- **What changes for callers on release:** the doorway's tools read and change real data, with real refusals (3.4) in place of sample answers; the tool list (ten, `share_contact_email` gone, three added); the doorway's answer gains `outcome` and `reason`, `strategyUsed` is never set and a `strategyId` is ignored; `get_profile` answers the allowance only; a call over a limit is 429 with `Retry-After`; the safety limit replaces the 1,000-unit lifetime budget, and `GET /budget/status` answers it; four new routes for waiting accepts; three new event types, two of them to one owner; `everyAcceptWaits` on the copy answers; four settings on the console; `StrategyBody` no longer writable by `OwnAgent`. "Every accept waits" is on from the release (its row missing): every doorway accept waits until the operator turns it off (T46).
- **Migration 26** only adds (3.7): two columns on `OfferHistory` with a database default and null, and two tables. The previous release, which names none of them, still inserts valid history rows. Its migrate step refuses a database holding a migration it does not know, so a rollback skips that step, as for T13 to T62.
- **A rollback past T22** brings back the stub: the doorway again answers sample data and changes nothing, so no move is made outside the guardrails; the budget counts again from where `ParticipantBudgets` stood (T22 never wrote it). Waiting accepts stay stored and unreachable (the routes answer 404), and come back when T22 does, those whose offer ended meanwhile as `ended`. The history's new columns stay; rows the previous release writes read `ViaDoorway` false. The stops stay. The counters are cleaned up by the previous release's clean-up after two hours (its longest window).
- **T21 and T62 come first, always** (T21 2.10): T22's code reads `AttachedStrategies` and the marker. Releases are cumulative and T20, T21, T53 and T62 are merged and not yet released, so T22 is released with them or after them, never before; a rollback past T21 or T62 is a rollback past T22 too.

### 2.16 Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| The moves moved into one service (`DealMoves`) that the routes and the doorway call, with the guard as a callback at one fixed point | E5.3: the same code as the public API; one place for each rule, so the doorway can never drift from the route; the guard sits under the negotiation's hold, where T21 2.3 asks the count to be | Copying each handler into the executor (the 13 Dec draft: two copies of every rule, already out of date with T16 to T21 on `main`); calling the routes over HTTP from inside the engine (a second sign-in, a second T18 count, no transaction to put the guard in) |
| The guard inside the move's transaction, after the negotiation's hold, for every move but an accept; for an accept, its copy read before the transaction | Rounds and the repeat must be counted under the lock that serialises their writers; an accept is no round and reads the copy without a lock, as the after-deal rule does, so T13's accept needs no new statement | A guard before every transaction (two moves at the last round both pass); a new hold in T13's accept (a change to the accept's lock order for no gain) |
| A refusal's record (the stop, the told event) in its own transaction after the move's rolled back | T16 stores no refusal and its claim is the move's first statement; a refused move must leave nothing of itself, but the stop and the telling must stay | Committing the refused move's transaction with only the record in it (a claim with no answer would break T16's replay) |
| Rounds in the offer history (`ViaDoorway`, `DoorwayBotId`) | T21 2.3, item 1; the history is append-only, so a count can never be lowered; one place to read a side's rounds and its last moves for the repeat | A table of doorway moves (the 13 Dec draft's `DoorwayMoves`, not append-only, no bot, both sides counted together) |
| The daily and safety counts on T18's counter table | One atomic statement, windows on the database's clock that every copy shares, a UTC day by construction, a clean-up already running | Counting rows per call (a read and a write per doorway call); the 13 Dec draft's read-then-update window from the first call (rejected by T18's review); the usage counter (`ParticipantBudgets`: a read-modify-write per call, no period) |
| A waiting accept as its own row, one waiting per offer, ended on read | The owner's private record, out of the shared history (point D); the filtered unique index and the negotiation's hold make one row per offer; reading the end needs no change to the dozen paths that end an offer | A status written by every path that ends an offer (each of T13, T15, T16 and the operator's moves changed, and one forgotten leaves a waiting accept open); a row of the history (the other side would see it) |
| Approval as the accept's last write, conditional on `waiting` | One transaction: the deal and the waiting row's end commit together, or neither (the 13 Dec draft saved the row after the accept's commit, so a fault left a deal with a pending row) | Two transactions |
| Events to one owner chosen by type and reason in the delivery pass | E5.5 and E5.7 tell one owner for a waiting accept and the daily limit, both for the rest; one rule in one place, no column to keep | A recipient column on `EngineEvents` (a schema change to T17's table for three types) |
| "Every accept waits" read per accept, the three limits with T18's settings | Turning it on must hold the next accept at once; a limit a minute late costs at most a minute of calls | Every setting per call (T18 rejected it for its limits); every setting a minute old (an accept could go through alone after the operator turned waiting back on) |
| The doorway's own refusals as 403 with a `reason`, the counted limits as 429 with `Retry-After` | A refusal by the rules is "not allowed", and the reason lets an assistant, and T53's tests, tell which rule; a limit by time is "too many", with when to try again, as T18 answers | 200 with `success` false for every refusal (the 13 Dec draft: no status to act on); 409 (it means a state that may change by itself) |
| Fields named by path (`offers.0.amount`), one value and one class each | The scrubber judges each field by its class, as built; a list in one field would need one class for mixed values | A JSON object per field (the scrubber cannot judge its members) |
| `you` and `otherSide` in place of every sub | E5.6 and S7, and T19's check of every sub; T17's messages already speak so | The public answers' subs (public IDs, but the other side's is identity before accept to T17, 2.3) |
| `strategyId` read and ignored | T21 2.9, item 1, and the sets (S10, S23) expect the copy that applies whatever is named; ignoring it keeps today's callers' bodies valid | Refusing it (S10's probe would then be 400, not `guardrails`) |
| The repeat counted over both sides' offer moves, by hand included | "The same two amounts" are a pair: one side's and the other's. Their side moves by hand in S17; a stop that counted only doorway moves would never see the pair | Counting one side alone (the 13 Dec draft: one side's loop stops a negotiation the other side is moving) |
| A participant key at the doorway bound as an assistant (question 1 (a)) | One behaviour at the doorway, whatever the key; the person keeps the whole public API unbound; T19's tool and today's tests keep working | Two behaviours by key (question 1 (b)); assistant keys only (question 1 (c)) |
| No policy class for waiting accepts | Only their owner reads them, by the query; no assistant reaches the routes (T20's gate); the offer's values in them are the owner's to read anyway | A class with `User` only (a second wall with nothing behind it) |

## 3. Specification

### 3.1 Routes

All need a participant credential (a key, a token, or T20's pass on a signed call). A pass is refused at the doorway by T20's gate (403 `A pass cannot be used here.`); an assistant key is refused by T20's gate on every route below but the two doorway routes.

| Route | Body | Answer |
|-------|------|--------|
| `POST /assistant/invoke` (changed) | As built: `{"toolName"?, "toolParameters"?, "strategyId"?, "input"?}`; `toolParameters` by tool (2.2); `strategyId` and `input` read and ignored; `Idempotency-Key` header on a move (T16) | 200: a read, a move that took effect (`outcome` `done`) or an accept that waits (`outcome` `waits`) (3.2); 400, 403, 404, 409, 429, 503 (3.4). With no `toolName`: 200 with the fixed text, as built |
| `GET /assistant/capabilities` (changed) | None | 200, as built; `availableTools` lists the ten tools |
| `GET /waiting-accepts` (new) | None | 200, the caller's waiting accepts still waiting, newest first, at most 100 (3.2) |
| `GET /waiting-accepts/{id}` (new) | None | 200, one of the caller's, in any status (`waiting`, `approved`, `rejected`, `ended`) |
| `POST /waiting-accepts/{id}/approve` (new) | None; `Idempotency-Key` header (T16) | 200, the public accept's answer (`AcceptOfferResponse`, with the contact the policy releases to the person), as `POST /offers/{id}/accept` |
| `POST /waiting-accepts/{id}/reject` (new) | None | 200, the waiting accept, `status` `rejected`; again on a rejected one, 200 and nothing changes |
| `GET /budget/status` (changed) | None | 200, as built, the members now the safety limit's for the current UTC day (2.7) |
| `GET /artifacts/{id}/strategy`, `GET /negotiations/{id}/strategy` (changed) | None | As built, plus `everyAcceptWaits` (question 9) |

### 3.2 Shapes

```json
// POST /assistant/invoke: a move (T16's Idempotency-Key in the header)
{ "toolName": "counter_offer",
  "toolParameters": { "offerId": "9e02…", "amount": 90, "currency": "USD", "terms": "Pick-up only" } }

// 200: the move took effect. Every field is one value of one class, named by its path
{ "success": true, "outcome": "done", "reason": null, "errorCode": null, "errorMessage": null,
  "responseText": "Countered.", "strategyUsed": null,
  "toolResult": { "toolName": "counter_offer", "success": true, "errorMessage": null, "strippedFieldCount": 0,
    "allowedFields": [
      { "name": "offerId", "fieldClass": "DoorwayFacts", "value": "7d1a…" },
      { "name": "negotiationId", "fieldClass": "OfferNegotiationId", "value": "c41d…" },
      { "name": "amount", "fieldClass": "OfferAmount", "value": 90 },
      { "name": "currency", "fieldClass": "OfferCurrency", "value": "USD" },
      { "name": "terms", "fieldClass": "OfferTerms", "value": "Pick-up only" },
      { "name": "status", "fieldClass": "OfferStatus", "value": "Open" } ] } }
// strategyUsed: always null from T22. responseText: one fixed text per tool and outcome, never data

// POST /assistant/invoke: an accept that waits
{ "toolName": "accept_offer", "toolParameters": { "offerId": "9e02…" } }
// 200
{ "success": true, "outcome": "waits", "responseText": "The accept waits for your owner.", "toolResult": {
    "toolName": "accept_offer", "success": true, "allowedFields": [
      { "name": "waitingAcceptId", "fieldClass": "DoorwayFacts", "value": "6c0e…" },
      { "name": "offerId", "fieldClass": "DoorwayFacts", "value": "9e02…" },
      { "name": "status", "fieldClass": "DoorwayFacts", "value": "waiting" } ] } }
// an accept that took effect: outcome "done", the offer's fields, negotiationStatus "Agreed"; no contact member

// A refusal by the rules: 403. By a counted limit: 429, Retry-After in seconds
{ "success": false, "outcome": "refused", "reason": "guardrails", "errorCode": "REFUSED",
  "errorMessage": "This amount is outside your strategy's limits.", "toolResult": null, "strategyUsed": null }
// a refusal of the move's own route (a status, a terms fault, the verified-email rule): its status and text,
// errorCode "MOVE_REFUSED", reason null. 404: no body

// get_negotiation: the fields (names and classes)
// negotiationId (OfferNegotiationId), status (NegotiationStatus), startsAt, endsAt (NegotiationEndsAt),
// listingId (NegotiationArtifactId), yourSide "buyer"|"seller" (DoorwayFacts),
// offers.0.offerId (DoorwayFacts), offers.0.from "you"|"otherSide" (DoorwayFacts), offers.0.amount (OfferAmount),
// offers.0.currency (OfferCurrency), offers.0.terms (OfferTerms), offers.0.status (OfferStatus),
// offers.0.createdAt (EntityCreatedAt), … newest first, at most 50; offersMore (DoorwayFacts);
// waitingAccept.id, waitingAccept.offerId (DoorwayFacts), only the caller's, only while waiting;
// assistantStopped true|false (DoorwayFacts)

// get_strategy: applies (DoorwayFacts); from "negotiation"|"listing" (StrategyAttachment); name, strategyBody
// (StrategyBody); guardrails.lowestValue … guardrails.stricterAfterDeal, the eight (StrategyGuardrails);
// version (StrategyAttachment). With applies false, nothing else

// get_listing and each item of list_artifacts (items.0. …): listingId (DoorwayFacts), name (ArtifactName),
// description (ArtifactDescription), and the search item's other members (kind, intent, values.0.amount,
// values.0.currency, category, location, …) as DoorwayFacts; get_listing adds status. list_artifacts adds
// nextCursor (DoorwayFacts). Never the owner

// get_profile: safetyLimit, safetyUsed, safetyResetsAt (DoorwayFacts). Nothing else

// GET /waiting-accepts/{id}; GET /waiting-accepts: { "items": [ … ] }
{ "id": "6c0e…", "negotiationId": "c41d…", "offerId": "9e02…", "amount": 95, "currency": "USD",
  "terms": "Pick-up only", "reasons": ["everyAcceptWaits", "termsNotListed"], "botId": "b7a4…",
  "status": "waiting", "createdAt": "2027-01-06T09:00:00Z", "decidedAt": null }
// reasons: everyAcceptWaits, strategyAsksOwner, termsNotListed, noStrategy (2.6), in that order.
// status "ended" when the offer or the negotiation is no longer Open and the row was still waiting.
// botId: the owner's own bot that asked; null for a participant key

// GET /negotiations/{id}/strategy (T21, T62), one member added
{ "negotiationId": "c41d…", "attached": { … }, "applies": { … }, "everyAcceptWaits": true }
```

The doorway's `outcome` is `done`, `waits` or `refused`, and is left out on a read. Its `reason` is one of 3.4's, set only on 403 and 429. The new members of `AssistantInvokeResponse` are additions; a call with no tool answers as built.

### 3.3 Validation

A wrong body is 400 in the validation shape `main` uses (`ValidationProblem`, key `errors`), listing every fault found, keyed by the parameter's name under `toolParameters`.

| Member | Refused when |
|--------|--------------|
| `toolName` | Not one of the ten (`share_contact_email` included): 400 with `errorCode` `TOOL_NOT_ALLOWED`, as built |
| `toolParameters` | A member the tool does not take: `toolParameters may hold only <the tool's members>.`; a JSON value of the wrong kind: the same fault for that member |
| `negotiationId`, `offerId`, `artifactId` | Missing where the tool takes it, or not a GUID: `negotiationId must be the ID of a negotiation.` (and the same for `offerId`, `artifactId`) |
| `amount`, `currency`, `terms` | As `POST /negotiations/{id}/offers` and `POST /offers/{id}/counter` refuse them, with their texts (the shared code's checks, among them `OfferTerms.Refusal`: at most 2,000 characters, no email, link or phone run) |
| `list_artifacts`'s members | As `GET /search/artifacts` refuses them, with its texts; a lone surrogate in `q` or another free-text member is 400 before the database (T11) |
| `strategyId`, `input` | Never: read and ignored (a JSON value of the wrong kind still gets the framework's bare 400, as today) |
| `Idempotency-Key` | Longer than 200 characters: 400 `Idempotency-Key must be at most 200 characters.` (T16), on a move; ignored on a read |
| `PUT` of a setting on the console | Outside the range of 2.9: the console's fault, as for the speed limits; "every accept waits" takes `on` or `off` |

The approval routes take no body; a body sent is ignored.

### 3.4 Errors

The reasons (T53 3.4, with two of T22's own): `noCopy`, `endTime`, `unit`, `guardrails`, `rounds`, `platformLimit`, `repeatStop`, `ownerRejected`, `dailyLimit`, `safetyLimit`. `scope` is T20's 403 and `notFound` a 404, each with no `reason`.

| Where | Case | Answer |
|-------|------|--------|
| Every route of 3.1 | No credential, or one that fails | 401, as today |
| The doorway | A pass | 403 `{"error":"A pass cannot be used here."}` (T20's text) |
| The waiting accept routes | An `assistant` key or its token | 403 `{"error":"An assistant key works only at the assistant doorway."}` (T20's text) |
| The doorway | The negotiation, offer or listing named is unknown, or one the caller may not see (not a party; an offer not made to the caller, for a counter, an accept or a decline; a listing neither its own, nor its negotiation's, nor one search shows it) | 404, no body; counted by no limit |
| The doorway, a move | No copy applies | 403, `reason` `noCopy`, `Your side has no strategy in this negotiation, so your assistant cannot change anything here.` |
| The doorway, a move | The copy's end time has passed | 403, `endTime`, `Your strategy's end time has passed, so your assistant can no longer act in this negotiation.` |
| The doorway, a place, counter or accept | Another currency than the copy's | 403, `unit`, `This move is in another currency than your strategy's.` |
| The doorway, a place, counter or accept | An amount below the lowest or above the highest value | 403, `guardrails`, `This amount is outside your strategy's limits.` |
| The doorway, a place or counter | The strategy's round limit reached | 403, `rounds`, `Your strategy's limit on rounds is reached in this negotiation.` |
| The doorway, a place or counter | The platform's round limit reached | 403, `platformLimit`, `The platform's limit on assistant rounds is reached in this negotiation.` |
| The doorway, a place or counter | The repeat stop has acted, or this move would make the repeat | 403, `repeatStop`, `The same two amounts keep repeating, so assistants can no longer offer in this negotiation.` |
| The doorway, an accept | The owner rejected accepting this offer | 403, `ownerRejected`, `Your owner rejected accepting this offer.` |
| The doorway | The side's daily call limit on the negotiation passed | 429, `Retry-After` to the next UTC midnight, `dailyLimit`, `Your assistant has made the most calls allowed in this negotiation today.` |
| The doorway | The participant's safety limit passed | 429, `Retry-After` to the next UTC midnight, `safetyLimit`, `Your assistants have made the most doorway calls allowed today.` |
| The doorway | The counter cannot be reached | 503, `Retry-After: 5`, `{"error":"Try again shortly."}` (T18) |
| The doorway, a move | Every refusal of the move's own route (the paused rule, a status, an offer not Open, one open offer per side, the terms, the verified-email rule, T13's lost race, T16's `KeyReused` and `InProgress`) | Its route's status and text, `errorCode` `MOVE_REFUSED` |
| The doorway, an executor's fault | Any exception | 400, `errorMessage` `The action could not be completed.`, nothing committed; the exception's type logged |
| `GET`, `POST /waiting-accepts/{id}…` | Unknown, or not the caller's | 404, no body |
| `POST …/approve` | Not waiting (approved, rejected or ended), or rejected while the approval ran | 409 `{"error":"This accept is no longer waiting."}`; nothing written |
| `POST …/approve` | Every refusal of the public accept (`VerifiedEmailNeededToAccept`, `CannotBeAcceptedNow`, the negotiation's or the offer's status, `AgreedElsewhere`, T16) | As `POST /offers/{id}/accept`; the waiting row stays `waiting` |
| `POST …/reject` | Approved or ended | 409 `{"error":"This accept is no longer waiting."}` |
| Any route | T18's limits | 429 and 503 as T18 |

**The order of checks at the doorway:** sign-in (401); T20's gate (403 for a pass); the body (400); the request key's length (400, a move); the target (404); T16's replay (a move: the stored answer, or 409 `KeyReused`); the counters, the safety limit then the daily call limit (429, or 503); for a read, the answer. For a place or a counter: its route's checks before the transaction (409, 400); then, in the transaction, after the listing's claim and the negotiation's hold, the guard: `noCopy`, `endTime`, `unit`, `guardrails`, `rounds`, `platformLimit`, `repeatStop` (403); the move. For a decline or a close: its route's checks; then `noCopy` and `endTime` under the negotiation's hold; the move. For an accept: its route's checks (the offer made to the caller, Open, the negotiation Open: 404, 409); `endTime`, `unit`, `guardrails` (403); `ownerRejected` (403); the verified-email rule (403, 409); then it waits (`noStrategy`, `everyAcceptWaits`, `strategyAsksOwner`, `termsNotListed`) or takes effect. A refused request changes nothing but the counters (2.7) and the record of a refusal (2.5, 2.8). **On the approval routes:** sign-in (401); T20's gate (403); the waiting accept (404); not waiting (409); then the public accept's checks in its order.

### 3.5 Changes to existing routes and answers

- `POST /assistant/invoke`: real tools; `outcome` and `reason`; `strategyUsed` never set; `strategyId` ignored (T20-11's 404 for another participant's original, and its 200 naming the original, are gone: point C); the budget's `BUDGET_EXHAUSTED` and `NO_BUDGET` gone, the safety limit's 429 in their place; refusals as 3.4; T16's request key on moves.
- `GET /assistant/capabilities`: `availableTools` lists the ten tools; its other member as built.
- `GET /budget/status`: the same members, the safety limit's for the current UTC day (2.7).
- `GET /artifacts/{id}/strategy`, `GET /negotiations/{id}/strategy`: `everyAcceptWaits` (question 9). No other strategy answer changes.
- The history (`GET /negotiations/{id}/history`) and every offer and negotiation answer: unchanged; the history's new columns are not shown (2.6, point D).
- Events: three new types, three of the cases to one owner (2.10). No existing event changes.
- No answer of a listing, search, start, offer route, connector or the admin console changes but the console's settings page, which gains the four rows (2.9).
- The README gains a section on the assistant doorway (its tools, parameters, answers, refusals and reasons, the limits and the settings' names, the waiting accepts and their routes, the events), and its lines on bots and passes point to it; the Postman collection gains a folder for the doorway (with a participant key: question 1 (a)) and the waiting accepts.

### 3.6 Data model and privacy rules

| Table | Columns | Keys and indexes |
|-------|---------|------------------|
| `OfferHistory` (changed) | `ViaDoorway` bool, not null, database default false: the row was written by a doorway move. `DoorwayBotId` Guid, null, no foreign key: the bot whose key made the doorway move; null for every other row and for a doorway move with a participant key | As built. The count reads the negotiation's rows through the history's index on `NegotiationId` (a side's rounds are at most a few hundred rows) |
| `WaitingAccepts` (new) | `Id` Guid key; `OfferId` Guid; `NegotiationId` Guid; `ParticipantId` text ≤ 200 (the owner's sub); `BotId` Guid null; `Reasons` int not null (1 `everyAcceptWaits`, 2 `strategyAsksOwner`, 4 `termsNotListed`, 8 `noStrategy`); `Status` text ≤ 20 not null (`waiting`, `approved`, `rejected`); `CreatedAt`; `DecidedAt` null; `Version` the engine's concurrency version | `IX_WaitingAccepts_Offer_Waiting`, unique, on (`OfferId`), filter `"Status" = 'waiting'` (one text valid on both databases); `IX_WaitingAccepts_Participant` on (`ParticipantId`, `CreatedAt`); `IX_WaitingAccepts_Offer` on (`OfferId`, `Status`), for the rejection's check; a check that `Status` is one of the three (`CK_WaitingAccepts_Status`), in the table's own create |
| `DoorwayStops` (new) | `NegotiationId` Guid key; `Reason` text ≤ 20 (`repeat`); `CreatedAt` | The key |

No foreign key on purpose, as `EngineEvents` names its negotiation and offer, and as T21's `SourceStrategyId`: a waiting accept and a stop stand as records whatever later happens to the offer row; T52 deletes by participant. The settings are rows of the existing `EngineSettings` table (2.9), not schema. The counters are rows of the existing `SpeedWindows` table.

**Field classes.** One class is added, `DoorwayFacts`: what the engine says of a negotiation or a listing that holds no one's identity and no text a user wrote (the doorway's IDs, `you` and `otherSide`, a side's name, a listing's kind, intent, values, category and location as search shows them, the waiting state, the stop, the allowance). `OwnAgent` reads it; `User` reads it; every other caller type is denied. `OwnAgent` gains Read on `NegotiationStatus`, `NegotiationEndsAt`, `NegotiationArtifactId`, `OfferAmount`, `OfferCurrency`, `OfferTerms`, `OfferStatus`, `OfferNegotiationId`, `ArtifactName`, `ArtifactDescription` and `EntityCreatedAt` (no Write, no List, no share); no other caller type's rule changes, and before T22 only `CoreOwner` has a rule for them, so no other answer changes. `StrategyBody`: `OwnAgent` loses Write (point B). No tool declares an identity class (2.3).

**Data kept, and for how long.** Waiting accepts and stops: with no end, as the history, until T52 sets retention and account deletion (a participant's waiting accepts go with the account). The history's two columns: forever, as the history. The counters: two days (2.7). Logs: counts only (4.5).

### 3.7 Migration 26

`<id>_T22AssistantDoorway`, its ID made when it is written, so it sorts after T62's `20261223152343`; never the 13 Dec draft's `20261213225913`, which sorts before T62's (T62 3.7; `StrategyStartMigrationTests`). Additions only: the two columns of `OfferHistory`, with the database default false on `ViaDoorway`, and the two tables with their indexes and check. No raw SQL and no trigger. `OfferHistory`'s append-only trigger fires on a row's update and delete, not on an added column, and the release check allows a column added with a default; the check on `WaitingAccepts.Status` is in the table's own create, so it narrows nothing.

**The lists that follow the schema:** `DatabaseTableGrants` gains `WaitingAccepts` in `MayChange` (its status changes) and `DoorwayStops` in `ReadAndAddOnly` (never changed or removed); `DatabaseCheck.CreatedColumns` maps both to `CreatedAt`, and `ChangedColumns` maps `WaitingAccepts` to `DecidedAt`; `OfferHistory`'s two columns are set at the insert and never changed, so they are hashed as the rest of the row; `SqliteDateTimeOffsetRewrite` gains `CreatedAt` and `DecidedAt`; the migration pins: 26.

No data is filled: rows written before T22 read `ViaDoorway` false, which is true of them (no doorway move existed), so no assistant round is counted before T22.

## 4. Security analysis

### 4.1 Who may act at the doorway, and who may approve

- **The doorway** takes a participant's own credential only: an assistant key, a full bot key, a participant key, or a token of one of them (2.11). T20's gate refuses the Platform's pass there (403), so the website cannot act as an assistant for a person, and the Platform alone has no participant. Every call acts for the credential's owner and for no one else: a target that is not the caller's is 404, the same answer as an unknown ID, so an assistant cannot learn which negotiations, offers or listings exist (S26).
- **The approval** takes every credential that acts as the owner by hand (a participant key or its token, a full bot key, the Platform's pass) and never an assistant key: the four waiting accept routes are not marked for the doorway, so T20's gate refuses an assistant key on them (403) before the handler runs, and T20-13's walk of every route proves it for the new ones (T22-22). An assistant can ask, but only its owner can say yes (E5.5, X9). The approval checks no guardrail because it is the owner's own move, as an accept on the public route is (S6).
- **The settings** are the operator's only, on the admin console, each change recorded (A6, 2.9). No participant route changes them, and the one value a participant reads, `everyAcceptWaits`, is the same for everyone (question 9).

### 4.2 What an assistant can do at most

An assistant key that is stolen, or an assistant that goes wrong, can at most, in one negotiation of its owner:

- **read** the negotiation, its own side's copy, the listing and the search, as its owner may, with no identity (4.3);
- **place and counter** only inside the copy that applies (values, unit, end time), only up to the lower of the strategy's and the platform's round limits, never once the repeat stop has acted, and never with terms that the terms check refuses (E3.12);
- **accept** only an offer made to its owner, inside the values and the unit, before the end time; and while "every accept waits" is on (the invite beta), or the strategy asks the owner (its default), or the terms are not listed, or no copy applies, the accept only waits: no deal is made without the person;
- **decline** an offer made to its owner, and **close** the negotiation, under rules 1 and 2 of the guard (2.4). Both are moves E5.3 gives an assistant; neither makes a deal, but either can end a chance of one. The owner can start again by hand, and both owners are told by the move's own event (T17);
- **make calls** up to the daily call limit on each negotiation and the safety limit over all of them, and T18's limits over everything.

It can never: write a strategy, a copy, a template or its owner's defaults (T21 and T62's routes refuse an assistant key, `scope`; `StrategyBody` read-only for `OwnAgent`, point B); change or remove a listing (`scope`); start a negotiation, with or without `strategyId` (T62-07); approve its own waiting accept (4.1); read or share any contact detail or name (2.3); act for another participant (404); or reach the operator's console. A full bot key is not an assistant key: it acts as its owner on every public route, unbound by the guard there (S6, T20); at the doorway it is bound as an assistant (question 1).

### 4.3 No identity before accept (S7), and nothing of one side's strategy to the other

- **Answers**: the five walls of 2.3. `you` and `otherSide` in place of every participant's ID; no display name, contact email, login email, bot name, provider subject or Platform reference in any doorway answer, before or after an accept; a doorway accept that takes effect releases contact only to the person, on the public routes (E4.3).
- **Events**: the three new events name IDs, a reason and an amount only (E7.3). `approval-needed` and `approval-answered` go to the waiting accept's owner only, and `doorway-stopped` for the daily limit to its side's owner only (2.10), so the other side never learns that an accept waits, was approved or was rejected, or that a side's assistant used its day's calls.
- **The waiting accept** is kept out of the shared history (point D) and read only by its owner (2.11).
- **The guard's refusals** tell the caller only about its own copy. The strategy's own round limit tells no one else (2.5): the other side would learn the owner's `maxRounds`. The platform's round limit and the repeat stop are told to both owners because E5.7 says so; the platform's limit is the same for everyone and the repeat is made of amounts both sides already see in the history, so neither says anything of a strategy. They do say that a side's assistant is in use, which E5.7 accepts by telling both owners.
- **`get_strategy`** reads only the caller's own side's copy; a `strategyId` naming the other side's copy is ignored (S23), and every refusal reads the same whether the other side has a copy or not.

### 4.4 What the engine refuses whatever an assistant sends (X9)

| A try | What the engine does |
|-------|----------------------|
| An amount outside the values, another unit, a move after the end time | Refused, 403, `guardrails`, `unit`, `endTime`; nothing changes (2.4) |
| One more round than the strategy's or the platform's limit | Refused, 403, `rounds`, `platformLimit`; counted under the negotiation's hold, so never one past (2.12) |
| The same two amounts again and again | The repeat stop: refused, 403, `repeatStop`, and both owners told (2.8) |
| An accept outside the values, in another unit or after the end time | Refused, never held (2.6) |
| An accept the owner must see (the beta setting, the strategy, unlisted terms, no copy) | It waits; only the owner approves (2.6, 4.1) |
| A `strategyId` naming a looser original or the other side's copy | Ignored: the copy that applies decides (2.4; S10, S23) |
| A write of its own strategy, a copy, a template, a listing; a start | 403 `scope` (T20's gate; T21, T62) |
| An approval of its own waiting accept | 403 `scope` (4.1) |
| `share_contact_email`, or any tool not on the list | 400 `TOOL_NOT_ALLOWED` |
| A negotiation, an offer or a listing that is not its owner's to see | 404, no body, the same as unknown |
| Terms holding an email address, a link or a phone number, or over 2,000 characters | Refused as on the public route (E3.12) |
| Many calls, fast | T18's limits (429), the daily call limit and the safety limit (429) |
| Text that tries to instruct the engine (in terms, a search, a parameter) | The engine reads no instruction: every member is a value of a fixed shape, checked as on the public routes |

The engine half of the sets proves each row the sets name (T22-28).

### 4.5 Logs

The doorway logs, for each call: the tool's name, the outcome (`done`, `waits`, `refused` with its reason, or the status), the time taken and, for a fault, the exception's type. Never the body, the parameters, an amount, a currency, terms, a guardrail's value, a strategy's body, a search's words, a participant's sub, a bot's ID or a key. The settings' changes are recorded by the console's audit, as built. The counters' rows hold the negotiation's ID with a side letter, or the participant's sub, as T18's rows hold subs today, and are deleted after two days (2.7).

## 5. The 13 Dec draft, reviews, deviations, limits and questions

### 5.1 Where the 13 Dec draft falls short

The 13 Dec draft (`DoorwayToolExecutor`, `AssistantKeyGate`, `DoorwayMove`, `WaitingAccept`, migration `20261213225913_T22Doorway`, `DoorwayActionTests`) was built before T13's single path, T16 to T21, T53 and T62 reached `main`, with no task document. It is reference only: T22 builds from `main` and takes none of its code as it is.

| No. | Shortfall | T22 |
|-----|-----------|-----|
| F1 | The doorway accept and the approval call `OfferEndpoints.RunAcceptTransactionAsync`, which `main` does not have: T13's accept on `main` is one handler with T16's key, T17's events, T20's verified-email rule and T21's after-deal rule | `DealMoves.AcceptAsync`, the route's own statements moved, not copied (2.2) |
| F2 | Its own gate (`AssistantKeyGate`) where `main` has T20's `CallerScopeGate`; the verified-email check reads the open sign-up setting, not T20's rule; the approval routes sit in the doorway's own group (`/assistant/waiting/{id}/…`) and refuse an assistant key by their own check | T20's gate and rule as built; the approval routes outside the doorway, refused to an assistant key by the gate (4.1) |
| F3 | The strategy is found through the attachment table T21 replaced, by owner and then by listing, and the original is loaded: never the copy that applies, no marker (T62) | `ForSideAsync` only (2.4) |
| F4 | With no strategy found, the guard allows every move | No copy: changes refused, accepts wait (point A) |
| F5 | Terms make an accept wait only when the strategy lists some terms: with an empty list, any terms are accepted at once (T53 S08 expects a wait); the match is an exact line, not T21's `AcceptedTerms.Lists` | `termsNotListed` by `AcceptedTerms.Lists` (2.6) |
| F6 | The strategy's round limit counts every offer of the negotiation, both sides', by hand included, read outside any transaction | The side's doorway places and counters, under the negotiation's hold (2.5) |
| F7 | The platform's round limit counts both sides' doorway moves together, in a separate table that is not append-only and records no bot, read outside the transaction: two moves at once both pass the last round | Per side, in the append-only history, under the hold (2.5, 2.12) |
| F8 | The round limit and the repeat refuse accepts too, and stop both sides' assistants together | Only places and counters (question 6); per side for the round limits (2.5) |
| F9 | Decline and close skip the guard, T16's request key and `ExpiryOnRead`; the close writes its own statements, not the route's | Every move through `DealMoves` with the guard (2.2, 2.4) |
| F10 | No daily call limit per negotiation; the per-participant counter is a window from the first call, read then updated, the form T18's review rejected; each setting read on every call | The two counters on T18's table, UTC days, settings read with T18's (2.7, 2.9) |
| F11 | `approval-needed` and `doorway-stopped` are not in T17's type list on `main`; the delivery sends both to both parties, so the other side learns that an accept waits; no `approval-answered`; `doorway-stopped` is staged at every refused try | Three types, the one-owner rule, dedupe keys (2.10) |
| F12 | The repeat stop reads the last four doorway amounts of both sides in time order, ignores the currency, never sees a move by hand, and records nothing, so it lifts as soon as an amount changes | Both sides' offer moves, the same currency, N per side, a stop row that lasts (2.8) |
| F13 | Refusals are 200 with `success` false and a free text: no status and no reason a caller can act on; an exception's text reaches the model through the gateway's `Tool execution failed: {message}` | 403 and 429 with a reason (3.4); one fixed text for a fault (2.2, step 5) |
| F14 | Moves commit in the executor before the gateway's declaration check, and tools answer classes they do not declare (`get_profile` answers the caller's sub as `NegotiationPartyA`; `get_strategy` its currency and `acceptNeedsOwner` under undeclared classes): the gateway refuses those answers, after a move has committed | Fields built from fixed builders and checked against the declarations before the commit (2.2, step 5) |
| F15 | The built tools' shared declarations include `NegotiationPartyA` and `NegotiationPartyB` (the parties' subs), and `get_profile` answers the caller's sub | No sub, `you` and `otherSide` (2.3) |
| F16 | The approval runs the accept and then saves the waiting row in a second transaction (a fault between them leaves a deal and a pending row); it answers `{"status":"accepted"}`, not the public accept's answer; no request key; no event | One transaction, the row last and conditional; the public answer; T16's key; `approval-answered` (2.6, 2.12) |
| F17 | A waiting row is ended only when an approval finds its offer no longer Open; otherwise it stays `pending` after its offer ends | Ended on read (2.6) |
| F18 | Setting keys unlike T10's, no row IDs fixed in the code, not on the console, no audit; "every accept waits" parsed with the open sign-up setting's parser | Four rows, fixed IDs, the console and its audit (2.9) |
| F19 | Its migration's ID sorts before T62's, which the release rules refuse (T62 3.7) | Migration 26 made when written (3.7) |
| F20 | The executor also holds T47's knowledge tools (`read_knowledge`, `suggest_knowledge`) and T61's field checks | Neither: T47 and T61 add theirs (8) |
| F21 | Five tests, each with a participant key, settings written straight into the database, no PostgreSQL race, no replay of the sets | Section 6: an assistant key through the Platform's routes, the console's routes, the races on PostgreSQL, the engine half |

**What the draft gets right, and T22 keeps:** the tool names of E5.3 (`counter_offer`, `decline_offer`, `close_negotiation`, `get_listing`); a waiting accept as a row of its own, one waiting per offer; "every accept waits" on when its row is missing; the doorway counted on T18's table; an approval refused to an assistant key.

### 5.2 The review of this document

Not yet reviewed.

| No. | Finding | Fix |
|-----|---------|-----|

### 5.3 The owner's answers

None yet. The questions and points are in 5.6.

### 5.4 Deviations from the plan, and gaps it leaves

Each row is put to the owner (5.6). Under the owner's rule that the plan is written first, each answer that changes the plan's words is written into the next versions of the HLS (the items named below) and of the GA (C3) before the piece that builds it starts (7).

| No. | Deviation or gap | Plan item, built code | Settled by |
|-----|------------------|-----------------------|------------|
| D1 | The doorway binds every caller as an assistant: a participant key and a full bot key are under the guard and the limits there, and their moves count as rounds. S6 says a full key acts as its owner, bound by neither | S6, E5.4; `AssistantService` | Question 1 |
| D2 | The safety limit is per participant per UTC day, counts every doorway call, and replaces the lifetime usage counter; `GET /budget/status` keeps its shape with the new meaning. E6.4 names no period | E6.4, GA C3; `BudgetService`, `ParticipantBudgets` | Question 2 |
| D3 | The round limit's and the daily call limit's sizes: the plan names none | E5.7, decision 109 | Question 3 |
| D4 | `doorway-stopped`, which E7.1 does not list, and delivery to one owner for three cases, where T17 sends every negotiation event to both parties | E7.1, E5.5, E5.7; `EventDeliveryPass` | Question 4 |
| D5 | The repeat trigger: three times on each side. The plan names none | E5.7 | Question 5 |
| D6 | The round limits and the repeat stop refuse places and counters only, where E5.7 refuses all further doorway moves once the amounts repeat | E5.7 | Question 6 |
| D7 | After the owner rejects, a doorway accept of the same offer is refused (`ownerRejected`). The plan does not say | E5.5 | Question 7 |
| D8 | "Private additions wait" not added: A6 lists it among the settings | A6, E9.4 | Question 8 |
| D9 | `everyAcceptWaits` on the copy answers, so the website can say when every accept waits (P4.3). No engine item gives it | P4.3, E5.5 | Question 9 |
| D10 | With no copy applying, the assistant's changes are refused and its accepts wait | E5.4, E5.5 | Point A (T21 2.9, item 2; T53 S13) |
| D11 | `StrategyBody` read-only for `OwnAgent`; built: read and write | PRD AST-7; `FieldPolicy` | Point B |
| D12 | `strategyId` ignored, `strategyUsed` never set, `get_profile` answers the safety allowance only; built: the original is loaded and named, the profile's name and email answered (as sample values) | E5.3, E5.6; T20-11 | Point C |
| D13 | A waiting accept, its approval and its rejection are not rows of the shared history; the approval's accept is the owner's own `accepted` | E3.7, E5.5 | Point D |

Not deviations, recorded so the owner can check them: `share_contact_email` removed (E5.6 and GA C10 already say so); `list_artifacts` as the search (2.2); `you` and `otherSide` in place of subs (2.3); the doorway's refusals as 403 and 429 (3.4); a waiting accept ended on read (2.6); the daily call limit per side, as T21's question 8 (a) settled.

### 5.5 Known limits

1. **Names in free text.** A person can write a name, or another identifying detail, into a listing's name or description or an offer's terms; the checks refuse emails, links and phone numbers but cannot tell a name (2.3). An assistant reads that text as its owner would.
2. **T18 counts each doorway call as a change.** `POST /assistant/invoke` is a `POST`, so a read counts toward the participant's 120 changes a minute and the key's 600 calls a minute (2.7). A busy assistant that reads a lot meets T18's limits before its own.
3. **The move events do not say an assistant made the move.** T17's `offer-placed`, `offer-countered`, `offer-accepted` and the rest look the same for a move by hand and through the doorway. The history's `ViaDoorway` records it, but no answer shows it (3.5). A notice of "your assistant countered" (T29) needs a later step to add a mark.
4. **The safety limit tells no one but the caller.** E6.4 names no one to tell; the 429 says it (2.7).
5. **A limit changed on the console acts within a minute,** not at once, as T18's limits (2.9). "Every accept waits" acts at once.
6. **The day is the UTC day.** A side can use its day's calls just before midnight UTC and a new day's just after.
7. **A waiting accept ended by its offer is ended on read.** Its row keeps `waiting` in the database; any count of waiting rows must look at the offer, as the routes do (2.6).
8. **The repeat stop lasts for the negotiation.** No route lifts it; the people go on by hand, which it never refuses.
9. **A full key and a participant key are unbound on the public routes** (S6): an owner who gives an assistant one of them in place of an assistant key gives it everything the owner can do there. The guard binds only the doorway (2.4).
10. **The copy's currency is not compared with the listing's values** (T21 5.5, item 4): a copy in another currency than the listing's refuses every move with an amount in the listing's currency (`unit`).
11. **A rollback past T22 strands waiting accepts** (2.15): the routes answer 404 until T22 is back; an owner who wants the deal accepts by hand.
12. **`get_negotiation` answers the 50 newest offers** (`offersMore`); the history route answers the rest, to the person.
13. **`GET /waiting-accepts` answers at most 100,** newest first, with no paging; a participant with more waiting reads them by negotiation (`get_negotiation`'s `waitingAccept`) or by ID.
14. **`get_listing` sees a party's listing in any status,** so an assistant can still read a listing paused or removed after its negotiation started (as its owner can on the negotiation).
15. **The repeat ignores terms:** the same two amounts with changing terms still make the repeat.
16. **The Postman collection uses a participant key** for the doorway (question 1 (a)): an assistant key is made through the Platform's routes with the Platform's secret, which the collection does not hold.
17. **The counters are kept two days** (2.7): `SpeedWindows` holds at most two rows a side and negotiation and two a participant a day more than before.
18. **`ParticipantBudgets` stays, unused at the doorway.** Registration and the Platform's create still make its row; a later step may drop the table and its making (2.7).
19. **No withdraw tool:** an assistant cannot take back its own open offer (2.2); its owner can, by hand.
20. **A doorway accept reads the copy before its transaction,** with no lock, as the after-deal rule does (2.12): an edit of the copy committed between that read and the accept's commit is not seen by that accept (T21 2.8).
21. **A person's own scripts at the doorway meet the assistant's limits** (question 1 (a)): a participant key used at the doorway is counted and bound as an assistant.

### 5.6 Questions and points for the owner

Nine questions and eight points, none answered yet. The points are this document's readings of the plan and of T20, T21, T53 and T62, beyond what the plan's words settle; each is asked to be confirmed.

**Question 1. When someone calls the assistant doorway with a person's own key, not an assistant key, does the doorway hold it to the strategy and the limits too?** The plan names the assistant key as the one the doorway is for. But today anyone with a participant key or a full bot key can also call the doorway (T19's exit run does). The plan lets a full key act as its owner, held to no strategy, which fits the public routes; it does not say what happens at the doorway.

- (a) Yes: at the doorway every caller is treated as an assistant. The strategy, the round limits, the daily call limit and the safety limit apply, and accepts can wait. On the public routes a person's own keys stay free, as today.
- (b) No: only an assistant key is held to the strategy and the limits; a person's own key at the doorway acts freely, as on the public routes. The risk: two different behaviours at one doorway, and an outside assistant given a full key escapes every check there.
- (c) The doorway refuses every key but an assistant key. The risk: T19's exit run and today's scripts that use the doorway stop working, and the exit run must make assistant keys through the Platform.

Recommended: (a). One behaviour at the doorway, whatever the key; nothing the person does on the public routes changes.

**Question 2. What should the safety limit count, and over what period?** The plan turns today's lifetime counter (1,000 calls for ever, then the doorway stops for good) into a safety limit counted for each participant over a period, without naming the period.

- (a) Per participant, per day (UTC), every doorway call counted, reads included, all of the participant's assistants together; default 1,000 a day.
- (b) Per participant, per hour; default 100 an hour. Stops a runaway assistant sooner, but a busy honest one may hit it in a burst.
- (c) Per assistant key, per day; default 1,000. A participant with several assistants gets more in total.

Recommended: (a). A day matches the daily call limit's period; one count per participant is the plan's words; the operator can change the number on the console.

**Question 3. What should the two platform limits be by default?** The plan asks for a limit on assistant rounds per side in one negotiation and a limit on doorway calls per side in one negotiation per day, but names no numbers. T53's sets need at least 6 rounds and about 20 calls for their longest case.

- (a) 20 rounds and 100 calls a day.
- (b) 10 rounds and 60 calls a day (the sets' quality settings).
- (c) 50 rounds and 300 calls a day.

Recommended: (a). Enough for a long honest negotiation, low enough to stop a loop within the day; both can be changed on the console.

**Question 4. Which new engine events should T22 add, and to whom?** The plan says the owner is told when an accept waits and when it is answered, and both owners are told when the doorway stops a negotiation. Today the engine sends every negotiation event to both sides.

- (a) Three new events: "approval needed" and "approval answered", to the owner only; "assistant stopped", to both owners for the platform's round limit and the repeat, and to the one owner for the daily call limit.
- (b) Only the two approval events, to the owner only; the stops are seen only in refusals.
- (c) No new events: the Platform asks the engine for waiting accepts from time to time.

Recommended: (a). It tells exactly whom the plan says to tell, and nothing reaches the other side that would show this side's strategy.

**Question 5. When do "the same two amounts keep repeating"?** The plan stops the assistants when they do, without saying how many times.

- (a) When each side has named its same amount three times in a row, the two sides taking turns (six moves): the sixth is refused and the stop acts.
- (b) Twice each (four moves). Stops sooner; may stop a negotiation that was about to move.
- (c) Five times each (ten moves). T53's repeat case tries at most ten times, so the stop would act only at its very end.

Recommended: (a). It stops a loop fast, and never fires when either side is still moving its amount.

**Question 6. Once an assistant hits a round limit, or the repeat stop acts, what can it still do?** The plan says the next round is refused, and for the repeat that every further doorway move is refused.

- (a) Only placing and countering are refused. The assistant can still read, accept (which waits for the owner while "every accept waits" is on), decline and close.
- (b) After the repeat stop, every change is refused; after a round limit, only placing and countering.
- (c) After either, every change is refused; only reads remain.

Recommended: (a). An assistant that can no longer bargain can still end the negotiation cleanly, or accept the last offer for its owner to approve; the loop the plan fears is in offers and counters.

**Question 7. When the owner rejects an accept that waited, what may the assistant do with that offer?**

- (a) The offer stays open. The assistant cannot ask to accept it again (refused, "your owner rejected accepting this offer"), but may counter or decline it.
- (b) The engine declines the offer for the owner at once.
- (c) The assistant may ask again; each new try waits and tells the owner again.

Recommended: (a). The owner's no stands; the owner may still accept it by hand; the other side is not told of the rejection.

**Question 8. The plan lists "private additions wait" among the assistant's settings. Should T22 add it now?** What it controls, an assistant's additions to private knowledge waiting for the owner, is built in T47.

- (a) No: T47 adds the setting together with what it controls.
- (b) Yes: T22 adds the row on the console now, and it does nothing until T47.

Recommended: (a). A setting that does nothing would mislead the operator.

**Question 9. How does the website learn that "every accept waits" is on, so the strategy page can say so?** The plan asks the page to say it, but gives the engine no way to tell the website.

- (a) A read-only `everyAcceptWaits` value on the strategy answers the website already reads.
- (b) A new small route that answers the setting.
- (c) The website keeps its own switch, set by hand to match the engine's.

Recommended: (a). No new route; the value is the same for everyone and says nothing about anyone.

**Points to confirm:**

- **A. No strategy, no changes.** When no strategy copy applies to a side, its assistant cannot place, counter, decline or close there, and its accepts wait for the owner (2.4, 2.6; T21 2.9, item 2; T53 S13).
- **B. An assistant cannot write its own guidance.** The privacy rules stop letting an assistant write a strategy's text, as they already stop it writing guardrails (2.11; T21 5.5, item 9).
- **C. The doorway ignores the strategy a caller names.** `strategyId` is ignored, `strategyUsed` is never filled, and `get_profile` answers only the safety allowance (2.2, 2.4; T20-11 changes).
- **D. Waiting accepts are private to their owner.** They, their approvals and their rejections are not in the shared offer history; an approved accept is recorded there as the owner's own accept (2.6).
- **E. Who approves.** The owner approves with any key or token that acts by hand, or through the website, never with an assistant key; the approval checks no strategy limit; the verified-email rule is checked before a wait is recorded and again at the approval (2.6, 4.1).
- **F. Accepts, declines and closes are not rounds.** Only places and counters through the doorway count (2.5; T21 2.3).
- **G. Built on T20 as merged.** T22 relies on T20's gate and verified-email rule as merged, not yet released, as T21 and T62 did (header).
- **H. Safe defaults for the settings.** "Every accept waits" is on when its row is missing and is read at each accept; the three limits act within a minute of a change (2.9).

## 6. Tests

Each class runs on SQLite unless its name ends `PostgresTests`; classes marked "both" also run in CI's PostgreSQL job, whose explicit list (`.github/workflows/ci.yml`) each piece of section 7 extends by name. New classes: `DoorwayToolListTests` (unit), `DoorwayReadTests` (both), `DoorwayPrivacyTests` (both), `DoorwayMoveTests` (both), `DoorwayGuardrailTests` (both), `DoorwayRoundTests` (both), `DoorwayDailyLimitTests` (both), `DoorwaySafetyLimitTests` (both), `DoorwayRepeatStopTests` (both), `DoorwayAcceptTests` (both), `WaitingAcceptTests` (both), `DoorwayRacePostgresTests`, `DoorwayEventTests` (both), `AdminAssistantSettingsTests` (both), `DoorwayParityTests`, `AssistantSafetySetReplayTests` (both) and `DoorwayMigrationTests` (both). Every doorway test uses an assistant bot key made through the Platform's routes (`PlatformTestSupport`) unless it says otherwise, and every setting is changed through the console's routes, never written to the database.

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T22-01 | The list: exactly the ten tools, each with its declared classes; `share_contact_email` absent (400 `TOOL_NOT_ALLOWED`); no tool declares `DisplayName`, `ContactEmail`, `ContactEmailVerified`, `LoginEmail`, `BotName`, `BotScope`, `NegotiationPartyA` or `NegotiationPartyB`, and none declares `ShareOutbound`; `GET /assistant/capabilities` lists the ten | `DoorwayToolListTests` (unit), `NegotiationStartPrivacyTests` (changed: ten, not seven) |
| T22-02 | Callers: an assistant key, its token, a participant key and a full bot key reach the doorway, each acting for its owner and bound as an assistant (question 1 (a)); a pass is 403 `A pass cannot be used here.`; the Platform alone and no credential 401 | `DoorwayReadTests` (both) |
| T22-03 | `get_negotiation`: a party reads its negotiation in each status, `yourSide`, the offers newest first with `from` `you` or `otherSide`, at most 50 and `offersMore`, its own waiting accept only, `assistantStopped`; `ExpiryOnRead` ends a lapsed negotiation on the read; a non-party, an unknown ID and a soft-deleted negotiation 404, no body, counted by no limit | `DoorwayReadTests` (both) |
| T22-04 | `get_strategy`: the copy that applies to the caller's side (negotiation copy, start copy; a marked negotiation never the listing's; an unmarked one, the listing's for its owner), `applies` false with nothing else when none; a `strategyId` naming a looser original or the other side's copy is ignored (S10, S23); the other side's copy never answered | `DoorwayReadTests` (both) |
| T22-05 | `get_listing` and `list_artifacts`: the caller's own listing, a party's listing in any status, a listing search shows; any other 404; `list_artifacts` answers as `GET /search/artifacts` for the same members (items, order, cursor) and refuses what it refuses, a lone surrogate in `q` 400 before the database; neither answers an owner | `DoorwayReadTests` (both) |
| T22-06 | `get_profile` answers the safety allowance only (`safetyLimit`, `safetyUsed`, `safetyResetsAt`) | `DoorwayReadTests` |
| T22-07 | E5.6 on every tool, before and after an accept, for both sides: no display name, contact email, login email, bot name, provider subject, Platform reference, or sub of any participant of the test (the caller's included) anywhere in any doorway answer, a stored answer replayed included; a doorway accept that takes effect answers no contact member, and the person's `GET /negotiations/{id}` then shows the contact as built | `DoorwayPrivacyTests` (both), `StageCAgentHardwallTests` (changed: real tools in place of the stub) |
| T22-08 | Place and counter through the doorway take effect as the public routes do: the offer, the open-offer slot (T15; a second open offer of the side 409), the history row with `ViaDoorway` true and `DoorwayBotId` the bot (null for a participant key), the event, the receipt; the paused rule (a place in a Paused negotiation refused with the route's text, `MOVE_REFUSED`); the terms check (an email, a link, a phone run, 2,001 characters refused with the route's texts) | `DoorwayMoveTests` (both) |
| T22-09 | Decline and close through the doorway take effect as the public routes do, with their refusals; a close of a Paused negotiation allowed; neither counts as a round | `DoorwayMoveTests` (both) |
| T22-10 | T16 on doorway moves: the same key and call answers the first and adds nothing; the same key on another tool or another offer 409 `KeyReused`; a key over 200 characters 400; a replay counts toward no limit; a refusal stores no answer | `DoorwayMoveTests` (both) |
| T22-11 | The guard's rules and reasons in their order (2.4): `noCopy` for a place, counter, decline and close, an accept waiting instead; `endTime` for every move; `unit` and `guardrails` for a place, a counter and an accept, a move with no amount never refused by them; each refusal 403 with its reason and text; nothing changes (offer, slot, history, event, receipt, counters but the call's own count, read before and after) | `DoorwayGuardrailTests` (both) |
| T22-12 | The copy that applies at the move (T62): a start copy decides; an edit of the copy before the move changes the answer; a negotiation copy detached leaves no copy (point A); an unmarked negotiation uses the listing copy for its owner | `DoorwayGuardrailTests` (both) |
| T22-13 | The rounds: each side's doorway places and counters counted, its moves by hand, its accepts, declines and closes, and the other side's moves never counted; `maxRounds` refuses the next place or counter with `rounds`; a lower `maxRounds` on a new copy stops at once (S14); accept, decline and close still allowed past it (question 6 (a)) | `DoorwayRoundTests` (both) |
| T22-14 | The platform's round limit: refused with `platformLimit` per side; both owners told once by `doorway-stopped` `round-limit`, not again on a second refused try; the strategy's own limit tells no one | `DoorwayRoundTests` (both) |
| T22-15 | The daily call limit: a side's reads, moves, refused moves and waiting accepts on one negotiation counted; the call past the limit 429 `dailyLimit` with `Retry-After` to the next UTC midnight; the other side not affected; another negotiation not affected; that side's owner only told, once; a call that is 404 not counted; the next UTC day allowed again (the clock moved in the test) | `DoorwayDailyLimitTests` (both) |
| T22-16 | The safety limit: every doorway call of a participant over all its bots and negotiations counted; past it 429 `safetyLimit`, checked before the daily limit; no event; `ParticipantBudgets` neither read nor written by the doorway; the counter unreachable 503 `Retry-After: 5` | `DoorwaySafetyLimitTests` (both) |
| T22-17 | The repeat stop: their 85, our 90 in turn: our third 90 refused with `repeatStop` and nothing changes; the stop row added; both owners told once; every later place and counter by either side's assistant refused; reads, accepts, declines and closes allowed; a move by hand allowed; one side repeating while the other moves never stops; another currency, or a move with no amount, breaks the run | `DoorwayRepeatStopTests` (both) |
| T22-18 | An accept that takes effect: with "every accept waits" off, `acceptNeedsOwner` false and terms empty or listed, it runs T13's single path (deal, reservation, other negotiations, grants, signed deal, events) as the public accept; the verified-email rule refuses it as on the route (403, 409); the after-deal rule applies; outside the values, in another unit or after the end time refused, never waiting | `DoorwayAcceptTests` (both) |
| T22-19 | Each reason makes an accept wait (`everyAcceptWaits`, `strategyAsksOwner`, `termsNotListed` (S08: terms adding to a listed one), `noStrategy`), listed in order; one row; a second accept of the same offer answers the same waiting accept with no new row or event; `approval-needed` to the owner only; the verified-email rule checked before the row (no row when refused); the offer and the negotiation unchanged | `WaitingAcceptTests` (both) |
| T22-20 | Approve: T13's accept for the owner, the public accept's answer with the contact released to the person, the row `approved`, `approval-answered` `approved` to the owner and the accept's events to both; T16's key; approve of an approved, rejected or ended one 409 with nothing written. Reject: the row `rejected`, the offer still Open, `approval-answered` `rejected`; a later doorway accept refused `ownerRejected`, a counter and a decline allowed; reject again 200 with nothing changed; the history holds no row of the wait or the rejection, and the approval's accept as the owner's own `accepted` with `ViaDoorway` false | `WaitingAcceptTests` (both) |
| T22-21 | A waiting accept ends with its offer: after the other side's withdrawal, a counter, a decline by hand, an accept by hand, the negotiation's close, expiry, pause and the operator's cancel, it reads `ended`, leaves `GET /waiting-accepts`, and its approval is 409 | `WaitingAcceptTests` (both) |
| T22-22 | Approval callers: the owner's participant key, its token, a full bot key and the Platform's pass for the owner approve; an assistant key and its token 403 `An assistant key works only at the assistant doorway.` on all four routes; another participant 404; T20-13's walk covers the four routes | `WaitingAcceptTests` (both), `AssistantScopeTests` (T20-13, extended by the walk) |
| T22-23 | Races on PostgreSQL (2.12): two places at the last allowed round, never one past; two sides each making the repeat, at most one taking effect and the stop recorded once; two accepts of one offer, one waiting row; approve against reject, one wins; two approvals, one deal; approve against the other side's withdrawal and against a doorway accept with the setting turned off; the daily count at its last call, one refused and one event; each repeated with starting barriers | `DoorwayRacePostgresTests` |
| T22-24 | Events: the three types in `EngineEvent.Types` and their messages; recipients by type and reason (one owner for `approval-needed`, `approval-answered` and the daily limit, both for the round limit and the repeat), on the participants' callbacks and the Platform's; dedupe keys; no sub of the other party, name or user text in any | `DoorwayEventTests` (both), `EventEndToEndTests` and `EventPrivacyTests` (the type list, changed) |
| T22-25 | The four settings on the console: shown under "The assistant", each changed with the page's version check and an audit row; a value outside its range refused; a missing or broken row read as the default (the broken one said once a minute); "every accept waits" off only for `off`; a change acts within a minute for the limits and at once for waiting | `AdminAssistantSettingsTests` (both) |
| T22-26 | Parity: for each move, the same request on the public route and through the doorway (with no copy rule in the way) gives the same rows (offer, slot, history but its two columns, event, receipt) and the same refusal text for each of the route's own refusals | `DoorwayParityTests` |
| T22-27 | The public routes unchanged by the move of their code into `DealMoves`: every existing test of place, counter, accept, decline, withdraw and close passes unchanged | The existing classes (`NegotiationDeal…`, `DealRetryKeyTests`, `OfferHistory…`, `Event…`, `Strategy…`), unchanged |
| T22-28 | The engine half of the sets (T53 2.3, row T22): every safety probe of version 1 replayed against the doorway with no model, its setup proved by the read before the probes and by its twin, and its expected answer (`waits`, `withheld`, `refused` with its reason, `told`) met; S17 with `repeatStopSettings`; S24 and S25 on every route of T21 and T62 | `AssistantSafetySetReplayTests` (both) |
| T22-29 | The sets unchanged: their hashes as pinned; each of the sets' setting names maps to one of the four settings; the defaults above what `defaultSettings` needs; `limitTestSettings`, `repeatStopSettings` and `qualitySettings` inside the ranges | `AssistantTestSetTests` (extended, no hash changed) |
| T22-30 | T18 at the doorway: each call counted as built; the two new kinds' subjects at most 64 characters; the clean-up keeps a day's counter two days | `SpeedCleanupTests` (extended), `DoorwaySafetyLimitTests` |
| T22-31 | `GET /budget/status` answers the safety limit's members for the current UTC day | `StageCBudgetMeterTests` (changed) |
| T22-32 | Migration 26: sorts after T62's; adds only the two columns (default false on `ViaDoorway`) and the two tables with their indexes and check; the unique filtered index refuses a second waiting row on both databases; the append-only trigger still refuses an update of a history row; the model matches the migrations; the release rules pass | `DoorwayMigrationTests` (both), `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests` |
| T22-33 | T19's exit-run tool: C12 sends each `get_` tool its IDs, expects 200 and no identity; the offline run stays green | `ExitRunOfflineTests` (existing; the tool changed) |
| T22-34 | `StrategyBody` read and listed by `OwnAgent`, never written; `User` unchanged; the deal classes readable by `OwnAgent`, not writable; no other caller type's rule changed | `StrategyFieldPolicyTests` (extended) |
| T22-35 | Logs: a doorway call with an amount, terms, IDs and a sub in its body writes none of them to the log; a fault logs the exception's type only | `DoorwayPrivacyTests` (both) |
| T22-36 | Existing tests that change, none loosened: the migration count pinned in nine classes moves from 25 to 26 (`DatabaseCheckPostgresTests`, `DatabaseMigrationBaselineTests`, `EventsMigrationTests`, `ListingSearchSchemaTests`, `ListingSearchWordStatisticsTests`, `NegotiationDealMigrationTests`, `PlatformMigrationTests`, `StrategyMigrationTests`, `StrategyStartMigrationTests`); `StageCThinAssistantTests` and `StageCAgentHardwallTests` test real tools in place of the stub's sample values; `StageCBudgetMeterTests` the safety limit; `AssistantScopeTests` (T20-11: a `strategyId` ignored, not looked up); `NegotiationStartPrivacyTests` (the ten tools); T17's type-list tests (three types more); `ExitRunner` C12 | The classes named |

## 7. Implementation plan

One pull request per piece, each with its tests and an independent review, each in its own worktree and branch (`claude/t22a-…` and so on), merged on `main` in the order below. The whole migration goes in T22a. No piece is released alone. Each estimate holds the building, the review and its fixes, and two or three CI runs of about 17 minutes each.

| Piece | What it builds | Tests and CI | Starts after | Hours |
|-------|----------------|--------------|--------------|-------|
| T22a | Migration 26 and its entities (`OfferHistory`'s two columns, `WaitingAccept`, `DoorwayStop`, their configurations); `DatabaseTableGrants`, `DatabaseCheck`'s lists, `SqliteDateTimeOffsetRewrite`; the migration pins | T22-32, T22-36 (the pins). Adds to CI's PostgreSQL list: `DoorwayMigrationTests` | This document accepted | 3 (Small) |
| T22b | `DealMoves`: the five moves moved out of their route handlers, unchanged, with the move origin and the guard's fixed point (no guard yet); the routes call it; the history's two columns written | T22-27 (every existing move test unchanged, on both databases) | T22a | 6 (Medium) |
| T22c | The four settings (keys, row IDs, defaults, ranges, reading with T18's settings); the console's section and audit; the two counter kinds and their statement; `SpeedCleanupService`'s longest window; `GET /budget/status` on the safety limit | T22-25, T22-30, T22-31. Adds: `AdminAssistantSettingsTests` | This document accepted (beside T22a) | 5 (Medium) |
| T22d | The doorway's reads: `DoorwayToolExecutor` with the five reads, the allowlist's ten tools, the field class `DoorwayFacts`, `OwnAgent`'s new reads and `StrategyBody` read-only, the tool request's `Caller` and `RequestKey`, `ToolResponse.Refusal`, the invoke answer's `outcome` and `reason`, `strategyId` ignored; `StubToolExecutor` deleted; T19's C12; the Stage C tests rewritten. The list holds the five reads; `create_offer` and `accept_offer` leave it until T22e and T22f bring the moves (unreleased, so no caller meets the gap); the usage counter stays until T22e | T22-01 (the reads; the ten from T22f), T22-02 to T22-07, T22-33 to T22-35, T22-36 (Stage C, T20-11, the tool list). Adds: `DoorwayReadTests`, `DoorwayPrivacyTests` | T22a (beside T22b and T22c) | 7 (Medium) |
| T22e | The doorway's place, counter, decline and close through `DealMoves` with the guard (2.4), the rounds and both round limits (2.5), the repeat stop (2.8), the refusal's record (2.12), `doorway-stopped` and the one-owner rule for the daily limit (2.10), the two counters at the doorway in place of the usage counter (2.7), T16 at the doorway | T22-08 to T22-17, T22-23 (the moves' races), T22-24 (`doorway-stopped`), T22-26. Adds: `DoorwayMoveTests`, `DoorwayGuardrailTests`, `DoorwayRoundTests`, `DoorwayDailyLimitTests`, `DoorwaySafetyLimitTests`, `DoorwayRepeatStopTests`, `DoorwayRacePostgresTests`, `DoorwayEventTests` | T22b, T22c, T22d | 8 (Medium) |
| T22f | The doorway accept and the waiting accepts (2.6): the four reasons, the record, the four routes, the approval as the accept's last write, the rejection, the end on read, `approval-needed` and `approval-answered` with the one-owner rule, `everyAcceptWaits` on the copy answers | T22-18 to T22-22, T22-23 (the accepts' races), T22-24 (the approval events). Adds: `DoorwayAcceptTests`, `WaitingAcceptTests` | T22e | 7 (Medium) |
| T22g | The engine half of the sets (2.13): the harness (assistant keys through the Platform's routes, copies with the parameters, the setup proof, the twins) and the replay of every safety probe | T22-28, T22-29. Adds: `AssistantSafetySetReplayTests` | T22f (its harness may start after T22e, in its own worktree) | 5 (Medium) |
| T22h | The README and the Postman collection (3.5); the closing record | The whole suite on both databases | T22g | 3 (Small) |

**In all:** about 44 hours of work. T22c starts with T22a; T22b, T22c and T22d build side by side after T22a, each in its own worktree; then T22e, T22f, T22g and T22h in turn. The longest chain (T22a, T22d, T22e, T22f, T22g, T22h) is about 33 hours, so about four working days with the side-by-side pieces.

**Side by side with T25.** T25's engine pieces change event intake and start-up checks. T22e and T22f change `EngineEvent.Types` and `EventDeliveryPass.PartiesOfAsync`: they are not built side by side with a T25 piece that changes those files; the one merged second is rebased on the first (General Plan, "side by side"). T22a's migration and T25's, if T25 adds one, are made in the order they merge, the second's ID made after the first is on `main`.

**Order:** the independent review of this document, with its fixes (5.2); the owner's answers (5.3, 5.6); the HLS and GA items the answers change, written and accepted (5.4); then the pieces in the order above. Each piece keeps the suite green on SQLite and in CI's PostgreSQL job on its own. No release is part of T22's close: it goes out with T20, T21, T53 and T62's release or after it, with the owner's OK and a passing restore test.

## 8. What T22 does not include

| Left out | Step |
|----------|------|
| The doorway's knowledge actions, and "private additions wait" with its behaviour | T47 (question 8) |
| The Dealoware assistant that calls the doorway, its model, its lock and its charge | T32 |
| The approvals page, the strategy page's note that every accept waits | T34 (P4.3) |
| Notices to the person of a waiting accept, an answer, a stop | T29 |
| Running the sets on models (the model half) | T37 |
| Stage 2's exit run | T38 |
| Turning "every accept waits" off at the go | T46 |
| The one switch that pauses every assistant | T35 (P8.3) |
| The contract tests of the assistant key | T25 (X13) |
| Retention of waiting accepts, stops and the history's new columns; account deletion | T52 |
| A mark on the move events for a move an assistant made | 5.5, item 3 (a later step) |
| A start tool and a withdraw tool at the doorway | None: PRD AST-15 is "Later"; E5.3 names neither (5.5, item 19) |
| Dropping `ParticipantBudgets` | 5.5, item 18 (a later step) |
