# T12: closing record (starting a negotiation from a listing)

| Field | Value |
|-------|-------|
| Scope | Closing T12 of the General Plan (Stage 1): starting a negotiation from a listing, and retiring the call that names the other participant. HLS items E3.1 and E3.2. The implementation plan's section 6 ("Closing T12"), item by item against the General Plan's "When a task is closed" list |
| Documents | [Architecture step](../architecture/2026-11-30__sa__architecture__t12-start-from-listing.md), [specification](../specs/2026-11-30__spec__spec__t12-start-from-listing.md), [implementation plan](../plans/2026-11-30__devplan__plan__t12-start-from-listing.md) |
| Branch | `claude/t12-close` from `main` at `4841155` (T11's closing pull request #116 merged); this pull request |
| Date | 2026-12-03 |
| The owner's decisions | PRD decisions 79 to 85 (29 November 2026), his answer to the architecture step's question 1 (2 December 2026, 15:06 ET: the buyer's own intent is any text in T12; the field checks come with T61), and his answers on the two known limits (3 December 2026, 07:37 ET: both accepted, section 3). Times are ET |
| Result | **T12 closes** when this pull request merges with CI green on `main` |

## 1. What was merged

| Pull request | What | Merged (ET) | Merge commit | Record |
|--------------|------|-------------|--------------|--------|
| #112 | The three task documents | 2026-12-02 18:41 | `3c0b9ac` | [T12 documents](2026-12-02__qa__verification__t12-documents.md) |
| #113 | T12a: the start from a listing, the table of 24 intent pairs, the migration widening `PartyBIntent` to 256 characters on PostgreSQL, about 150 existing starts moved, tests T12-01 to T12-18 and T12-20 | 2026-12-02 20:25 | `00e2399` | [T12a](2026-12-02__qa__verification__t12a-start-from-listing.md) |
| #115 | T12b: the README, both Postman collections and their hygiene check (T12-21, its Postman part), the upgrade rehearsal (T12-19), the speed-proof tool (T12-22) | 2026-12-03 04:29 | `a231c51` | [T12b](2026-12-03__qa__verification__t12b-start-callers.md) |
| This pull request | This record; the owner's answers on the two known limits in the architecture step (section 8.3, two rows of section 7, the Result row) and in the specification (§6.2, the owner's answers row); the field-check step named as T61 wherever the documents said it was still to be added | when it merges | on merge | This record |

Each piece had one independent, adversarial reviewer who did not write it, and merged only with all nine CI checks passing on its pull request. CI passed on `main` at `4841155` (run 47105107395), which holds T12a and T12b.

## 2. The General Plan's closing list, item by item

| Item | How T12 meets it |
|------|------------------|
| 1. Merged, automated tests pass | #112, #113 and #115 are merged, CI is green on `main` at `4841155`, and this pull request merges only with its nine checks passing |
| 2. The spec's tests pass; each HLS item has one | T12-01 to T12-18 and T12-20 to T12-22 are in the repository, each engine test carrying its number. T12-19 is, as spec §14 defines it, CI's upgrade rehearsal (the start in `scripts/upgrade-rehearsal/records.mjs`) and its one manual run against T12a's merge. Spec §14 maps every rule of E3.1 and E3.2 to its tests. Two rules rest on later steps, as §14 says: a suspended party (T24; the owner's stand-in is T12-07) and a party without a verified email (T20) |
| 3. Security review passed | Each piece's adversarial review, in its record: no blocker and no should-fix left open. Neither review found a blocker or a should-fix in the code, so no re-review was needed; T12a's nit fixes passed CI, and T12b's one should-fix was a flaky check, re-run green. The typed intent is not checked in T12 (the owner's answer of 2 December 2026, PRD decision 86). The field-check step that checks it is in the General Plan as T61, from version 11 (plan section 6). The two known limits are accepted by the owner (section 3) |
| 4. Existing data survives; the previous release still runs | T12-18 (the migration), T12-20 (negotiations made the old way are left as they are), and T12-19: the upgrade rehearsal from `release-8` passes in CI on every pull request and on `main`, by the fallback that the T12b record describes; the manual run against T12a's merge proved the new body's path (T12b record, run 47032992779) |
| 5. Contract tests, where the task touches the Platform contract | Not touched: the Platform is not built. The start's body is part of the API the Platform will call (T25 onward); T25's contract tests hold its new shape |
| 6. Alerts and an operator's note | No alert is added: the new refusals are 400 and 409, never a server error, and write no line at Error. The operator's note is the implementation plan's section 7 |
| 7. The General Plan's private tracker names the proof | The three pull requests, the piece records, this record, and the open item below |

## 3. The two known limits, accepted by the owner

Both were asked of the owner before this pull request, each as a plain question with a recommended answer; he answered on 3 December 2026 at 07:37 ET, both as recommended (architecture step, section 8.3).

1. **The owner's opaque ID in the start's answer: accepted.** Starting and closing on many listings can show which listings share an owner, never who the owner is. PRD CON-1 allows it; T18's speed limits and daily start limit bound it.
2. **An owner deactivated in the instant after the start reads the owner: accepted until T24.** That one start gets through (spec §6.2). T24's suspension settles it.

## 4. What T12 leaves, and where it is tracked

- **The rehearsal's fallback.** `scripts/upgrade-rehearsal/records.mjs` sends the old body only on release 8's exact refusal. It is removed in the first pull request after T12's release tag, when the previous release has T12; the script's comment says so. The General Plan's private tracker holds it as an open item.
- **The release.** T12 goes out with T11 in one release 9, by the owner's answer of 3 December 2026 at 07:37 ET, with his recorded OK and by the procedure built in T09. The implementation plan's section 7 is T12's part of the note. Releasing is not part of closing.
- **Later steps named by the documents,** among them (architecture step, section 6): the owner's move of a listing with open negotiations (T13, GA O14), the daily start limit (T18), suspension (T24), verified email (T20), the field checks of the buyer's own intent (T61), the Platform's contract tests (T25).
- **Recorded nits** in the piece records stay as recorded there: T12a's nit 2 and its information item 6, and T12b's nits 2 to 5, none of which changes behaviour.

## 5. The review

One independent, adversarial reviewer, who did not write this pull request, checked the record against the plan's section 6, GitHub's merge facts and CI runs, the tests, spec §14, the piece records and privacy. Verdict: fix first; two should-fix findings and six nits, all fixed with this record.

| # | Severity | Finding | What was done |
|---|----------|---------|---------------|
| 1 | Should fix | The architecture step (sections 2, 4.5 and 5) and spec §4.3 still said the field-check step was "to be added to the General Plan" | Fixed: they name T61 of the General Plan, from version 11; the dated answers gain "now T61"; the architecture step's section 6 gains a T61 point |
| 2 | Should fix | Section 4 named "T12a's nits 2, 4 and 6"; nit 4 was fixed and item 6 is information | Fixed: nit 2 and information item 6 |
| 3 | Nit | The confirmation that the field-check step is in the General Plan was only implied | Fixed in section 2, item 3 |
| 4 | Nit | "Each test carrying its number" included T12-19, which is the CI rehearsal | Fixed in section 2, item 2 |
| 5 | Nit | The "This pull request" row of section 1 was a cell short | Fixed |
| 6 | Nit | The list of later steps was incomplete | Fixed: "among them", with a pointer to the architecture step's section 6 |
| 7 | Nit | The plan's "re-review" was dropped without a word | Fixed: section 2, item 3 says why none was needed |
| 8 | Nit | The architecture step's Result row and the spec's "The owner's answers" row did not mention the 3 December answers | Fixed |
