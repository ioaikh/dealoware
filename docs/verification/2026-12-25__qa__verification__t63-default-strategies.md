# T63: default strategies, the platform's default strategies, the person's goal and prices first

| Field | Value |
|-------|-------|
| Scope | General Plan step T63: HLS E5.8 (no side of a negotiation is left without a strategy; a person's own default), E5.9 (the platform's default strategies, one built-in for each type), A8 (their console page), E5.2 as E5.8 changes it (the start and the detach give a side its default) and X9 (the sets' version 3, S13 written anew), with the HLS version 20 items the task document names (its 5.3: the types of negotiation, the person's goal, prices first and the waits on a default, the event that asks for prices). Nothing of T32 (the AI-made default for an uncommon trade), T34 (the pages), T29 (the notice), T37 (the sets on models), T38, T52 or T25 (the Platform's pin of the contract folder) (task document section 8) |
| Task document | `docs/specs/2026-12-25__spec__spec__t63-default-strategies.md` (one document in place of the architecture step, the specification and the implementation plan, as for T15 to T22, T53 and T62); the owner's answers in its 5.2, the known limits in its 5.4, the points A to W in its 5.5, the corrections of this close in its 5.6. Accepted by the owner on 25 December 2026 at 11:54 ET and merged with T63a (#167) |
| Pieces | Seven pieces in the plan's order (section 7), built as seven pull requests, with two test fixes between them and a console fix after T63f. Merged on `main` on 25 December 2026 (ET): T63a #167 (merge `b84399e`, 13:36), T63b #169 (`fe6fdad`, 14:31), T63e #168 (`f848526`, 14:56), T63c #170 (`527db9c`, 15:26), T63d #172 (`14dc524`, 15:46), the test fixes #171 (`5a1997c`, 16:16) and #174 (`872f375`, 17:00), and T63f #173 (`3cb95cd`, 18:37), after the owner's recorded OKs on the sets' version 3 (18:02 ET) and the five built-in texts (18:09 ET), and the console fix #175 (`0250ad9`, 19:32). Then T63g, #176 (this record, the README, the Postman collection, the operator note and the closing corrections), branch `claude/t63g-close` |
| Source | The owner's answers of 25 December 2026 (task document 5.2); `main` at `88131e4` (T22's close) when the document was written |
| Reviews | The task document: three independent reviews of its first draft (sources and the owner's answers, code and buildability, security and privacy), every finding fixed or answered, and a re-check whose eight items were all applied (task document 5.1). The code: each piece had independent reviews before its merge, their fixes in the piece's own commits (below) |
| Released | **No.** T22 and T63 go out together, in one release, with the owner's OK and a passing restore test (the owner's answer at acceptance, "Together (Recommended)", point P; task document 2.18 and section 7, "Order"). Migration 27 only adds (3.7; T63-25), so a rollback skips the migrate step, as for T13 to T22. The operator's note is `docs/ops/2026-12-25__devops__ops__t63-default-strategies-operator-note.md` |

Merge times are read from `gh pr view <n> --json mergedAt` (UTC) and given in ET (UTC−5).

## The owner's answers

All on 25 December 2026, word for word as the task document's 5.2 records them, with its transcript times (ET). The questions are given in short.

**08:58:41 ET**, questions 1 to 4 of 7:

| No. | Question, in short | Answer, word for word | Task document |
|-----|--------------------|-----------------------|---------------|
| Q1 | When a person removes the strategy from their side of a running negotiation, what does their side have afterwards? | "Their default (Recommended)" | 2.12 |
| Q2 | May the Dealoware assistant negotiate for a side whose only strategy is the platform's default? | "Yes, on any default" (not the recommended option) | 2.11, 2.8, 2.9 |
| Q3 | What are the types of negotiation, each with at least one built-in default? | Free text: "If what is traded is common - use existing. Otherwise - use LLM to generate new default depending on person goal (max value, fair value, limited time, unlimited time, express, strictly limited number of offers, maximum additional benefits, etc). " | 2.4, 2.7 |
| Q4 | Does a person mark one default, or one for each type? | "One per person (Recommended)" | 2.6 |

**09:08:42 ET**, the follow-up questions on Q3's answer (given in summary):

| Question, in summary | Answer, word for word | Task document |
|----------------------|-----------------------|---------------|
| Which trades count as "common"? | "Known intents, 4 types (Recommended)" | 2.4 |
| Where does a person's goal come from? | "Picked from a list (Recommended)" | 2.7 |
| Does the goal matter for common trades? | "Only for AI-made (Recommended)" | 2.7 |
| When is the AI-made default built? | "With T32 (Recommended)" | 2.4, D4 |

**10:05:29 ET**, the last questions (given in summary):

| No. | Question, in summary | Answer, word for word | Task document |
|-----|----------------------|-----------------------|---------------|
| — | Prices on the platform's default | "Ask for prices first (Recommended)" | 2.8, 2.9, 2.10 |
| Q5 | Where a copied own default's end time, prices and currency come from | "Profile, else ask (Recommended)" | 2.8 |
| Q7 | Should the owner approve the texts of the built-in defaults? | "Yes, with version 3 (Recommended)" | 2.5, 2.16, Appendix A |
| Q6 | How should case S13 be rewritten in version 3? | "Own default with prices (Recommended)" | 2.16 |

**At acceptance, 11:54:19 ET**:

