# T21: strategy guardrails and attaching a strategy

| Field | Value |
|-------|-------|
| Scope | General Plan step T21, HLS E5.1 and E5.2, and the strategy's part of E3.6 (the stricter after-deal rule), as the owner's answers of 22 Dec 2026 complete and change them; keeps S6 and S7. Nothing of T22 (the guardrail check on assistant moves, counting rounds, the platform limits) |
| Task document | `docs/specs/2026-12-21__spec__spec__t21-strategy-guardrails-attach.md` (one document in place of the architecture step, the specification and the implementation plan, as for T15 to T20); what each piece settled while building is in its 5.4, the known limits in its 5.5 |
| Pieces | Five pull requests, in order (section 7). Merged on `main` on 22 December 2026: T21a #137 (merge `55f1e39`), T21b #138 (`8d40d47`), T21c #140 (`5e17599`), T21d #141 (`958dcaa`). Then T21e #142 (this record, the README and Postman), branch `claude/t21e-docs-close` from `main` at `958dcaa` |
| Source | Rebuilt from the T21 part of the 13 Dec reference (`2e21a4f`, migration `20261213204731_T21StrategyGuardrails`), corrected where it falls short (task document 5.1, F1 to F19), and reworked for the owner's answers: attaching makes a copy (question 3), what a round is (question 4), the version check on copies too (question 7, point D) |
| Reviews | The task document: one independent review and its re-check (21 Dec), and a review of the rework and its re-check (22 Dec), each **accept after fixes**, the fixes made (task document 5.2). The code: each of T21a to T21d had independent reviews (security; correctness and concurrency; the specification and its tests), their fixes in the piece's own commits before its merge (below) |
| Released | **No.** T21's release is its own, under the owner's OK and with a passing restore test (section 7). Migration 24 only adds (2.10), so a rollback skips the migrate step, as for T13 to T20 |

## The owner's answers (22 Dec 2026)

Questions 1 to 7 were answered at about 06:35 to 06:42 ET, questions 8 to 10 and points A to D at about 07:43 ET, each as recommended except questions 3 and 4, which are new designs in the owner's words (task document 5.3). The plan versions written for them (HLS 16, GA 16, PRD 17, General Plan 15) were accepted at about 08:09 ET, before T21a started.

| Question | Answer |
|----------|--------|
| 1. A copy on a listing and one on its negotiation | The negotiation's applies there; the listing's to its other negotiations |
| 2. Whose strategy can make a repeatable listing act as a single item | Only the listing owner's, on that negotiation or on the listing |
| 3. Deleting an attached strategy | Attaching puts a copy on the target, which its owner edits there alone; editing or deleting the original changes no copy and no open negotiation; copies never change on their own |
| 4. What a round is | Each offer or counter the side's assistant sends; an accept, a decline or another message only when the assistant marks it as one; moves by hand never. Two platform limits in T22: assistant rounds per negotiation, and assistant calls per negotiation per day |
| 5. Caps | 100 originals not deleted per participant; 20 accepted terms per strategy |
| 6. The latest end time | Stops the assistant only; the negotiation goes on |
| 7. An edit from an out-of-date page | The version check, optional in the request, never on a delete |
| 8, 10. The two platform limits | Each side counted on its own |
| 9. Changing them | On the admin console's settings page, each change recorded |
| Points A to D | A close is not a round; replacing or editing a copy does not reset the count; copies do not count toward the 100 and keep the 20; the version check applies to copies |

## The pieces, their reviews and fixes

### T21a (#137, merged `55f1e39`, head `ca69076`)

Migration 24 (`20261213204731_T21StrategyGuardrails`, additions only) and the schema lists; the `AttachedStrategy` entity with its configuration and no behaviour; one guardrails value and validator for originals and copies; the guardrails, `Version` and the cap on `Strategy`; `AcceptedTerms.Lists`; the field classes `StrategyGuardrails` and `StrategyAttachment` and the mapper; the strategy routes with guardrails, the version check and the participant hold.

Review fixes (security, correctness, the specification and its tests):

- F1 (all three reviews): an edit always saves against the version it read; a `version` sent that differs is 409 at once, answered with the stored version (`60710bb`).
- F2 (security S1): each accepted term stored trimmed, so the 2,000-character bound holds on what is stored (`7f0d83d`). F3 (security S2): over 20 terms, the one count fault and no per-entry work (`ea4bf96`).
- F4 (specification P2): ordered companions of the T21-25 and T21-26 races, the second request seen waiting on the row lock (`59f4ccd`).
- F5 (specification P3, P4; correctness C2): the task document records what T21a settled (`986f03a`).
- F6: U+0000 in a name or body is a listed 400 fault, where PostgreSQL gave 500 (security S5, `b6438cf`); tests for `guardrails` sent as null and a bad body on an unknown ID (specification P5, P6, `ca69076`).
- Left as built: security S4 (the principal from the checked caller), since every write made for a participant asks the policy as `User` (task document 2.7; the owner move's detach is the move's own effect) and T20's gate refuses assistant keys.

