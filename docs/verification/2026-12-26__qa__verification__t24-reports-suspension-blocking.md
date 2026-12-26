# T24: reports, suspension with a reason, the reports queue, blocking

| Field | Value |
|-------|-------|
| Scope | General Plan step T24: HLS E8.1 (reports), E6.7 (suspension), E6.8 (blocking), A3 (the reports queue), A4 (suspend and reinstate with a reason) and T24's event of E7.1. Nothing of T52 (the data file and account deletion) or T55 (asking for a second look) |
| Task document | `docs/specs/2026-12-26__spec__spec__t24-reports-suspension-blocking.md`, one document in place of the architecture step, the specification and the implementation plan |
| State | Built in full, in one pull request from the branch `claude/t24-reports-suspension`. **T24 closes when that pull request is merged** |
| Built from | `main` at `701bcf8` (T63's close, release 18); `main` at `eca45fd` (T64's first pull request) merged in with `1652e00`, and at `c0d2fa0` (T49) with the merge after `7cd07b7` |
| Reviews | The task document: two independent reviews on 26 December 2026, their eighteen findings applied in `3962c7c`. The code: three independent reviews on 26 December 2026, security and correctness at `ed6d8f6` (parts 1 and 2) and fidelity at `7cd07b7` (the whole step, with an extra look at the console), all three approved. Three small findings, and those of a re-check after T49 was merged in, all fixed ("The findings of the code's reviews", below) |
| Released | **No.** The owner's OK is asked for the release, as always. The operator's note is `docs/ops/2026-12-26__devops__ops__t24-reports-suspension-operator-note.md` |

## The owner's answers

| Date | Question, in short | What follows | Task document |
|------|--------------------|--------------|---------------|
| 21 December 2026 | Does the other side get a suspended person's email? | No: while a party is suspended, contact reads and later signed deals show no email for them | 3.4 |
| 26 December 2026 | Is the other side told when a person is suspended? | No: they see nothing special, and the negotiation stays open | 3.5, settled point 14 |

No question waits for the owner.

## What was built

**The suspension** (part 1: `c9dd3e5`, `34acd55`, `25188f3`; task document 3.1 to 3.6, 3.10).

- Migration 30, `20261226163000_T24ReportsSuspensionBlocking`, for the whole step and additive only: `Participants.SuspensionReason` and `SuspendedAt`, `Artifacts.RemovalReason`, `EngineEvents.ParticipantSub`, the tables `Reports` and `ParticipantBlocks`, and their indexes.
- `ParticipantSuspension`, the one service that suspends and reinstates, for the edit page and the queue. A reason is required both ways and is in the audit row whole.
- The 401 of a suspended person has a body with the reason (`SuspendedAnswerMiddleware`); an assistant's has none. The refusal of a pass has the reason too.
- Search, its count and pages, and the doorway's reads leave out the listings of suspended and removed owners. No contact read and no later signed deal has a suspended party's email.
- The event `participant-suspended`, to the suspended person only. It and the operator's removal of their listing are the two events that still reach them.
- A start and a suspension at the same instant have one order: the suspension holds the owner's listings.

**Reports, the queue's routes, blocks** (part 2: `b8a0609`, `dacd534`, `88cea75`, `6c3fbbc`, `98f93f7`; 3.7 to 3.9).

- `POST /reports`; `POST`, `GET` and `DELETE /blocks`; the six routes under `/admin/api/reports`.
- `ListingRemoval`: the owner's removal and the queue's are one code. The owner of a listing removed from the queue reads why in the 404.
- A blocked person's start is refused with the paused listing's answer, byte for byte.
- The audit log keeps a text with an emoji. Before, its redaction gave up on such a text and the whole row was lost (3.1).
- Two contract examples, the Postman folder `21-Reports-and-Blocks`, and a CI job that runs the whole Postman collection against the commit's own engine.

**The console** (part 3: `9bf142e`, `5e63547`; section 4).

- The edit page asks, in a dialog that says what will happen, before a suspension or a reinstatement. The participant's page shows the reason and the time.
- The Reports page, `/admin/reports`, screen `S-F1`: the filter, the paging, one report by its ID, and Dismiss, Remove listing and Suspend participant, each through a dialog.
- `Report` among the audit pages' record types, linked to its report.
- The README's section "Reports, Suspension and Blocking (T24)" and the sections it touches, the operator's note, and this record.