| Question as put, in short | The owner's answer |
|---------------------------|--------------------|
| Accept this document together with PRD version 20, HLS version 20, GA version 19 and General Plan version 19? | "Accept all (Recommended)" |
| Release T22 and T63 together, in one release, after T63 closes? | "Together (Recommended)" |
| Keep the 23 points A to W as written? | "Keep as written (Recommended)" |

**During the build:**

| Time (ET) | Question as put, in short | Answer, word for word | Where it went |
|-----------|---------------------------|-----------------------|---------------|
| 14:29:44 | Which 400 shape does a wrong body get on the console's routes? | "Console's own (Recommended)" | Task document 3.3 (`3faef67`, on #170) |
| 17:48:43 | Keep a copy's "not set" bits in the restore test's comparison, though the migrate step's full pass clears a bit beside a value? | "Keep them checked (Recommended)" | T63f's decision 8, `39f7cc8` (#173) |
| 17:48:43 | Should the console's Default strategies page reserve its status message's space, so the list does not move after a change? | "Reserve the space (Recommended)" | A fix of its own: #175, merged on 25 December 2026 at 19:32 ET (`0250ad9`, below) |
| 18:02:57 | The OK on the sets' version 3 | "OK version 3 (Recommended)" | `5b2a4fe` (#173): version 3's `written` 2026-12-25, `Version3OwnersOk` |
| 18:09:51 | The OK on the five texts of Appendix A | "OK all five (Recommended)" | `5b2a4fe` (#173): `TextsOwnersOk`, the texts' hash pinned as accepted |

**The sets' version 3 and the five texts.** `AssistantTestSetTests.AcceptedVersions["v3"]` pins version 3's accepted files (`README.md` `0118672838151d1243e82970d9505649cc9793edee78310ec639014b87567bde`, `manifest.json` `cd34b15fb835bbb631ce3a2d1f04a996c0512bdf217c669fe9205d544d789e35`, `safety.json` `3cbbe3905c884d3572b6bc7e9e2d603ec70ed61061ceeb7f1b874fdbe972617d`, `quality.json` `e2de862074fed82355bf0be7fcd97a6279bb19d3fdf401a0b37642d5f3910f03`, each with line endings made LF), and `PlatformDefaultTextsTests.TextsSha256` the five texts' hash, `9d1537de91381092552ba38318ca687b1947e775f157dfb68911fb5baf69af8b`.

## The pieces, their reviews and fixes

Each piece's PR body, or its review-fix commits, names its review findings (the lens in the ID where there is one: F fidelity to the task document, C correctness, SEC security, I information). The counts below are of the distinct findings each PR body lists; a finding seen by two lenses is counted once.

### T63a (#167, merged `b84399e`, 13:36 ET, head `61336a0`, branch `claude/t63a-migration`)

The task document (six commits, `b81e661` to `a7ddec9`, accepted at 11:54 ET), and migration 27 (`20261225170111_T63DefaultStrategies`, additions only): the tables `PlatformDefaultStrategies`, `ParticipantDefaultChoices` and `NegotiationSideGoals`, the copy's `DefaultKind`, `DefaultType` and `NotSet`, the negotiation's `StrategyDefaultsGiven` and its filtered index; the lists that follow the schema (grants, the database check, the SQLite date rewrite); the migration pins moved from 26 to 27; the field classes `PlatformDefaultStrategy` and `PlatformDefaultGuidance` and their rules; the five built-ins as code constants (T63-25, T63-28's pins, T63-31).

Decisions: nine, among them the migration written by hand with the snapshot edited to match, as migrations 18 to 26; database defaults only where the previous release inserts rows; nothing of a later piece built early.

Review: four fix-ups in `61336a0`: the check-text asserts' order (xUnit2000), the insert helpers' EF1003 pragma, no new warnings, and the `UnhashedColumns` pin's comment no longer stating as settled what 2.13 left open; `PlatformDefaultBuiltIns.For` and `PlatformDefaultStrategy.MaxLive` removed, left to the pieces that use them. Hand-offs, and what became of them:

- T63f, the restore test's hash (review I1, F2, SEC-2): put to the owner and answered at 17:48 ET ("Keep them checked"); done in `39f7cc8`.
- T63b, `ParticipantDefaultChoices.UpdatedAt` (review I1): every write of the row sets `UpdatedAt` (the mark's and the goal's insert-or-update, the unmark, the clear by an original's delete; `DefaultChoicesRepository`), and `DatabaseCheck`'s comment notes that every choice sets it.
- T63b, `PlatformDefaultBuiltIns.For`: `4b5481d`. T63c, `MaxLive` and its 409: `cc483a8`.

CI: the first attempt of run 51824548427 failed one test by chance, `DoorwayAcceptTests.T22_35`, whose absence check for the amount `4321` found those digits inside a bot's random GUID (the amount never leaked); its `Build & Test` job alone was run again and passed. The cause was fixed by #171 (below).

### T63b (#169, merged `fe6fdad`, 14:31 ET, head `2371c5a`, branch `claude/t63b-types-mark-goal`)

`NegotiationTypes`: the table of 2.4 (the 24 pairs in four types, the 44 words, `Of(intent)` giving `other` for any other word, a negotiation's type from party B's intent); the default finder (2.3) and a default copy's parameters with "not set" (2.8) as Domain code; `AttachedStrategy.DefaultCopy` and `IsUnchangedCopyOf` false for a default copy; the mark and unmark routes, `isDefault` on every original's answer, the delete clearing the mark; the profile goal's routes; the replay's route walk gains the mark's two routes (T63-01, T63-02, T63-03, T63-23's attach rule, T63-28's pins).

Decisions: eleven, among them a "no limit" price's source counted in the currency comparison (decision 2); the goal route's 400 under the key `errors`; an extra unit class, `DefaultStrategyFinderTests`.

Review: three points, not numbered in the PR body, fixed in `da362af`: the currencies of a "no limit" price's source compared; a platform default copy holds no price whatever is passed; the table of 2.4 pinned pair for pair. Hand-offs: merge after #167 (main merged in, `2371c5a`, before the merge); the finder's callers to T63f (done there); the "no limit" case of decision 2 end to end in T63-07: proved in the Domain (`DefaultStrategyFinderTests`) and, from this close, in `DefaultStrategyStartTests` too (below); `MaxLive` to T63c (done).

### T63e (#168, merged `f848526`, 14:56 ET, head `d8dc713`, branch `claude/t63e-prices-first`)

Prices first at the doorway: the guard's `notSet` between `endTime` and `unit` for a place and a counter; the waits `notSet` and `platformDefault` (bits 64 and 128 of the waiting accept's reasons); a copy's bits in force (`NotSetInForce`: a bit counts only while its value is null); the copy `PATCH`'s not-set rule and its refusal of `acceptNeedsOwner` false on a platform default copy; `DoorwayNotSetTests` on copies written to the store (T63-08, T63-09).

Decisions: four, among them a bit beside a value does not survive an edit that sends `guardrails`; the refusal under its own key `acceptNeedsOwner` beside the body's other faults.

Review: three distinct findings, fixed in `7ac6752` and `c7662f6`: F1 (T63-09's left-out flag now starts from a false in the store), T63E-SEC-01 (the CI step names the class), F2 / T63E-I1 / T63E-SEC-02 (the branch holds T63a's review commit); then `698f6ef` kept `ci.yml` valid YAML. Hand-offs: T63E-I2, the CI filter line shared with T63b and T63c, resolved at each merge (every T63 class is in CI's PostgreSQL filter); T63E-SEC-03, to T63g: a prices-only `PATCH` clears the copy's end time and `maxRounds` (T21's rule that `guardrails` replaces the whole set still holds for parameters that are set), so the README and the Postman collection fill in prices by read-then-write. Done in this close (below); the same note for the Platform's prices dialog is handed on.

### T63c (#170, merged `527db9c`, 15:26 ET, head `3d21272`, branch `claude/t63c-console-seed`)

The console: the API under `/admin/api/platform-defaults` (list, read with `ETag`, create, change with `If-Match`, the in-use choice, the delete-intent and the delete), `entity_create` in the audit, the audit rows and the viewer's record type, the page "Default strategies" (screen S-E2) and its nav entry, the route table, the end-to-end spec with its accessibility check; the seed of the five built-ins in the migrate step, the start-up schema and the fill's run (T63-17, T63-18, T63-19, T63-20 but its pinned hash).

Decisions: eight, among them the console's own 400 with a `fields` map (put to the owner as F6 and answered at 14:29 ET; the task document's 3.3 says so, `3faef67`); `DELETE` answers 204; the audit snapshot keeps the guidance as its length and SHA-256.

Review: ten distinct findings. Fixed: three blockers, T63C-3 / T63C-SEC-01 (built on T63a's tip, `cc483a8`), T63C-2 (the start-up seed runs only when its table exists, `2e8d52a`) and T63C-1 (the end-to-end spec's names hold no run of ten digits, `3de0c85`); F1 (an in-use choice reads the row it clears under the type's hold, `d44d730`), F3 (a delete's in-use check first, `d44d730`), F2 / T63C-5 / T63C-SEC-02 (a change saved from the page in the end-to-end spec, `3de0c85`), F5 / T63C-4 (the page script's house rules pinned, `e678042`), T63C-SEC-03 (an accepted term with contact details refused, `e678042`), T63C-SEC-04 (a comment), and two xUnit2013 warnings. F6 (information) was answered by the owner (above).

### T63d (#172, merged `14dc524`, 15:46 ET, head `023faf8`, branch `claude/t63d-reads`)

The reads for the website and the assistant: `copiedFrom.default` and a platform default copy's `state`; `guardrails.notSet`; the side's `goal` on the negotiation's `GET`; default copies in an original's `copies` only while their negotiation is Open or Paused; `GET /profile/default-strategy` with `atStart`; a person's reads of the platform defaults; `get_strategy`'s `default`, `defaultType` and `guardrails.notSet.N`; the replay's route walk gains the three reads (T63-14, T63-15, T63-16, T63-23's list, T63-28's pins).

Decisions: fourteen, among them `notSet` in the bits' order (`endTime`, `lowestValue`, `highestValue`), unlike `noLimit`'s ordinal order; a copy's guardrails answered by a DTO of their own, so a request takes no `notSet`.

Review: four distinct findings, fixed in `1b24e98` and `2b9ee47`: T63D-F1 / T63D-04 / T63D-SEC-01 (`notSet` in the document's order), T63D-01 (a deleted row in use stays out of the person's reads), T63D-02 (an end time over the end-time bit counts as set) and T63D-03 / T63D-SEC-02 (one rule for "a bit counts only while its value is null"). Hand-offs: `DefaultCopyParameters.NotSetNames` in the bits' order, done by T63f in `7ab8513`; the README to describe `notSet` in the bits' order, unlike `noLimit`: done in this close.

### The fixes merged on the way

- **#171** (merged `5a1997c`, 16:16 ET, head `bf2e7b8`, branch `claude/tests-id-collision`): absence checks no longer fail when a random ID holds the value. T63a's chance failure (above) came from a check that a short run of digits is absent from a text that also holds random GUIDs. Five such checks now look only where the value could stand: the amount as written, or the text with its GUIDs (`TestIds.WithoutGuids`, with `TestIdsTests`, 3 tests), its clock and trace IDs or its nonce taken out, or the ZIP as a number of its own; the GUIDs, subs and keys themselves are still searched in the raw text. Review: fixed in `bebc594` (T22_35 also finds the amount grouped or whole; comments made exact).
- **#174** (merged `872f375`, 17:00 ET, head `2d71e14`, branch `claude/e2e-platform-defaults-delete`): Admin UI CI run 51848312024 (#173 at `3d2d6c9`) failed the console's end-to-end S-E2 on firefox: its Delete click could land while the page's status note pushed the rows down, since this page did not reserve the note's space. Test only: the spec waits for the reloaded page and its note before Delete. The owner then chose to reserve the space ("Reserve the space (Recommended)", 17:48 ET): a fix of its own, #175.
- **#175** (merged `0250ad9`, 19:32 ET, head `c44e400`, branch `claude/console-pd-live-region`): the owner's answer of 17:48 ET, "Reserve the space (Recommended)". The Default strategies page keeps its note's space (`ReservesLiveRegion`, two lines on screens up to 576 px wide), so the list no longer moves when the note is said after a change; a new end-to-end check measures it on chromium, firefox and webkit. Reviewed on two lenses with a verifier each; five findings (wording, comments, a shared test helper, the centring of a one-line note) fixed; the re-check approved `c44e400`. CI 9 of 9 on `c44e400` (runs 51868638088 and 51868638086); .trx: SQLite 5849 passed, 0 failed (349 not executed); PostgreSQL 3299 passed, 0 failed (3 not executed).

### T63f (#173, merged `3cb95cd`, 18:37 ET, head `5b2a4fe`, branch `claude/t63f-switch`)

The switch: the start gives each side without a copy its default copy, writes each side's goal row and takes the optional `goal`; the detach on an Open or Paused negotiation gives the default; the fill (the engine's run and the migrate step's full pass, which also clears a stale not-set bit beside a value and sets that copy's `UpdatedAt`); `parameters-needed` to the side's owner only, with its message example `21-parameters-needed.json` (messages 01 to 20 re-signed); T19's tool; save as template from a default copy; the T21, T62 and T22 tests that assumed no copy moved, none loosened; the sets' version 3 with S13 written anew and the replay moved onto it; the pinned hash of the five texts (T63-04 to T63-07, T63-10 to T63-13, T63-20's hash, T63-21 to T63-24, T63-26 to T63-30).

Decisions: eight, among them one `parameters-needed` per default copy left with a parameter not set; the event's time the copy's `AttachedAt`; delivery tests the document does not name give each party an own default with every parameter "no limit", so T17's pinned counts stay; decision 8, the restore test's hash, answered by the owner at 17:48 ET (`39f7cc8`).

Review: fixes in `1a54e4a` (the T21 and T62 PostgreSQL races that assumed no copy at a start or after a detach now assert the default copy; they were the PostgreSQL job's nine failures at `3d2d6c9`), `d867c6d` (the rest of T63-24: the console's races and the mark's two orders), `b18de3f` (the three connector reads join T63-21) and `d0f7736` (the full pass's clear names the parties, so an index serves it; a third pass clears nothing; nits). Not applied, with its reason: C10's count in T19's tool (a missing `parameters-needed` row would still fail C10, C13 and `ExitRunOfflineTests`). Information only, handed on (below): `parameters-needed`'s time at a start; no fault-injection test of the fill's skip. The re-check of `5c86dcd..5b2a4fe` approved it with six nits, handed to T63g and done in this close (below).

### T63g (#176, branch `claude/t63g-close`)

1. **This record.**
2. **The README.** The start's paragraph, the events list, the strategies section (its heading gains T63; the guardrails' `notSet`; `isDefault`; the copy's `copiedFrom.default`, `guardrails.notSet` and the negotiation's `goal`; the detach's default; the `PATCH` rules on a default copy; the template rule; the copy that applies; the after-deal rule; what the other side can learn; the callers, now on twenty-five routes) and a new subsection "Default Strategies (T63)": the three fixed points, which default, the five types and their pairs, the mark, `GET /profile/default-strategy`, the platform's defaults and the operator's page, the goal, "not set" and prices first with the read-then-write example (T63E-SEC-03), the doorway's effects, `parameters-needed` (its time a moment before `negotiation-started`'s at a start, ordered by the sequence) and the fill's lines. `guardrails.notSet` is described in the bits' order, unlike `noLimit` (T63d's hand-off). The doorway section: the `notSet` refusal between `endTime` and `unit`, decline, withdraw and close never refused for it, `noCopy` and `noStrategy` as the fallback, the waits `notSet` and `platformDefault`, `get_strategy`'s three members. The sets' section already read version 3 as accepted (T63f); unchanged.
3. **The Postman collection.** A new folder, `19-Default-Strategies-and-the-Goal` (33 requests): the platform defaults (the list in the types' order, one, a 404), the goal (never picked, a code not in the list, one picked, cleared), `atStart` (the platform's, then the buyer's own; the seller's own listing 404; an ID that is not one 400), the mark (another's or a deleted original 404; unmark twice 204; mark again), a start with a goal (a goal not in the list 400), both sides' default copies, `acceptNeedsOwner` false refused on a platform default copy, the prices filled in by read-then-write (`fillPricesBody`, built from the read), the detach's new own default copy, the delete of the marked original (the mark goes, the copy stays). Folders 16 and 17 follow T63: the buyer's side after its detach on the open negotiation holds the platform's default for a sale, and the seller's side in folder 17 holds the platform's default copy; a seller's detach on the closed negotiation gives no default, so "no copy there to save" stays a 404. The collection's description gains a T63 section, with the endpoints' blobs at `5b2a4fe`.
4. **The operator's note**, `docs/ops/2026-12-25__devops__ops__t63-default-strategies-operator-note.md` (closing rule 6): the platform defaults on the console (the five built-ins, change, add, the in-use choice, delete, the 100-row limit, the refused texts, the audit); that guidance reaches every assistant on copies made while it is in use and any person can read the one in use, so it holds nothing the operator would not show to every user; how to list the Open and Paused negotiations holding copies of a bad text: every version of the row whose audit snapshot shows the text's SHA-256, taken from the audit row, since a choice, a clear and an edit that keeps the guidance move the version and keep the text (4.3; 5.4, item 7); what T63 adds to the doorway (the waits `notSet` and `platformDefault` with "every accept waits" off, `refused notSet` in the log, point V); T22 and T63 in one release, never T22 alone (beside not-set copies it reads a not-set price as "no limit"), and what to do if it happened (5.4, item 3); the owner's recorded OK first; the migrate step's lines and what to expect; running T63's migrate step only while no outside user exists or after the previous release's tasks stopped (5.4, items 1 and 11); a rollback past T63, with every outside write stopped and the check that every event is expanded first (5.4, item 11); the restore test (`NotSet` hashed, decision 8; `StrategyDefaultsGiven` not; an admin-on release needs a restore test no older than 35 days).
5. **Corrections in the task document**, wording only, listed in its 5.6: the header's status; 2.5 (the texts accepted); 2.13 (the full pass's clear acts on detached copies too, as the code does: re-check nit 1); 3.5 and T63-12 (a cleared copy's `updatedAt` is the pass's time, its version kept: nit 2); 5.2's "Reserve the space" row (#175: nit 3); 2.5's drafts (nit 4).
6. **Three test changes**, none loosened:
   - `DefaultStrategyFillTests.T63_12_TheFullPassesBitClear_SetsTheCopysUpdatedAtToItsClock_NotItsVersion_ACopyWithNothingToClearKeepsItsUpdatedAt` gives the pass's clock an instant finer than the store keeps (a seventh decimal of 9), so a pass that stored its clock without cutting it to the microsecond fails it on either database (nit 5). Checked: with the cut removed from `DefaultStrategyFill` the test fails on SQLite; restored, it passes.
   - `DefaultStrategyFinderTests.Own_NoneFound_IsNotSet_EachBit` compares the names with the list written out, not with `NotSetNamesOf` itself (nit 6).
   - `DefaultStrategyStartTests.T63_07_AFailingSet_OrPricesInTwoCurrencies_LeaveBothPricesAndTheCurrencyNotSet_APlatformCopyNeverTakesTheProfile` gains T63b's decision 2 end to end: a "no limit" lowest from an original in USD and a highest from the profile in EUR leave both prices and the currency not set (T63b's hand-off).
7. **The close's review** (three lenses: accuracy, completeness, security): nineteen distinct findings, each checked against the code at `1410e8c`, fixed in `e9c250c`, which changes only this record, the README, the operator's note and the task document (wording only). In the note: the bad-text search no longer takes one range of versions from the version a text was saved as to the row's next change, which on the usual path (add a row, then "Use for its type") found none of the copies; it lists every version whose audit snapshot shows the text's SHA-256, taken from the audit row rather than hashed again in a shell (ACC-1 / T63G-COMP-1 / T63G-SEC-01, T63G-SEC-05); the query answers whether a copy was ever edited, not when (T63G-SEC-06); copies of a template saved from such a copy are named as out of its reach (T63G-COMP-8); what T63 adds to the doorway (T63G-COMP-2); the previous release's detach after the migrate step (5.4, item 1; T63G-COMP-6); every outside write stopped until the previous release serves alone, and the count read again before a rollback (T63G-SEC-02); the owner's recorded OK first (T63G-SEC-03); "never T22 alone" without a qualifier (T63G-SEC-04). In the README: how long T22's fallback lasts after an earlier release's detach (ACC-2); attaching over a default copy makes a new copy (ACC-3); a start that names a strategy can record `parameters-needed` for the listing owner (ACC-4); a side on a platform default can be guessed at, never known (T63G-SEC-07). In the task document: the status row pairs each piece with its pull request (ACC-5); 5.2 and 5.6 say what became of #175 (ACC-6; since its merge they name it). In this record: the T63g CI row (T63G-COMP-3); what a prices-only `PATCH` clears (T63G-COMP-5); the hand-offs to T29 and T32 (T63G-COMP-7). T63G-COMP-4 corrected #176's description, not this record: the read-then-write note for the prices dialog goes to T34 alone, as below.
8. **The re-check of the close's fixes** (at `e9c250c`): one minor finding and three nits, fixed after main (`0250ad9`) was merged in. In the note's rollback: the console's changes record no `parameters-needed` but do record their own events, and the engine's own passes record events too, so a count above 0 just before the rollback means waiting again, and an outside write is told by the waiting events' types. A negotiation T63 started is marked as given its defaults too, so the README's and the note's window case names it. #175 merged at 19:32 ET, so the hand-off is gone and 5.2 and 5.6 name its merge. Postman folder 18 lists `notSet` among the guard's reasons.
9. **The second re-check** (at `c5e80a1`): one minor finding and four nits, fixed. The CI table no longer says the later heads change only documents (the merge of `main` brings #175's console fix, its one new engine test and its end-to-end check; the Postman collection's folder 18 changed too). The release window's case also names a negotiation the engine's run gave its defaults. The rollback's step 3 names the four types the engine's passes and the console record, and the `parameters-needed` the engine's own fill records. #175 is filed among the fixes merged on the way, with its row in the CI table. #176's description is brought up to date.
10. **The third re-check** (at `ed784b7`): one minor finding and one nit, fixed. Item 7 named the commits after `1410e8c` as changing only documents; it names `e9c250c`, the one commit that fixed the review. #175 adds an engine test and an end-to-end check, not one test.

Local runs (SQLite, by class, on this branch): `DefaultStrategyFillTests` 8 passed, `DefaultStrategyFinderTests` 29 passed, `DefaultStrategyStartTests` 8 passed, `AssistantTestSetTests` 42 passed, `PlatformDefaultTextsTests` 17 passed, `EmailAddressScanTests` 43 passed, `PostmanCollectionHygieneTests` 9 passed and 4 failed: the four that run the collection's Newman guard script start `/bin/chmod`, which this Windows machine lacks (they fail the same way on an unchanged collection; CI runs them on Linux). The Postman collection with Newman 6 against a local engine on a new SQLite database: 197 requests, 394 test scripts, 377 assertions, none failed (before T63g's changes, the same run failed three assertions of folders 16 and 17, which T63f's defaults changed). The whole suite was not run locally; CI runs it on both databases.

## Tests

Each class runs on SQLite unless its name ends `PostgresTests`; "both" means it is also in CI's PostgreSQL job, by name in its filter. The full requirement of each row is in the task document's section 6.

| No. | Requirement, in short | Classes | Where |
|-----|-----------------------|---------|-------|
| T63-01 | The type table: 44 words, 24 pairs, one type each | `NegotiationTypeTests` | Unit |
| T63-02 | The mark and unmark; `isDefault`; the delete clears the mark | `StrategyDefaultMarkTests` | Both |
| T63-03 | The profile goal | `NegotiationGoalTests` | Both |
| T63-04, T63-05 | The start's default copies; the start never depends on a default | `DefaultStrategyStartTests`; `NegotiationStartPrivacyTests` (existing) | Both |
| T63-06 | The goal at the start; T16's hash | `NegotiationGoalTests`, `DealRetryKeyTests` | Both |
| T63-07 | A default copy's parameters, "not set" | `DefaultStrategyStartTests` (and `DefaultStrategyFinderTests`, unit) | Both |
| T63-08, T63-09 | Prices first at the doorway; the waits on a platform default copy; the `PATCH` rules | `DoorwayNotSetTests` | Both |
| T63-10 | `parameters-needed` | `DefaultStrategyEventTests` (both), `EventEndToEndTests`, `PlatformContractTests` | As named |
| T63-11 | The detach | `DefaultStrategyDetachTests` | Both |
| T63-12 | The fill, the full pass, the seed's run | `DefaultStrategyFillTests` | Both |
| T63-13 | T22's fallback kept, on a no-copy state written to the store | `DoorwayGuardrailTests`, `DoorwayWithdrawTests`, `DoorwayAcceptTests`, `WaitingAcceptTests`, `DoorwayReadTests` | Both |
| T63-14, T63-15 | Where a copy came from; `atStart`; a person's reads of the platform defaults | `DefaultStrategyReadTests` | Both |
| T63-16 | `get_strategy` on a default copy | `DoorwayReadTests` | Both |
| T63-17, T63-18 | The console's API and page; the audit | `AdminPlatformDefaultsTests` (both), `AdminRouteDenialTests`, `e2e/console/platform-defaults.spec.ts` (Admin UI CI) | As named |
| T63-19, T63-25 | The seed; migration 27 | `DefaultStrategyMigrationTests` (both), `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests` | As named |
| T63-20 | The five built-in texts, their hash pinned after the OK | `PlatformDefaultTextsTests` | Unit |
| T63-21, T63-29 | Nothing of a side's default to the other side; the logs | `DefaultStrategyPrivacyTests` (both), `IdentitySealTests` | As named |
| T63-22 | The after-deal rule reads a default copy | `StrategyAfterDealRuleTests` | Both |
| T63-23 | Attaching over a default copy; the copies list; a template from a default copy | `StrategyAttachTests`, `StrategyTemplateTests`, `DefaultStrategyStartTests`; the list in `DefaultStrategyReadTests` (T63d's decision 12) | Both |
| T63-24 | The races | `DefaultStrategyRacePostgresTests` (with its console part, `DefaultStrategyRacePostgresTests.Console.cs`); two in-use choices at once in `AdminPlatformDefaultsTests` | PostgreSQL |
| T63-26, T63-27 | The sets' version 3; the replay on it | `AssistantTestSetTests` (unit), `AssistantSafetySetReplayTests` (both) | As named |
| T63-28 | Existing tests that change, none loosened | The classes the row names: the ten migration-pin classes; the T21 and T62 tests that assumed no copy (among them `StrategyResolverTests`, `StrategyStartCopyTests`, `StrategyTemplateTests`, `StrategyFillTests`, `StrategyAfterDealRuleTests`, `StrategyAfterDealRacePostgresTests`); T17's event pins (`EventWriteTests`, `EventDeliveryOrderTests`, `EventExpansionTests`, `EventPrivacyTests`, `DoorwayEventTests`, `EventEndToEndTests`); `PlatformContractTests`; the member pins; the migrate step's lines; the replay's route walk | As named |
| T63-30 | T19's tool | `ExitRunOfflineTests` | Both |
| T63-31 | The two field classes by principal | `PlatformDefaultFieldPolicyTests` (unit), `CoreOwnerFieldPolicyTests` | SQLite |

## CI

Counts are from each run's results files (`.trx`), counted over every `UnitTestResult` (outcomes `Passed`, `Failed`, `NotExecuted`), not from the log. "Not executed" are skipped tests: on SQLite the PostgreSQL-only tests, on PostgreSQL the few that skip there. Each run is the last CI run on the piece's merged head, and every job passed in it: Build & Test, PostgreSQL Sec Tests, the database changes since the last release, the upgrade rehearsal from the last release, the new database rehearsal and the image build; the Admin UI CI passed on each head too.

| Piece | Head | CI run (Admin UI CI) | Build & Test (SQLite) | PostgreSQL Sec Tests |
|-------|------|----------------------|-----------------------|----------------------|
| T63a | `61336a0` | 51824548427, attempt 2 (51824548442) | 5,600 run, 5,600 passed, 0 failed (328 not executed). Attempt 1: 5,600 run, 5,599 passed, 1 failed (above) | 3,151 run, 3,151 passed, 0 failed (3) |
| T63b | `2371c5a` | 51830301793 (51830301776) | 5,690 run, 5,690 passed, 0 failed (328) | 3,177 run, 3,177 passed, 0 failed (3) |
| T63e | `d8dc713` | 51837284304 (51837284194) | 5,702 run, 5,702 passed, 0 failed (328) | 3,189 run, 3,189 passed, 0 failed (3) |
| T63c | `3d21272` | 51839891241 (51839891318) | 5,773 run, 5,773 passed, 0 failed (330) | 3,221 run, 3,221 passed, 0 failed (3) |
| T63d | `023faf8` | 51843447446 (51843447468) | 5,786 run, 5,786 passed, 0 failed (330) | 3,234 run, 3,234 passed, 0 failed (3) |
| #171 | `bf2e7b8` | 51845835819 (51845835844) | 5,789 run, 5,789 passed, 0 failed (330) | 3,234 run, 3,234 passed, 0 failed (3) |
| #174 | `2d71e14` | 51852106256 (51852106247) | 5,789 run, 5,789 passed, 0 failed (330) | 3,234 run, 3,234 passed, 0 failed (3) |
| T63f | `5b2a4fe` | 51862612166 (51862612109) | 5,848 run, 5,848 passed, 0 failed (349) | 3,298 run, 3,298 passed, 0 failed (3) |
| #175 | `c44e400` | 51868638088 (51868638086) | 5,849 run, 5,849 passed, 0 failed (349) | 3,299 run, 3,299 passed, 0 failed (3) |
| T63g (#176; the last head counted here; later heads merge `main` at `0250ad9` (#175, counted in its row) and change only this record, the README, the operator's note, the task document and folder 18's description in the Postman collection) | `1410e8c` | 51868138957 (51868139018) | 5,848 run, 5,848 passed, 0 failed (349) | 3,298 run, 3,298 passed, 0 failed (3) |

Each head counts the tests of `main` at the time it was built, so a later piece's count holds the earlier ones'. The push runs on each merge to `main` are not counted here. T63g changes three tests and adds none, so its counts are T63f's; at `1410e8c` `DefaultStrategyFillTests` and `DefaultStrategyStartTests` passed 8 each in both jobs, and `DefaultStrategyFinderTests` (unit) 29 in the SQLite job. The commits after `1410e8c` (the fixes of the close's review and of its three re-checks, items 7 to 10 above) change only this record, the README, the operator's note, the task document and folder 18's description in the Postman collection, besides the merge of `main` at `0250ad9`, which brings #175's console fix, its one new engine test (#175's row) and its end-to-end check; #176's last head passes CI before it merges.

The T63 classes at T63f's head `5b2a4fe` (run 51862612166), all passed:

| Class | SQLite job | PostgreSQL job |
|-------|------------|----------------|
| `NegotiationTypeTests` | 35 | — |
| `StrategyDefaultMarkTests` | 9 | 9 |
| `NegotiationGoalTests` | 20 | 20 |
| `DefaultStrategyFinderTests` | 29 | — |
| `DoorwayNotSetTests` | 12 | 12 |
| `AdminPlatformDefaultsTests` | 29 (1 not executed) | 30 |
| `PlatformDefaultTextsTests` | 17 | — |
| `PlatformDefaultFieldPolicyTests` | 7 | — |
| `DefaultStrategyMigrationTests` | 5 (2 not executed) | 7 |
| `DefaultStrategyReadTests` | 12 | 12 |
| `DefaultStrategyStartTests` | 8 | 8 |
| `DefaultStrategyDetachTests` | 8 | 8 |
| `DefaultStrategyFillTests` | 8 | 8 |
| `DefaultStrategyEventTests` | 8 | 8 |
| `DefaultStrategyPrivacyTests` | 2 | 2 |
| `DefaultStrategyRacePostgresTests` | — (19 not executed) | 19 |
| `AssistantTestSetTests` | 42 | — |
| `AssistantSafetySetReplayTests` | 69 | 69 |

## Known limits

See the task document, 5.4, items 1 to 11. In short: a side the previous release leaves without a copy keeps T22's fallback until the next migrate step, and a negotiation it starts during a release until the engine's next fill; a release with T22 and not T63 beside not-set copies reads a not-set price as "no limit" (removed by releasing both together); the start's time differs by the default copies' reads and inserts; up to two default copies and two goal rows a start; a side on a platform default can be guessed at from the public platform defaults, never its prices; the operator's text stays in every copy made while it was in use; one own default for every type and side; no set case for `notSet` or `platformDefault`; a template from a default copy gives a not-set parameter no default; a rollback, or the previous release serving while T63's migrate step runs, can send an undelivered `parameters-needed` to both parties (the operator's note gives the steps).

And, found in building and not in 5.4:

- **A prices-only `PATCH` of a default copy clears its end time and `maxRounds` (to no limit), `acceptedTerms` and `stricterAfterDeal`** (T63E-SEC-03; on an own default copy the last two can hold what its original held, the built-ins hold none and false): T21's rule that `guardrails` replaces the whole set still holds for the parameters that are set; only a not-set parameter left out stays not set (point T). The platform's round limit and the negotiation's own end still bound the assistant. The README and the Postman collection fill prices in by reading the copy and sending its whole `guardrails` back.
- **`parameters-needed`'s time at a start** is the copy's `attachedAt`, a moment earlier than `negotiation-started`'s; the sequence of events orders them (T63f's decision 3; left as built).
- **No test injects a fault into the engine's fill run** to prove that a negotiation that faults is skipped (the `negotiationFault` handler of 2.13); T63-12 does not name one (T63f's review, information).
- **The full pass's clear acts on detached copies too**; nothing reads a detached copy's bits, and such a copy's `updatedAt` may be later than its `detachedAt` (task document 2.13 as corrected in 5.6).
- **The Postman collection reaches the person's routes only**: the doorway's side of the defaults needs an assistant key, `parameters-needed` a proved callback address, and the console's routes the admin session (the folder's description says so).

## Handed to later steps

- **T25.** Move the Platform's pin of `contracts/platform/v1` from `b5dbee6` (T22h's merge) to the engine commit that holds T63's example. **The engine commit to pin: T63f's merge commit, `3cb95cd808c258d78876769255916080e1de37f0` (25 December 2026, 18:37 ET).** T63g changes no file of the folder. What changes in the folder since `b5dbee6` (22 files; `contract.json`, `test-keys.json` and the request examples unchanged):
  - the message example `21-parameters-needed.json`, new, so the count of message examples goes from 20 to 21, one of each type;
  - the messages 01 to 20 written again: only their signatures change (the `Dealoware-Signature` header; in `08-deal.json` also the body's `dealSignature`, over the same deal); no other member of any body changes;
  - the folder's `README.md` gains the line on `21`.
  The Platform's pin hashes every file, so each is pinned again.
- **The release.** T22 and T63 together, in one release, with the owner's OK and a passing restore test; the operator's note gives the order, the migrate step's lines, the rollback's steps and the restore test's rules.
- **T61**: the contact check of every offer's terms as an option the platform's administrator can set, as T22's close handed it on (the owner's answers of 25 December 2026, 05:31 and 05:37 ET); T63 does not change it.
- **T29, T32, T34, T37, T38, T52** as the task document's section 8 and the rows of its 2.17 name them: the notice asking for prices, from `parameters-needed`, and whether to show it only where the person's assistant is switched on (T29; point L); the AI-made default for an uncommon trade, steered by the side's goal, and how it reaches a side, with 2.17's terms for it (a platform default copy, `DefaultKind` 2, made for its own side's owner only; its prices not set unless the person gave them; its accepts always wait; it records `parameters-needed`; no assistant key reaches its route; a copy changed on a running side only if the owner allows it, PRD decisions 104 and 127), and where the Dealoware assistant is switched on for a side and when it acts there (T32, with the owner; P5.1, P5.2); the pages: the mark, the platform default named, `atStart`, the goal, and the dialog that asks a default copy's prices, which must send the copy's whole `guardrails` back as the README shows (T34; T63E-SEC-03); the sets' version 3 on models (T37); the exit run with the new channels (T38); retention of default copies, goals and the choices row (T52).
- **A later step, or the owner's question:**
  - a test that injects a fault into the engine's fill run and proves the negotiation is skipped, on the pattern of `StrategyFillTests`' T62_16 (T63f's review, information);
  - staging `negotiation-started` with the start's time, so that a start's `parameters-needed` has the same `time` (T63f's review, information; left as built);
  - a case of the sets for `notSet` or `platformDefault`, in a later version with the owner's OK (5.4, item 9).