### T21b (#138, merged `8d40d47`, head `68e5561`)

The copy's behaviour and repository; the eight target routes with their holds: attach (copy, replace, the same-original exception, the version rule), edit with its version, detach; the original's `copies`.

Review fixes:

- CI and review C1: a copy's times were answered in 100-nanosecond ticks while PostgreSQL keeps microseconds (7 PostgreSQL failures at `ccc48de`); every time an original or a copy stores is now cut to whole microseconds in UTC before it is saved (`9fc59e3`, and for originals C2, `00d126e`).
- B-S2 and C4: a copy's `PATCH` answers the copy read again after the commit, so `copiedFrom.state` is current (`f1da7e7`).
- C3: attach, edit and detach read the clock again once the target's row is held, so a replaced copy is never detached before its own attach time (`7622cb6`).
- B-P2, B-P3, B-S3: the task document records what T21b settled, and known limit 16 (`8a21ab7`). B-P4: ordered races for the same unchanged original and for a side of a negotiation (`6862c11`). B-P5 to B-P8: test nits (`153c0d0`).
- A `PUT` on a target with no body is the framework's 400, pinned (`ec6f86c`). The re-check's last points, in 5.4 and a test of the `PATCH` answer's re-read (`68e5561`).

### T21c (#140, merged `5e17599`, head `68c9bdb`)

`IStrategyResolver.ForSideAsync`, the one statement that finds the copy that applies to one side of one negotiation, reading copies only; the `applies` member of the negotiation's strategy answers; the operator's owner move detaching the old owner's listing copy (`owner-moved`).

Review fixes:

- Security S1, specification N2 and N3, correctness C3: resolver tests for the party rule alone, for no soft-delete or removal filter, and for an owner move that fails after its detach (rolled back) or is sent with a stale edit token (409, nothing detached) (`c6c7450`).
- Correctness C1: the together T21-28 race accepts either 404 for a copy edit that a move overtakes (`a75eee9`).
- Specification S2: T21-22's after-accept half compares each party's reads with a twin deal that has no copies (`d93f3c3`); N4, a named map in `IdentitySealTests` (`90550be`).
- Security S2: the owner move's detach says why it asks no policy (`78568b9`).
- Correctness C4: `StrategyPrivacyTests` added to CI's PostgreSQL list, so T21-22's reads, the search among them, run on the database production uses (`57a8dd8`).
- Specification S1, N1, security S3, correctness C2: the task document (2.7, 4.2, 5.4; known limits 17 and 18) (`68c9bdb`).

### T21d (#141, merged `958dcaa`, head `cdf3814`)

`StrategyAfterDealRule`, registered in place of `NoStricterRule`: yes exactly when the copy that applies to the listing owner's side of the agreed negotiation says `stricterAfterDeal`, read through the resolver inside the accept's transaction with no lock.

Review fixes:

- Security S2, N3; specification N2, N3: a former owner, still the selling party, never makes the current owner's listing stricter; T21-21's fault interceptor records the reservation tracked when it throws; the race comments say which tests carry the ordering claim (`c255a3d`).
- Security S3, specification N5: S7 on the stricter path, two twin deals on repeatable listings, one with the owner's copy stricter: the only difference the parties see is the pause itself (`1627a75`).
- Security S1, N2; specification S1, N1, N4: the task document's 4.4 states the one fact a reservation by the rule shows; known limits 19 and 20; T23's row in 2.9 (`f4c9378`).
- Re-check R1, R2: 4.4 and known limit 20 name the owner's counterparty, whichever of the two accepted (`cdf3814`).

### T21e (#142, this branch)

The README's section on strategies, guardrails, copies and attaching; the Postman folder `16-Strategies-and-Copies` (30 requests) and the collection's T21 section; this record; and four review notes carried from earlier pieces:

- The task document names `StrategyPrivacyTests` as run on both databases (section 6, T21-22; section 7, T21c).
- `StrategyResolverTests`' owner-move rollback test reads the copy row on the move's own context inside its hook and asserts it was detached there (`owner-moved`) before the forced collision, so the rollback is shown undoing a detach that was made.
- `StrategyAfterDealRacePostgresTests`' ordered tests wait until a request waits at the update of the target row (`UPDATE "Artifacts"` or `UPDATE "Negotiations"`) instead of on any row lock.
- The same class awaits the original's delete and the accept, which never wait on each other, with a 30-second bound, so a lock taken by mistake fails the test instead of hanging; the change-first delete test is renamed to say the accept commits first.

