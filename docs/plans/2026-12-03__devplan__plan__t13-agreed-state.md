# T13 — Implementation plan: the Agreed state, the after-deal rule, one agreed deal at a time

| Field | Value |
|-------|-------|
| Task | T13 of the General Plan, version 13 (Stage 1): the Agreed state, the after-deal rule, and a single item agreed only once, which now means one agreed deal at a time |
| Date | 2026-12-03 |
| Implements | The [T13 specification](../specs/2026-12-03__spec__spec__t13-agreed-state.md), sections 3 to 17 |
| Follows | The specification, which follows the [T13 architecture step](../architecture/2026-12-03__sa__architecture__t13-agreed-state.md) |
| Pieces | **T13a**, the accept, the party moves, the database and every engine test; **T13b**, complete, reopen, the pause limit and the console; **T13c**, the callers outside the engine's code (section 2) |
| Then | The closing pull request (section 7) |
| Release | A separate step after T13 closes, with the owner's recorded OK (section 8) |
| Where it is kept | In the public engine repository, by General Plan rule 6. The private plan documents are cited by name, version and item or section number only. |

"Spec §n" below means section n of the T13 specification. Test numbers (T13-nn) are the spec's, section 17.3.

## 1. How every piece runs

0. **Before any piece.** PRD version 15, GA version 14, HLS version 14 and GP version 13 are accepted (by 10:26 ET, 3 December 2026). T12 is closed (GP rule 4). The three T13 documents merge together first, as T12's did. No question is open.
1. **A fresh branch from `main`** for each piece. Each starts after the one before it has merged.
2. **Tests first.** The new tests listed for the piece are written before the code, and seen to fail on `main`.
3. **One pull request per piece.** A builder writes the change. A second agent, which took no part in writing it, checks it against the spec sections the piece names and tries to break it. Findings are fixed with a test each, and reviewed again.
4. **CI is the test run.** Every required check must pass: the six jobs of `.github/workflows/ci.yml` (the main test job on SQLite, the database-change check, the PostgreSQL job, the image build, the upgrade rehearsal from the last release, and the new-database rehearsal), and the console's browser tests of `.github/workflows/admin-ui-ci.yml`, which run on every pull request.
5. **The PostgreSQL job runs only the classes its filter names** (`.github/workflows/ci.yml:141`; the step's name, which lists them in words, is at `:137`). Every new T13 class is named `NegotiationDeal...`. T13a adds `FullyQualifiedName~NegotiationDeal` to the filter and "the negotiation deal classes" to the step's name. No existing test name holds "negotiationdeal", so the term pulls in nothing else. The changed race classes it already runs: `ListingRace...`, `ListingPauseRemoveTests`, `AdminEditApiTests`, `AdminDeleteApiTests`, `NegotiationStart...`. Each piece's review reads the PostgreSQL job's results file and confirms that every test of the piece marked **PG** ran there and was not skipped.
6. **A verification record per piece**, in `docs/verification/`, in the form of the T12 records: scope, branch, what was built, tests run on SQLite and on PostgreSQL (read from the results files), review findings and fixes, every existing test changed with the rule of spec §17.2 it follows, what is not done. No record holds anything private.
7. **No deployment.** Merging a piece does not release it. Production waits for section 8.
8. **No local containers.** No piece starts containers on the build machine; CI runs the PostgreSQL tests and the rehearsals.

## 2. Order

| Piece | Starts after | Why it must wait |
|-------|--------------|------------------|
| T13a — statuses, the accept, the party moves, the reservation, the removal, the live check, the hook, the owner move, the migration, and every engine test | The documents (step 0) | Every test that accepts changes in the same commit as the accept, or `main` breaks |
| T13b — complete and reopen, the pause-limit task and setting, the console's close of a Paused negotiation and its offer rule | T13a | They act on the Paused negotiations and reservations T13a makes |
| T13c — the README, the Postman collection | T13b | The documents describe complete and reopen |

**Why the owner move is in T13a.** Decision 91 settles it "before an accept can reserve a listing". T13a is where an accept starts to reserve, so `main` never has one without the other.

**`main` is never broken.** Between T13a and T13b, a reserved listing has no complete or reopen, and a paused negotiation can only be closed by a party: the operator's close of a Paused negotiation and the refused cancel of a frozen offer come in T13b. Nothing is released in between. The README and Postman describe the old accept until T13c; nothing runs them in CI except the hygiene test.

## 3. T13a — the accept, the party moves and the database

**Goal.** Spec §3 to §6, §8, §10, §11.1, §11.3, §13 to §15, on both databases, with every existing engine test moved by spec §17.2.

**Spec sections.** §3, §4, §5, §6, §8, §10, §11.1, §11.3, §12 rows 1 to 6 and 9, §13, §14, §15, §16.2, §16.3 (the guide's, the browser tests' list and the rehearsal's rows), §16.4, §17.2.

**Branch.** `claude/t13a-agreed-state`.

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Domain/Negotiations/NegotiationStatus.cs` | Paused = 3, Agreed = 4 (spec §3.1) |
| `src/Dealoware.Domain/Negotiations/NegotiationMoves.cs` (new) | The table of spec §3.2 |
| `src/Dealoware.Domain/Negotiations/Negotiation.cs` | `PausedAt`; `Agree`, `Pause`, `Resume`; `Close` on Paused; `CheckAndApplyExpiration` and `HasLapsed` on Paused (`:255-308`); the class comment (`:6-14`) |
| `src/Dealoware.Domain/Negotiations/ListingReservation.cs` (new), `IAfterDealRule.cs` (new) | The reservation (spec §5) and the hook (spec §10) |
| `src/Dealoware.Domain/Artifacts/ListingMoves.cs`, `Artifact.cs` | Paused → Reserved (`ListingMoves.cs:22-25`); public `Reserve`, `Complete`, `Reopen` through `MoveTo` (`Artifact.cs:327-339`); `Complete` and `Reopen` are used in T13b |
| `src/Dealoware.Domain/Settings/EngineSetting.cs` | The pause limit's key, ID, default and range (spec §9.1), beside the listing limit's |
| `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs`, `IArtifactRepository` | The accept's claim (any status, not removed) and the read of status, kind and owner from the claimed row, beside `GetContentVersionAsync` (`:160-165`) |
| `src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs`, `INegotiationRepository` | The conditional writes of spec §4.3 and §6.1 (to Agreed; pause and expire the others; the negotiation claim; close); the live check with Paused (`:92-106`); the removal's step renamed and widened to Paused, Agreed skipped (`:58-84`) |
| `src/Dealoware.Infrastructure/Persistence/OfferRepository.cs`, `IOfferRepository` | Conditional writes to Accepted, Declined, Superseded and Cancelled, each moving `Version` and `UpdatedAt` |
| `src/Dealoware.Infrastructure/Persistence/ListingReservationEntityConfiguration.cs` (new), `DealowareDbContext`, `NegotiationEntityConfiguration.cs` | The table, its filtered unique index and foreign keys; `PausedAt` |
| `src/Dealoware.Infrastructure/Persistence/Migrations/<n>_NegotiationDealAndReservations.cs`, its designer file, the model snapshot | Spec §15.1 |
| `src/Dealoware.Infrastructure/Persistence/DatabaseCheck.cs`, `DatabaseTableGrants.cs`, `SqliteDateTimeOffsetRewrite.cs` | Spec §15.3 |
| `src/Dealoware.Infrastructure/AfterDealRules/NoStricterRule.cs` (new), `Program.cs` | The engine's own hook, answering no, registered by default |
| `src/Dealoware.Api/Endpoints/OfferEndpoints.cs` | The accept of spec §4 (`:118-194`); decline and counter of spec §6 (`:196-336`), the counter's supersede moved inside its transaction (`:316-319`); the messages of spec §12 rows 3 to 6 as named constants |
| `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs` | Place and close of spec §6 (`:367-485`); rows 3 and 4 in their pre-checks |
| `src/Dealoware.Api/Admin/AdminEditEndpoints.cs`, `AdminEditCopy.cs` | The owner move's refusal of spec §11.3, inside its claim (`:405-434`) |
| `docs/product/2026-09-20__product__guide__poc-negotiation-scenarios.md` | S6 (`:318-335`): the negotiation becomes Agreed; a dated note at its head |
| `.github/workflows/ci.yml` | `FullyQualifiedName~NegotiationDeal` in the filter (`:141`), and the step's name (`:137`) |
| `e2e/console/lists.spec.ts`, `e2e/console/seed_entities.py` and any other spec whose counts the new rows change | The five statuses in the negotiation list's filter (`lists.spec.ts:53`); a Reserved listing seeded with its Agreed negotiation, its holding reservation and one Paused negotiation (`seed_entities.py:40`, `:193-212`), with `ListingReservations` added first to the tables it empties (`:36`); the other specs' counts of listings, negotiations and offers checked. The enum's new names reach the console's filter in this piece, and the browser tests run on every pull request. |
| `scripts/upgrade-rehearsal/run.sh` | One step after this commit's migrate (`:150`): the previous release's migrate runs again on the new schema, and its exit code is checked (spec §15.2, rule 3; §16.2). Read from the code, it is expected to exit 1, because the previous release's grant step refuses `ListingReservations`. If it does, the step is not loosened to pass: it checks the rollback path that is then settled, T13a's record states the finding, and the path is brought to the owner with the release note before T13's release (section 8). Recommended: a rollback skips the previous release's migrate, because the schema is ahead of it; the step then accepts either exit 0 (once the previous release itself has T13 and knows the table) or exit 1 with the "in neither list" refusal and no grant changed (its search-text refill may have run before the refusal), and checks that its API runs, as steps 5 and 6 already prove. |

### Tests to write first

| Tests | Class |
|-------|-------|
| T13-01, T13-02 | `NegotiationDealDomainTests` (no host) |
| T13-03 to T13-08, T13-29 | `NegotiationDealAcceptTests` |
| T13-09 to T13-12 (T13-11 **PG**) | `NegotiationDealOneAtATimeTests` |
| T13-13 to T13-21, T13-39, T13-40 (their **PG** parts) | `NegotiationDealRaceTests`, with the wait detection of `ListingTestHarness` |
| T13-30, T13-31 | `NegotiationDealLiveAndRemovalTests` |
| T13-33 | `NegotiationDealAdminTests` |
| T13-34 (the list's part) | The console's browser tests |
| T13-35, T13-36 | `NegotiationDealMigrationTests`; the existing `ReleaseMigrationRulesTests` |
| T13-37 | `NegotiationDealPrivacyTests` |
| T13-38 (engine part) | Every existing class |

T13-10 forces its fault at the commit, after the unit of work's final save, with a transaction interceptor, in the pattern of `ListingPauseRemoveTests.T10_21_*` (`tests/Dealoware.Api.Tests/ListingPauseRemoveTests.cs:641`), and reads the statement order from the test host's statement list (`tests/Dealoware.Api.Tests/TestCollection.cs`). T13-36 inserts with the previous release's columns named, in the pattern of `NegotiationStartMigrationTests.T12_20_*`.

### The existing tests

**The harness.** `ListingTestHarness` gains `RepeatableBody(...)`, the built `Body` with `"kind": "repeatable"`, and a hook helper for "before the accept's first write" and "before its commit", which replaces the private `BeforeSave<Offer>` and `BeforeCommit<Offer>` where they watch an accept (spec §17.2, rule 5).

**How each moves, with no assertion weakened.** By the rules of spec §17.2, in this order: run the suite; for each failure, decide which rule applies; change only what the rule allows. The known cases are those the rules name. The verification record lists every changed test by class, with its rule and, for rule 5, its old and new hook.

**The reviewer's check.** For every changed test, the old and new versions side by side: the same assertions, except where a rule of spec §17.2 names the change; no assertion removed, loosened or moved behind a condition; a listing made repeatable only where the reservation is not the test's point; each hook at the same moment of the request as before.

### Review

The reviewer tries to break it, at least by:

- running two accepts on one single item at once on PostgreSQL, many rounds, and checking one holding reservation, one Agreed, the other Paused, and grants for the winner only;
- forcing each pair of party moves of spec §13 in both orders, and looking for an Accepted offer beside a Superseded or Cancelled one of the same move, an Open offer in an Agreed or Paused negotiation, or a Closed negotiation with an Accepted offer;
- checking every new write's lock order against R6, and that decline and close never take the listing;
- checking that a frozen offer cannot be acted on, and that Agreed is never written over;
- checking that the hook is never asked for a single listing, and that no answer of it can skip the single path;
- checking that no T13 statement writes a soft-deleted negotiation or offer;
- checking that the accept catches only its own index's unique violation, matched by name, and that every other fault keeps its built answer;
- checking that no refusal names a participant;
- checking that the migration passes the release check without loosening it, that the previous release's columns still work, and what the new rehearsal step shows of the previous release's migrate;
- checking each changed test against its old version, as above.

**Verification record.** `docs/verification/<date>__qa__verification__t13a-agreed-state.md`.

**Done when.** The tests above pass on SQLite and on PostgreSQL, every existing class passes, the release check and both rehearsals pass, and the pull request is merged.

## 4. T13b — complete, reopen, the pause limit and the console

**Goal.** Spec §7, §9 and §11.2, §11.4: the owner's way out of a reservation, the limit on how long a negotiation stays paused, and the operator's part.

**Spec sections.** §7, §9, §11.1, §11.2, §11.4, §12 rows 7, 8, 10 and 11; §16.3 (the browser tests' row).

**Branch.** `claude/t13b-complete-reopen-pause-limit`.

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs` | The two routes of spec §7.1 beside pause and resume (`:87-99`); their transactions (spec §7.2, §7.3); rows 7 and 8 as constants beside `NotPausable` (`:53`) |
| `src/Dealoware.Infrastructure/Persistence/NegotiationRepository.cs`, `ListingReservation` repository | The conditional writes of complete, reopen and the task; the release of a reservation |
| `src/Dealoware.Api/Negotiations/NegotiationPauseLimitService.cs` (new), `NegotiationPauseLimitPass.cs` (new), `Program.cs` | Spec §9.2, in the pattern of `src/Dealoware.Api/Search/SearchTextRefillService.cs` |
| `tests/Dealoware.Api.Tests/TestCollection.cs` | `DEALOWARE_PAUSE_LIMIT_DISABLED` set to `true` for the run, beside the refill's (`:40`) |
| `src/Dealoware.Api/Admin/AdminEngineSettingsEndpoints.cs`, `AdminEngineSettingsPage`, `AdminConsoleCopy.cs`, `AdminEditCopy.cs` | The pause-limit routes and the second row of S-E1 (spec §11.4) |
| `src/Dealoware.Api/Admin/AdminEditEndpoints.cs`, `AdminEditPage.cs` | Close on Paused (`:457-470`, `:508-512`); the offer cancel's claim on the negotiation and its refusal in Paused (`:641-701`); the page's actions (`AdminEditPage.cs:108-117`) |
| `src/Dealoware.Api/Admin/AdminDeleteEndpoints.cs` | The delete screen counts Open and Paused as live (`:643`, `:668`; spec §11.2) |
| `e2e/console/engine-settings.spec.ts`, `edit.spec.ts` | Spec §16.3: the pause-limit row; close offered on a Paused negotiation, nothing on an Agreed one |

### Tests to write first

| Tests | Class |
|-------|-------|
| T13-22, T13-23, T13-24 (**PG**) | `NegotiationDealCompleteReopenTests` |
| T13-26, T13-27 (**PG**), T13-28 | `NegotiationDealPauseLimitTests` |
| T13-25 (**PG** for its claim), T13-32 | `NegotiationDealAdminTests` |
| T13-34 (the setting's and the edit's parts) | The console's browser tests |

T13-26 calls the pass directly with its own time; T13-28 starts a host without the setting, as `ListingSearchRefillTests` does for the refill (`tests/Dealoware.Api.Tests/ListingSearchRefillTests.cs:35`).

### Review

The reviewer checks that complete and reopen take the listing first, change only Paused negotiations, and leave one ended meanwhile as it is; that reopen's three outcomes follow "end time wins", then the limit; that a reopened deal stays Agreed with its grants; that the task never takes the listing row, ends each negotiation once against every other writer, tries each due row at most once a pass and always ends, writes at most two Error lines with the type only, and is off in the test run; that the setting's range, audit and refusals match the listing limit's pattern; that the operator cannot change an Agreed negotiation or a frozen offer; and that the browser tests pass.

**Verification record.** `docs/verification/<date>__qa__verification__t13b-complete-reopen-pause-limit.md`.

**Done when.** The tests above pass on SQLite and on PostgreSQL, the browser tests pass, and the pull request is merged.

## 5. T13c — the callers outside the engine's code

**Goal.** The README and the Postman collection describe what T13a and T13b built (spec §16.3).

**Spec sections.** §16.3; T13-38 (its Postman part).

**Branch.** `claude/t13c-deal-callers`.

| File | Change |
|------|--------|
| `README.md` | Spec §16.3's row: Agreed and Paused in the status lists and the 409 list; the accept on a single item and on a repeatable one; complete and reopen with examples; closing after a deal refused; the folder order with `12-Single-Item-Deal` |
| `postman/Dealoware-PoC-Negotiations.postman_collection.json` | Spec §16.3's row. The second buyer uses a variable that the hygiene test does not count as a secret, empty in the file, as the keys are. |
| `tests/Dealoware.Api.Tests/PostmanCollectionHygieneTests.cs` | One check: the sell listing's create body sends `"kind": "repeatable"` (T13-38) |

**Review.** The reviewer runs through the collection's folders in order against the spec's answers, and checks the README's examples against the routes and messages of spec §7 and §12.

**Verification record.** `docs/verification/<date>__qa__verification__t13c-deal-callers.md`.

**Done when.** T13-38 passes and the pull request is merged.

## 6. Estimates

From this project's measured cycles: a build takes 35 to 110 minutes; review, fixes and merge 45 to 75 minutes per piece; GitHub's checks about 7 minutes a run, counted twice per piece.

| Piece | Build | Review, fixes, merge | Checks | In all |
|-------|-------|----------------------|--------|--------|
| T13a | 180–240 min: the accept and four other moves rebuilt, the migration, about 30 new tests, and about 58 accept calls in 14 test files reviewed, with the race tests at 10 hook sites moved to new hooks | 100–130 min | 14 min | 5.0–6.4 h |
| T13b | 120–160 min | 75–100 min | 14 min, plus the browser tests' run | 3.5–4.6 h |
| T13c | 40–60 min | 40–55 min | 14 min | 1.6–2.2 h |
| Closing pull request | Record 30–45 min | 30–45 min | 7 min | 1.1–1.6 h |

**In all, about 11.2 to 14.8 hours of working time**, one piece after another. T13a's build and review are above the measured ranges, as T12a's were, because of the size of the test change; the estimate says so rather than squeeze it in. Any slip past these ranges is reported at once, with the reason.

## 7. Closing T13

The **closing pull request** (`claude/t13-close`) holds any wording fix found on the way. T13 is closed when every item of the General Plan's "When a task is closed" list holds:

| Item | How T13 meets it |
|------|------------------|
| 1. Merged, automated tests pass | T13a, T13b, T13c and the closing pull request are merged, and CI is green on `main` |
| 2. The spec's tests pass; each HLS item has one | T13-01 to T13-40 *(corrected at T13's close: this said T13-38; the documents' review added T13-39 and T13-40)*. Spec §17.1 maps every rule of E3.5, E3.6, E3.11, E3.13 and T13's parts of E1.3, E1.4, A1 and A6 to its tests. |
| 3. Security review passed | Each piece's adversarial review and its re-review, in its record. Any known limit a review leaves goes to the owner before the closing pull request, as a plain question with a recommended answer. |
| 4. Existing data survives; the previous release still runs | T13-35, T13-36; the upgrade rehearsal from the last release |
| 5. Contract tests, where the task touches the Platform contract | Not touched: the Platform is not built. The accept, complete and reopen are part of the API the Platform will call (T25 onward). |
| 6. Alerts and an operator's note | The pause-limit task writes Error lines only on a fault, with its type, at most two a pass, which the alarms outside the engine count, as they count the search refill's. The operator's note is in section 8. |
| 7. The General Plan's private tracker names the proof | The four pull requests and the three piece records; the T10 race follow-up, due before T13 closes, closed by T13a's record |

Releasing to production is not part of closing. It is the next step.

## 8. Release note for the owner's OK: T13's part

Nothing is released until the owner has recorded his OK for this release. T13 can go out alone, or with T14, which depends on it. If it goes out with another task, this is its part of the note.

**What is released.** `main` at the commit where T13's closing pull request merged.

**What changes for people and bots using the engine.**

- Accepting an offer makes the negotiation **Agreed**. Nothing more can be offered, accepted, declined, countered or closed in it.
- On a single item, the accept also **reserves** the listing, which leaves search, and **pauses** the item's other open negotiations. Their offers are kept. A buyer in a paused negotiation can only close it.
- The owner then **completes** the listing, which closes the paused negotiations, or **reopens** it, which resumes them. The agreed negotiation stays Agreed either way.
- A negotiation left paused for **7 days** is closed. Its own end time keeps running.
- On a repeatable listing an accept changes nothing else.
- Two accepts on one item at the same moment: one succeeds, the other is told the item was just agreed. Two actions on the same offer at the same moment: one succeeds, the other gets a 409.
- Removing a listing leaves an agreed negotiation as it is, and also closes paused ones.
- In the admin console: the lists show Paused and Agreed; the operator can close a paused negotiation; a listing cannot be moved to another owner while it is reserved or has open or paused negotiations, and the console says how many; the pause limit is a setting on the engine settings screen.

**The database change.** One migration, additions only: a table of reservations with one unique rule, one empty column on the negotiations table, and one settings row. It rewrites no data. The upgrade rehearsal has checked that the previous release's API keeps working on it, and what the previous release's migrate step does on it (T13a's record).

**Checks before the release.**

1. One read-only look in the admin console on the live engine: the "accepts" total, and the negotiations list for any Open negotiation that already holds an accepted offer, or whose listing's owner is not one of its parties. Recorded in the private release note. Whatever it shows, nothing breaks; a found row is listed for the project owner with what T13 would do with it (architecture step, section 7).
2. Whether the restore test's check needs to know the new table is confirmed in the private release note, and the release waits for a passed restore test within the age the procedure requires.
3. The rollback path. If T13a's rehearsal step showed that the previous release's migrate refuses the new schema, the note says how a rollback runs (recommended: without the previous release's migrate, because the schema is ahead), and the owner's OK covers it.

**Checks after the release.**

1. The health check answers with the new version.
2. The migrate step's log shows the new migration applied.
3. The engine's log shows no Error line from the pause-limit task in its first minutes.
4. The console's engine settings screen shows the pause limit at 7.
5. A deal end to end needs participants and listings. If records marked as test records must be written for it, that waits for the owner's separate OK. Otherwise it is first proved by the Stage 1 exit run (T19).

**If it has to be rolled back.** Redeploy the previous release, named when this note is sent, by the rollback path settled above. The new table, column and row stay, and the previous release's API runs on them. Paused and Agreed negotiations then show as "3" and "4", and nothing can be done in them; reserved listings stay reserved; the pause limit is not applied. No data is lost. Rolling forward again unfreezes them.

**Cost and access.** No purchase and no change to cloud access. The release follows the procedure built in T09.

**The operator's note.**

1. The pause-limit task logs one Information line when it closes negotiations, and Error only on a fault, with its type.
2. A listing reserved by a deal cannot be moved to another owner. Close its open and paused negotiations first, or wait for its owner to complete or reopen it.
3. An agreed negotiation cannot be changed in the console. A paused one can only be closed.
4. The pause limit can be changed on the engine settings screen; the change applies from the task's next pass, within a minute, and is recorded in the audit log.

**What the owner is asked.** One recorded OK for this release.
