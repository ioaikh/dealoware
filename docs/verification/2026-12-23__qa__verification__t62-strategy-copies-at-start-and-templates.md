# T62: strategy copies at the start, parameters asked at assignment, and saving a copy as a template

| Field | Value |
|-------|-------|
| Scope | General Plan step T62, HLS E5.2, the duration and the count of E5.1, and the start's strategy in E3.1, from the owner's request and answers of 23 December 2026 (PRD decisions 112 to 120). Nothing of T22 (what an assistant does with the copy that applies) |
| Task document | `docs/specs/2026-12-23__spec__spec__t62-strategy-copies-at-start-and-templates.md` (one document in place of the architecture step, the specification and the implementation plan, as for T15 to T21 and T53); the owner's answers in its 5.2, the known limits in its 5.4 |
| Pieces | Five pull requests in the plan's order (section 7). Merged on `main` on 23 December 2026 (ET): T62a #146 (merge `5796e72`, 12:04), T62e #147 (`e320574`, 15:12), T62b #149 (`73a8d34`, 19:40), T62c #150 (`a435e99`, 20:33). Then T62d #151 (this record, the README and Postman, and the review points carried from T62b and T62c), branch `claude/t62d-close` from `main` at `73a8d34`, with `a435e99` merged in |
| Source | Built new: there is no 13 Dec draft of this step |
| Reviews | The task document: an independent review and its re-check, and a review of the parameters' design (2.14 to 2.16) written after the owner's answers and its re-check at `3217df2` (R1 to R3), each with its fixes (task document 5.1); accepted by the owner at about 10:05 ET ("Docs accepted"). The code: each piece had independent reviews (security; correctness and concurrency; the specification and its tests). T62a, T62e and T62c made their fixes in their own commits before their merge; T62b made none, its points carried to T62d (below) |
| Released | **No.** T62's release goes out with T20 and T21's release or after it, under the owner's OK and with a passing restore test (task document 2.12). Migration 25 only adds; a rollback past T62 has the effects in known limit 4 |

## The owner's answers and decisions (23 December 2026)

The owner's request and four answers of about 08:40 ET (PRD decisions 112 to 115), and the answers on the document's questions at about 09:25 to 09:35 ET (decisions 116 to 120), are in the task document's 5.2. In short: each negotiation gets its own copy of the seller's listing copy at the start; the buyer may name one of their own originals at the start; "save as template" makes a new original from a copy, counted toward the 100; the end time, the lowest and highest price and the currency are asked at each assignment, with the original's and then the profile's defaults, saved to the profile only when the person agrees; a template keeps the end time as a duration; "no limit" is an explicit choice.

Two decisions came from the build:

| No. | Decision | When | Where built |
|-----|----------|------|-------------|
| D7 | The owner's answer 4: "Save the currency too, skip clashes". A price saved to the profile takes the copy's currency when the profile has none; a save that would clash with the profile (its lowest above the highest, or a price in another currency) is skipped as a whole, the assignment still made, and the answer says why (`defaultsNotSaved`) | Answered at about 14:05 ET | T62e (`17fa464`) |
| D8 | An assignment's save to the profile is conditional on the profile version it read: a row made or changed since is not written, the assignment is made and `defaultsNotSaved` says so. Decided in building D7 (T62e's review), approved by the owner at about 14:50 ET ("Approve the skip") | Approved at about 14:50 ET | T62e (`0465859`); the start's 201 carries it from T62b |

## The pieces, their reviews and fixes

### T62a (#146, merged `5796e72`, head `6632027`)