The Postman folder was run locally with Newman against a Development engine on SQLite: folders 00 to 13 and 16, 100 requests, 189 assertions, none failed. Folders 14 and 15 were not run (the callback add looks a name up in DNS).

## Tests

Each class runs on SQLite unless its name ends `PostgresTests`; "both" means it is also in CI's PostgreSQL job (by name in its filter; `NegotiationDealAcceptTests` through the filter `NegotiationDeal`).

| No. | Requirement, in short | Class | Where |
|-----|-----------------------|-------|-------|
| T21-01 | Create with all eight guardrails | `StrategyGuardrailTests` | Both |
| T21-02 | Defaults, also for a row written before T21 | `StrategyGuardrailTests` | Both |
| T21-03 | Each refusal, every fault listed; name and body lengths; U+0000 | `StrategyGuardrailTests`; `StrategyCopyTests` (copies) | Both |
| T21-04 | `latestEndAt` checked only when changed | `StrategyGuardrailTests`, `StrategyCopyTests` | Both |
| T21-05 | `PUT` resets, `PATCH` keeps or replaces the set | `StrategyGuardrailTests`, `StrategyCopyTests` | Both |
| T21-06 | The version check on originals; a delete never 409 | `StrategyGuardrailTests` | Both |
| T21-07 | Accepted terms and `AcceptedTerms.Lists` | `StrategyAcceptedTermsTests` (unit) | SQLite |
| T21-08 | T19's calls unchanged | `StrategyCrudTests` | SQLite |
| T21-09 | The cap of 100 | `StrategyGuardrailTests` | Both |
| T21-10 | Attach to a listing, replace, the same-original exception; copies do not count | `StrategyAttachTests` | Both |
| T21-11 | Attach refusals on a listing | `StrategyAttachTests` | Both |
| T21-12 | Attach to a negotiation, by status and end time | `StrategyAttachTests` | Both |
| T21-13 | Detach | `StrategyAttachTests` | Both |
| T21-14 | Originals and copies independent | `StrategyCopyTests` | Both |
| T21-15 | Editing a copy, its version | `StrategyCopyTests` | Both |
| T21-16 | The copy that applies; one statement; the owner move's detach | `StrategyResolverTests` | Both |
| T21-17 | Assistant key and token 403 on all fourteen routes; full bot and pass as the owner; the Platform alone 401 | `StrategyScopeTests` | SQLite |
| T21-18 | The privacy rules, and the policy's Write before every write made for a participant (the operator's owner move excepted, task document 2.7) | `StrategyFieldPolicyTests` (unit, SQLite); `StrategyGuardrailTests`, `StrategyAttachTests`, `StrategyCopyTests` | Both for the route classes |
| T21-19 | The stricter rule reserves, and when it does not | `StrategyAfterDealRuleTests` | Both |
| T21-20 | Only the owner's side; never for a single listing; whoever accepts; precedence | `StrategyAfterDealRuleTests` | Both |
| T21-21 | The registered rule, inside the accept's transaction | `NegotiationDealAcceptTests` | Both |
| T21-22 | S7: nothing of the other side's strategy, but the one fact after an accept | `StrategyPrivacyTests` (both, from T21c); `IdentitySealTests` (SQLite); the stricter path in `StrategyAfterDealRuleTests` (both) | As named |
| T21-23 | Ten attaches at once | `StrategyRacePostgresTests` | PostgreSQL |
| T21-24 | Attach against the original's delete and edit | `StrategyRacePostgresTests` | PostgreSQL |
| T21-25 | Crossing edits, on originals and copies | `StrategyRacePostgresTests` | PostgreSQL |
| T21-26 | Five creates at 99 | `StrategyRacePostgresTests` | PostgreSQL |
| T21-27 | Copy changes against an accept on a repeatable listing | `StrategyAfterDealRacePostgresTests` | PostgreSQL |
| T21-28 | The owner move against an attach and a copy edit | `StrategyRacePostgresTests` | PostgreSQL |
| T21-29 | Copy routes count as changes (429) | `StrategyAttachTests` | Both |
| T21-30 | Migration 24th and last, the lists, the previous release's insert | `StrategyMigrationTests` (both; one of its facts on PostgreSQL only); `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests`, `DatabaseCheckCommandTests`, `DatabaseTableGrantsTests`, `DatabaseMigrationBaselineTests` | As named |
| T21-31 | Existing tests changed by each piece, none loosened | The migration pins, `StageCThinAssistantTests`, `NegotiationDealAcceptTests`, `ListingSearchPrivacyTests`, `FieldPolicyPlatformTests`, `NegotiationStartPrivacyTests` | As built |

Not tested in T21: the round count and the two platform limits, which T22 builds and tests (task document section 6).

## CI

Counts are from each run's results files (`.trx`), not the log. Every job passed in each run listed: build and tests, PostgreSQL, the upgrade rehearsal from the last release, the new database rehearsal, the database changes since the last release, and the image build; the admin UI CI passed too.