**Not changed**: the settings, the alarms, the exit tool, the console's own delete of a listing, and the contract's version (v1).

## Points settled in building

1. The search's owner condition is `NOT EXISTS` against a partial index of the participants not shown. A form that forced one lookup for each listing was measured and rejected (3.3 has the figures).
2. An action of the queue names what the operator saw: the report's `ETag` covers the listing, its owner and the person who would be suspended, and is checked again on the held rows.
3. An action that could only be refused has no button on the page. The route refuses it all the same.
4. A removal whose numbers no longer hold shows the new ones and keeps the reason; nothing is removed until the operator confirms them.
5. A suspension from a listing's report settles every open report about that listing, so its removal is no longer offered there. The operator's note says to remove first when both are wanted.
6. T64 and T49 merged first. T24's migration took a later number than theirs and is the 30th; its Postman folder is the 21st, its contract examples are the requests 24 and 25 and the message 23. Nothing else changed for it.

## Faults found by CI, and their causes

| Run | What failed | Cause | Fixed in |
|-----|-------------|-------|----------|
| 51967955545, PostgreSQL | Both T24-24 tests of `AdminReportQueueTests` | The tests expected an empty queue; on PostgreSQL the test database is shared, and 66 reports of other classes were open. The engine was right | `66c22db`: the tests empty the queue first |
| 51976610440, SQLite | `T20_28_…` of `PlatformMigrationTests` and `T21_30_…` of `StrategyMigrationTests` | The merge with T49 moved every position pin by one but the last in each of these two tests. The migrations were right | The commit after `45c0c07`: the two pins |
| 51972286502, the three browsers | `audit.spec.ts`, the list of record types; `reports.spec.ts`, "Remove listing" | The first spec's list had no `Report`. The second read the removed listing's "Deleted" badge as the negotiation's status. The pages were right | `e776bbb` |

## The findings of the code's reviews

| Finding | What was wrong | Fixed in |
|---------|----------------|----------|
| SEC-1, minor | The audit's redaction kept a secret typed beside some emoji (joined emoji, first-plane signs, an emoji before a closing quote, one right after `Bearer` or `Basic`). Before this step a text with an emoji outside Unicode's first plane lost its whole row instead; one with a first-plane sign already kept the secret | `AdminAuditSnapshots`: a picture counts as white space around a name, its separator and its value; `AdminAuditSecretStripTests` has the review's forms and more, and ordinary texts that must stay as written |
| T24-COR-1, minor | No test sent different targets together at the limits of 100 open reports and 1,000 blocks. The code was right | Two tests of `ReportRacePostgresTests` (T24-20, T24-30): one more is made, the others get the limit's answer. They fail when the count is read before the participant's row is held |
| Re-check, minor | A signed token (JWT) followed directly by a keycap, the information sign or a mark of direction and an emoji was kept whole; so was a value with a keycap or the information sign right after `Bearer`, or with one between a word and `Bearer`. A text with U+FFFE after a name lost its whole row | `AdminAuditSnapshots`: such a picture ends a word; two more forms, and the token's own, in `AdminAuditSecretStripTests` |
| Second re-check, minor | The first fix cut a forbidden name at a keycap or an information sign inside it (`pℹn: ...`), and the secret after it stayed. A signed token followed by an invisible mark and one more character was kept whole, before T24 too | The whole name is looked at as well; in a word the token ends where its alphabet does. A first version of this second fix took out less than before in three rare texts and was corrected before the merge. Sixteen forms more in `AdminAuditSecretStripTests`; 732,000 random texts compared with the version before both fixes, none with less taken out |
| FID-1, nit | On the Reports page, unticking the only ticked state left its box empty over the same list | `console-audit.js` ticks it again; `reports.spec.ts` checks it |

## Tests

The full requirement of each row is in the task document's section 7. "Both" means SQLite and CI's PostgreSQL job.