Migration 25 (the negotiation's marker `StrategyCopiedAtStart`, `SourceCopyId`, the index, and the schema of the parameters and the profile defaults); the copy at the start; the resolver's rule (2.3: a marked negotiation never reads the listing copy); `copiedFrom.listingCopyId`; an original's `copies` without ended start copies; the fill of open negotiations, in the migrate command and as the engine's run (question 1 (a)).

Review fixes (`6632027`): T21's accept test reads the negotiation's copy; the owner move's refusal in the singular; the marker in the database check's unhashed columns; the reviews' notes in the task document.

### T62e (#147, merged `e320574`, head `2ab3d57`)

The parameters asked at assignment and the profile defaults (2.14, 2.15): the originals' `endsAfterMinutes` and `noLimit`, `latestEndAt` refused on originals and the conversion of their dates; `parameters` and `saveAsMyDefaults` on both `PUT .../strategy`; the same-original exception; `GET` and `PUT /profile/strategy-defaults` and the field class `StrategyDefaults`; the T21 and T62a tests and the Postman collection sending the parameters.

Review fixes:

- A participant deactivated after sign-in gets 401 on the profile `PUT` and on an attach that saves, all rolled back; a save also needs Read on `StrategyDefaults` (`9008ddb`).
- The assistant-key scope test's attach asks to save, and no defaults row is left after the 403 (`51ba426`); T21-04's copy test named for what it asserts (`c6dfcf8`).
- The restore check's end-time exclusion is for a time, its removal condition in the comment and in known limit 15 (`a152cf8`).
- D7 (`17fa464`, `9905d43`) and D8 (`0465859`, `3a82322`, `2cf2d9e`, `2ab3d57`), above; known limit 14 withdrawn.

### T62b (#149, merged `73a8d34`, head `cb5bcc5`)

The start's `strategyId` with `strategyParameters` and `saveAsMyDefaults`: the members left out of T16's hash when null; the original held; the caller's copy made with its parameters found; the save to the profile under D7 and D8, and `defaultsNotSaved` in the 201 when it is skipped (`857b2a0`); its tests (`cb5bcc5`).

Its reviews' remaining points were carried to T62d (below).

### T62c (#150, merged `a435e99`, head `4e6def1`)

`POST /artifacts/{id}/strategy/template` and `POST /negotiations/{id}/strategy/template`: a new original from the caller's live copy there, the copy's date turned into a duration from its `attachedAt` (decision 118), `savedFrom` in the answer, the cap of 100 (`34fa135`); T62-19's race at the 100th original on PostgreSQL (`601b66e`); the fixes from CI and review (`89ab23f`). Its security review's N3 (the routes' API description) and its notes N1 and the duration after a `PATCH` were carried to T62d.

### T62d (#151, this branch)

The review points carried from T62b and T62c:

- A date given at an assignment is checked again after the holds, at the attach and at the start, so a date that passed while the request waited is 400 `latestEndAt` and nothing is stored (`62ff07d`; T62-26). At the start the check falls after the listing's own 409 refusals, since the start's time is known only then (task document 2.14, "Where the 400 falls"). The tests prove the hold ran before the date passed (`42fbdec`).
- `strategyId` on the start bound in the GUID's one lower-case form, so the same GUID in upper case or in braces under the same request key replays the first answer (`2ee7360`; T62-08).
- A test of the start's `StrategyDefaults` policy branch: a policy denying Read or Write on it makes a start that saves 404, nothing stored and no profile row (`9117d2e`; T62-07, `StrategyStartCopyTests`).
- The reviews asked to reword 2.8 because the profile save was not last on the wire; it is (`StrategyDefaultsRepository.SaveLastAsync` saves the tracked changes before its upsert), so 2.8 and the code's comments now say how the order holds (`9372af7`).
- Asking the policy for Write on `StrategyGuardrails` at an assignment was not built: T21 2.7 and T21-18 assert that an attach asks `StrategyAttachment` only. Recorded as known limit 16 (`aacca85`).
- Both template routes declare 403 (an assistant key or its token, T20's gate) and 429 (T18's speed limits) in the API description (T62c's security review, N3; `902c7b0`).
- Known limits 17 (deleted originals pile up through a save-then-delete loop, T62c's N1, as T21's create-then-delete loop already allows) and 18 (a negotiation copy whose end time was edited, then saved as a template, gives (edit time − attach time) + m, not m; the owner has not answered on it) (`902c7b0`).

The guide and Postman:

- The README: "Strategies at the start (T62)" in the start's section, and the strategies section rewritten as "Strategies, Guardrails and Copies (T21, T62)", with parameters, profile defaults, the copy at the start, naming a strategy at the start and saving a copy as a template; the callers rule over all eighteen routes and the start (`a8f6907`, `e9274a1`).
- The Postman folder `17-A-Strategy-Named-at-the-Start` (19 requests: the start's refusals, a start with `strategyId` that saves defaults, the buyer saving that copy as a template, the template's refusals, and a start whose save is skipped with `defaultsNotSaved`), and the collection's T62 section with its blob pins (`7fd15ab`, `e9274a1`).

The Postman collection was run locally with Newman against a Development engine on SQLite: folders 00 to 13, 16 and 17, 122 requests, 232 assertions, none failed. Folders 14 and 15 were not run (the callback add looks a name up in DNS). Run locally, each in the foreground: `StrategyParameterTests` 42 passed, `DealRetryKeyTests` 17 passed and 2 skipped, `StrategyStartCopyTests` 24 passed, and `StrategyTemplateTests`, `NegotiationStartPrivacyTests` and `PostmanCollectionHygieneTests` (without its Newman script tests, which fail on Windows only) 50 passed.

## Tests

Each class runs on SQLite unless its name ends `PostgresTests`; "both" means it is also in CI's PostgreSQL job, by name in its filter. The full requirement of each row is in the task document's section 6.

| No. | Requirement, in short | Class | Where |
|-----|-----------------------|-------|-------|
| T62-01 | The start copies the seller's live listing copy | `StrategyStartCopyTests` | Both |
| T62-02 | No listing copy, no start copy; later listing changes leave it | `StrategyStartCopyTests` | Both |
| T62-03 | Each copy stands alone | `StrategyStartCopyTests` | Both |
| T62-04 | Stored values copied as they are; the start never fails for it | `StrategyStartCopyTests` | Both |
| T62-05 | `strategyId` at the start | `StrategyStartCopyTests` | Both |
| T62-06 | `strategyId` refused, nothing stored | `NegotiationStartRefusalTests` | Both |
| T62-07 | Callers and the policy on the start and the template routes | `StrategyScopeTests`, `StrategyStartCopyTests`, `StrategyTemplateTests` | As named |
| T62-08 | T16 with `strategyId`; the GUID in another spelling replays | `DealRetryKeyTests` | Both |
| T62-09 | The resolver's rule | `StrategyResolverTests` | Both |
| T62-10 | The stricter after-deal rule reads the negotiation's copy | `StrategyAfterDealRuleTests` | Both |
| T62-11 | S7 for start copies and chosen copies | `StrategyPrivacyTests` (both), `IdentitySealTests` (SQLite) | As named |
| T62-12 | Save as template from each kind of copy and status | `StrategyTemplateTests` | Both |
| T62-13 | The end time on a save (decision 118) | `StrategyTemplateTests` | Both |
| T62-14 | Save refused | `StrategyTemplateTests` | Both |
| T62-15 | An original's `copies` | `StrategyStartCopyTests` | Both |
| T62-16 | The fill (question 1 (a)) | `StrategyFillTests` | Both |
| T62-17 | Races of the start and the fill against listing copy changes and the owner move | `StrategyStartRacePostgresTests` | PostgreSQL |
| T62-18 | Races of a start naming an original; ten starts at once | `StrategyStartRacePostgresTests` | PostgreSQL |
| T62-19 | Five saves or creates at 99 originals | `StrategyStartRacePostgresTests` | PostgreSQL |
| T62-20 | Template routes count as changes (429) | `StrategyTemplateTests` | Both |
| T62-21 | Migration 25, the lists, the previous release's insert | `StrategyStartMigrationTests` (both), `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests` | As named |
| T62-22 | T53's sets unchanged | `AssistantTestSetTests` | SQLite |
| T62-23 | T19's tool unchanged | `ExitRunOfflineTests` | Both |
| T62-24 | Existing tests changed by each piece, none loosened | The migration pins and the T21 classes named in the task document | As built |
| T62-25 | Parameters found: given, then the original's, then the profile's | `StrategyParameterTests` | Both |
| T62-26 | The end time on the copy; a date re-checked after the holds | `StrategyParameterTests`, `StrategyFillTests` | Both |
| T62-27 | Saving to the profile, with D7 | `StrategyParameterTests`, `StrategyDefaultsTests` | Both |
| T62-28 | The profile defaults routes, with D8 | `StrategyDefaultsTests` | Both |
| T62-29 | Originals' end times; the conversion | `StrategyCrudTests` (SQLite); `StrategyGuardrailTests` (`latestEndAt` on an original is 400), `StrategyFillTests` (both) | As named |
| T62-30 | The same-original exception with parameters | `StrategyAttachTests` | Both |
| T62-31 | T16 and the start's parameters | `DealRetryKeyTests` | Both |
| T62-32 | Races of the profile save (D8) | `StrategyStartRacePostgresTests` | PostgreSQL |

## CI

Counts are from each run's results files (`.trx`), not the log: tests run, passed and failed (skipped tests are not run). Every job passed in each run listed: build and tests, PostgreSQL, the upgrade rehearsal from the last release, the new database rehearsal, the database changes since the last release, and the image build; the admin UI CI passed too.

| Piece | Head | Run (pull request) | Build & Test (SQLite) | PostgreSQL Sec Tests |
|-------|------|--------------------|-----------------------|----------------------|
| T62a | `6632027` | 51383628172 | 4806 run, 4806 passed, 0 failed | 2148 run, 2148 passed, 0 failed |
| T62e | `2ab3d57` | 51424314904 | 4883 run, 4883 passed, 0 failed | 2228 run, 2228 passed, 0 failed |
| T62b | `cb5bcc5` | 51438980189 | 4911 run, 4911 passed, 0 failed | 2258 run, 2258 passed, 0 failed |
| T62c | `4e6def1` | 51481316258 | 4973 run, 4973 passed, 0 failed | 2322 run, 2322 passed, 0 failed |
| T62d | `e9274a1` | 51484206759 | 4978 run, 4978 passed, 0 failed | 2327 run, 2327 passed, 0 failed |

T62d's counts are T62c's plus its own new tests (the date re-checks, the GUID spelling and the start's `StrategyDefaults` policy); its admin UI CI run 51484206983 passed too. The commits after `e9274a1` on the branch change text only (this record, the task document, the README and the Postman collection's descriptions). The push runs on each merge to `main` are not counted here.

## Known limits

See the task document, 5.4, items 1 to 18 (14 withdrawn). In short: no call brings the listing's current copy into a running negotiation, and no "update every copy"; saving a template is not safe to repeat; unmarked negotiations keep T21's rule until the fill; a rollback past T62 brings back the previous release's rules; a start copy on an ended negotiation stays live and leaves its original's `copies`; the start's time differs slightly whether the seller has a listing copy; copies grow one per start, bounded only by T18's start limit before T52; originals may share a name; a listing copy's date can pass while the listing lives; copies made by `strategyId` stay listed under their original; profile defaults are one set per person; the conversion of originals' dates measures from their last change; an unmarked negotiation reading a listing copy with only a duration sees no end time until the fill; the restore check leaves out the originals' end-time columns for a time (with its removal condition). And, from T62d:

- **16.** An assignment's parameters are guardrails, but the start and `PUT .../strategy` ask the policy for Write on `StrategyAttachment` only, as T21's attach does; no caller sees a difference today.
- **17.** Deleted originals pile up through a save-then-delete loop, as T21's create-then-delete loop already allows; a daily cap on new originals or a purge (T52) is for a later step.
- **18.** A negotiation copy whose end time was edited with `PATCH`, then saved as a template, gives (edit time − attach time) + m, not the m typed; this follows the accepted rule, and the owner has not answered on it.

## Handed to later steps

- **T22.** Depends on T62 (decision 115): find the copy that applies only with `IStrategyResolver.ForSideAsync`, with no listing fallback for a marked negotiation; the doorway's strategy read gives the negotiation's copy; its tests send the assistant-key probe to T62's routes too and make each case's copies with the parameters (task document 2.10, 2.11); its migration sorts after T62's.
- **T34.** The pages: "save as template", the choice at the start with its parameters and `saveAsMyDefaults`, the assignment dialog showing where each value came from, `defaultsNotSaved`, and the profile defaults page (2.16).
- **T52.** Retention of copies and originals, deleted originals among them (known limits 7 and 17); account deletion deletes originals, copies (start copies and saved templates included) and the profile defaults (2.11).
- **A follow-up for the API description.** The template routes declare 403 and 429 since T62d; the sibling routes answer both through the same gate and limiter without declaring them: the copy routes, the two profile defaults routes, and every `/strategies` route (`POST /strategies` declares 403 but not 429). A later step adds `.Produces(403)` and `.Produces(429)` there if the description is to be uniform (T62d's review). No code changed for it in T62d.
- **The release.** The restore check's end-time exclusion is removed in the first release after every environment's migrate step has printed `Strategy end times converted` and 35 days have passed (known limit 15).