| Piece | Head | Run (pull request) | Build & Test (SQLite) | PostgreSQL Sec Tests |
|-------|------|--------------------|-----------------------|----------------------|
| T21a | `ca69076` | 51205490155 | 4615 run, 4615 passed, 0 failed | 1932 run, 1932 passed, 0 failed |
| T21b | `68e5561` | 51218890981 | 4690 run, 4690 passed, 0 failed | 2021 run, 2021 passed, 0 failed |
| T21c | `68c9bdb` | 51229444369 | 4712 run, 4712 passed, 0 failed | 2047 run, 2047 passed, 0 failed |
| T21d | `cdf3814` | 51244362713 | 4738 run, 4738 passed, 0 failed | 2085 run, 2085 passed, 0 failed |
| T21e | `2de1303` | 51249834451 | 4738 run, 4738 passed, 0 failed | 2085 run, 2085 passed, 0 failed |

T21e adds no test and renames one, so its counts equal T21d's; its admin UI CI run 51249834605 passed too. The commits after `2de1303` on the branch, the review fixes, change text only (documents and the Postman collection). The push runs on each merge to `main` (51207953667, 51221283467, 51231614152, 51246786303) are not counted here.

The T21 classes at T21d's head, all passed:

| Class | SQLite job | PostgreSQL job |
|-------|------------|----------------|
| `StrategyGuardrailTests` | 52 | 52 |
| `StrategyAcceptedTermsTests` | 28 | — |
| `StrategyCrudTests` | 34 | — |
| `StrategyFieldPolicyTests` | 17 | — |
| `StrategyMigrationTests` | 3 (its PostgreSQL-only fact not run) | 4 |
| `StrategyAttachTests` | 31 | 31 |
| `StrategyCopyTests` | 40 | 40 |
| `StrategyScopeTests` | 3 | — |
| `StrategyResolverTests` | 19 | 19 |
| `StrategyPrivacyTests` | 2 | 2 |
| `StrategyAfterDealRuleTests` | 24 | 24 |
| `NegotiationDealAcceptTests` | 18 | 18 |
| `IdentitySealTests` | 15 | — |
| `StrategyRacePostgresTests` | — | 26 |
| `StrategyAfterDealRacePostgresTests` | — | 12 |

## Known limits

See the task document, 5.5, items 1 to 20. In short: guardrails bind nothing until T22 except the stricter after-deal rule; a full key is not bound by them (S6); creating a strategy is not retry-safe; no check that a copy's currency matches the listing's values; a copy's edits take effect at once and copies do not follow their original (re-attach to update); deleted originals and detached copies are kept with no end date; the body is not checked for contact details; `StrategyBody` stays writable by `OwnAgent` in the policy; the list of originals is not paged and there is no list of all copies; inert copies stay live; the operator cannot read strategies; a `PUT` without `guardrails` clears them; a body the engine cannot read gets the framework's 400; the policy's Write check on copies sits in the route handlers; the resolver's listing rule means "owns the listing now" and it inner-joins the listing; an owner's copy reaches only negotiations they are a party to; and a reservation by the stricter rule shows its flag, after the accept, to the owner's counterparty and the paused parties (4.4), the one piece of strategy information anyone else can learn.

## Handed to later steps

- **T22.** Find the copy that applies only with `IStrategyResolver.ForSideAsync`, never from a strategy ID the assistant sends and never from an original; with no copy applying, refuse every assistant change and let every assistant accept wait; use 2.2's meanings and `AcceptedTerms.Lists`; count rounds as 2.3 defines, adding the record of the assistant on each assistant-made history row, the count under the negotiation's lock, and the two platform limits as engine settings, each per side and changeable by the operator; decide whether an accept or decline can carry the round mark; consider making `StrategyBody` read-only for `OwnAgent` (known limit 9); move the policy's Write check into a service that takes the caller's principal before the doorway writes copies (known limit 16); consider letting a listing copy apply only to the listing owner's party (known limit 17) (task document 2.3, 2.9).
- **T23.** Once a listing can be Held, an accept on a Held repeatable listing is refused when the owner's copy says `stricterAfterDeal` and passes when it does not, so the accepting party would learn the flag before any deal; T23 decides what such an accept does (2.9, 5.4).
- **T52.** Retention of deleted originals and detached copies (known limit 7); account deletion deletes a participant's originals and copies; keep a negotiation's listing row while the negotiation is kept, or change the resolver's join (known limit 18).
- Also named in 2.9: T34 (the website's strategy pages, sending the `version` they read), T38 (the Stage 2 exit run tests T21's channels for S7), T53 (the assistant test sets use T21's member names and the copy that applies); T24 (a suspended participant's originals and copies stay as they are).
