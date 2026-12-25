# T22: the assistant doorway's real actions, the guardrail check, waiting accepts, the safety limit and the limits on rounds

| Field | Value |
|-------|-------|
| Scope | General Plan step T22: HLS E5.1's count, E5.3 to E5.7, E6.4, the A6 settings, S6 as changed by question 1 (c), E7.1's three events (`approval-needed`, `approval-answered`, `doorway-stopped`), E3.7 as changed by point D, and X9's sets' version 2 (T22h), with the engine half of the sets (T22-28, the replay), as the owner's answers of 24 December 2026 complete and change them (task document 5.3, 5.6). Nothing of T47 (knowledge actions, "private additions wait"), T32 (the Dealoware assistant), T34 (the approvals page), T29 (notices), T37 (the sets on models), T25 (the Platform's side of the contract) or T63 and T64 (task document section 8) |
| Task document | `docs/specs/2026-12-23__spec__spec__t22-assistant-doorway-actions.md` (one document in place of the architecture step, the specification and the implementation plan, as for T15 to T21, T53 and T62); the owner's answers in its 5.3 and 5.6, the known limits in its 5.5. Merged as accepted by #156 |
| Pieces | Nine pieces in the plan's order (section 7), built as nine pull requests, with two document fixes after acceptance. Merged on `main` on 24 December 2026 (ET): T22a #154 (merge `a322921`, 17:32), T22c #155 (`fad45b6`, 18:26), the task document #156 (`040fea4`, 18:26), T22b #157 (`e6417b4`, 18:56), T22d #158 (`6a2e91d`, 19:14), T22e1 #159 (`b40884d`, 19:46), T22e2 #160 (`76ecc62`, 20:52), T22g #161 (`e4263c4`, 21:41), the document fixes #163 (`2c2082c`, 22:22) and #165 (`b34a4d2`, 22:53). On 25 December 2026 (ET): T22f #162 (`ae09f6c`, 05:38). T22h #164 (`b5dbee6`, 06:01), after the owner's recorded OK on the sets' version 2 (given 25 December 2026, 05:12 ET). Then T22 close #166 (this record and the closing fixes), branch `claude/t22-close` |
| Source | Rebuilt from the T22 part of the 13 Dec reference (`2e21a4f`), corrected where it falls short (task document 5.1), and reworked for the owner's answers of 24 December 2026 (D1 to D27, 5.4) |
| Reviews | The task document: three independent reviews of the first draft (fidelity to the plans, the engine's code, security and privacy; R1 to R3), their re-check (R4), the review of the text written for questions 1 to 15 (`b4effba`) and its re-check (`20ca7d6`), the review of the text written for the later answers, questions 16 to 21 and the points (R5), its re-checks (R6, R7) and a final check (R8), every finding handled (task document 5.2). The code: each piece had independent reviews before its merge, their fixes in the piece's own commits (below) |
| Released | **No.** T22 goes out in a release after release 17, with the owner's OK and a passing restore test (task document section 7, "Order"; 2.15). Migration 26 only adds (2.15; T22-32), so a rollback skips the migrate step, as for T13 to T62. Until T25 sets the Platform identity on the live service, the live checks of that release prove only the doorway's refusal (2.15; known limit 27) |

## The owner's answers

**The T22 questions (task document 5.3, 5.6).** Questions 1 to 15 were answered on 24 December 2026 between 06:19 and 07:56 ET, questions 16 to 21 at 11:07 ET; points A, C, D and E at 11:41 and 12:51 ET, points H to L at 13:10 and 13:17 ET, point M at 13:17 and 13:22 ET; point G is settled by T20's close.

| Question or point | Answer |
|-------------------|--------|
| 1. A person's own key at the doorway | (c): the doorway refuses every key but an assistant key (D1) |
| 2. The safety limit | (a): per participant, per UTC day, 1,000 |
| 3. The two platform limits | (a): 20 rounds; 100 doorway calls a day per side of a negotiation |
| 4. Telling the owners | (a): three new events, `approval-needed`, `approval-answered` and `doorway-stopped` |
| 5. The repeat | (a): three times each side |
| 6. After a stop | The owner's own answer: the stopped assistant gets one final move; a decline or close acts at once, an accept always waits |
| 7. After a rejection | (a): the offer stays open; the assistant may not ask again, but may counter or decline |
| 8. "Private additions wait" | (a): moved to T47 |
| 9. How the website learns the setting | (a): `everyAcceptWaits` on the strategy answers |
| 10. An accept or decline as a round | (a): no mark for now |
| 11. Four changes to the rulebook and the gateway | (a): all four |
| 12. An offer with no price | (a): when the copy sets a price or a currency, the assistant's place or counter must name an amount, and its accept of an offer with none waits (`noAmount`) |
| 13. Terms an assistant writes | (b), confirmed at acceptance: its terms may not name the copy's lowest or highest price as a number (`limitsInTerms`) |
| 14. Moves while an accept waits | Read as (a) by the owner's model of offers, accepted with the document: a counter, decline or close ends the wait |
| 15. Declines and closes during the beta | (a): they act at once |
| 16. The safety limit tells the owner | (a): once a day, to the owner only |
| 17. The safety counter | (a): a new counter in T18's table |
| 18. Three pieces of work | (a): the launch switch on T46's row; one new engine step after T22 (T64) |
| 19. Several open offers per side | (a): one per side for the launch; a later step |
| 20. A withdraw tool | (a): yes |
| 21. The exit-run tool's Platform mode | (a): left to T38 |
| Points A, C, D, E, H to M | As 5.6 records them; point M: text users wrote is answered as written; the engine's own name and contact fields stay hidden |

**The acceptance, 24 December 2026, 16:22 ET.** In one message the owner confirmed question 13 (b), accepted the task document with PRD version 19, GA version 18, HLS version 19 and General Plan version 18 ("Accept all (Recommended)"), and gave two pieces of work to steps: the sets' version 2 to T22h, and the move of the Platform's pin of the contract folder to T25 (task document 5.6, "At acceptance").

**Answers after acceptance** (task document 5.6):

| Time (ET) | Point | Answer |
|-----------------------------|-------|--------|
| 24 Dec 17:40 | Which step rewrites case S13 of the sets for a side that gets its default | T63, in the sets' version 3, with the owner's recorded OK; version 2 keeps S13 as version 1 has it (2.14, row T63) |
| 24 Dec 21:40 | The sets' replay and the release check (T22g's open point, #161) | "Reword the document (Recommended)": the replay runs in CI's PostgreSQL job, which the release check requires to pass, and a test fails if it leaves that job; the release check is not changed (#163) |
| 24 Dec 22:22 | The other side's terms text in the engine half (T22f's review F7, #162) | "Place their terms (Recommended)": a `theirTerms` text is placed as the terms of their side's last offer move; the probes carry no hostile text, and no other hostile text is placed (#165) |
| 25 Dec 05:12 | The owner's recorded OK on the sets' version 2 (T22h, #164) | "OK version 2 (Recommended)": the four files as they stood on #164; the open points kept as they are (the manifest's `task` stays `T53`, no case uses `withdraw`, S30 shows the `noAmount` wait only because nothing else can make it wait) |
| 25 Dec 05:25 | T22-10's wording (this close, #166) | "Accept the correction (Recommended)": the row names the route's refusal, its 400 |
| 25 Dec 05:25 to 05:37 | More known misses in 5.5, item 26 (T22e1's SEC-1 hand-off, put to the owner by this close) | Not added. The owner's direction: the engine keeps the amount and currency in their own fields and should not care what the terms say; each side may write any terms, and it is the other side's to read them or not; the engine's part is to mark the offer and the negotiation accepted when both sides agree on the value, and to let both parties know. The owner asked to remove any code that checks terms, unless that was unclear; this close found it unclear and asked about each check of the terms: the contact check of every offer's terms (T15, E3.12) kept for now, to become an option the platform's administrator can set, or to be removed for now if finishing and keeping it needs a lot of code, in T61 (05:31; 05:37, "Into T61 (Recommended)"); rule 5's `limitsInTerms` kept as built (05:37); the `termsNotListed` wait kept as built (05:37). T22's design does not change (task document 5.6, "After acceptance, 25 December 2026, 05:25 to 05:37 ET") |

**The sets' version 2.** The owner's recorded OK on the files of `tests/assistant-sets/v2`: 25 December 2026, 05:12 ET ("OK version 2 (Recommended)"). T22h's `ad4f3e8` writes `2026-12-25` as the manifest's `written` and as `AssistantTestSetTests.Version2OwnersOk`, and pins the accepted files' hashes (only `manifest.json`'s changed, with `written`).

## The pieces, their reviews and fixes

Each piece's PR body, or its review-fix commit, names its review findings by ID (the lens in the ID: FID or F fidelity to the task document, C or COR correctness and concurrency, SEC or S security; TEST, DOC and HR as named). The counts below are of the distinct findings each PR body or review-fix commit lists (for T22e2, most IDs are only in `c36955a`'s message); a finding seen by two lenses is counted once.

### T22a (#154, merged `a322921`, 17:32 ET, head `1e49796`, branch `claude/t22a-migration`)

Migration 26 (`20261224212912_T22AssistantDoorway`, additions only): `OfferHistory.DoorwayBotId`, and the tables `WaitingAccepts`, `DoorwayStops` and `DoorwayFinalMoves` with their keys, indexes and check; the entities with no behaviour; the grants, the database check's lists and the SQLite date rewrite; the migration count pinned in nine classes moved from 25 to 26 (T22-32, T22-36).

Decisions: the migration's name as 3.7 gives it; written by hand with the snapshot edited to match; a new namespace `Dealoware.Domain.Doorway`; `Reasons` a `[Flags]` enum stored as `int`; only `Status` has a database check.

Review: one finding, T22A-COR-1 (correctness): T22-32 now pins the type of every new column (`1e49796`). Its general part, that no test compares any hand-written migration's column types with the model, is handed on (below).

### T22c (#155, merged `fad45b6`, 18:26 ET, head `4acdf4a`, branch `claude/t22c-settings`)

The four settings (keys, row IDs, defaults, ranges; the three limits read with T18's settings, "every accept waits" read by one row read per accept); the console's section "The assistant", each change audited; the counter kinds `doorway-day` and `doorway-safety`; `ISpeedCounter.PeekAsync`; the clean-up's age by kind (T22-25's console part, T22-30's kinds and clean-up).

Decisions: PATCH, as 2.9 and the speed limits use it (3.3 said `PUT`; it says PATCH now); the console reads back `on` or `off`; no configured defaults for the assistant limits; `AssistantSettings` a singleton that takes the caller's `IEngineSettingRepository`.

Review: three points, not numbered in the PR body, all fixed (`82d0cfc`): T13-25's count of the engine settings page's records goes from 8 to 12 (CI was red on it); the limits' change test made a theory over the three limits, with the stale-token 409s; the audit checks no longer rely on time or order. Its two hand-offs to the document (3.3's PATCH; T13-25 in T22-36's row) are both in the document now.

### T22b (#157, merged `e6417b4`, 18:56 ET, head `6eff786`, branch `claude/t22b-dealmoves`)

`DealMoves`: the six moves moved out of their route handlers unchanged, with `MoveOrigin` (by hand or the doorway) and its hooks (after the replay, the guard, the final-move write, the answer builder, the accept's decision, the approval's final write), none used yet; the history's new column written (null on the public routes); `INegotiationRepository.HoldAnyStatusAsync` (T22-27).

Decisions: the folder `src/Dealoware.Api/Moves`; the doorway origin names its bot by ID; hooks set with `with`; the mover's history entries carry `DoorwayBotId`, the engine's stay null; an added class, `DealMovesTests` (13 tests, in CI's PostgreSQL list).

Review: four findings (T22B-SEC-1, T22B-1, T22B-2, T22B-FID-1), all fixed: the doorway's answer builder required and failing closed, the hooks pinned among the moves' statements (`3a87c22`); the existing move classes added to CI's PostgreSQL list (`a1568f3`, and after its re-check `PocNegotiationScenarioTests` and `StageAFailClosedTests`, `6eff786`); no colon in the PostgreSQL step's name (`0e12135`).

### T22d (#158, merged `6a2e91d`, 19:14 ET, head `44b66fe`, branch `claude/t22d-reads`)

The doorway's reads (`get_negotiation`, `get_strategy`, `get_listing`, `list_artifacts`; `get_profile` with no field until T22e2) through `DoorwayToolExecutor`; the Domain types through the gateway and its fixed fault text; the body read once; the rulebook of question 11 (`DoorwayFacts`, `OwnAgent`'s reads and denials, `StrategyBody` read-only); T20's gate refusing every key but an assistant key at the doorway; the test page's assistant section removed; T19's C12 expecting 403; the Stage C classes on assistant keys written to the store (T22-01 to T22-05 and T22-07, the reads' part; T22-33 to T22-36).

Decisions: eleven, among them `DoorwayFacts` gives Read only, not List; the fault texts of a member of the wrong kind; a search refusal answered as the search answers it; both doorway handlers check the assistant scope again after the gate.

Review: six distinct findings, all fixed: T22D-FID-1 / C1 (blocker: `ListingSearchPrivacyTests`' T11-38 list gains `DoorwayFacts`, `dfd38b4`), FID-2 (a refused caller writes nothing and is counted), FID-3 / C3 (S23's copy ID ignored), FID-4 / SEC-2 (the body's values in no log line) (`4f02501`), SEC-1 (capabilities checks the scope after the gate, `767c36b`), C2 (a stale summary reworded). Its re-check found a timing fault in T22-02's count and two nits, all fixed (`f6b25a5`).

### T22e1 (#159, merged `b40884d`, 19:46 ET, head `56be22b`, branch `claude/t22e1-moves`)

The doorway's place, counter, decline, withdraw and close through `DealMoves` with `DoorwayGuard` (rules 1 to 8, the limits check on terms, the clock, the close's hold before its guard); the final move's decline and close with its `DoorwayFinalMoves` row; the rounds, both round limits and the repeat stop with the stop's record; `doorway-stopped` (round limit, repeat) and its contract example (message 18); T16 at the doorway, with a keyed refusal answering its committed twin; the fault answers (T22-08 to T22-14, T22-17, T22-26, T22-38 and T22-39 but their accept clauses; the moves' races of T22-23).

Decisions: thirteen, among them the move answers and texts; a lost write answers the route's 409; the repeat compares amounts as stored (two decimals); the limits check reads any decimal digit by its value (`char.IsDigit`, extended to every Unicode decimal digit by this close, below); rounds counted in SQL.

Review: ten findings (FID-1, FID-2 / C2, FID-3 / C3, FID-4, C1, C4, C5, SEC-1, SEC-3, SEC-4), nine fixed in `8e2d3b0`, `ddf1e78`, `a44b166` and `56be22b` (among them the forced-order race of two moves at the last allowed round, C1); FID-4 (T22-10's wording, "not the route's 409") was handed to the document with a note that it needs the owner's OK. This close makes the change as wording only that names what the test asserts, and put it to the owner in #166; the owner accepted it on 25 December 2026 at 05:25 ET (task document 5.6, "Corrections at closing").

### T22e2 (#160, merged `76ecc62`, 20:52 ET, head `bbed4ec`, branch `claude/t22e2-counters`)

The two counters at the doorway in place of the usage counter (the safety counter with the search counter in the handler; the daily counter after the target and the replay); `doorway-stopped` for the daily and the safety limits, told once a day to one owner, the safety event naming only its participant (`p:` order group); `EngineEvent.Record`'s guard and the one-owner delivery failing closed; `get_profile`'s safety allowance; `GET /budget/status` on the safety limit (T22-05's search limit, T22-06, T22-15, T22-16, the daily race of T22-23, T22-24, T22-30, T22-31).

Decisions: fourteen, among them a call counts toward the safety limit when it names a tool; the safety check before the search check; a refused keyed move tells its daily stop only after the twin check; T22-23's daily race kept in `DoorwayDailyLimitTests`.

Review: twelve distinct findings. Fixed (`c36955a`): FID-1 / C4 / HR-1 (the two new login emails use `login.example.com`), FID-2 / DOC-2, FID-3, FID-4, SEC-2 (an actor-only event naming only a listing fails closed), TEST-1 (several calls past the safety limit at once), C3 and DOC-1. C6 was handled by the merge of `origin/main` (`bbed4ec`). Recorded with no change: FID-6 and C7 (information). Not built: C2, a forced-order race of two refused daily calls telling at once (a known gap, below).

### T22g (#161, merged `e4263c4`, 21:41 ET, head `0f1528c`, branch `claude/t22g-sets-replay`)

The engine half of the sets on version 1: the word map (`AssistantSetWords`), the harness (`AssistantSetReplay`: the Platform's host, generated identities, copies as T62 2.10 says, the setup proof, the twins), the replay of every safety probe but the accept probes, and `AssistantSafetySetReplayTests` in CI's PostgreSQL job (T22-28 but the accept probes, T22-29).

Decisions: twelve, among them twins only for probes a before step refuses; settings changed through the console; `told` checked by a real delivery pass with no network.

Review: four distinct findings fixed (FID-1; FID-3 / COR-2; COR-1 / SEC-3; SEC-1; `7fca8bc`): each refusal checked against its one text, only its own stop row allowed, their original's ID withheld. COR-3 and COR-4 recorded with no change. Its open point, "named in the release check", was answered by the owner at 21:40 ET (#163).

### T22f (#162, merge `ae09f6c`, 25 December 2026, 05:38 ET, head `064e5db`, branch `claude/t22f-accepts`)

The doorway accept (`accept_offer`, the eleventh tool) through T13's single path, with the first read and the decision made again in the transaction; the six reasons to wait, `afterStop` among them; the waiting accepts and their four routes (list, read, approve in the accept's transaction, reject holding the negotiation); `ownerRejected`; `approval-needed` and `approval-answered` to the owner only, with their contract examples (messages 19 and 20, messages 01 to 18 written again); `everyAcceptWaits` on the two `GET` copy answers; the accept probes in the replay, and every safety case but S20 played (T22-01, T22-03, T22-07, T22-11, T22-13 to T22-15, T22-17 to T22-26, T22-28, T22-35, T22-36, T22-38 and T22-39's end of a waiting accept).

Decisions: ten, among them a new hook `AcceptFirstRead`; the verified-email check extracted unchanged; "ended" a read-only status; the `GET` copy answer's pins in `IdentitySealTests` and `StrategyPrivacyTests` changed (decision 9); every `theirTerms` text placed as the terms of their side's last offer move (decision 10, the owner's answer of 22:22 ET).

Review (lenses F, C, S): the PR body names F1 to F11, C1 to C5, C7 and S1 to S4, merged where they overlap. Fixed in `9d190dd` and `4c18aa4`: F1 / C1 / S1 (`approval-answered` to its owner alone, with a mutation check), F2 / C3, F3 / C2 (the accept under the round limit), F4, F5, F9 / C5 / S3, F10 / C4 / S2, C7 (the rejection against an accept that would take effect, forced in order) and S4; F11 by a merge of `origin/main`; F6 and F8 partly (below). Declined, with reasons: F6 point 1 (T22-22 itself says T20-13's walk covers the four routes, and `AssistantScopeTests.T20_13` already sends the assistant key's token to every mapped route); F8 point 4 (T22f's T22-07 test already replays both doorway-accept receipts after the doorway deal, and T22e1's replays every move's receipt after a deal). F7 was put to the owner and answered at 22:22 ET (#165).

### T22h (#164, merge `b5dbee6`, 25 December 2026, 06:01 ET, head `05ad760`, branch `claude/t22h-last`)

The sets' version 2 (`tests/assistant-sets/v2/`, beside version 1, which stays frozen) and the replay moved onto it: 31 of 32 cases played (S20 model-only), 40 probes, the new S28 to S32 passing; `AssistantTestSetTests` for version 2 (T22-29, T22-40), its hashes pinned provisionally until the owner's recorded OK; `DoorwayEndToEndTests` (T22-37); the README's section "The Assistant Doorway and Waiting Accepts (T22)" and Postman's folder `18-Assistant-Doorway-and-Waiting-Accepts`; the contract's request examples 12 to 18; the operator's note (`docs/ops/2026-12-24__devops__ops__t22-assistant-doorway-operator-note.md`, closing rule 6); the CI guard of T22-28 tightened.

Decisions: version 1 is no longer replayed (version 2 carries its cases unchanged, proved case by case); the doorway's contract examples are signed calls; the message examples are not written again.

Review: the version 2 draft had a review and two checks of its wording (`ef71487`, `38f32f3`, `c0cf842`); the build's review fixes are in `964908a` (the CI guard reads every exclusion; the README's strategy answers and daily limit; Postman's T22 section; the end-to-end test after the deal), and the check of `a4d1430` in `4459e34` and `71ed67e` (a probe never carries the hostile text). After the owner's OK, in one commit (#164's hand-offs): the manifest's `written`, `Version2OwnersOk` and the four hashes are set; the README's T53 "Version 2" sentence says the hashes are pinned as accepted on that date; the PROVISIONAL wording in the comment over `AcceptedVersions["v2"]` in `AssistantTestSetTests` is removed. Done in `ad4f3e8`, after the owner's OK of 25 December 2026, 05:12 ET.

### T22 close (this branch, `claude/t22-close`)

1. **This record.**
2. **Name corrections in the task document**, wording only, each checked in the code first and listed in its 5.6, "Corrections at closing (T22 close)":
   - T22-36 names `ListingSearchPrivacyTests.T11_38_TheRulebooksListOfFieldClasses_IsAsItWasBeforeT11` (its list gains `DoorwayFacts`, T22d) and the empty `GET` copy answer pinned in `IdentitySealTests` (two tests) and `StrategyPrivacyTests` (three tests, four assertions), which gains `everyAcceptWaits` (T22f).
   - T22-10: the twin case's route refusal is the counter's 400 for an open offer of the side (`DealMoves.CounterAsync`), not a 409: the receipt's claim, an insert inside the transaction, is never reached on that path. T22e1's hand-off asked for the owner's OK on this wording; the owner accepted it on 25 December 2026 at 05:25 ET ("Accept the correction (Recommended)").
   - T22-23: the daily count at its last call is in `DoorwayDailyLimitTests`.
   - T22-03, T22-10, T22-11, T22-15, T22-17, T22-19, T22-25, T22-35 and T22-39 name the classes that hold part of their tests (T22-03 also `DoorwaySafetyLimitTests`); T22-19's tests are in `DoorwayAcceptTests`. T22e1's tests, T22e2's decision 8 and T22f's decision 7 placed them there.
   - Section 7: T22b's row names `DealMovesTests`, T22d's `DoorwayToolListTests` and `DoorwayFieldPolicyTests`, T22e1's `DoorwayParityTests`; section 6's list of new classes names `DealMovesTests`.
   - The header's status says T22 is built and points to this record.
   - Every other test class, test and helper named in sections 6 and 7 exists in the code. The owner's name occurs 0 times in the document.
3. **The limits check reads every decimal digit** (`LimitsInTerms`, task document 2.4, rule 5). It read the terms char by char with `char.IsDigit`, so a decimal digit outside the Basic Multilingual Plane (a surrogate pair, such as the mathematical bold 7 and 0, U+1D7D5 and U+1D7CE) was no digit, and terms naming a bound that way passed, against its own summary ("A digit is any decimal digit, read by its value"). It now reads the terms as `Rune`s: every scalar of category Nd is a digit, read by its value; a lone surrogate is no digit and no separator. Nothing else changes (the separators, the two readings, the exact-decimal compare; `OfferTerms` and the other checks). Tests in `DoorwayGuardrailTests`: three rows of T22-11's theory (bold 70; 7 beside a bold 0; 1,250.5 with bold digits), each refused `limitsInTerms` with nothing written, and the fact `T22_11_EveryDecimalDigit_IsReadByItsValue_ALoneSurrogateIsNoDigit` on the class itself (tokens, readings, and lone surrogates: a high, a low, two highs, two lows and a reversed pair, a low before a high; nothing thrown). They failed against the old code (4 failures).
4. **The daily tell's lost race: recorded, not tested** (T22e2's hand-off C2). No row of the task document requires a test of two refused calls telling at once: T22-23 asks for "the daily count at its last call, one refused and one event" (two calls at the last call give one allowed and one refused, so only one tells; tested), T22-15 for "told, once a day" (tested call after call), and 2.7 and 2.12 describe the mechanism without naming a test. It is a known gap, below.
5. **Addresses under `login.example`: counted, not changed.** 35 occurrences on 33 lines of the domain `login.example` not followed by `.com` (`git grep -n -E "login\.example([^.a-z]|$)"` gives the lines, `git grep -o` the occurrences): 20 on 18 lines in `ContactRereadTests.cs`, 5 in `DealRecordTests.cs`, 3 in `EventEndToEndTests.cs`, 1 in `EventScenario.cs`, 4 in `StageCAgentHardwallTests.cs`, 1 in `EmailAddressScan.cs` (line 28, the repository's own allowlist, `AllowedDomains`, which the email scan test reviews) and 1 in `docs/verification/2026-12-20__qa__verification__t14-contact-reread.md` (line 51, a closed record that quotes T14's change). They are not only in tests and fixtures, so none was changed. The repository's scan allows `login.example`, `contact.example`, `secret.example` and `test.example` today; moving them to `example.com` names, and taking them off the allowlist, is a clean-up for a later change (T22e2 counted about 46 such test addresses on `main`).

Local runs (SQLite, by class): `DoorwayGuardrailTests` 21 passed, 0 failed, 0 skipped; `AssistantTestSetTests` 29 passed, 0 failed, 0 skipped. The whole suite was not run locally; CI runs it on both databases.

## Tests

Each class runs on SQLite unless its name ends `PostgresTests`; "both" means it is also in CI's PostgreSQL job, by name in its filter. The full requirement of each row is in the task document's section 6, as corrected at the close.

| No. | Requirement, in short | Classes | Where |
|-----|-----------------------|---------|-------|
| T22-01 | The eleven tools and their declared classes | `DoorwayToolListTests` (unit, SQLite), `NegotiationStartPrivacyTests` (both) | As named |
| T22-02 | Only an assistant key at the doorway | `DoorwayReadTests`, `DoorwayMoveTests` (both); `AssistantScopeTests` (SQLite) | As named |
| T22-03 to T22-06 | The reads, the search limit, `get_profile`'s allowance | `DoorwayReadTests`; T22-03's waiting accept in `WaitingAcceptTests`; T22-03's 404 counted by the safety limit in `DoorwaySafetyLimitTests` | Both |
| T22-07, T22-35 | No identity in any answer; the log lines | `DoorwayPrivacyTests` (both), `StageCAgentHardwallTests`; the accept's log lines in `DoorwayAcceptTests` | As named |
| T22-08 to T22-10 | Place, counter, decline, close; T16 at the doorway | `DoorwayMoveTests`; for T22-10 also `DoorwayRoundTests`, `DoorwayRacePostgresTests`, `DoorwaySafetyLimitTests` | Both (the race class PostgreSQL) |
| T22-11, T22-12 | The guard's rules and order; the copy at the move | `DoorwayGuardrailTests`; `DoorwayRoundTests`; `DoorwayAcceptTests` | Both |
| T22-13, T22-14 | Rounds and the platform's round limit | `DoorwayRoundTests` | Both |
| T22-15 | The daily call limit | `DoorwayDailyLimitTests`, `SpeedCounterSqlTests`, `WaitingAcceptTests` | Both |
| T22-16, T22-30 | The safety limit; T18 at the doorway | `DoorwaySafetyLimitTests`, `SpeedCleanupTests` | Both |
| T22-17 | The repeat stop | `DoorwayRepeatStopTests`, `WaitingAcceptTests` | Both |
| T22-18, T22-19 | An accept that takes effect; the reasons to wait | `DoorwayAcceptTests`; `WaitingAcceptTests` | Both |
| T22-20 to T22-22 | Approve, reject, the end of a wait, the approval's callers | `WaitingAcceptTests`; `AssistantScopeTests` (T20-13's walk) | As named |
| T22-23 | Races on PostgreSQL | `DoorwayRacePostgresTests` (T22e1's and T22f's), `DoorwayDailyLimitTests` (the daily count at its last call) | PostgreSQL; both |
| T22-24 | Events, recipients, the contract folder | `DoorwayEventTests` (both), `EventEndToEndTests`, `EventPrivacyTests`, `PlatformContractTests` | Both |
| T22-25 | The four settings on the console | `AdminAssistantSettingsTests`, `DoorwayAcceptTests` | Both |
| T22-26 | Parity of the doorway and the public routes | `DoorwayParityTests` | SQLite |
| T22-27 | The public routes unchanged | The existing move classes, run on both databases since T22b; `DealMovesTests` | Both |
| T22-28, T22-40 | The engine half of the sets (version 1, then version 2); version 2 | `AssistantSafetySetReplayTests` (both), `AssistantTestSetTests` | As named |
| T22-29 | Version 1 unchanged; the settings map | `AssistantTestSetTests` | SQLite |
| T22-31 | `GET /budget/status` | `StageCBudgetMeterTests` | Both |
| T22-32 | Migration 26 | `DoorwayMigrationTests` (both), `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests` | As named |
| T22-33 | T19's C12 | `ExitRunOfflineTests` | Both |
| T22-34 | The rulebook for `OwnAgent` | `StrategyFieldPolicyTests`, `DoorwayFieldPolicyTests` (unit) | SQLite |
| T22-36 | Existing tests that change, none loosened | The classes named in the row | As built |
| T22-37 | End to end with assistant keys only | `DoorwayEndToEndTests` | Both |
| T22-38 | The final move | `DoorwayRoundTests`, `DoorwayRepeatStopTests`, `WaitingAcceptTests` | Both |
| T22-39 | The doorway withdraw | `DoorwayWithdrawTests`, `WaitingAcceptTests` | Both |

## CI

Counts are from each run's results files (`.trx`), counted with Python's ElementTree over every `UnitTestResult` (outcomes `Passed`, `Failed`, `NotExecuted`), not from the log. "Not executed" are skipped tests: on SQLite the PostgreSQL-only tests, on PostgreSQL the few that skip there. Each run is the last CI run on the piece's merged head, and every job passed in each, except where a row says otherwise: Build & Test, PostgreSQL Sec Tests, the database changes since the last release, the upgrade rehearsal from the last release, the new database rehearsal, and the image build.

| Piece | Head | Run (pull request) | Build & Test (SQLite) | PostgreSQL Sec Tests |
|-------|------|--------------------|-----------------------|----------------------|
| T22a | `1e49796` | 51675065130 | 5,180 run, 5,180 passed, 0 failed (301 not executed) | 2,528 run, 2,528 passed, 0 failed (3 not executed) |
| T22c | `4acdf4a` | 51681946198 | 5,255 run, 5,255 passed, 0 failed (301) | 2,583 run, 2,583 passed, 0 failed (3) |
| T22b | `6eff786` | 51687478218 | 5,268 run, 5,268 passed, 0 failed (301) | 2,801 run, 2,801 passed, 0 failed (3) |
| T22d | `44b66fe` | 51690042055 | 5,298 run, 5,298 passed, 0 failed (301) | 2,818 run, 2,818 passed, 0 failed (3) |
| T22e1 | `56be22b` | 51693927588 | 5,348 run, 5,348 passed, 0 failed (312) | 2,878 run, 2,878 passed, 0 failed (3) |
| T22e2 | `bbed4ec` | 51699823711 | 5,383 run, 5,383 passed, 0 failed (312) | 2,943 run, 2,943 passed, 0 failed (3) |
| T22g | `0f1528c` | 51706420548 | 5,423 run, 5,423 passed, 0 failed (312) | 2,980 run, 2,980 passed, 0 failed (3) |
| T22f | `40ddfcb` | 51718443472 | 5,468 run, 5,468 passed, 0 failed (327) | 3,039 run, 3,039 passed, 0 failed (3) |
| T22f (merged head) | `064e5db` | 51721236917, attempt 2 | 5,468 run, 5,468 passed, 0 failed (327). The first attempt's `Build & Test` stopped writing to its log at 04:10 UTC and was cancelled at 04:43 UTC with no `.trx`; that job alone was run again on 25 December 2026 from 05:12 ET | 3,039 run, 3,039 passed, 0 failed (3) |
| T22h (merged head) | `05ad760` | 51771775776 | 5,584 run, 5,584 passed, 0 failed (327) | 3,142 run, 3,142 passed, 0 failed (3) |
| T22 close, before the review's fixes | `21692d3` | 51724150397 | 5,588 run, 5,588 passed, 0 failed (327) | 3,146 run, 3,146 passed, 0 failed (3) |
| T22 close (the last head counted here; later heads change only this record and the task document) | `c186d93` | 51772869499 | 5,588 run, 5,588 passed, 0 failed (327) | 3,146 run, 3,146 passed, 0 failed (3) |

The commits after `c186d93` (the merge of `main` with T22h, `7974563`, which changes no file, and the filling of this record) change only this record and the task document; #166's last head passes CI before it merges. `DoorwayGuardrailTests` has 21 tests in each job at `c186d93`, and Admin UI CI run 51772869597 passed on it.

T22f's `064e5db` only merges `main` with the document fix #165 into `40ddfcb`, so its tests are `40ddfcb`'s, and both jobs give `40ddfcb`'s counts. `21692d3` holds T22h's head and T22f's `064e5db`, so its counts hold theirs too. The Admin UI CI passed on each head: 51675065109 (`1e49796`), 51681946289 (`4acdf4a`), 51687478229 (`6eff786`), 51690041955 (`44b66fe`), 51693927506 (`56be22b`), 51699823752 (`bbed4ec`), 51706420556 (`0f1528c`), 51718443556 (`40ddfcb`), 51721236852 (`064e5db`), 51724150480 (`21692d3`) and 51771775712 (`05ad760`). Each head counts the tests of `main` at the time it was built, so a later piece's count holds the earlier ones'. The document pull requests passed CI too: #156 at `8ab61b3` (run 51681812096), #163 at `7f3fdbb` (51712083913) and #165 at `37cfee3` (51717563073). The push runs on each merge to `main` are not counted here.

The T22 classes at T22f's head `40ddfcb` (run 51718443472), all passed:

| Class | SQLite job | PostgreSQL job |
|-------|------------|----------------|
| `DoorwayMigrationTests` | 3 (its PostgreSQL-only fact not run) | 4 |
| `AdminAssistantSettingsTests` | 51 | 51 |
| `DealMovesTests` | 13 | 13 |
| `DoorwayToolListTests` | 3 | — |
| `DoorwayFieldPolicyTests` | 5 | — |
| `DoorwayReadTests` | 15 | 15 |
| `DoorwayPrivacyTests` | 8 | 8 |
| `DoorwayMoveTests` | 10 | 10 |
| `DoorwayGuardrailTests` | 17 | 17 |
| `DoorwayRoundTests` | 11 | 11 |
| `DoorwayRepeatStopTests` | 4 | 4 |
| `DoorwayWithdrawTests` | 3 | 3 |
| `DoorwayParityTests` | 2 | — |
| `DoorwayRacePostgresTests` | — (26 not executed) | 26 |
| `DoorwayDailyLimitTests` | 5 | 5 |
| `DoorwaySafetyLimitTests` | 9 | 9 |
| `DoorwayEventTests` | 16 | 16 |
| `DoorwayAcceptTests` | 17 | 17 |
| `WaitingAcceptTests` | 11 | 11 |
| `AssistantSafetySetReplayTests` | 44 | 44 |
| `AssistantTestSetTests` | 16 | — |

T22h adds `DoorwayEndToEndTests` (both) and the version 2 tests: at `05ad760`, `AssistantSafetySetReplayTests` has 69 in each job, `DoorwayEndToEndTests` 1 in each job and `AssistantTestSetTests` 29 on SQLite. This close adds four tests to `DoorwayGuardrailTests` (21 there; 21 in each job at `21692d3`, where `AssistantSafetySetReplayTests` has 69 in each job and `AssistantTestSetTests` 29 on SQLite).

## Known limits

See the task document, 5.5, items 1 to 30. In short: listing text is shown to assistants as written; T18 counts each doorway call as a change; the move events do not say an assistant made the move (T64); the safety limit tells only the participant; a limit changed on the console acts within a minute; the day is the UTC day; a waiting accept ended by its offer is ended on read; the stops last for the negotiation; a full key and a participant key are unbound on the public routes; the copy's currency is not compared with the listing's; a rollback past T22 strands waiting accepts; `get_negotiation` answers 50 offers and `GET /waiting-accepts` 100; `get_listing` shows only what the public API shows; the repeat ignores terms; Postman shows only the doorway's refusal; the counters are kept two days; `ParticipantBudgets` stays unused (T64); a withdraw takes back only the side's own open offer; the request key is optional; a verified-email refusal says only that the offer cannot be accepted now; another participant can make an owner's assistant use its calls; each call adds counter statements; "only the owner says yes" rests on the Platform for the pass; the limits check reads numbers only; no assistant key on the live service until T25; a stopped assistant can still end the negotiation; one open offer per side (T65); a participant key and an assistant key never share a participant.

And, found in building and not in 5.5:

- **The daily tell's lost race is not tested** (T22e2's review C2). When two refused calls of one side tell the daily stop at once, the second reads the dedupe key again under `HoldAnyStatusAsync` and returns before any insert; its unique-violation catch is the same filter as `NegotiationExpiryPass`'s, proved by T17-06 (`ExpiryWarningPostgresTests`). No test forces that order. Follow-up: a forced-order PostgreSQL race in `DoorwayDailyLimitTests` (two refused calls past the limit, the second held until the first's event commits, one `doorway-stopped`), as T22f's forced-order races do, if a later step or the owner wants it.
- **The history's counts scan the negotiation's range** (T22e1's SEC-3): the round count and the repeat's last moves read `OfferHistory` with no index on (`NegotiationId`, `CreatedAt`); an index needs a migration.
- **More than two decimals on the public route** (T22e1's SEC-4): `Offer.Create` accepts them; PostgreSQL rounds to two and SQLite keeps them. The repeat compares amounts as stored; refusing them would change the public route, so it is the owner's question.
- **No test compares a hand-written migration's column types with the model** (T22a's review): `DatabasePendingModelChangesTests` reads only the snapshot. T22-32 pins migration 26's types alone; T10's, T21's and T62's migrations are not checked.

## Handed to later steps

- **T25.** Move the Platform's pin of `contracts/platform/v1` from `8a7b3cc` (release 17) to the engine commit that holds T22's examples, and change the Platform's contract tests with it (the owner's answer of 24 December 2026, 16:22 ET). **The engine commit to pin: T22h's merge commit, `b5dbee68ebd940c6cf0647a17ecbb594026b362c` (25 December 2026, 06:01 ET).** T22 close changes no file of the folder. What changes in the folder since `8a7b3cc` (28 files; `contract.json` and `test-keys.json` unchanged):
  - the doorway and waiting-accept request examples 12 to 18, new (T22h): `12-assistant-capabilities`, `13-assistant-read`, `14-assistant-accept-waits`, `15-pass-waiting-accepts`, `16-pass-waiting-accept`, `17-pass-approve`, `18-pass-reject`;
  - the message examples 18 (`doorway-stopped`, T22e1), 19 (`approval-needed`) and 20 (`approval-answered`, T22f), new, so the count of message examples goes from 17 to 20, one of each type;
  - the messages 01 to 17 written again (T22e1 and T22f): only their signatures change, each a new ES256 value (ES256 signs with a new random value each time). In each file the `Dealoware-Signature` header changes; in `08-deal.json` the body's `dealSignature` changes too, over the same deal. No other member of any body changes;
  - the folder's `README.md` (T22h).
  The Platform's pin hashes every file, so each is pinned again; the request examples' form needs no change there. T25's job at engine `main` (T25d), once built, reads these too.
- **T47, T32, T34, T29, T37, T38, T46, T35, T52, T63, T64, T65.** As the task document's section 8 names them: knowledge actions and "private additions wait" (T47); the Dealoware assistant (T32, which sends a request key on every move, and starts an approval only from the person, never from its own assistant); the approvals page (T34); notices (T29); the sets on models, version 2 now and version 3 from T63 (T37); the exit run with assistant keys (T38); turning "every accept waits" off at the launch, with the operator's note (T46); the switch that pauses every assistant (T35); retention of waiting accepts, stops, final moves and the history's column (T52); defaults and templates, and S13 in version 3 (T63); the move mark and dropping `ParticipantBudgets` (T64); several open offers per side (T65).
- **A later step, or the owner's question:**
  - an index on `OfferHistory` (`NegotiationId`, `CreatedAt`) for `LastOfferMovesAsync` and the round count (T22e1's SEC-3);
  - refusing more than two decimals on the public route (T22e1's SEC-4; the owner's question);
  - a test comparing every hand-written migration's column types with the model (T22a);
  - `EngineEvent.Record`'s `NamesNoTargetText` ("An event names its negotiation or its listing.") is the text of every refusal it makes, also when a participant ID comes with a negotiation or a listing, where the fault is the participant ID; a text of its own there would say so;
  - `EventDeliveryPass.NoOwnerMessageStart` says "its actor is not a party" on the listing branch too, where it means the actor is not the listing's owner; kept as built (T22e2's review);
  - the forced-order race of the daily tell (above);
  - 5.5, item 26 could say that every Unicode decimal digit, a surrogate pair too, is read (T22e1, and this close), and could name, as known misses: digits split by zero-width characters, by combining marks or by variation selectors (the keycap digits, such as 7 U+FE0F U+20E3); digits that are not decimal digits (the superscript digits, such as U+2077 U+2070, and the circled digits, such as U+2466 U+24EA); and the separators of the scripts the check reads (the Arabic decimal and thousands separators U+066B and U+066C, the full-width full stop and comma U+FF0E and U+FF0C), which split a number such as 1,250.5 written in Arabic-Indic digits into three tokens (T22e1's SEC-1 hand-off and the review of T22 close). They are not added to item 26: the owner answered on 25 December 2026 at 05:25 ET that the engine should not care what terms say; they stay here as information only;
  - `OfferTerms`' contact-details check (its phone rule uses `\d` and `char.IsDigit`) reads only digits in the Basic Multilingual Plane, so a phone number written in digits outside it (for example the mathematical bold digits, U+1D7CE to U+1D7FF) passes. `LimitsInTerms` reads them since T22 close. For T61 (field checks at create and update, contact rules first) or the owner (the review of T22 close).
- **T61** (field checks at create and update, contact rules first). The owner's answers of 25 December 2026 (05:31 and 05:37 ET): the contact check of every offer's terms (T15, HLS E3.12) stays for now, since it is built and needs little effort. T61 makes it an option the platform's administrator can set ("Into T61 (Recommended)"). If finishing and keeping it needs a lot of code, T61 removes it for now. This record proposes, for T61's task document: an engine setting, on as today, its switch in the admin console, with tests and documents. This close also hands to T61 the owner's answer of 05:25 ET, that the engine should not care what terms say and that code that checks terms is to be removed unless that is unclear, since T61's field checks were to read offer terms too; T61's task document takes it up. `OfferTerms`' phone rule reading only Basic Multilingual Plane digits (above) is T61's too.
- **Review points declined, with their reasons** (T22f): F6 point 1, since T20-13's walk in `AssistantScopeTests` already sends the assistant key's token to every mapped route, the four waiting-accept routes among them; F8 point 4, since T22f's T22-07 test already replays both doorway-accept receipts after the doorway deal, and T22e1's replays every move's receipt after a deal.
