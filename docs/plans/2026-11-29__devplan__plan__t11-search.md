# T11 — Implementation plan: search

| Field | Value |
|-------|-------|
| Task | T11 of the General Plan, version 9 (Stage 1): search with a text index, filters and pages |
| Date | 2026-11-29 |
| Implements | The [T11 specification](../specs/2026-11-29__spec__spec__t11-search.md), sections 3 to 16 |
| Follows | The specification, which follows the [T11 architecture step](../architecture/2026-11-29__sa__architecture__t11-search.md) |
| Pieces | **T11a** first; then **T11b**; then **T11c** and **T11d** side by side; **T11e** built beside them and merged after both (section 2) |
| Then | The speed proof run and the closing pull request (sections 8 and 11) |
| Release | A separate step after T11 closes, with the owner's recorded OK (section 12) |
| Where it is kept | In the public engine repository, by General Plan rule 6. The private plan documents are cited by name, version and item or section number only. |

"Spec §n" below means section n of the T11 specification. Test numbers (T11-nn) are the spec's, section 16. **The first measurement** is the groundwork run of 29 November 2026 that chose the design (spec §13.2). Its record is private, and nothing from it is cited here beyond what the spec says.

## 1. How every piece runs

0. **Before any piece.** General Plan version 9, GA version 10 and HLS version 10 are accepted by the owner (architecture step, section 8.1; General Plan rule 2). The three T11 documents merge together first, as T10's did. The owner's five answers were given on 29 November 2026 (spec §1.3). Nothing else is asked of him before the pieces are built.
1. **Groundwork is not repeated.** The first measurement is done and chose the design and the index set. No piece re-runs it or copies code from it. The final proof is new work (T11e and section 8).
2. **A fresh branch from `main`** for each piece. General Plan rule 4 is applied piece by piece: no piece starts before the pieces it depends on have merged (section 2).
3. **Tests first.** The tests listed for the piece are written before the code, and seen to fail on `main`.
4. **One pull request per piece.** A builder writes the change. A second agent checks it against the spec sections the piece names and tries to break it. That agent took no part in writing it. Findings are fixed with a test each, and reviewed again.
5. **CI is the test run.** All six jobs must pass: the main test job (SQLite), the database-change check, the PostgreSQL job, the image build, the upgrade rehearsal from the last release, and the new-database rehearsal (`.github/workflows/ci.yml:26`, `:67`, `:97`, `:158`, `:213`, `:260`).
6. **The PostgreSQL job runs only the classes its filter names** (`.github/workflows/ci.yml:141`; the step's name, which lists them in words, is at `:137`). A PostgreSQL-only test left out is skipped without failing (`tests/Dealoware.Api.Tests/PostgresOnlyFactAttribute.cs:3-10`). So every new T11 test class is named `ListingSearch...` (T11-46). T11a adds `FullyQualifiedName~ListingSearch`. T11b adds `FullyQualifiedName~DiscoverySearchTests` and `FullyQualifiedName~StageCBasicUITests.Search_DiscoveryOmitsPrivateFields`, the one test of that class that T11-09 changes, so that it runs on both databases. Each also updates the step's name.
7. **The filter's trap.** The filter matches without regard to case, so `FullyQualifiedName~SecR` already pulls in any name holding "secr". Today it runs `DiscoverySearchTests.Search_Results_NoAuthSecrets` (`tests/Dealoware.Api.Tests/DiscoverySearchTests.cs:253`) on PostgreSQL, though the class is not named. So a reviewer never judges coverage from the filter's text. Each piece's review reads the PostgreSQL job's results file and confirms that every test of the piece marked PG ran there, and was not skipped (T11-46). No T11 test name may rely on "Secret" or "SecR" to be run.
8. **One migration** (spec §12.1), in T11a: `20261129000100_ListingSearchWordList`. `BaselineSchema` is not edited. The model snapshot is updated with it. Its raw SQL is sent as one `Sql` call per statement, with no comment inside, so that no stray word meets the release check's pattern (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:57-58`). The check reads `Up` only (`:73`), so `Down` may drop what `Up` added (section 3).
9. **A verification record per piece**, in `docs/verification/`, in the form of the T10 records (`docs/verification/2026-11-28__qa__verification__t10a-listing-status.md`): scope, branch, what was built, tests run on SQLite and on PostgreSQL (read from the results files), review findings and fixes, existing tests changed and why, what is not done. `<date>` below is the day the record is written. No record holds anything private: no host, account, cost, or measurement beyond what the spec states.
10. **No deployment.** Merging a piece does not release it. Production waits for section 12.

## 2. Order, and what runs side by side

| Piece | Starts after | Can run beside | Why it must wait |
|-------|--------------|----------------|------------------|
| T11a — the stored text and the schema | The documents (step 0) | Nothing | Every other piece reads the text columns or the one class (spec §9.7) |
| T11b — the call, on both databases | T11a | Nothing | Its SQLite path matches in the text columns (spec §5.7), and its cut uses T11a's fold table |
| T11c — the word search on PostgreSQL | T11b | T11d, T11e | It replaces T11b's word condition on PostgreSQL |
| T11d — the filters | T11b | T11c, T11e | It adds lines to T11b's statement and checks to its parameter reader |
| T11e — the speed proof tool | T11b | T11c, T11d | It calls the finished call and asks the database for the plans of T11b's statements. It merges after T11c and T11d, so its own run is against the finished search. |

**Why not the other cut.** Building the call (T11b) beside the stored text (T11a) was looked at. It does not work without throwaway code: the SQLite path reads the text columns, and the fold table must live in one class that both pieces would write (spec §5.7, §9.7). And the spec fixes one migration (§12.1), so the filter indexes go in with T11a, not with the filters.

**T11c beside T11d.** Both change the same source files: the statement builder (`ListingSearchStore.cs`) and the search function (`ListingSearch.cs`). T11b builds each as a list of separate parts (who is shown, words, filters, place), and it already reads every filter parameter in `SearchEndpoints.cs` and passes it on unchecked and unused, so T11d does not touch the endpoint. The two pieces then touch different parts. They share one test file: T11b creates `ListingSearchPlanTests` with the plan harness of spec §13.7 (the real migrations, a few thousand listings, planning with full reads switched off), and T11c and T11d each add their own test methods to it. Whichever of T11c and T11d merges second rebases the shared source and test files, and its CI runs again on the rebased branch.

**`main` is never broken, and search is never slower than today.** T11a does not touch search; it adds about 1 ms to an edit (architecture step, section 4.4). After T11b, search on PostgreSQL still reads every Active row, as today, but in one table and with no join to the content tables. T11c and T11d put it on the indexes.

## 3. T11a — the stored text, the mark, the schema and the refill

**Goal.** Every listing row carries its searchable text, kept current by every write, and refilled when stale. The word list and all seven indexes exist. Search itself does not change yet.

**Spec sections.** §5.1 (the fold table and the cut, as code), §9.1 to §9.4, §9.6, §9.7, §10.4 point 9 (the refill line), §11.4 (the new columns in no answer), §12, §13.7 rule 1.

**Branch.** `claude/t11a-search-text`. *(Corrected at T11's close: built on `claude/t11a-word-list`.)*

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Domain/Artifacts/ListingSearchRules.cs` (new) | The one class of spec §9.7: the fold table (172 letters and the 112 accent marks), the engine's fold and cut (§5.1), **clean**, the word list's expression, the statement that adds the column, the four raw index statements, the condition each of the seven indexes serves (for T11-42), and the Active condition. In the domain project, because the application layer and the database layer both read it. |
| `src/Dealoware.Domain/Artifacts/ListingSearchText.cs` (new) | The one piece of code that builds the three texts (spec §9.3, rule 2): the fixed order, the line-feed joins, the caps of 5,000, 20,000 and 20,000, and a cut never inside a character of two units (§9.1). A second form builds names and descriptions only, for the operator's correction. |
| `src/Dealoware.Domain/Artifacts/ArtifactSearchText.cs` (new) | The three text columns as a second entity type on the `Artifacts` table (EF Core table splitting; see "The table split" below). A listing loaded for a read never selects them, which spec §9.5 and T11-38 require. |
| `src/Dealoware.Domain/Artifacts/Artifact.cs` | `SearchText`, the navigation to the texts. `SearchTextVersion`, the mark. The create (`:149-163`) and the edit (`:178-194`) set the texts and the mark through `SetContent` (`:196-213`). One private step moves the version at `:189`, `:230`, `:247` and `:298`, and moves the mark with it only when the mark equalled the version (§9.3, rule 3). |
| `src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs` | The mark, nullable with no default. The table split. Indexes 2, 3 and 4 with their descending columns and the filter `"DeletedAt" IS NULL AND "Status" = 0`, beside the owner index (`:59`). |
| `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs` | The owner's edit (`:120-171`) writes the three texts with the content, in the edit's transaction, without reading the old texts. The reads (`:21-54`) do not change and select no text column. |
| `src/Dealoware.Api/Admin/AdminEditEndpoints.cs` | The operator's correction writes `SearchNames` and `SearchDescriptions` from the loaded entities (`:335-337`), in the save's transaction, after the claim (`:398-409`). `SearchProperties` is never written, and never set to null. |
| `src/Dealoware.Infrastructure/Persistence/SearchTextRefill.cs` (new) | The refill pass of spec §9.4: it notes the time it starts; rounds of up to 500 IDs by `"SearchTextVersion" IS DISTINCT FROM "Version"`; for each listing its own transaction; the version read first, then the content; one conditional write that matches only that version; no move of `Version`, `UpdatedAt` or `ContentVersion`. It returns `n`, the rows filled; `m`, the rows still stale at its end and last changed before it started; and `k`, those changed after it started (§9.4, point 6). |
| `src/Dealoware.Api/DatabaseMigrateCommand.cs` | Right after the migrations (`:72-74`): run the pass, print `Search text refilled: Listings=<n>, StaleLeft=<m>, StaleNew=<k>` always, and return 1 on a fault or when `m` is not 0. `k` never fails the step. |
| `src/Dealoware.Api/Search/SearchTextRefillService.cs` (new) | The background pass: once after start, then every 5 minutes. A fault is caught and logged at Error with its type and no text. The line is written when `n` is not 0. Registered in `src/Dealoware.Api/Program.cs`, after `AddInfrastructure` (`:70-73`). *(Corrected at T11's close, as built: a fault in one listing is logged and the pass goes on; ten in a row end it; at most two Error lines a pass; spec §9.4.)* |
| `src/Dealoware.Infrastructure/Persistence/DatabaseSchemaBootstrap.cs` | After `EnsureCreated` (`:36`), on PostgreSQL only, the raw SQL of the migration's part 2, taken from the one class (§12.2, rule 7). Safe on every start. |
| `src/Dealoware.Infrastructure/Persistence/DatabaseCheck.cs` | For `Artifacts`, the known-record hash reads a list of columns without the five search columns, in place of the whole row (`t::text`, `:320`). The comment at `:23-27` says so. The output keeps its shape (§12.4). |
| `src/Dealoware.Infrastructure/Persistence/Migrations/20261129000100_ListingSearchWordList.cs` and the model snapshot (*corrected at T11's close:* no designer file, as T10's migrations have none) | The migration of spec §12.1: part 1 through the model, part 2 as raw SQL on PostgreSQL only, in the pattern of `src/Dealoware.Infrastructure/Persistence/Migrations/20261006000380_AdminAuditLogAppendOnly.cs:21-22`. It fills no row. |
| `tests/Dealoware.Api.Tests/DatabaseMigrationBaselineTests.cs` | The pinned list of applied migrations, `AllAppliedMigrationIds` (`:26-42`, used at `:309`, `:352`, `:379`, `:401` and `:612`), and the list and count at `:721-736` gain the new one. The lookup of a table's entity type (`:260-261`) uses `.Single(...)` on the table name, which throws once two entity types share `Artifacts`; it becomes a lookup by type (`FindEntityType(typeof(Artifact))` for that table). No assertion is weakened. |
| `tests/Dealoware.Api.Tests/DatabaseCheckPostgresTests.cs` | The newest migration it pins (`:97`) becomes the new one |
| `src/Dealoware.Api/Search/SearchTextRefillService.cs`, `tests/Dealoware.Api.Tests/TestCollection.cs` | One setting turns the background pass off. The test project sets it once for the whole test run, as an environment setting, so the many test factories that start the API need no change each. Tests call the pass directly (§9.4). A test checks that the API host runs the pass when the setting is absent. |
| `tests/Dealoware.Api.Tests/TestCollection.cs` | The command interceptor (`:354`) counts statements and keeps no text. It gains a list of the statements' text, which T11-38 here, and T11-14 and T11-35 later, read. |
| `tests/Dealoware.Api.Tests/PostgresOnlyFactAttribute.cs`, `SqliteOnlyFactAttribute.cs` | An optional skip reason. Their present reasons speak of row locks and triggers, which would mislead for a search test. The default reason is unchanged. |
| `scripts/new-database-rehearsal.sh` | Checks that the migrate step prints `Search text refilled: Listings=0, StaleLeft=0, StaleNew=0` on the empty database (section 9) |
| `scripts/upgrade-rehearsal/records.mjs` | T11-43's step, in the write phase (`:69-106`): after the previous release writes its listing, the second participant searches for a word of it and must find it |
| `.github/workflows/ci.yml` | `FullyQualifiedName~ListingSearch` in the filter (`:141`), and the step's name (`:137`) |

### Migration

`20261129000100_ListingSearchWordList`. Part 1: `SearchNames`, `SearchDescriptions`, `SearchProperties` (text) and `SearchTextVersion` (the type of `Version`), all nullable with no default; indexes 2, 3 and 4. Part 2, on PostgreSQL only: `SearchWords` by the statement of spec §9.2; indexes 1, 5, 6 and 7, each `CREATE INDEX IF NOT EXISTS`. No index is unique.

`Down`, in this order: on PostgreSQL only, raw `DROP INDEX IF EXISTS` for indexes 1, 5, 6 and 7, then `ALTER TABLE "Artifacts" DROP COLUMN IF EXISTS "SearchWords"`; then the model part. The order matters: a stored generated column blocks dropping the columns it reads. `ListingMigrationTests` migrates down on PostgreSQL in CI (`tests/Dealoware.Api.Tests/ListingMigrationTests.cs:324`), and T11-39 adds the same for this migration. The release check reads `Up` only.

### The table split

`ArtifactSearchText` is a plain second entity type: `HasOne(a => a.SearchText).WithOne().HasForeignKey<ArtifactSearchText>(s => s.Id)`, both types `ToTable("Artifacts")`, the navigation required. It is **not** `OwnsOne`, and has no `AutoInclude`. A required navigation removes EF Core's warning about an optional dependent, and the hidden all-null rows that would let a refill rooted at the second type find nothing. The texts are written only through the tracked listing: the create adds them with it; the edit and the refill update a tracked dependent, never replace it. The operator's correction attaches a stub keyed by the listing's ID with only `SearchNames` and `SearchDescriptions` marked modified (or one raw update of those two columns), so `SearchProperties` is never set to null. For later tasks: EF Core refuses `ExecuteDelete` on a table shared by two entity types.

**If the split does not work** (a test of T11-38 or T11-53 cannot be made to pass), the fallback is: the three text columns are left out of the model, added by raw SQL on both databases (in the migration and in the start-up schema of §12.2 rule 7), and written with `ExecuteSql` in the same transactions. That changes spec §12.1 part 1 and §12.2 rule 6, so the spec is changed first (General Plan rule 2), and the reviewer is told.

### Tests to write first

| Tests | Class |
|-------|-------|
| T11-39, T11-41, T11-56, and T11-42 rule 1 of spec §13.7 (each index named in the plan of its own condition) | `ListingSearchSchemaTests` (**PG**, and the SQLite parts of T11-39) |
| T11-52 | `ListingSearchFoldTests` |
| T11-53, without the clauses that search; T11-55, without the clauses that search | `ListingSearchTextTests` |
| T11-54, without the clauses that search; the migrate step's line and exit codes | `ListingSearchRefillTests` |
| T11-57 | `ListingSearchDbCheckTests` (**PG**) |
| T11-38, the part for the owner's read and list and the admin console's read: no answer holds a search column, and no statement they send selects a text column, read through the test host's command interceptor with its new list of statement texts (`tests/Dealoware.Api.Tests/TestCollection.cs:47`, `:354`) | `ListingSearchTextTests` |
| T11-40 | the existing `ReleaseMigrationRulesTests` |
| T11-43 | the upgrade rehearsal |
| T11-45 so far | the existing classes |

The clauses left out here ("the new search finds it") are added by T11b, when search first reads the text columns.

### Review

The reviewer tries to break it, at least by:

- finding any write that can leave stale words under a mark that looks current: each path of spec §9.3, the refill racing an edit at every point, and a write on a stale row;
- checking that the refill moves no version and no time, works one listing per transaction, and is safe with two copies running at once;
- checking that no read of a listing selects a text column (owner's read and list, admin read, today's search), and that no answer names a search column;
- checking that every SQL text of spec §9.7 is spelt once, in the one class;
- checking that a previous-release insert works, that the raw SQL runs twice without change, and that nothing touches `BaselineSchema`;
- checking that a fault in the background pass never stops the engine, logs no text, and that the migrate step fails on a fault or a `StaleLeft` above 0, never on `StaleNew`;
- checking that the database check's output keeps its shape.

**Verification record.** `docs/verification/<date>__qa__verification__t11a-search-text.md`.

**Done when.** The tests above pass on SQLite and on PostgreSQL, the release check and both rehearsals pass, and the pull request is merged.

## 4. T11b — the call, who is shown, pages and the time limit

**Goal.** The search call of spec §3 on both databases: its parameters, its refusals, the four rules of who is shown, newest and best order, pages by cursor, the time limit, and the split load. The word match is the simple one of spec §5.7, on both databases, over the text columns and the intent.

**Spec sections.** §3 (but the filter rows: 2 and 8 to 20 of §3.5), §4, §5.2, §5.7, §6.2 (its last paragraph: every rank 0), §8, §9.5 (statement 2 without the word-list lines, statements 3 to 7), §10.1 to §10.3, §11.1 to §11.3, §11.4 (the shown list), §15.

**Branch.** `claude/t11b-search-call`.

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Application/Search/ListingSearch.cs` (new) | The one search function (§3.1): checks in the order of §3.5; the cut by T11a's class; no statement for a `q` with no word (§5.2); one cancellation source joined to the caller's and set to the time limit, a named number of 2,000 ms that tests replace (§10.2); the 422 outcome and its one Warning line in category `Dealoware.Api.Search` (§10.3); the cursor made from what statement 2 returned |
| `src/Dealoware.Application/Search/ListingSearchQuery.cs` (new) | The parsed call: caller, words, sort, place, limit. T11d adds the filters. |
| `src/Dealoware.Application/Paging/PageCursor.cs` (new) | The cursor of §8.3 to §8.5: coding, strict decoding, the ten refusals, the re-coding check. It knows nothing of listings, so T15 can use it. |
| `src/Dealoware.Domain/Artifacts/IArtifactRepository.cs` | `SearchDiscoverableAsync` (`:95-110`) gives way to a page query and a page load; the comments at `:103` and `:106` are corrected (§4, rule 4) |
| `src/Dealoware.Infrastructure/Persistence/ListingSearchStore.cs` (new) | Statement 2 in both orders, and statements 3 to 7, with a PostgreSQL branch and a SQLite branch in the pattern of `src/Dealoware.Infrastructure/Admin/AdminLockoutStore.cs:249-260`. The four rules of §4 in one place, in every statement. Each part of statement 2 (who is shown, words, filters, place) is built separately. Until T11c the word part on PostgreSQL is the match of §5.7 written with `ILIKE` (or `lower(column) LIKE`) and an explicit `ESCAPE`, because PostgreSQL's `LIKE` heeds capital letters and the existing tests use names with capitals; the word is escaped first, as §5.7 rule 3 says. Registered beside the repositories (`src/Dealoware.Infrastructure/DependencyInjection.cs:78`). |
| `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs` | Today's query and load (`:182-229`) removed |
| `src/Dealoware.Api/Endpoints/SearchEndpoints.cs` | Sign-in first (`:60-66`); `limit` still bound by the framework as `int?` (`:53`, §3.3 rule 6); the other parameters read from the query string, so that a repeat joins with commas (§3.3 rule 2), the filter parameters among them: T11b passes them on unchecked and unused, as today ignores them, so T11d does not touch this file; 422 declared beside 200, 400 and 401 (`:38-40`); `NextCursor` on the answer (`:92-108`); the comments at `:10-29` and `:47` corrected |
| `src/Dealoware.Application/Artifacts/Dtos/DiscoverableArtifactResponse.cs` | The paragraph of §11.4 on the fields found by but not shown |
| `tests/Dealoware.Api.Tests/DiscoverySearchTests.cs`, `StageCBasicUITests.cs` | T11-09: the six tests and the one at `StageCBasicUITests.cs:326-344` search as a second participant. No assertion changes. |
| `tests/Dealoware.Api.Tests/ListingMigrationTests.cs` | T11-44: the direct call at `:634` runs the refill pass first and uses the new method. What it asserts stays. |
| `.github/workflows/ci.yml` | `FullyQualifiedName~DiscoverySearchTests` and `FullyQualifiedName~StageCBasicUITests.Search_DiscoveryOmitsPrivateFields` in the filter (`:141`), and the step's name (`:137`) |
| `tests/Dealoware.Api.Tests/ListingSearchPlanTests.cs` (new) | The plan harness of spec §13.7, shared by T11c and T11d (section 2): the real migrations into a database of its own, a few thousand listings, and planning with full reads switched off. T11b's own method checks that a later page's place condition walks index 2. |

### Tests to write first

| Tests | Class |
|-------|-------|
| T11-01, T11-02, T11-03 (rows 3 to 5, 7, 21, 22), T11-04 (but its `state` clause), T11-05, T11-12 | `ListingSearchCallTests` |
| T11-06, T11-07 (but its filter clause), T11-08, T11-09 | `ListingSearchWhoTests`, and the changed tests above |
| T11-10, T11-11, T11-18, T11-51 (its Both part), T11-20 (its SQLite part) | `ListingSearchWordsTests` |
| T11-26 to T11-31 (their Both parts), T11-32 (**PG**) | `ListingSearchPageTests` |
| T11-33, T11-34, T11-50 (but its PostgreSQL clause on statement 1) | `ListingSearchLimitTests` |
| T11-35, T11-36, T11-37, T11-38 (the answer's fields; `owner`, `kind` and `status` narrow nothing; the rulebook's list of field classes is as it was, and the field-policy tests pass unchanged) | `ListingSearchPrivacyTests` |
| T11-44; and the clauses of T11-53, T11-54 and T11-55 that search | `ListingSearchRefillTests`, `ListingSearchTextTests` |

The slow statement of T11-33 and T11-50 is made with the test host's extra interceptor (`tests/Dealoware.Api.Tests/TestCollection.cs:100`): on PostgreSQL the wait is in the database itself, so the cancel can be seen there.

### Review

The reviewer checks, at least:

- that every statement that reads a listing for the answer carries all four rules, whatever the cursor says, in both orders and on every page;
- that no owner, caller, search text or filter value is in an answer, a refusal, a cursor, a log line or a trace;
- that sign-in comes before every check, that the refusals come in the order of §3.5, and that a refused call sends no statement (read through the command interceptor);
- that `limit` behaves exactly as today (T11-04), and an old-style call gets what it got, plus `nextCursor`;
- that every cursor of §8.5 is refused, and that the cursor's time is the stored one;
- that the time limit is one source over all statements, is not a command or statement timeout, answers 422 and never 5xx, and writes no line at Error or Critical from any part of the engine, the database layer included;
- that a dropped call is not counted as a time-limit refusal.

**Verification record.** `docs/verification/<date>__qa__verification__t11b-search-call.md`.

**Done when.** The tests above pass on SQLite and on PostgreSQL, the tests that already search on PostgreSQL in CI pass unchanged (T11-45), and the pull request is merged.

## 5. T11c — the word search on PostgreSQL

**Goal.** On PostgreSQL, words match by the word list: whole words, the last word as a start, English word rules, ignored words, folded letters, and best match by the rank.

**Spec sections.** §5.3 to §5.6, §5.9, §5.10, §6.1, §6.2, §9.5 (statement 1, the word lines, the best-match statement), §13.7 rule 2 (for words and pages) and rule 3.

**Branch.** `claude/t11c-word-search`.

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Infrastructure/Persistence/ListingSearchStore.cs` | Statement 1 (the words as one array parameter). The word part of statement 2 on PostgreSQL: one line per kept word, the last word's start-of-word line, the `simple` line of §5.5 rule 5. The rank of §6.2 in the best-match statement, a whole number. The SQLite branch is not changed. |
| `src/Dealoware.Application/Search/ListingSearch.cs` | The ignored words left out after statement 1; no statement 2 when no word is kept and rule 5 does not apply (§5.6) |

### Tests to write first

| Tests | Class |
|-------|-------|
| T11-13, T11-14, T11-15, T11-16, T11-17 | `ListingSearchWordRulesTests` (**PG**) |
| T11-19, T11-20 (its PostgreSQL part); the PostgreSQL clauses of T11-26 and T11-27 | `ListingSearchRankTests` (**PG**) |
| T11-42 rule 2 for one word, several words, a first and a later page; rule 3 | `ListingSearchPlanTests` (**PG**) |
| T11-50's clause on statement 1; T11-51's PostgreSQL part; T11-35 again, with statement 1 | the T11b classes |

### Review

The reviewer checks, at least:

- that no search is ever sent with no text condition, whatever words are typed (T11-14);
- that no query text is built from a typed value, and that the only symbol added to a word is the engine's `:*` (§11.1);
- that the English rules are named in every call, and that the word list and the search fold alike (T11-52 stays green);
- that the rank comes back through the cursor exactly, and that a walk across rank edges misses and repeats nothing;
- that a word repeated in the properties cannot outrank a name, and the one route left is recorded as T11-19 states it;
- that the plans use the indexes the spec names.

**Verification record.** `docs/verification/<date>__qa__verification__t11c-word-search.md`.

**Done when.** The tests above pass on PostgreSQL, the T11b tests still pass on both databases, and the pull request is merged.

## 6. T11d — the filters

**Goal.** Intent, category, state, city, ZIP, a value range in one unit and a time window, on both databases.

**Spec sections.** §3.2 and §3.5 (rows 2 and 8 to 20), §7, §9.5 (the filter lines), §11.4 (the found-by list), §13.7 rule 2 (for filters).

**Branch.** `claude/t11d-search-filters`. *(Corrected at T11's close: built on `claude/t11d-filters`.)*

### Files touched

| File | Change |
|------|--------|
| `src/Dealoware.Application/Search/ListingSearchQuery.cs`, `ListingSearch.cs` | The filter parameters and their checks, in the order of §3.5: control characters, lengths, the category and state lists by the create's own functions (`src/Dealoware.Domain/Artifacts/ListingCategories.cs:25`; `src/Dealoware.Domain/Artifacts/UsStates.cs:27`), the ZIP shape, the unit made upper case by the stored rule (`src/Dealoware.Domain/Artifacts/ArtifactValue.cs:26`), the plain-number grammar (§7.5), and a strict reader for the date and time shape (§7.6), not the framework's lenient parse |
| `src/Dealoware.Infrastructure/Persistence/ListingSearchStore.cs` | The filter part of statement 2, in the exact forms of §7.3 and §9.5, on both databases. Only the bounds given have their comparison. |

### Tests to write first

| Tests | Class |
|-------|-------|
| T11-21 to T11-25 | `ListingSearchFilterTests` |
| T11-49; T11-03 rows 2 and 8 to 20; T11-04's `state` clause | `ListingSearchFilterRefusalTests` |
| T11-07's filter clause; T11-35, T11-36 and T11-37 with filter values as markers; T11-38's found-by list | the T11b classes |
| T11-42 rule 2 for each filter, F1 to F9 and M1 and M2 in kind | `ListingSearchPlanTests` (**PG**) |

### Review

The reviewer checks, at least:

- that no filter value can reach PostgreSQL with U+0000 in it, and that no refusal is a server error;
- that `_` and `%` mean themselves in every filter;
- that a listing with no location, no value in the unit or no time period is left out, and that city never works without state;
- that the number and time readers refuse every case of T11-49, and accept only what §7.5 and §7.6 allow;
- that a filter never widens who is shown;
- that the plans use the indexes of §9.6.

**Verification record.** `docs/verification/<date>__qa__verification__t11d-search-filters.md`. *(Corrected at T11's close: written as `docs/verification/2026-11-29__qa__verification__t11d-filters.md`.)*

**Done when.** The tests above pass on SQLite and on PostgreSQL, and the pull request is merged.

## 7. T11e — the speed proof tool

**Goal.** The data maker and the timed run of spec §13, kept in the repository so that each load test reuses them (§13.8).

**Spec sections.** §13.3 to §13.6, §13.8.

**Branch.** `claude/t11e-speed-proof-tool`.

### Files touched

| File | Change |
|------|--------|
| `tools/Dealoware.SearchProof/` (new console project, added to `Dealoware.sln`) | **make**: the data maker. From a fixed seed it writes the data of §13.3 into a scratch PostgreSQL. It makes the schema with the engine's own migrations, records each search index's definition, and removes the word list and the indexes. It loads the rows in creation order, with the three texts built by T11a's `ListingSearchText` and the mark in step, so no refill is needed. It then adds the column and each index again, timing each, and checks that the catalog matches the migration (§13.8 item 5). **count**: T11-47's counts. **run**: the 200 interleaved rounds of §13.5 and §13.6 over HTTP with a key, every answer checked. **plans**: each search's statement 2, made by T11b's statement builder, run under `EXPLAIN (ANALYZE, BUFFERS)`. **writes**: the timings of §13.8 item 7. The output is a table the record copies. *(Corrected at T11's close: the plans are taken of the statement the public search call sends, not from the builder; `make` drops and rebuilds every key and index of the five listing tables for the load; spec §13.8.)* |
| `tools/Dealoware.SearchProof/words/` (new) | The 20,000-word list and the class words (§13.3) |
| `tests/Dealoware.Api.Tests/ListingSearchProofToolTests.cs` (new), and a project reference from `tests/Dealoware.Api.Tests/Dealoware.Api.Tests.csproj` to the tool | One **PG** test: the data maker at 5,000 listings, made twice from one seed, gives the same counts. It keeps the tool working for T43. |

The tool may be started as soon as T11b has merged. It merges after T11c and T11d, and before that its **run** mode is tried once on a small data set against the finished search.

### Review

The reviewer checks that the data matches §13.3 (shares, words older than a year, words of one category and state, the caller's 100 listings; *corrected at T11's close:* the words of one category and state gave way to N19's common words under a narrow filter, spec §13.3), that rows are loaded in creation order, that the run interleaves and keeps the cold first call, that a 422 on a judged search counts as a failed call, and that no output holds anything private.

**Verification record.** `docs/verification/<date>__qa__verification__t11e-speed-proof-tool.md`.

**Done when.** The test above passes, the image build still passes, and the pull request is merged.

## 8. The speed proof run

| Point | What is done |
|-------|--------------|
| Who | Claude, in a session on the owner's local machine, after T11e merges. It needs no purchase and no cloud access. Claude tells the owner before the timed run, because the machine must be quiet for it. |
| On what | PostgreSQL 16 in Docker: `--cpus=2 --memory=4g --memory-swap=4g --shm-size=1g`, data on a named Docker volume, `shared_buffers=1GB` and every other setting at PostgreSQL 16's default (§13.4). TLS with a throwaway certificate, the two limited logins made by `dbroles`, as the rehearsals do (`.github/workflows/ci.yml:281-310`; `scripts/upgrade-rehearsal/run.sh`). The engine at the merged commit, built for release, production settings, logs at the shipped level, tracing off, outside the container on the same machine. |
| Order | 1. Fill and count (T11-47). 2. Stop the database, empty the Linux page cache of Docker's virtual machine, start it again; no warm-up. 3. The timed run (T11-48). 4. The plans. 5. The writes. |
| How it ran | *(Corrected at T11's close.)* Four timed runs on the one filled database, each recorded in the closing record: before T11f (21 of 33 judged searches passed); after T11f and T11g, with JIT firing (12 of 33); after T11h (24 of 33). The first three runs had a fault of the test setup: each cancel request waited about 2 s on Windows, see the script's connection below. Then the clean run on the script's fix (19 of 33), which is the proof. The script connects to the database by `127.0.0.1`, never `localhost`, and its throwaway certificate names `127.0.0.1` (spec §13.8). |
| How long | Fill: an estimate of 2 to 4 hours, unattended; it has not been measured in this project, and the record states the real times. The fill may start as soon as T11e's data maker has passed review; if the data maker changes after that, the fill is made again. Timed run: 7,200 calls, about 30 to 75 minutes, the slowest calls being best match at the time limit. Plans and writes: about 20 minutes. The record: 45 to 60 minutes. |
| The record | `docs/verification/<date>__qa__verification__t11-speed-proof.md` (*corrected at T11's close:* the section "The speed proof" of the closing record, `docs/verification/2026-11-29__qa__verification__t11-close.md`), public, holding every item of §13.8: the tool's commit and seed, the counts, the machine by processor, memory and disk, the container's limits, each search's cold call, median, 95th percentile, slowest and pass or fail, the plans, the index sizes and build times, the writes, and the statement that this is a local proof for one caller at a time. Nothing private: no host names, accounts, costs or the first measurement's record. |
| The time limit | Fixed from the slowest single newest-first call, cold calls included (§10.2). It stays 2,000 ms if that is at least twice the slowest call. Otherwise it is raised to twice that call, rounded up to the next 500 ms, by a change to the spec and to the named number, reviewed like a piece. Above 5,000 ms the value goes to the owner. *(Corrected at T11's close: it went to the owner. The limit stays 2,000 ms (PRD decision 90), and stays at least about 1.5 times the slowest single call of the searches expected to answer, every search but the known limits, cold first calls included, checked again at each growth step's load test; at the close that call was 1,128.6 ms (N11, run 4) and 1,206.3 ms (N2, run 3), about 1.7 times under 2,000 ms; spec §10.2.)* |
| A miss | Any judged search over 500 ms at its 95th percentile, or with a wrong answer, goes to the owner with its numbers before T11 closes, as a plain-language question with a recommended answer: a named limit or a rule (§13.6, rule 7). It is never settled by a silent cap, by dropping the search from the list, or by raising the time limit. If the answer changes the spec, that change is made first (General Plan rule 2). *(Corrected at T11's close: the misses went to the owner and are known limits at 10 million listings, or searches near the target, by PRD decisions 87 and 90; spec §10.2, "Known limits at 10 million listings".)* |
| The writes | The numbers of §13.8 item 7 go to the owner with the record. They have no pass mark. |

## 9. Open checks the spec leaves to the plan

**The largest listing and the request size (T11-55).** The engine sets no request size of its own: `ConfigureKestrel` only removes the server header (`src/Dealoware.Api/Program.cs:54-57`), and nothing in `src/` sets a body limit. So Kestrel's default applies: 30,000,000 bytes. The listing of T11-55, with every field the validator allows at its largest (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:8-21`: 50 entities, 4,096-character names and descriptions, 50 properties of 1,024-character name, type and value, 100 facts of 4,096, 50 free-text locations of 4,096, 20 values, 50 periods) is 28,880,805 bytes of JSON in plain ASCII. It fits, 1.1 MB under the limit. It fits only because its text is ASCII: the same character counts in mostly accented text would pass 30,000,000 bytes, and Kestrel would answer 413 before the validator. T11-55 does not need that case, and T11 changes no limit. So the piece writes the listing in ASCII, with the few characters of two units that the cap test needs placed in the names. The test asserts the body's size against 30,000,000 bytes itself, so the check holds whether or not the test host applies Kestrel's limit.

**The PostgreSQL job's filter.** Section 1, steps 6 and 7. T11a adds `FullyQualifiedName~ListingSearch`; T11b adds `FullyQualifiedName~DiscoverySearchTests` and `FullyQualifiedName~StageCBasicUITests.Search_DiscoveryOmitsPrivateFields`. No existing name holds "listingsearch", so the term pulls in nothing else. Coverage is judged from the results file, never from the filter text.

**The release migration check** (`.github/workflows/ci.yml:89-95`; T11-40). It reads the migrations added since release-8, the last release tag on the date of this plan, for both databases. T11a's one migration adds nullable columns with no default and indexes that are not unique, on a table release-8 writes. Its raw SQL must not match the check's pattern (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:57-58`), which also refuses `ALTER` followed anywhere by the word `TYPE`, without regard to case. Hence one `Sql` call per statement and no comments (section 1, step 8).

**The upgrade rehearsal** (`.github/workflows/ci.yml:213-254`; T11-43). From release-8, on PostgreSQL 16 with TLS. Its migrate step (`scripts/upgrade-rehearsal/run.sh:149`) now runs the refill pass on the seeded data as the migrate login, so it also proves that login may write the text. T11a adds the search step to the write phase. The new-database rehearsal (`:260-316`) runs the pass on an empty database, but its script checks only the migrate step's exit code. T11a adds one check to `scripts/new-database-rehearsal.sh`: the migrate step's output holds `Search text refilled: Listings=0, StaleLeft=0, StaleNew=0`.

## 10. Estimates

From this project's measured cycles: a build takes 35 to 110 minutes; review, fixes and merge 45 to 75 minutes per piece; GitHub's checks about 7 minutes a run, counted twice per piece (first push and after fixes).

| Piece | Build | Review, fixes, merge | Checks | In all |
|-------|-------|----------------------|--------|--------|
| T11a | 80–110 min | 60–75 min | 14 min | 2.6–3.3 h |
| T11b | 80–110 min | 60–75 min | 14 min | 2.6–3.3 h |
| T11c | 45–80 min | 45–75 min | 14 min | 1.7–2.8 h |
| T11d | 45–80 min | 45–75 min | 14 min | 1.7–2.8 h |
| T11e | 60–100 min, beside T11c and T11d | 45–75 min | 14 min | 2.0–3.2 h |
| Proof run | Fill 2–4 h unattended; run, plans and writes 1–1.6 h | | | 3–5.6 h |
| Closing pull request | Record 45–60 min | 45–75 min | 7 min | 1.6–2.4 h |

**The critical path.** After T11a and T11b (5.2 to 6.6 hours), two paths run at once:

- **The fill path:** T11e's build and review (1.75 to 2.9 hours), because the fill can start only once the data maker has passed review; then the fill (2 to 4 hours). In all 3.75 to 6.9 hours.
- **The merge path:** the longer of T11c and T11d (1.7 to 2.8 hours); the rebase and CI rerun of the one merged second (15 to 30 minutes); T11e's rebase and second review (35 to 65 minutes). In all 2.5 to 4.4 hours.

The fill path is the longer. Then the timed run, plans and writes (1 to 1.6 hours) and the close (1.6 to 2.4 hours). **In all, about 11.5 to 17.5 hours of working time.** Done one after another, the same work would take about 15 to 23 hours. Waiting for the owner's acceptance of General Plan version 9, GA version 10 and HLS version 10, or for his answers before the close (section 11), is not counted. Any slip past these ranges is reported as it happens.

## 11. Closing T11

The **closing pull request** (`claude/t11-close`) holds the proof's record, the time limit as confirmed (or its change, section 8), and any wording fix found on the way. T11 is closed when every item of the General Plan's "When a task is closed" list holds:

| Item | How T11 meets it |
|------|------------------|
| 1. Merged, automated tests pass | The five pieces and the closing pull request are merged, and CI is green on `main` *(corrected at T11's close: with the documents #99, the listing-read fix #101, the proof script's fixes #106 and #109, and the three pieces added after the speed proof, T11f #108, T11g #110 and T11h #114: twelve pull requests before the closing one)* |
| 2. The spec's tests pass; each HLS item has one | T11-01 to T11-57 *(corrected at T11's close: and T11-58 to T11-60, added by T11f and T11g)*. Spec §16 maps every rule of E2.1 and E2.3 to its tests. T11-47 and T11-48 are the proof's, in its record. |
| 3. Security review passed | Each piece's adversarial review and its re-review, in its record. The owner's five answers are recorded (architecture step, section 8.2). Any miss of the proof is answered by the owner. Two named limits go to the owner **before** the closing pull request, each as a plain question with a recommended answer, because nothing a review finds may stay open without his acceptance: (1) search has no speed limit until T18 (architecture step, section 4.5), recommended: accept until T18, which is in the same stage; (2) the one ranking route left open (spec §6.2, T11-19): a word PostgreSQL cuts in two, such as "12e45abc", repeated in the properties, can outrank a match in a name under best match, recommended: accept and look at it again with order by score (T51). A line in the release note is not enough. *(Corrected at T11's close: three limits went to the owner, the T11b review adding one: two or three listings at the largest allowed size on one page can make a search answer 422, until T18. He accepted all three, as recommended, on 29 November 2026 at 18:08 ET; spec §5.10, items 7 to 9. The proof's misses went to the owner too, and are known limits or searches near the target by PRD decisions 87 and 90; spec §10.2.)* |
| 4. Existing data survives; the previous release still runs | T11-40, T11-43, T11-44, T11-54 and T11-57; the upgrade rehearsal from release-8 |
| 5. Contract tests, where the task touches the Platform contract | Not touched by T11. The answer keeps every field and gains `nextCursor` (T11-01). |
| 6. Alerts and an operator's note | No alert is added (spec §10.4). The operator's note is in section 12. The alarm proposal goes to the owner with it. |
| 7. The General Plan's private tracker names the proof | The six pull requests, the five piece records and the proof's record *(corrected at T11's close: pull requests #99 to #106, #108 to #110, #114 and the closing one; the eight piece records, the listing-read fix's record, and the closing record, which holds the proof)* |

Releasing to production is not part of closing. It is the next step.

## 12. Release note for the owner's OK

Nothing is released until the owner has recorded his OK for this release.

**What is released.** `main` at the commit where the closing pull request merged. One release for all of T11. *(Corrected at T11's close: the same release also puts live the listing-read fix of pull request #101, `docs/verification/2026-11-29__qa__verification__listing-split-reads.md`.)*

*Corrected at T11's close: what release 9 holds.* T11 is the five pieces and the three added after the speed proof: T11f (newest first in two steps, and the word list's statistics; a second migration), T11g (the search's own settings, its gate of places, and the memory rule) and T11h (JIT off for the search). With it, the listing-read fix (#101). `main` at that commit **also holds T12**, starting a negotiation from a listing (T12a #113 and T12b #115, with a migration that lengthens the owner's intent column of a negotiation). T12's own plan has its release as a separate step after T12 closes, and gives its part of the note for the case where it goes out with another task (`docs/plans/2026-11-30__devplan__plan__t12-start-from-listing.md`, section 7). Whether release 9 waits for T12's close and carries both, or goes out before it with T12 merged but not yet closed, is the project owner's choice when this note is sent; this note does not make it. Either way, T12's part of the note is added to this one if T12's code goes out in it.

**What changes for people and bots using the engine.**

- Search no longer shows you your own listings.
- Search matches whole words, in any order, anywhere in the listing. The last word typed also matches the start of a word, from 3 letters: "lam" finds "lamp", "amp" does not. "lamps" finds "lamp". Very common words like "the" are ignored, but a very common word typed alone is searched as the start of a word: "the" finds "Theatre". "cafe" finds "Café".
- The first page is the newest matches. More pages follow with `nextCursor`. A caller can ask for best match first instead.
- New filters: intent, category, state, city, ZIP, a value range in one unit (such as a price in USD), a time window.
- New refusals: a search text over 200 characters or 10 words, a bad filter value or a bad cursor get 400. A search that takes too long gets 422, asking for another word or a filter. Best match on a very common word is expected to get it (the owner's answer to question 5). *(Corrected at T11's close:* the time limit stays 2,000 ms. At 10 million listings on a 4 GB database server, some kinds of search are known to miss the speed target or reach the limit, and are decided at the growth step: spec §10.2, "Known limits at 10 million listings" (PRD decisions 87 and 90). Production's data is far smaller today.*)*
- Every old request still works. The answer gains one field; none is removed or renamed.

**The database change.** One migration, additions only: four columns and the word list on the listing table, and seven indexes. It rewrites the listing table once, and reads and writes of it wait while it runs; the table is small today. Then the migrate step fills the search text of every listing, one by one, before the new version starts, and prints one line. The engine repeats the check at start and every 5 minutes. The upgrade rehearsal has checked that the previous release keeps working on the new schema. The restore test's check leaves the search columns out of a listing's fingerprint; its output keeps its shape. A later migration sets the word list's statistics target and does not analyze the table (spec §10.2). Each migration's `ALTER TABLE` of the listing table can wait behind searches that are running: at most about the time limit, 2 seconds.

**Checks after the release.**

1. The health check answers with the new version.
2. The migrate step's log holds `Search text refilled: Listings=<n>, StaleLeft=0, StaleNew=<k>`. `n` is the number of listings in the database, removed ones included. Any other `StaleLeft` means the step failed and the release stopped there. *(Corrected at T11's close: so does a line `Search text refill failed: <type>` in place of it.)* A `StaleNew` above 0 is normal: the old version, still serving, wrote those listings during the pass, and the engine's own pass takes them within 5 minutes of the new version's start.
3. The engine's log has no line at Error from the refill in its first 10 minutes.
4. A search as one participant finds another participant's existing listing by a word of its name. This needs a live listing. If records marked as test records must be written for it, that waits for the owner's separate OK, as in T59.

**If it has to be rolled back.** Redeploy the previous release, named when this note is sent (release-8 on the date of this plan). The schema stays, and the previous release runs on it. While it runs, search reads every row: own listings show, fragments match, filters and pages are ignored. Listings it creates or edits are stale in the new search. After rolling forward, the migrate step refills them, and the engine's own pass refills, within 5 minutes of its start, what the previous release wrote after that step (the line's `StaleNew`). Until then such a listing is found by its intent or by its old words, and an operator's correction made under the previous release is not yet in effect in search. No data is lost.

**Cost and access.** No purchase and no change to cloud access. The release follows the procedure built in T09.

**The operator's note** (spec §10.4).

1. **The line.** `Search time limit reached: Sort=…, Words=…, Filters=…, Page=…, LimitMs=…`, at `Level` `Warning`, `Category` `Dealoware.Api.Search`. One line is one refused search.
2. **How to count them.** In the engine's logs, count the lines with that level, that category and a `Message` that starts with `Search time limit reached:`, over the period wanted. Healthy: few or none with `Sort=newest`. Lines with `Sort=best` are expected.
3. **What a run of them means.** For `Sort=newest`: a kind of search has become slow as the data grew (the line's `Sort`, `Words`, `Filters` and `Page` say which); the database is under load from something else; or a caller is sending broad searches on purpose.
4. **What to do.** A few a day: nothing. A run: look at the kind named and at the database's load. The time limit is not raised to make a run go away; a slow kind of search comes back to a task.
5. **What the line does not hold:** the search text, the filter values, the caller.
6. **No speed limit** on search until T18, and registering is open until T20.
7. **The access log in front of the engine.** The search text travels in the URL. Any access log in front of the engine must not keep query strings.
8. **The tracing setting that must never be set:** `OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_DISABLE_URL_QUERY_REDACTION`. With tracing on it would send every sampled search text to the tracing service.
9. **The refill line.** `Search text refilled: Listings=<n>, StaleLeft=<m>, StaleNew=<k>` is the refill of section 9.4 of the spec: `n` listings filled, `m` stale ones left that the pass should have filled (the migrate step fails when it is not 0), and `k` written by an older version during the pass, which the engine's own pass takes within 5 minutes. The checks after a release read it from the migrate step's log. After a rollback and a roll forward, the listings the older release wrote are found again only once the refill has run.
10. **The search's memory** (spec §10.2, T11g). Each search reads PostgreSQL in its own read-only transaction with read-ahead 64, a `work_mem` of its own, a hash held to that `work_mem` (`hash_mem_multiplier` 1), no parallel workers and no JIT compilation (`jit` off, T11h: the two-step statement's estimated cost counts a step that never runs, crossed the JIT thresholds on 10 million listings, and compiling took up to about a second for work of under a millisecond; PostgreSQL 16's default for `jit` is on), set for that transaction only; and at most a set number of searches read at once per engine task. A search that waits past its time limit for a place is refused with the same line as point 1. Two engine settings, checked at start-up (a value out of range refuses the start, with a line naming the setting): `Search__Places`, 1 to 16, default 1, and `Search__WorkMemMegabytes`, 16 to 64, default 16. The engine says both in one line at start, with the computed bound: `[Search] Places: 1, WorkMemMegabytes: 16, at most 144 MB per engine task`. **The rule:** engine tasks × places × 9 × `work_mem` ≤ a quarter of the database server's memory, 9 being the most steps that take memory in one search statement. The rest of the server holds its shared buffers, the routine analysis of the listing table at statistics target 1,000, autovacuum and the connections. `work_mem` stays at least 16 MB; below that, lower the places. **Production runs 1 place at 16 MB on its one engine task**, the defaults, set by nothing: on db.t3.micro, 1 GB, that is 1 × 1 × 9 × 16 MB = 144 MB at the very most, within its quarter of 256 MB. It is safe there because production's data is small and a search takes milliseconds, so one at a time keeps up until the growth step; a search that waits past its limit is refused as in point 1. The 4 GB proof server runs 3 places at 32 MB, 864 MB of its 1,024 MB quarter. **The operator checks the rule** at every change of the database server's size or of the number of engine tasks, and as the listing table grows, beside the statistics-target check of point 10 of the spec's section 10.4. A second engine task on production needs a larger database server first (two tasks would make 288 MB, over the 1 GB server's quarter), or the rule recomputed; more places on a larger server are a change of the setting, with the owner's OK. While a migration's `ALTER TABLE` waits up to about 2 s behind running searches, every new read and write of the listing table queues behind it for that time.

**A proposal for an alarm**, for the owner's OK as a deployment change, and not part of T11: an alarm on a run of the `Sort=newest` lines of point 1. The threshold goes to the owner in the private release note; a healthy system has few or none, and the proof's record shows how rare a newest-first refusal is.

**What the owner is asked.** One recorded OK for this release, and a yes or no on the alarm proposal.
