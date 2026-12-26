# T61: field checks at create and update for listings and negotiations

| Field | Value |
|-------|-------|
| Scope | General Plan step T61: HLS E1.8, with the parts of E1.6, E3.1, E3.12, S7 and A6 that name it. Nothing of T23 (photos, the prohibited list, the queue of held listings) |
| Task document | `docs/specs/2026-12-26__spec__spec__t61-field-checks.md`, one document in place of the architecture step, the specification and the implementation plan |
| State | Built in full, on one branch, `claude/t61-field-checks`, with one pull request. T61 closes when that pull request is reviewed and merged |
| Built from | `main` at `701bcf8`; merged in since, on 26 December 2026: `eca45fd` (T64's first pull request, in `9856517`) and `c0d2fa0` (T49). T61's migration is the 30th |
| Reviews | The task document: two independent reviews on 26 December 2026, their findings applied in `14a743e`. The pull request: reviewed independently before its merge |
| The owner's answers | 26 December 2026, 09:24 ET, each as recommended: contact details in a listing are refused, with a switch that starts on; no refused words on the first day; no accept while a listing is on hold (task document, section 9) |
| Released | **No.** The owner's OK is asked for the release, as always. The operator's note is `docs/ops/2026-12-26__devops__ops__t61-field-checks-operator-note.md` |
| Outside services | **Off.** No account, no key, no call. What the owner does before any text is sent is in section 5 of the task document and in the operator's note |

## What was built

**The engine's own checks** (`00cc977`, `2a429d9`; task document 2.2 to 2.6, 3.1, 3.2).

- Migration 30, `20261226113749_T61FieldChecks`: `FieldCheckChains`, `FieldCheckTerms`, `FieldTermProposals` and `ListingHolds`, and nothing else.
- The contact rules for listings and for the intent of a start, and their switch; the switch of the contact check of offer terms and accepted terms; the word matcher; the chain of each of the six kinds of field and its runner; the check on the four writes.
- Hold and release: `Held` with its row, the open hold of a paused listing, no accept while a hold is open, the release route, and the events `listing-held` and `listing-released` (contract messages 23 and 24).

**The admin console** (`e277135`, `5ce3a8b`; task document 3.3). The page "Field checks" with its routes, the five settings, the Status column and the hold filter of the listings page, the hold and the Release button on a listing's page, the audit rows and the two field classes.

**The outside services, off** (`61f0f50`; task document 2.4, 2.7).

- Two adapters behind one interface: Jev over plain HTTP, and the AI model through Anthropic's C# SDK. Each sends to one https address, a constant in the code, through a guard that lets no other address and no header but the engine's own through.
- The two locks (the key of the copy, the switch), the time and size limits, the pause after five failures, the daily cap and one participant's share of it, on T18's counter; one log line for each call.
- The intake of the words the AI model proposes, for the operator's queue.

**The accuracy test** (`f81263b`; task document, section 5). `tests/field-check-sets/v1` (330 made-up texts in 222 calls, its hashes pinned) and `tools/Dealoware.FieldCheckTest` (offline, `--live`, `--timing`, and `timing.sh`).

**The documents**: the README's section "Field Checks (T61)", two requests in the Postman collection's folder 02-Artifact, the contract folder's line, the operator's note and this record.

## Points settled in building

1. **A call holds at most 35 texts**, beside the 16,000 characters: the AI model's answer is limited to 1,000 tokens, and an answer that is cut off would make every text of the listing not sure.
2. **A write that would be refused anyway gets the built refusal.** The new tests found that an end rule of hold or refuse answered first for a create at the listing limit, because its texts were "not asked". Now such a write goes on to its transaction, which refuses it as built; if it no longer would, nothing is stored and the answer is the engine's 409 "Read it again and retry" (2.4).
3. **The participant's share is counted before the platform's day**, so that a participant past the share uses nothing of it.
4. **A proposed word is kept once the write is over**, also when the text was refused for its kind, but never from a text refused for a hidden contact detail.
5. **Anthropic's SDK reads addresses and keys from environment variables of its own.** The adapter gives it both, and the guard replaces every header, so none of those variables changes a request (T61-20).
6. **Newer than the document's first text**: Jev 1.16 came out on 16 December 2026, and TypeSafe AI offers an address that processes in the US only. The default stays the version the document chose; both facts are in sections 2.4 and 5 for the owner.

## NFR-2: the time of a listing's create and edit

NFR-2 asks for 95% of API calls within 300 ms. `tools/Dealoware.FieldCheckTest/timing.sh` ran on 26 December 2026, from 11:12 to 11:28 ET: images of `eca45fd` (`main`, before) and `f81263b` (the branch, after), each as production runs it (limited logins, TLS with full verification, the shipped log level), on PostgreSQL 16 with 2 processors and 1 GB, the engine with 1 processor and 1 GB, in turns, three rounds. After: 1,000 refused entries in the lists. The usual listing is a car with 17 texts, 929 bytes, 200 calls a round; the largest has 344 texts and 990,880 bytes, 20 calls a round.

p50 / p95 in milliseconds:

| Write | Round 1 before | after | Round 2 before | after | Round 3 before | after |
|-------|------|------|------|------|------|------|
| Usual listing, create | 69 / 207 | 46 / 152 | 33 / 110 | 23 / 42 | 99 / 273 | 33 / 112 |
| Usual listing, edit | 127 / 358 | 72 / 202 | 64 / 209 | 34 / 64 | 182 / 480 | 52 / 172 |
| Largest listing, create | 162 / 410 | 311 / 799 | 113 / 178 | 123 / 250 | 220 / 677 | 416 / 820 |
| Largest listing, edit | 220 / 620 | 342 / 872 | 135 / 205 | 144 / 178 | 264 / 912 | 387 / 1161 |

Other builds ran on the same computer, so the rounds differ more than the two engines do; the quietest is round 2.

- **The usual listing meets NFR-2 after T61 in every round**, and in none is it slower than before.
- **The largest listing**, near the limit of 1 MB that a body may have, takes longer with the check than without: about 10 ms more at p50 in the quiet round, 120 to 200 ms more in the busy ones, where the processor is short. Its p95 is under 300 ms in the quiet round and over it in the busy ones, before T61 and after it. Such listings are a rare exception among the calls that NFR-2 counts.
- An outside service would add its own time to a listing's write, at most 1.5 s for one and 2 s for both, and nothing to other calls. The live accuracy test measures it before a service is turned on.

## Tests

The full requirement of each row is in the task document's section 6. "Both" means SQLite and CI's PostgreSQL job.

| No. | Requirement, in short | Classes | Where |
|-----|-----------------------|---------|-------|
| T61-01 to T61-04 | The switch of offer terms, and what it does not touch | `OfferTermsSwitchTests` | Both |
| T61-05 | The contact rules of listings | `ListingContactRulesTests` | SQLite job (no database) |
| T61-06 | Create and edit refused, nothing stored | `ListingFieldCheckTests` | Both |
| T61-07 | Every text of a listing belongs to a kind | `FieldKindTests` | SQLite job (no database) |
| T61-08 | The word matcher | `FieldTextMatcherTests` | SQLite job (no database) |
| T61-09, T61-10 | The chain; unknown intents | `FieldCheckRunnerTests`, `NegotiationStartFieldCheckTests` | The first in the SQLite job, the second in both |
| T61-11, T61-12 | Hold, accept on hold, release, and their races | `ListingHoldTests` (both), `ListingHoldRacePostgresTests` (PostgreSQL) | As named |
| T61-13 | The start | `NegotiationStartFieldCheckTests` | Both |
| T61-14, T61-17 | The operator's edit; the console's routes | `AdminFieldChecksTests` (both), `AdminRouteDenialTests` | As named |
| T61-15 | The two events and the contract | `EventWriteTests`, `EventPrivacyTests`, `PlatformContractTests` | Both |
| T61-16 | Privacy | `FieldCheckPrivacyTests` | Both |
| T61-18 | The console's pages | `AdminFieldChecksPageTests` and the console's own classes; `e2e/console/field-checks.spec.ts` on three browsers | SQLite; Admin UI CI |
| T61-19, T61-20 | The two adapters | `JevAdapterTests`, `ModelAdapterTests` | SQLite job (no database) |
| T61-21 | The locks | `FieldCheckLockTests` | Both |
| T61-22 | The limits | `FieldCheckLimitTests` (both), `FieldCheckRunnerTests` | As named |
| T61-23 | The queue of proposed words | `FieldTermProposalTests` | Both |
| T61-24 | Migration 30 | `FieldCheckMigrationTests` (both) and the pinned classes | As named |
| T61-25 | The set and the tool | `FieldCheckSetTests` | SQLite job (no database) |
| T61-26 | The README's and Postman's examples | `PostmanCollectionHygieneTests`, `ListingFieldCheckTests` (both) | As named |

No test makes an outside call: every service is a fake handler, and `OutsideFieldCheckTestSupport` fails a test that asks for another address.

**Existing tests changed**, none loosened, as section 6 of the task document names them. T22_07 and T11_16 create listings with contact details on purpose: they turn the listings' switch off first and keep their texts and assertions.

## CI

Counts are from each run's results files (`.trx`), over every `UnitTestResult`. "Not executed" are skipped tests: on SQLite the PostgreSQL-only tests, on PostgreSQL the few that skip there. In each run every job passed: Build & Test, PostgreSQL Sec Tests, the database changes since the last release, the upgrade rehearsal from release 18, the new database rehearsal and the image build.

| Head | CI run | Build & Test (SQLite) | PostgreSQL Sec Tests |
|------|--------|-----------------------|----------------------|
| `5ce3a8b` (the engine's checks and the console) | 51966092181 | 6,219 passed, 0 failed (360 not executed) | 3,463 passed, 0 failed (3) |
| `61f0f50` (the outside services) | 51971069375 | 6,380 passed, 0 failed (361 not executed) | 3,530 passed, 0 failed (3) |

Admin UI CI (the console's page on three browsers) passed on `5ce3a8b`, run 51966096049; its run on `e277135` (51964541178) had failed and was fixed in `5ce3a8b`. Nothing of the console changed after that. The pull request's own checks run on its head.

The classes of T61's rows at `61f0f50`; `ListingFieldCheckTests` has 41 and `FieldCheckSetTests` 34 since then:

| Class | SQLite job | PostgreSQL job |
|-------|------------|----------------|
| `OfferTermsSwitchTests` | 16 | 16 |
| `ListingContactRulesTests` | 74 | - |
| `ListingFieldCheckTests` | 39 | 39 |
| `FieldKindTests` | 4 | - |
| `FieldTextMatcherTests` | 28 | - |
| `FieldCheckRunnerTests` | 40 | - |
| `NegotiationStartFieldCheckTests` | 9 | 9 |
| `ListingHoldTests` | 30 | 30 |
| `ListingHoldRacePostgresTests` | - (7 not executed) | 7 |
| `AdminFieldChecksTests` | 38 (2 not executed) | 40 |
| `AdminFieldChecksPageTests` | 11 | - |
| `FieldCheckPrivacyTests` | 3 | 3 |
| `JevAdapterTests` | 29 | - |
| `ModelAdapterTests` | 57 | - |
| `FieldCheckLockTests` | 18 | 18 |
| `FieldCheckLimitTests` | 20 | 20 |
| `FieldTermProposalTests` | 10 (1 not executed) | 11 |
| `FieldCheckMigrationTests` | 3 (1 not executed) | 4 |
| `PlatformContractTests` | 282 (1 not executed) | 282 (1 not executed) |

The one of `PlatformContractTests` not executed is the one that writes the folder, run on demand only.

Local runs on SQLite, 26 December 2026: `FieldCheckSetTests` 34 of 34 and `ListingFieldCheckTests` 41 of 41 passed. The tool run by hand, offline: `terms`, `jev` and `model` each end with exit code 0, `jev` and `model` with 330 of 330 texts right.

## What waits for the owner

- **His OK to the release.** With it the contact check of listings starts, and nothing is sent anywhere.
- **The deviations D1 to D8** of the task document's section 8, to accept with the document.
- **Before any outside call**, the eight steps of section 5, Jev first: the account and its agreement, the spending limit and two keys, the spend, one live run of the accuracy test, its result, the OK to send that company the words of listings and intents, the key in the secret store with the release that refers to it, and the switch.

## Handed to later steps

- **T23**: `ListingHolds.Source`, `Artifact.Hold`, `Artifact.Release`, the two events, the hold filter and `FieldTextMatcher` are written to take the sources `prohibited-list` and `photo-check`. The queue page and the removal with a reason are T23's.
- **T47**: whichever of T47 and T61 merges second connects `IPublicKnowledgeCheck` to the field check (task document, section 1).
- **T25**: the Platform's copy of `contracts/platform/v1` gains messages 23 and 24 and the README's line.
- **T38**: depends on T61, as the General Plan says.