| No. | Requirement, in short | Classes | Where |
|-----|-----------------------|---------|-------|
| T24-01, 02 | Suspend and reinstate with a reason; the audit; two saves at once | `SuspensionEditTests` | Both |
| T24-03 to 08 | What each credential gets while suspended; every signed-in route; two copies; the pass | `SuspensionCallerTests` | Both |
| T24-09 | Waiting accepts | `SuspensionWaitingAcceptTests` | Both |
| T24-10 | Search and the doorway's reads | `SuspensionSearchTests` | Both |
| T24-11 | The search plans with 200,000 owners not shown | `SuspensionSearchPlanTests` | PostgreSQL |
| T24-12 to 15 | Contact, signed deals, the other party's moves, the start | `SuspensionDealTests` | Both |
| T24-16 | A start and a suspension at once | `SuspensionRacePostgresTests` | PostgreSQL |
| T24-17 to 19 | The event, what is dropped, the contract | `SuspensionEventTests` and `PlatformContractTests` (both), `ExitRunCheckTests` (SQLite) | As named |
| T24-20, 22, 23 | Reports: each answer; nothing tells of a report; who may call | `ReportTests` | Both |
| T24-20, 30 | The limits of open reports and of blocks, with different targets sent together | `ReportRacePostgresTests` | PostgreSQL |
| T24-21, 29 | Two reports at once; a removal against an accept and the owner's own | `ReportRacePostgresTests` | PostgreSQL |
| T24-24 to 26 | The queue, dismiss, suspend | `AdminReportQueueTests` | Both |
| T24-27, 28 | The removal and its token | `AdminReportRemovalTests` | Both |
| T24-30, 31 | Blocks and the refused start | `BlockTests` | Both |
| T24-32 | The six field classes; the logs | `SuspensionFieldPolicyTests`, `SuspensionLogTests`, `ReportLogTests` | SQLite |
| T24-33 | The migration, up and down, with the previous release's queries | `SuspensionMigrationTests` and the classes with migration pins | Both |
| T24-34 | The console's pages; every new route and page refused without a session | `AdminReportsPageTests`, `AdminEditPageTests`, `AdminAuditPageTests`, `AdminConsoleShellTests`, `AdminReturnPathTests`, `AdminRouteDenialTests` | SQLite |
| T24-35 | In Chromium, Firefox and WebKit: suspend, reinstate, dismiss, remove, a conflict, keyboard only, axe | `reports.spec.ts`, `edit.spec.ts` | Admin UI CI |
| T24-36 | The Postman folder | `PostmanCollectionHygieneTests`; every request sent, in the CI job `Postman collection` | SQLite; CI |

**Tests of `main` that changed.** No test was removed or skipped. The changes are of these kinds:

- A test that suspends or reinstates now gives a reason, and one that read the empty 401 of a suspended person reads the new body (`AdminEditApiTests`, `AdminEditDomainTests`, `CallerCheckTests`, `CallbackAddressTests`, `AdminOfferHistoryTests` and others).
- The lists that name every migration, event type, page, route or record type have T24's.
- `ListingSearchPlanTests` looks at the plans' reads of the participants' table too, which it did not before. One read is let through: the index of the participants not shown, which holds only those. That a long such list is never read again for each listing is T24-11's own check.

## CI

Counts are from each run's results files (`.trx`), over every `UnitTestResult`. "Not executed" are skipped tests: on SQLite the PostgreSQL-only tests, on PostgreSQL the few that skip there.

| Head | CI run | Build & Test (SQLite) | PostgreSQL Sec Tests |
|------|--------|-----------------------|----------------------|
| `25188f3` (part 1) | 51960995187 | 5,911 passed, 0 failed (356 not executed) | 3,359 passed, 0 failed (3) |
| `ed6d8f6` (part 2) | 51967955545 | 6,021 passed, 0 failed (364) | 3,448 passed, **2 failed** (3): above |
| `5e63547` (part 3, with T64) | 51972283424 | 6,065 passed, 0 failed (365) | 3,474 passed, 0 failed (3) |

The runs of later heads are the pull request's own checks; their counts are in its text, so that no figure needs another commit.

In each run the other jobs passed: the database changes since the last release, the upgrade rehearsal from release 18, the new database rehearsal, the image build and, from part 2 on, the Postman collection. In the rehearsal release 18 runs on the new schema, and its migrate step refuses it with exit 1 and changes no grant, so a rollback skips that step.

The Admin UI's run 51972286502 at `5e63547` had the two failures above in each browser, and passed everything else.
