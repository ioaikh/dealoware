# T13 documents: the review

| Field | Value |
|-------|-------|
| Scope | The three T13 task documents: the [architecture step](../architecture/2026-12-03__sa__architecture__t13-agreed-state.md), the [specification](../specs/2026-12-03__spec__spec__t13-agreed-state.md) and the [implementation plan](../plans/2026-12-03__devplan__plan__t13-agreed-state.md) |
| Branch | `claude/t13-docs` from `main` (`29cfc49`): the documents `aa79b3a`; the review's fixes `d66d186`; the re-check's three nits in the commit that adds this record. Pull request #119 |
| Date | 2026-12-03 |
| Review | One independent, adversarial reviewer, who did not write the documents. It read them only, and changed nothing. It checked them against the owner's six answers of 3 December 2026 (PRD version 15, decisions 91 to 96; GA version 14, C18), HLS version 14 (E1.3, E1.4, E3.5, E3.6, E3.11, E3.13, A1, A6) and GP version 13 (T13's row and the rows after it), against the engine code at `29cfc49`, and against T12's documents and their review. It traced every writer against the lock order on PostgreSQL read committed, checked the new table against the release migration rules, and counted the accept calls the tests make (58 in 14 files, as the specification says). A re-check followed the fixes. |
| Result | **Accept after these fixes.** No blocker. Six should-fix findings and eight nits, all fixed; the re-check accepted them and left three nits, also fixed. Nothing in the documents is a new question for the owner. One point may reach him with T13's release note: the rollback path (finding 6). |

## The writer's choices, as judged by the review

| Choice | Judgement |
|--------|-----------|
| Placing and countering also check the negotiation inside their transaction | Right: without it an offer could enter a negotiation that has just become Agreed or Paused |
| Decline and a party's close do not claim the listing row | Right: they lock the negotiation, then its offers, the tail of the lock order; no lock cycle |
| The owner check is "the owner is one of the two parties", refused only when the deal would reserve | Right, and narrower than the groundwork's note |
| The accept expires lapsed Open negotiations instead of pausing them; "end time wins" | Right, by decision 95 |
| The pause limit is applied only by the task, not when a negotiation is touched | Acceptable: Paused negotiations exist only on Reserved listings, which take no start, and only closing is allowed in them |
| The operator cannot cancel a frozen offer in a Paused negotiation | Not a new question: HLS E3.11 ("no action … except closing it") and decision 94 settle it |
| The pause limit's range (1 to 90 days), a pass every 60 s, the setting's key, the routes `/complete` and `/reopen` | Left to the task by HLS §6 |
| The owner-move refusal is built in T13a | Right: decision 81 needs it before an accept can reserve a listing |

## Findings

| # | Severity | Finding | How it was closed |
|---|----------|---------|-------------------|
| 1 | Should fix | The new set-based offer cancels would also write soft-deleted offers, which the built code skips and two tests pin | Every T13 statement on negotiations or offers skips soft-deleted rows (spec §2 and each statement) |
| 2 | Should fix | Complete and reopen did not say what happens when one negotiation's write matches nothing | Such a negotiation is skipped; only a lost listing claim gives 409 (spec §7, §13, T13-24) |
| 3 | Should fix | One pass of the pause-limit task might never end on a row that always faults | Due rows are read in order of ID after the last seen, each tried once per pass (spec §9.2; T13-26 adds a row that always faults) |
| 4 | Should fix | The accept must catch only the reservation index's unique violation; the statement order was not the real one | Only `IX_ListingReservations_ArtifactId_Holding` is caught; the reservation is saved explicitly while the listing row is held; T13-09 and T13-10 follow (spec §4.3) |
| 5 | Should fix | Missing races: two accepts of two offers in one negotiation; a party move racing an accept that pauses its negotiation; the owner as party A reserving | §13 rows; new tests T13-39 and T13-40; T13-07's positive case |
| 6 | Should fix | A rollback runs the previous release's migrate, which refuses a table missing from its lists; the documents claimed more than is proven | The documents claim only that the previous release's API runs on the new schema. T13a adds a rehearsal step that runs the previous release's migrate after this commit's; if it refuses, the rollback path goes to the owner with the release note (recommended: skip the previous release's migrate, the schema being ahead) |
| 7 | Nit | A wrong citation of `EngineUnitOfWork.cs` | `:36-74` |
| 8 | Nit | The plan overstated what `main` allows between T13a and T13b | Wording corrected; the two console changes stay in T13b |
| 9 | Nit | The tests' wait detection sees any row-lock wait, not which row | Reworded (spec §17.2 rule 5, §13, T13-11) |
| 10 | Nit | What the operator's soft delete does in a Paused negotiation was not stated | It stays as built (moderation); the delete screen counts Open and Paused as live (T13b, T13-32) |
| 11 | Nit | The browser-test seed could break the rule that Paused exists only on a Reserved listing | The seed holds a Reserved listing with its reservation and a Paused negotiation; the new table is emptied first |
| 12 | Nit | Small test gaps | The inbound connector on a Paused negotiation; `PausedAt` kept when a negotiation ends |
| 13 | Nit | A private label was quoted | Paraphrased |
| 14 | Nit | A point for T21 | Recorded in the architecture step §6 |

## Re-check

The re-check confirmed all fourteen findings fixed at `d66d186`, found nothing private added, and left three nits, fixed with this record:

1. The new rehearsal step accepts exit 0 as well (once the previous release has T13 and knows the table), or exit 1 with the refusal and no grant changed; its search-text refill may run before the refusal.
2. T13-26: under the reads by ID, the same pass ends every other due row.
3. Plan §6: about 30 new tests, and the race tests at 10 hook sites.
