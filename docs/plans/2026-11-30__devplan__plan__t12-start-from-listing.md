# T12 — Implementation plan: starting a negotiation from a listing

| Field | Value |
|-------|-------|
| Task | T12 of the General Plan, version 10 (Stage 1): starting a negotiation from a listing, and retiring the call that names the other participant |
| Date | 2026-11-30 |
| Implements | The [T12 specification](../specs/2026-11-30__spec__spec__t12-start-from-listing.md), sections 3 to 14 |
| Follows | The specification, which follows the [T12 architecture step](../architecture/2026-11-30__sa__architecture__t12-start-from-listing.md) |
| Pieces | **T12a**, the start and every engine test; then **T12b**, the callers outside the engine's code (section 2) |
| Then | The closing pull request (section 6) |
| Release | A separate step after T12 closes, with the owner's recorded OK (section 7) |
| Where it is kept | In the public engine repository, by General Plan rule 6. The private plan documents are cited by name, version and item or section number only. |

"Spec §n" below means section n of the T12 specification. Test numbers (T12-nn) are the spec's, section 14.

## 1. How every piece runs

0. **Before any piece.** PRD version 12, GA version 11, HLS version 11 and GP version 10 are accepted (21:47 ET, 29 November 2026). T11 is closed (GP rule 4). The three T12 documents merge together first, as T10's and T11's did. **Question 1 of the architecture step** (what the buyer's own intent may contain) was answered by the owner on 2 December 2026 at 15:06 ET: any text in T12, with no character rule. The typed intent is **not checked**, for contact details or for meaning, in T12 (spec §4.3). The check comes with the new field-check step that the owner placed beside T23, to be added to the General Plan (now T61, from version 11): every field of a listing and of a negotiation (subject, intent, location, value, time period and the others) is checked when it is created and at every update. Contact details are the first rule, and meaning is the second (for example, an intent should be a feasible verb). The owner also asked, on 2 December 2026, that the check be a chain of adapters (dynamic accept and deny term lists, a decision engine, an LLM, always-allow and always-deny), designed in a later step beside T23, to be added to the General Plan. No T12 piece builds any part of it.
1. **A fresh branch from `main`** for each piece. T12b starts after T12a has merged.
2. **Tests first.** The new tests listed for the piece are written before the code, and seen to fail on `main`.
3. **One pull request per piece.** A builder writes the change. A second agent, which took no part in writing it, checks it against the spec sections the piece names and tries to break it. Findings are fixed with a test each, and reviewed again.
4. **CI is the test run.** All six jobs must pass: the main test job (SQLite), the database-change check, the PostgreSQL job, the image build, the upgrade rehearsal from the last release, and the new-database rehearsal (`.github/workflows/ci.yml`).
5. **The PostgreSQL job runs only the classes its filter names** (`.github/workflows/ci.yml:141`; the step's name, which lists them in words, is at `:137`). Every new T12 test class is named `NegotiationStart...`, and T12a adds `FullyQualifiedName~NegotiationStart` to the filter and "the negotiation start classes" to the step's name. No existing test name holds "negotiationstart", so the term pulls in nothing else. The filter matches without regard to case, so coverage is never judged from the filter's text: each piece's review reads the PostgreSQL job's results file and confirms that every test of the piece marked **PG** ran there and was not skipped.
6. **A verification record per piece**, in `docs/verification/`, in the form of the T10 and T11 records: scope, branch, what was built, tests run on SQLite and on PostgreSQL (read from the results files), review findings and fixes, existing tests changed and the rule of spec §12 each follows, what is not done. No record holds anything private.
7. **No deployment.** Merging a piece does not release it. Production waits for section 7.
8. **No local containers.** No piece starts containers or runs `proof.sh` on the build machine; CI runs the PostgreSQL tests and the rehearsals.

## 2. Order

| Piece | Starts after | Why it must wait |
|-------|--------------|------------------|
| T12a — the start, the table, the migration, and every engine test | The documents (step 0) | Every test that starts a negotiation changes in the same commit as the start, or `main` breaks |
| T12b — the README, the Postman collections, the upgrade rehearsal script and the speed-proof tool | T12a | The tool uses T12a's `IntentComplement.PartnersOf`; the rehearsal's new path can be proved only against a commit that has T12a; the documents describe what T12a built |

**Why not one piece.** T12a already changes about 150 test starts in 24 files. Keeping the documents, the script and the tool out of it keeps its review on the engine. **Why not three.** The engine change and the test flips cannot be split: every test that starts a negotiation would fail on the commit between them.

**`main` is never broken.** After T12a, the README and the Postman collections still show the old body until T12b. Nothing runs them in CI except the hygiene test, which does not send requests. The rehearsal script still sends the old body, which the previous release accepts.

## 3. T12a — the start, the table, the migration and the tests

**Goal.** The start of spec §3 to §8 and §10, on both databases, with every existing test moved to the new body.

**Spec sections.** §3, §4.1, §4.2, §5, §6, §7, §8, §9, §10, §11.3 (its first two rows), §12.

**Branch.** `claude/t12a-start-from-listing`.

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Domain/Negotiations/IntentComplement.cs` | One list of the 24 pairs of spec §5.2, from which the set of ordered entries and each word's partners are both built (the two copies at `:19-74` and `:79-134` go). `AreComplementary` and `GetAllIntents` kept over it. `PartnersOf(intent)` added. `GetComplement` removed (`:157-165`; nothing outside the file calls it). One normal-form function, used by every lookup. The comments at `:3-12` brought in line. |
| `src/Dealoware.Domain/Negotiations/Negotiation.cs` | The second factory of spec §6.3, beside `Create` (`:100-158`, kept). Its result: the negotiation, or a refusal value (own listing; intents with the listing's intent and its partners). The invariant in the class comment (`:9`) reworded. |
| `src/Dealoware.Domain/Negotiations/StartRefusal.cs` (new) | The refusal value the factory returns, with no text: the endpoint owns the wording |
| `src/Dealoware.Application/Negotiations/Dtos/CreateNegotiationRequest.cs` | `CounterpartyParticipantId` and `CounterpartyIntent` typed `JsonElement?`, so that any JSON value reaches row 2 (spec §3.2), with comments saying they are retired and read only to be refused (spec §3.2). The other comments corrected. |
| `src/Dealoware.Domain/Artifacts/IArtifactRepository.cs`, `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs` | One read of the listing's owner and intent, beside `GetContentVersionAsync` (`:160-165`): two columns, no content, `DeletedAt` null (spec §6.1) |
| `src/Dealoware.Domain/Negotiations/INegotiationRepository.cs`, `src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs` | The live check of spec §7.1 and §7.2: one query, returning the ID of the live negotiation created first, or none, with "now" passed in |
| `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs` | The start (`:102-180`) rewritten in the order of spec §3.5 and §8.1: sign-in; the retired fields; the body checks, collected; `ExistsAsync`; the transaction with the claim first, the read, then one method that runs rows 9 to 12 in order: the owner looked up (row 10) before the factory is called (rows 9 and 11), the live check last; then the insert. Every message of spec §3.5 a named constant beside `ListingNotTakingNegotiations` (`:35`). The class comment (`:13-28`) brought in line. The answers declared (`:46-52`) are unchanged. |
| `src/Dealoware.Infrastructure/Persistence/NegotiationEntityConfiguration.cs` | `PartyBIntent` length 256 (`:30-32`), so that a listing's whole intent fits (architecture step, section 4.3). `PartyAIntent` stays 50, the limit of the caller's own intent. |
| `src/Dealoware.Infrastructure/Persistence/Migrations/<n>_NegotiationOwnerIntentLength.cs`, its designer file and the model snapshot | The migration of spec §10.1 |
| `docs/product/2026-09-20__product__guide__poc-negotiation-scenarios.md` | The buyer starts with the new body in every scenario (`:193-224`, `:375`, `:478`, `:502-528`). The catalog (`:33-108`) gains the four pairs, the partners of rent out and lease out, and the rule for an intent not in the table. A dated note at its head says what T12 changed. It changes with `PocNegotiationScenarioTests`, which follows it. |
| `.github/workflows/ci.yml` | `FullyQualifiedName~NegotiationStart` in the filter (`:141`), and the step's name (`:137`) |

### Tests to write first

| Tests | Class |
|-------|-------|
| T12-01, T12-02, T12-03 (and its **PG** run), T12-04 | `NegotiationStartCallTests` |
| T12-05, T12-06, T12-07 | `NegotiationStartRefusalTests` |
| T12-08 | `NegotiationStartTableTests` (domain, no host) |
| T12-09, T12-10 (and its **PG** run) | `NegotiationStartIntentTests` |
| T12-11 | `NegotiationStartLiveTests` |
| T12-12, T12-13, T12-14 (**PG**) | `NegotiationStartRaceTests`, in the placements of `tests/Dealoware.Api.Tests/ListingRaceStartTests.cs` and with its wait detection (`ListingTestHarness`, the helper that sees a connection waiting on a lock) |
| T12-15, T12-16, T12-17 | `NegotiationStartPrivacyTests` |
| T12-18 (**PG**), T12-20 | `NegotiationStartMigrationTests`; and the existing `ReleaseMigrationRulesTests` |
| T12-21 | Every existing class |

T12-03 reads the statements through the test host's statement list (`tests/Dealoware.Api.Tests/TestCollection.cs`, the command interceptor T11a extended). T12-20 inserts with the previous release's columns named, in the pattern of `tests/Dealoware.Api.Tests/ListingMigrationTests.cs:698-699`.

### The existing tests: how about 150 starts move to the buyer

**The helper.** A new `tests/Dealoware.Api.Tests/NegotiationStartHelper.cs`: `StartAsync(HttpClient caller, Guid listing, string callerIntent = "buy", DateTimeOffset? startsAt = null, DateTimeOffset? endsAt = null)` returns the response; `StartIdAsync(...)` asserts 201 with the body in the failure message and returns the ID. Inline starts become calls to it, except where a test's subject is the request body itself.

**The T10 helpers** (`tests/Dealoware.Api.Tests/ListingTestHarness.cs:94-101`, `:188-194`; `tests/Dealoware.Api.Tests/ListingTestHarness.PauseRemove.cs:63-72`) and the three private helpers (`tests/Dealoware.Api.Tests/AdminDeleteApiTests.Races.cs:502`; `tests/Dealoware.Api.Tests/AdminDeleteApiTests.Engine.cs:267-273`; `tests/Dealoware.Api.Tests/InboundConnectorEndpointTests.cs:52`) lose their counterparty parameter and call the new helper. Removing the parameter makes the compiler list every call site; each is then rewritten by the rules of spec §12, never by a search-and-replace that keeps the owner as caller.

**Files, and their inline starts** (counted on `main` at `29cb6b2`; 90 bodies in 15 files: 88 in 13 test files and one in each of the two T10 helper files): `NegotiationEndpointTests` 26, `PocNegotiationScenarioTests` 16, `StageAFailClosedTests` 13, `IdentitySealTests` 12, `StageBContactOnAcceptTests` 8, `InboundConnectorEndpointTests` 4, `StrategyCrudTests` 2, `SecurityHygieneSoftTests` 2, and one each in `UtcDateTimeOffsetTests`, `StageCBasicUITests`, `AdminEditApiTests.Races`, `AdminDeleteApiTests.Races`, `AdminDeleteApiTests.Engine`, `ListingTestHarness` and `ListingTestHarness.PauseRemove`: about 90. Through T10's helpers: about 58 calls in `ListingEditTests`, `ListingLargestReadTests`, `ListingLimitTests`, `ListingPauseRemoveTests`, `ListingRaceEditTests`, `ListingRaceRemoveTests`, `ListingRaceStartTests`, `ListingSearchTextTests`, `ListingStartTests` and the two harness files.

**How each is flipped, with no assertion weakened.**

1. The owner's start becomes the other participant's, sending the partner of the listing's intent (spec §12, rule 2). In most tests the seller listed `sell` and started naming the buyer; now the buyer starts with `buy`.
2. Assertions that name a party letter swap it with the role (rule 3): `Assert.Equal(subA, n.PartyAParticipantId)` for the seller becomes `Assert.Equal(subA, n.PartyBParticipantId)`, and the intents likewise. The assertion's value and strength stay.
3. Offer steps need no change: offers go from one party to the other by ID, whichever letter each holds (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:247`).
4. Where a starter is already not the owner (T10's buyer-started races), the caller stays, and `callerIntent` becomes the partner of the listing's intent (rule 4).
5. A second live negotiation between the same two participants on one listing (rule 5): the second uses a further participant, or the first is ended first, whichever keeps the test's point. Known cases, as spec §12, rule 5 sets them out: `ListingPauseRemoveTests` (`tests/Dealoware.Api.Tests/ListingPauseRemoveTests.cs:377-400`), where one fourth participant starts `lapsed`, `closed` and `expired` in turn; and `ListingRaceRemoveTests` (`tests/Dealoware.Api.Tests/ListingRaceRemoveTests.cs:63-71`), whose `DealAsync` already holds a live negotiation, so `lapsed`, `closed` and `future` go to one other participant in turn. The builder lists every further case found.
6. Tests whose subject is retired behaviour move to the new rule, as spec §12, rule 6 lists them.
7. The pins forced by the migration (spec §10.3): `DatabaseMigrationBaselineTests` (`:26-43`, `:743`), `DatabaseCheckPostgresTests` (`:97`), `ListingSearchSchemaTests` (`:337`), `ListingSearchWordStatisticsTests` (`:34`).
8. The two tests whose expectations the start's new shape changes, with the new assertions of spec §12, rules 8 and 9: `ListingLargestReadTests` (two listing reads for a start, one inside its transaction, neither of a content table) and `ListingStartTests.T10_18_TheExistingChecks_StillComeFirst` (a blank `callerIntent` on a Paused listing, still 400).

**The reviewer's check.** For every changed test, the reviewer puts the old and new versions side by side and confirms: the same assertions, letters swapped only with roles; no assertion removed, loosened, or moved behind a condition; every setup start now asserting 201. The verification record lists each changed file, how many tests changed, and the rule each follows.

### Review

The reviewer tries to break it, at least by:

- sending the retired fields every way JSON allows (other cases, empty strings, numbers, objects, `null`) and checking that only `null` gets through;
- checking that nothing about the owner can be learned from any answer or refusal, and that rows 8 and 10 are byte-identical;
- checking that the owner and intent are read after the claim, in the transaction, and that nothing else is read from the request;
- running two starts by one caller, a start against an intent edit and a start against an owner move, on PostgreSQL;
- checking that the table holds exactly the pairs of spec §5.2, that every built ordered pair still works, and that a listing intent not in the table is never refused for the intents;
- checking that a 256-character listing intent is stored whole on PostgreSQL, and that the caller's intent is refused above 50 or with U+0000 and is otherwise taken as typed, with no other check (spec §4.1, §4.3);
- checking that the migration only lengthens, runs only on PostgreSQL, and passes the release check without loosening it;
- checking each changed test against its old version, as above.

**Verification record.** `docs/verification/<date>__qa__verification__t12a-start-from-listing.md`.

**Done when.** The tests above pass on SQLite and on PostgreSQL, every existing class passes, the release check and both rehearsals pass, and the pull request is merged.

## 4. T12b — the callers outside the engine's code

**Goal.** Every caller of the old body in the repository moves to the new one (spec §11.3 to §11.5).

**Spec sections.** §11.3, §11.4, §11.5; T12-19, T12-21 (its Postman part), T12-22.

**Branch.** `claude/t12b-start-callers`.

### Files touched

| File | Change |
|------|--------|
| `README.md` | The start's example (`:251-266`) and the expiry example (`:372-382`) show the new body. The walk-through (`:410-421`) has the buyer start with the buyer's key. A short paragraph says what was retired and what to send. |
| `postman/Dealoware-PoC-Negotiations.postman_collection.json` | The description at `:535` and the ten bodies at `:538`, `:1046`, `:1199`, `:1362`, `:1465`, `:1555`, `:1709`, `:1904`, `:2059`, `:2111`: sent by the buyer, with `{{buyerApiKey}}`, with the new body and the partner of the scenario's listing intent. The request names say "Buyer". The case at `:1362` keeps its purpose (spec §11.3). No variable is added that the hygiene test would count as a secret. |
| `postman/Dealoware-Inbound-Connectors.postman_collection.json` | The body at `:269`, the same way |
| `tests/Dealoware.Api.Tests/PostmanCollectionHygieneTests.cs` | One more check: no request body in `postman/` names `counterpartyParticipantId` or `counterpartyIntent` (T12-21) |
| `scripts/upgrade-rehearsal/records.mjs` | Spec §11.4: a `start` function that sends the new body as the buyer and falls back to the old body, as the buyer naming the seller, only on the old release's own refusal; the seed (`:50-53`) and write (`:85-88`) steps use it; the seller's ID in the state file (`:62-68`); one printed line per start saying which body it used; a failed call reports its status and body text (`:25-27`), never a key or a token. A comment marks the fallback for removal after T12's release tag. |
| `tools/Dealoware.SearchProof/WriteTimer.cs` | Spec §11.5: the sample query (`:229-237`) also returns each listing's intent and owner; before the starts, one active participant row is written for each sampled owner that has none, with the owner ID as its `Sub`, straight to the database as `DataMaker.AddParticipantAsync` writes participants (`tools/Dealoware.SearchProof/DataMaker.cs:174-186`), because the filled table's owners have no rows (`DataMaker.cs:56-70`; `ListingPlanner.cs:325-326`); the start (`:216-226`) sends the new body with the partner chosen by `IntentComplement.PartnersOf`, or `buy`; a start that is not 201 throws `ProofException` naming the status (`:91-94`, `:122-123`). The class comment (`:36-40`) corrected. |
| `tests/Dealoware.Api.Tests/ListingSearchProofToolTests.cs` | T12-22: the intent choice for every intent of `ProofDataSpec.Intents` (`tools/Dealoware.SearchProof/ProofDataSpec.cs:97-101`), as a plain unit test with no database; and, in the existing **PG** test at 5,000 listings, the owners' participant rows written for a sample |

### Proving the rehearsal's two paths (T12-19)

- **The fallback path** runs in T12b's own CI: the previous release is the last release tag, which has no T12.
- **The new-body path** runs once by hand: CI's manual run with `previous_ref` set to the full hash of T12a's merge commit (`.github/workflows/ci.yml:10-13`, `:227-231`), on T12b's branch. The run's link, and its printed lines saying which body each start used, go in T12b's verification record.

### Review

The reviewer checks that the fallback fires only on the old release's exact refusal and on nothing else; that the parties are the same on both paths, so the before-and-after reads compare equal; that no key or token can reach the log; that the tool can no longer lose a negotiation silently; that the README and Postman bodies match spec §3.2 and each scenario's intents pair; and that the hygiene test still passes.

**Verification record.** `docs/verification/<date>__qa__verification__t12b-start-callers.md`.

**Done when.** T12-19, T12-21 (its Postman part) and T12-22 pass, the manual rehearsal run has passed, and the pull request is merged.

### After T12's release (not part of T12's close)

In the first pull request after T12's release tag, the fallback is removed from `records.mjs`, because the previous release then has T12. The General Plan's private tracker carries it as an open item until it is done. If it is forgotten, nothing breaks: the fallback is then never taken.

## 5. Estimates

From this project's measured cycles: a build takes 35 to 110 minutes; review, fixes and merge 45 to 75 minutes per piece; GitHub's checks about 7 minutes a run, counted twice per piece (first push and after fixes).

| Piece | Build | Review, fixes, merge | Checks | In all |
|-------|-------|----------------------|--------|--------|
| T12a | 110–160 min: the engine change is small, but about 150 starts in 24 files move by hand, with the fourth-participant cases and the two changed tests | 75–110 min: the reviewer compares about 150 changed starts against their old versions | 14 min | 3.3–4.7 h |
| T12b | 45–70 min | 45–60 min | 14 min, plus one manual rehearsal run of about 10 min | 1.9–2.6 h |
| Closing pull request | Record 30–45 min | 30–45 min | 7 min | 1.1–1.6 h |

**In all, about 6.3 to 8.9 hours of working time**, one piece after another. T12a's build and review are above this project's measured ranges (35 to 110 and 45 to 75 minutes), because of the size of the test change; the estimate says so rather than squeeze it in. Any slip past these ranges is reported at once, with the reason. Question 1 is answered (2 December 2026), and needs no change to T12's pieces.

## 6. Closing T12

The **closing pull request** (`claude/t12-close`) holds any wording fix found on the way, and confirms that the new field-check step beside T23 has been added to the General Plan (the owner's answer to question 1). T12 is closed when every item of the General Plan's "When a task is closed" list holds:

| Item | How T12 meets it |
|------|------------------|
| 1. Merged, automated tests pass | T12a, T12b and the closing pull request are merged, and CI is green on `main` |
| 2. The spec's tests pass; each HLS item has one | T12-01 to T12-22. Spec §14 maps every rule of E3.1 and E3.2 to its tests. |
| 3. Security review passed | Each piece's adversarial review and its re-review, in its record. Question 1 answered by the project owner on 2 December 2026: the typed intent is not checked in T12, and the field-check step beside T23 covers it. Two known limits go to the project owner **before** the closing pull request, each as a plain question with a recommended answer, because nothing a review finds may stay open without his acceptance: (1) the start's answer gives the caller the owner's opaque ID, so starting and closing on many listings shows which listings share an owner (architecture step, section 7), recommended: accept as PRD CON-1 allows, bounded by T18's limits; (2) an operator's deactivation of an owner that lands in the instant after the start reads the owner lets one start through (spec §6.2), recommended: accept until T24's suspension. |
| 4. Existing data survives; the previous release still runs | T12-18, T12-19, T12-20; the upgrade rehearsal from the last release |
| 5. Contract tests, where the task touches the Platform contract | Not touched: the Platform is not built. The start's body is part of the API the Platform will call (T25 onward), and its new shape is what T25's contract tests will hold. |
| 6. Alerts and an operator's note | No alert is added: the new refusals are 400 and 409, never a server error, and write no line at Error. The operator's note is in section 7. |
| 7. The General Plan's private tracker names the proof | The three pull requests and the two piece records; the open item for the fallback's removal |

Releasing to production is not part of closing. It is the next step.

## 7. Release note for the owner's OK: T12's part

Nothing is released until the owner has recorded his OK for this release. If T12 goes out in the same release as another task, this is its part of the note.

**What is released.** `main` at the commit where T12's closing pull request merged.

**What changes for people and bots using the engine.**

- A negotiation now starts from a listing. The caller sends the listing's ID and their own intent. The engine makes the listing's owner the other side, with the listing's intent. Nobody needs the other side's ID to start.
- The old way, naming the other participant, is refused with a message that says what to send. No caller of it outside the engine's own repository is known.
- An owner cannot start a negotiation on their own listing.
- One open negotiation per person per listing: a second start by the same person on the same listing, while the first is open, is refused and names the open one.
- Rent in and lease in now pair with rent out and lease out, and exchange and swap each pair with themselves. Every pair that worked still works. A listing whose intent is not in the engine's table can be negotiated: the buyer types their own intent.
- Refusal messages for a start have changed.
- The buyer's own intent, typed when the listing's intent is not in the table, is not checked yet. A later step checks every field of listings and negotiations at creation and at every update: for contact details first, then for meaning (the owner's answer of 2 December 2026).

**The database change.** One migration: the column that holds the owner's intent in a negotiation grows from 50 to 256 characters, on PostgreSQL. It writes no data, adds no index, and takes a brief lock on the negotiations table. The upgrade rehearsal has checked that the previous release keeps working on it.

**Checks before the release.** One read-only look at the admin console's negotiation total on the live engine, recorded in the private release note. Whatever it is, nothing breaks: negotiations made the old way are left as they are.

**Checks after the release.**

1. The health check answers with the new version.
2. The migrate step's log shows the new migration applied.
3. A start sent the old way gets 400 with the message that says what to send. It needs no data: it is refused before any listing is read.
4. A start the new way needs two participants and a listing. If records marked as test records must be written for it, that waits for the owner's separate OK, as in T59. Otherwise it is first proved by the Stage 1 exit run (T19).

**If it has to be rolled back.** Redeploy the previous release, named when this note is sent. The longer column stays, and the previous release runs on it. While it runs, the old way of starting comes back, with its hole: anyone can name any participant on any listing. No data is lost. Rolling forward closes it again.

**Cost and access.** No purchase and no change to cloud access. The release follows the procedure built in T09.

**The operator's note.**

1. New refusals of a start are 400 or 409 and are never logged at Error. Nothing new needs watching.
2. The start's answer shows each side's opaque participant ID, as before. It never shows a name or an email.
3. A negotiation's owner is fixed when it starts. If the operator moves a listing to another owner in the console, its open negotiations keep the old owner. T13 decides what should happen then, before a deal can reserve a listing (GA O14). Until then, avoid moving a listing that has open negotiations.
4. After T12's release, the next pull request removes the rehearsal script's fallback to the old way.

**What the owner is asked.** One recorded OK for this release.
