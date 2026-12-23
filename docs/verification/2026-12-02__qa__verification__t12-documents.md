# T12 documents: the review

| Field | Value |
|-------|-------|
| Scope | The three T12 task documents: the [architecture step](../architecture/2026-11-30__sa__architecture__t12-start-from-listing.md), the [specification](../specs/2026-11-30__spec__spec__t12-start-from-listing.md) and the [implementation plan](../plans/2026-11-30__devplan__plan__t12-start-from-listing.md) |
| Branch | `claude/t12-start-docs` from `main` (`29cb6b2`): the documents `75cc7a3`; the owner's answer to question 1 `73ff1ae`; the review's fixes `7c9199a`; the re-check's fixes in the commit that adds this record |
| Date | 2026-12-02 |
| Review | One independent reviewer, who did not write the documents. It read them only, and changed nothing. It checked them against the owner's answers (PRD version 12, decisions 79 to 85, and his answer to the architecture step's question 1 of 2 December 2026) and against the code at `main`. A re-check read the fixes. |
| Result | **Accept after these fixes.** All ten findings and the five re-check items are fixed. Findings 1 to 5 had to be fixed before T12a is built. |

## Findings

| # | Finding | How it was closed |
|---|---------|-------------------|
| 1 | The speed-proof tool's write timings would fail every start after T12. The filled table's owners have no participant row (`tools/Dealoware.SearchProof/DataMaker.cs:56-70`; `tools/Dealoware.SearchProof/ListingPlanner.cs:325-326`), and the sample leaves out the caller, the one owner with a row (`tools/Dealoware.SearchProof/WriteTimer.cs:235`), so every start would meet "owner not found". | Spec §11.5, rule 2, and the plan's T12b row: before the starts, the tool writes an active participant row for each sampled owner, with the owner ID as its `Sub`, straight to the database as it already writes participants (`DataMaker.cs:174-186`). T12-22 checks it. |
| 2 | Two more existing tests change with the new start. `ListingLargestReadTests` counts the start's listing reads, which become two, one inside the transaction. `ListingStartTests.T10_18_TheExistingChecks_StillComeFirst` has the owner start on their own Paused listing, which becomes 409. | Spec §12, rules 8 and 9, with the new assertions; plan item 8. |
| 3 | The cases of a second live negotiation between the same two participants were incomplete. In `ListingPauseRemoveTests.cs:377-400`, `lapsed`, `closed` and `expired` all need another participant. `ListingRaceRemoveTests.cs:63-71` needs one too, if its deal holds a live negotiation. | Checked: `DealAsync` does hold one (`:1017-1022`). Spec §12, rule 5, and plan item 5: one further participant serves each test's three starts in turn. |
| 4 | A listing still in search that answers "not taking new negotiations" shows that its owner is inactive or removed. | Recorded as a residue until T24 leaves such owners' listings out of search: spec §3.5, architecture step §4.5 and §6. |
| 5 | A retired field with a value that is not a string would be refused by the web framework with a bare 400 before sign-in. | The two retired properties are typed `JsonElement?`, so any JSON value reaches the engine's own refusal. Spec §3.2; T12-02 sends a number, `true`, an object and an array. |
| 6 | The wording of the owner's 2 December answer: every field is checked at creation and at every update, with contact details as the first rule and meaning as the second, not for contact details only. His later request for a chain of adapters was not mentioned. | Reworded in all three documents, with one line on the chain of adapters where the later step is described. |
| 7 | Row 4 refused every control character, which narrows "any text". Only U+0000 is a technical need. | Row 4 refuses only U+0000, after trimming. Spec §4.1, rule 2; T12-03. |
| 8 | Both intents are now text from the other side, and the inbound connectors deliver them to the other side's assistant. | A row in the architecture step §4.5: they are data, never instructions (`src/Dealoware.Api/Endpoints/InboundConnectorEndpoints.cs:154-155`, `:226-227`). |
| 9 | Public hygiene: the live engine's expected negotiation total and a line on test data; mentions of the owner's machine; a quoted line of a private document. | Moved to the private release note, removed, and paraphrased. |
| 10 | Small points: rule map rows; which body the rehearsal used; where the owner is looked up; the "one ordered list" wording; the file count; the estimate for T12a. | Rows added and moved; the rehearsal prints which body each start used, and T12-19 cites it; the endpoint looks the owner up before it calls the factory; the estimate widened, above the measured range, and said so. |

## Re-check

The re-check closed all ten findings and asked for five small edits, all made:

1. No vendor name, no hour and no step number in the line on the chain of adapters.
2. The architecture step's list of new refusals names the U+0000 refusal, not control characters.
3. The file counts: 90 inline bodies in 15 files, 88 of them in 13 test files and one in each of T10's two helper files; about 150 starts in 24 files.
4. The read inside the start's transaction is read committed on PostgreSQL; the test class runs on SQLite too.
5. In `ListingPauseRemoveTests`, the read that expires `expired` (`:403`) moves to the further participant too.

## Not done here

Nothing is built. The owner's answer to question 1 makes a new General Plan step beside T23. Adding it to the General Plan is a private document change, outside these documents; T12's closing pull request confirms it (plan, section 6).
