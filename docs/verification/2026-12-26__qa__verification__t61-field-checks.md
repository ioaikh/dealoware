# T61: field checks at create and update for listings and negotiations

| Field | Value |
|-------|-------|
| Scope | General Plan step T61: HLS E1.8, with the parts of E1.6, E3.1, E3.12, S7 and A6 that name it. Nothing of T23 (photos, the prohibited list, the queue of held listings) |
| Task document | `docs/specs/2026-12-26__spec__spec__t61-field-checks.md`, one document in place of the architecture step, the specification and the implementation plan |
| State | Built in full, on one branch, `claude/t61-field-checks`, with one pull request. T61 closes when that pull request is reviewed and merged |
| Built from | `main` at `701bcf8`; merged in since, on 26 December 2026: T64 (`eca45fd`), T49 (`c0d2fa0`) and T24 (`45c0c07`, then `8557ee8`; its pull request #181 merges before this one). T61's migration is the 31st |
| Reviews | The task document: two independent reviews, their findings applied in `14a743e`. The pull request: three independent reviews, below. All on 26 December 2026 |
| The owner's answers | 26 December 2026, 09:24 ET, each as recommended: contact details in a listing are refused, with a switch that starts on; no refused words on the first day; no accept while a listing is on hold (task document, section 9) |
| Released | **No.** The owner's OK is asked for the release, as always. The operator's note is `docs/ops/2026-12-26__devops__ops__t61-field-checks-operator-note.md` |
| Outside services | **Off.** No account, no key, no call. What the owner does before any text is sent is in section 5 of the task document and in the operator's note |

## What was built

**The engine's own checks** (`00cc977`, `2a429d9`; task document 2.2 to 2.6, 3.1, 3.2).

- Migration 31, `20261226165834_T61FieldChecks`: `FieldCheckChains`, `FieldCheckTerms`, `FieldTermProposals` and `ListingHolds`, and nothing else.
- The contact rules for listings and for the intent of a start, and their switch; the switch of the contact check of offer terms and accepted terms; the word matcher; the chain of each of the six kinds of field and its runner; the check on the four writes.
- Hold and release: `Held` with its row, the open hold of a paused listing, no accept while a hold is open, the release route, and the events `listing-held` and `listing-released` (contract messages 24 and 25).

**The admin console** (`e277135`, `5ce3a8b`; task document 3.3). The page "Field checks" with its routes, the five settings, the Status column and the hold filter of the listings page, the hold and the Release button on a listing's page, the audit rows and the two field classes.

**The outside services, off** (`61f0f50`; task document 2.4, 2.7).

- Two adapters behind one interface: Jev over plain HTTP, and the AI model through Anthropic's C# SDK. Each sends to one https address, a constant in the code, through a guard that lets no other address and no header but the engine's own through.
- The two locks (the key of the copy, the switch), the time and size limits, the pause after five failures in a row of at least three participants, the daily cap and one participant's share of it, on T18's counter; one log line for each call.
- The intake of the words the AI model proposes, for the operator's queue.

**The accuracy test** (`f81263b`; task document, section 5). `tests/field-check-sets/v1` (330 made-up texts in 222 calls, its hashes pinned) and `tools/Dealoware.FieldCheckTest` (offline, `--live`, `--timing`, and `timing.sh`).

**The documents**: the README's section "Field Checks (T61)", two requests in the Postman collection's folder 02-Artifact, the contract folder's line, the operator's note and this record.

## Points settled in building

1. **A call holds at most 35 texts for Jev and 11 for the AI model**, beside the 16,000 characters: the model writes its answer out, and with more texts the 1.5 seconds would run out and no text would have an answer. 11 is an estimate until the accuracy test's live run, whose largest call has as many. So with all six kinds given to the model a usual listing of 17 texts does not fit one call; the operator's note gives it Description and facts only.
2. **A write that would be refused anyway gets the built refusal.** The new tests found that an end rule of hold or refuse answered first for a create at the listing limit, because its texts were "not asked". Now such a write goes on to its transaction, which refuses it as built; if it no longer would, nothing is stored and the answer is the engine's 409 "Read it again and retry" (2.4).
3. **The participant's share is counted before the platform's day**, so that a participant past the share uses nothing of it.
4. **A proposed word is kept once the write is over**, also when the text was refused for its kind, but never from a text refused for a hidden contact detail, and never while the listing contact check is off.
5. **Anthropic's SDK reads addresses and keys from environment variables of its own.** The adapter gives it both, and the guard replaces every header, so none of those variables changes a request (T61-20).
6. **Newer than the document's first text**: Jev 1.16 came out on 16 December 2026, and TypeSafe AI offers an address that processes in the US only. The default stays the version the document chose; both facts are in sections 2.4 and 5 for the owner.

7. **Where T24 and T61 meet.** A removal from the reports queue ends the listing's open hold as its owner's own removal does. A start that T24 refuses (the owner suspended, the caller blocked) sends no text outside, like one on a paused listing. A suspension leaves the hold, and a release works meanwhile (2.6). `ListingHoldTests` and `FieldCheckLimitTests` hold all three.

## The three code reviews

Independent reviews of the pull request, on 26 December 2026. Every finding is fixed at its cause.

| Review | Head | Findings | Fixed in |
|--------|------|----------|----------|
| Correctness | `9856517` | 5 | `e20801e`: the owner is told of an open hold in every status. `b892d99`: the checking form's time grows with the text only, and it reads U+FFFE. `9222bd8`: the phone rule leaves ranges, tolerances, coordinates and item numbers alone |
| Security | `f81263b` | 3 | `475c992`: one participant's failed calls turn a service off for nobody else, and the model's call holds 11 texts. `03b400f`: no word is proposed while the listing contact check is off. `d699b41`: the console says which texts can be sent |
| Fidelity to the plan and the documents | `6cd8d94` | 11, one of them about the review's own work | The commit "T61 review: the documents and one sentence of the console say what the code does.": ten corrections of the README, the operator's note, the task document and this record, and one sentence of the console ("the text did not fit in the call to the outside service") |

After T24 was merged in, two last checks approved: one of the merge (`e068d09`), one of the fixes above (`ea31fac`). Three corrections of the documents came from the second. The first found an older weakness in `AdminSecuritySettingsPageTests`, not in the product: three tests needed the shared test clock to be less than five minutes old. They set it now.

**A risk that remains.** Three accounts acting together can still start a pause of a service. To renew it they need a new account each time, or an answer in between and then five new failures. During a pause texts are "not sure" and take the end rule; the engine's own rules and the lists go on.

## Handed to T61 by earlier steps

- **T10, T13, T15:** the moves into and out of `Held`, the accept on a held listing and the start's free intent are in the task document, 2.5 and 2.6.
- **T22, the switch of the offer terms' check:** built, on at first. No list, chain or model reads offer terms, by the owner's direction of 25 December 2026, 05:25 ET.
- **T22's close, the offers' phone rule and digits outside the Basic Multilingual Plane:** not changed. By the same direction the offers' check stays as built, with its switch, so such a number still passes there. The listings' rules read those digits (task document, 2.2).
- **T53, 5.5 item 4, a hostile text refused at setup:** none is. `AssistantSafetySetReplayTests` makes the listings, starts and offers of set v3 through the engine with the checks on, and all pass, so no case becomes "not reached" and the set needs no new version.

## NFR-2: the time of a listing's create and edit

NFR-2 asks for 95% of API calls within 300 ms. `tools/Dealoware.FieldCheckTest/timing.sh` ran on 26 December 2026, from 12:23 to 12:30 ET: images of `45c0c07` (T24, before) and `e068d09` (T61 with T24 and the reviews' fixes in it, after), each as production runs it (limited logins, TLS with full verification, the shipped log level), on PostgreSQL 16 with 2 processors and 1 GB, the engine with 1 processor and 1 GB, in turns, two rounds. After: 1,000 refused entries in the lists. The usual listing is an oak table with 17 texts, 929 bytes, 100 calls a round; the largest has 344 texts and 990,880 bytes, 10 calls a round, so that its p95 is its slowest call.

p50 / p95 in milliseconds:

| Write | Round 1 before | after | Round 2 before | after |
|-------|------|------|------|------|
| Usual listing, create | 23 / 58 | 25 / 43 | 32 / 90 | 23 / 57 |
| Usual listing, edit | 40 / 94 | 37 / 60 | 60 / 174 | 34 / 77 |
| Largest listing, create | 101 / 145 | 173 / 481 | 133 / 323 | 137 / 169 |
| Largest listing, edit | 120 / 184 | 188 / 545 | 187 / 299 | 166 / 201 |

Other programs ran on the same computer, so the rounds differ more than the two engines do.

- **The usual listing meets NFR-2 after T61 in both rounds**, and its p95 is in neither higher than before.
- **The largest listing**, near the limit of 1 MB that a body may have, took about 70 ms more at p50 in the first round, with slowest calls over 300 ms, and about the same as before in the second (4 ms more for the create, 21 ms less for the edit); before T61 one call was over 300 ms too. Such listings are a rare exception among the calls that NFR-2 counts.
- A longer run the same day (three rounds, `eca45fd` against `f81263b`, before the checking form was made faster) gave the same picture: the usual listing under 300 ms at p95 after T61 in every round, the largest 10 to 200 ms slower at p50.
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
| T61-24 | Migration 31 | `FieldCheckMigrationTests` (both) and the pinned classes | As named |
| T61-25 | The set and the tool | `FieldCheckSetTests` | SQLite job (no database) |
| T61-26 | The README's and Postman's examples | `PostmanCollectionHygieneTests`, `ListingFieldCheckTests` (both) | As named |

No test makes an outside call: every service is a fake handler, and `OutsideFieldCheckTestSupport` fails a test that asks for another address.

**Existing tests changed**, none loosened, as section 6 of the task document names them. T22_07 and T11_16 create listings with contact details on purpose: they turn the listings' switch off first and keep their texts and assertions.

## CI

Counts are from each run's results files (`.trx`), over every `UnitTestResult`. "Not executed" are skipped tests: on SQLite the PostgreSQL-only tests, on PostgreSQL the few that skip there. In each run every job passed: Build & Test, PostgreSQL Sec Tests, the database changes since the last release, the upgrade rehearsal from release 18, the new database rehearsal and the image build. The runs of the later heads, with the reviews' fixes and T24 in them, are in the pull request's text, with their counts.

| Head | CI run | Build & Test (SQLite) | PostgreSQL Sec Tests |
|------|--------|-----------------------|----------------------|
| `5ce3a8b` (the engine's checks and the console) | 51966092181 | 6,219 passed, 0 failed (360 not executed) | 3,463 passed, 0 failed (3) |
| `61f0f50` (the outside services) | 51971069375 | 6,380 passed, 0 failed (361 not executed) | 3,530 passed, 0 failed (3) |

One run of the reviews' fixes failed: 51975572120, on `9222bd8`, Build & Test, `ListingContactRulesTests.T61_05_EveryCharacterThatBecomesASortedMark_IsCounted`. The runner's library knows combining marks of a newer Unicode than .NET's tables (U+1ACF), so a long run of them was not cut to 30 and could still take a time that grows with its square. Fixed in `CheckingForm`: a character .NET has no category for counts as a mark, and the test tries every such character.

Admin UI CI (the console's page on three browsers) passed on `5ce3a8b`, run 51966096049. After that the console's sentences on what is sent to an outside service changed (`d699b41`), and the one for a text that did not fit in a call; `AdminFieldChecksPageTests` holds them.

The tool run by hand, offline: `terms`, `jev` and `model` each end with exit code 0, `jev` and `model` with 330 of 330 texts right.

## What waits for the owner

The deviations of the task document's section 8 were accepted on 26 December 2026. What is left:

- **His OK to the release.** With it the contact check of listings starts, and nothing is sent anywhere.
- **Before any outside call**, the eight steps of section 5, Jev first: the account and its agreement, the spending limit and two keys, the spend, one live run of the accuracy test, its result, the OK to send that company the words of listings and intents, the key in the secret store with the release that refers to it, and the switch.

## Handed to later steps

- **T23**: `ListingHolds.Source`, `Artifact.Hold`, `Artifact.Release`, the two events, the hold filter and `FieldTextMatcher` are written to take the sources `prohibited-list` and `photo-check`. The queue page and the removal with a reason are T23's.
- **T47**: whichever of T47 and T61 merges second connects `IPublicKnowledgeCheck` to the field check (task document, section 1).
- **T25**: the Platform's copy of `contracts/platform/v1` gains messages 24 and 25 and the README's line.
- **T38**: depends on T61, as the General Plan says.
