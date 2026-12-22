# T17: events, callback addresses, the signed deal, delivery

| Field | Value |
|-------|-------|
| Scope | General Plan step T17, HLS E7.1, E7.2, E7.3, E4.2, E4.4, S2 and the event part of S3; keeps T13 to T16 |
| Task document | `docs/specs/2026-12-21__spec__spec__t17-events-callbacks-signed-deal-delivery.md` (one short document for the step, as for T16) |
| Branch | `claude/t17-events` from `main` at `3f053f1`; pull request #128; final head `16926e0` |
| Source | Rebuilt from the T17 part of the 13 Dec reference (`2e21a4f`), corrected where it fails an HLS item (task document 5.1) |
| Reviews | The task document: one independent reviewer, **accept after fixes**, twice (`03ce667`, then `f317768`). The code: three independent reviewers (security; correctness and concurrency; the specification and its tests) at `cb639d9`, each **merge after fixes**, none with a blocking finding; fixes up to `de11d3f`; re-checks: concurrency **merge**, specification and tests **merge**, security **merge after fixes**; the last fixes up to `16926e0`; final re-checks: security **merge**, concurrency **merge**, specification and tests **merge** |
| Released | **No.** The API refuses to start outside Development without the signing key, so T17 needs the signing-key secret in production first: an infrastructure change, merged separately, whose releases need the owner's OK |

## The owner's answers (21 Dec 2026)

| Question | Answer |
|----------|--------|
| 1. Where the signing key lives in production | A Secrets Manager secret; putting it there is a separate infrastructure change with the owner's OK. The engine reads the key from configuration at start and refuses to start without a valid one outside Development |
| 2. Delivery to the Platform before T25 | A deployment setting for the Platform's address, off until set; built and tested now with a test receiver |
| 3. Closing T17 without the approval, held, released and suspended events | Yes: the steps that build those changes add their events (task document section 6) |
| 4. How a callback address is proved | A fresh code sent to the address, read back by the caller (`challenge`, then `prove`); only the code's hash is kept, for one hour |
| 5. What a message says besides IDs | IDs, plus the amount and currency on offer messages and the end time on the warning; no text a user wrote, except the signed deal after the accept, to the parties' proved addresses and the Platform only |

## The document reviews

The first version (`03ce667`): the bulk paths named and each moved row reported by ID and outcome; the deal's emails from the grants in hand; single expansion under a lost lease; fair delivery across destinations; the proof limits; the HTTP version; the warning's claim; the owner's questions put fairly. The re-check of the second version (`f317768`): a pause per destination across passes, the deal's email rule stated exactly, and a set of nits. Each finding and how it is met is in the task document, 5.2.

## The code review (at `cb639d9`) and its re-checks

The three reviews' findings A1 to E6 (the Platform's start time; amounts on every offer message; the deal's user text stated; fair rounds by destination; expansion read again per batch; the lock order of the material edit; faults in a send or an expansion; conditional records and the database clock; the add's checks before any lookup; the code and body limits; suspended participants; no body drained; the unsigned message ID header; four tests; the CI filter; logs; the public document's wording) and how each is met are in the task document, 5.5. The fixes are in `9aa2fc9`, `5242722`, `47d584f`, `ce50ea8`, `6a7477b`, `6d7b63d` and `de11d3f`.

The re-checks of `de11d3f` found: add attempts refused by the lookup were not counted (S2); one fast answer cleared a destination's strikes (S1); an expansion failing for ever held its group (point 3); a copy with the Platform setting off expanded events the Platform then never got (point 4); two wording points (point 5). Fixed in `d4b6da9`, `ddda15c` and `16926e0`; each is in the task document, 5.5.

The final re-checks of `16926e0` said merge. Their remaining notes are recorded as known limits in the task document, 5.4, including the T25 prerequisites.

## CI

At `16926e0`:

- CI run 50880079466: every job passed (build and tests, PostgreSQL, the upgrade rehearsal from the last release, the new database rehearsal, the database changes since the last release, the image build).
- Admin UI CI run 50880085072: chromium and firefox passed; webkit passed on a rerun of the failed job. The first webkit attempt failed in the admin sign-in suite on a navigation race (`page.goto` interrupted by the page's own navigation), not in code T17 changes.

The PostgreSQL job's results file: 1660 tests, 1658 run, 1658 passed, 0 failed. Per T17 class, all passed:

| Class | Passed |
|-------|--------|
| `EventRacePostgresTests` | 6 |
| `ExpiryWarningPostgresTests` | 2 |
| `EventOrderTests` | 2 |
| `DealRecordTests` | 3 |
| `EventsMigrationTests` | 4 |
| `EventDeliveryPostgresTests` | 3 |
| `DeliveryLeasePostgresTests` | 5 |
| `CallbackChallengeLimitPostgresTests` | 8 |
| `EventRetryTests` | 5 |
| `EventDeliveryOrderTests` | 15 |
| `EventExpansionTests` | 11 |
| `AdminUndeliveredEventsTests` | 3 |
| `DatabaseRolesPostgresTests` | 12 |
| `ListingPauseRemoveTests` | 38 |

## Known limits

See the task document, 5.4: the events left to later steps; no event for the operator's deletes or the owner's pause and resume; no retention for events, deliveries, attempts and the deal's emails; one send at a time; the slow-answer threshold and a receiver just under it; the deploy overlap and the T25 prerequisites; a failing expansion's 24-hour release; the clocks; suspended recipients dropped; the Postman collections not covering the callback routes (closed after T17: `14-Callbacks-and-Event-Keys`).
