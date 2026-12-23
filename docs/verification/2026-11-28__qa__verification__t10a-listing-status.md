# T10a: listing status, kind, category and US location; the search filter and the start check

| Field | Value |
|-------|-------|
| Scope | T10a of the T10 implementation plan, section 2: spec §3, §4, §6.4, §9.2 and §9.3 (except `contentVersion`), §10 (the T10a rows), §11.3 (the start row) and §13 |
| Branch | `claude/t10a-listing-fields` at `dd5d207`, from `main` at `5ba7c42` (pull request #92, draft) |
| Since the branch point | `main` gained one docs-only commit (`3367dcb`, the test clauses placed by piece). It narrows T10-01 to leave out the content version, which matches what was built. The pull request merges cleanly. |
| Date | 2026-11-28 |
| Review | Independent and adversarial. The reviewer took no part in writing the change. |
| Result | **Merge.** No blocker and no should-fix item. Five nits: two fixed in this pull request, three recorded (below). |

## What was built

| Plan item | Where |
|-----------|-------|
| Six statuses. Removed is never stored: it is read from `DeletedAt`. The 12 moves of spec §4.2. One internal move method. | `src/Dealoware.Domain/Artifacts/ListingStatus.cs`, `ListingMoves.cs`, `Artifact.cs` |
| The kind, the six categories and the 51 state codes, read without regard to ASCII case only | `ListingKind.cs`, `ListingCategories.cs`, `UsStates.cs` |
| Six columns with database defaults (0, 0, `'other'`) and three nullable location columns. No index. | `ArtifactEntityConfiguration.cs`, migration `20261128000100_ListingStatusKindCategoryLocation`, model snapshot |
| Search shows only Active listings that are not removed | `ArtifactRepository.cs` |
| The start's claim: one transaction, with the claim as its first statement. 409 with the spec's sentence; 404 when the listing is gone. | `ArtifactRepository.ClaimForNewNegotiationAsync`, `EngineUnitOfWork.cs`, `NegotiationEndpoints.cs` |
| Request fields `kind`, `category`, `location`; response fields `version`, `status`, `kind`, `category`, `location`; `ETag` on create and read | `CreateArtifactRequest.cs`, `ArtifactResponse.cs`, `ArtifactMapper.cs`, `ArtifactValidator.cs`, `ArtifactEndpoints.cs` |
| The PostgreSQL job also runs `ListingRace` and `ListingMigrationTests` | `.github/workflows/ci.yml` |

## What was checked

**The start's claim.**
- On PostgreSQL, statement logging during one start showed this order: `BEGIN TRANSACTION ISOLATION LEVEL READ COMMITTED`, then `UPDATE "Artifacts" SET "Version" = a."Version" WHERE Id AND "DeletedAt" IS NULL AND "Status" = 0`, then `INSERT INTO "Negotiations"`, then `COMMIT`. Nothing runs between the begin and the claim. On SQLite the transaction begins and the claim is its first command.
- Under read committed, the claim waits on a pause or removal that holds the row. It then checks its conditions again against the committed row and matches nothing. In the reverse order, a pause that waits on the start's claim finds the version unchanged and lands.
- After a failed claim, the read again answers only 404 (gone) or the fixed sentence `This listing is not taking new negotiations.` The listing's status is never named.
- `CreateNegotiation` is the only path that stores a negotiation. Nothing else calls `Negotiation.Create`, and nothing else adds to `Negotiations`.
- Deadlocks: the start locks one row. `Negotiations` has no foreign key to `Artifacts`, so its insert takes no other lock.

**The unit of work.**
- On success it saves and commits. On false or on an exception it rolls back, clears the tracker, and disposes the transaction.
- The claim matching nothing returns 0 and does not throw (spec §9.1).
- See nit 1 for the one weak spot.

**The migration.**
- It only adds. Postgres types: `integer NOT NULL DEFAULT 0` twice, `character varying(32) NOT NULL DEFAULT 'other'`, and three nullable `character varying` columns of 2, 100 and 5. SQLite: `INTEGER`/`TEXT` with the same defaults.
- `BaselineSchema`, `DatabaseMigrationBaseline` and the frozen 13- and 15-table lists are unchanged.
- The snapshot matches the model: the SQLite pending-changes test passes.
- Down drops the six columns with plain SQL, and is tested on SQLite.

**The domain.**
- `StoredStatus` changes only through `Create` (Active) and `MoveTo`, which never stores Removed. `Status` reports Removed whenever `DeletedAt` is set.
- The public `SoftDelete` used by the admin delete stays consistent with the table, because every stored status may move to Removed.
- Defaults are the same in the domain, the model and the database. EF leaves `Kind`, `Status` and `Version` out of the insert when they equal the CLR default, and reads them back with `RETURNING`. Because the database defaults equal those values, nothing is lost. A non-default value, such as `repeatable` or a future Held, is sent.

**The API.**
- Every new request field is optional, and every new response field is added. The search answer keeps its seven fields.
- The six messages match spec §3.5 word for word. Empty and all-space parts count as left out.
- Look-alike letters outside ASCII are refused (`ſingle`, `ＴＸ`, full-width digits).
- The `ETag` is strong and quoted, for example `"0"`. The start's 409 is declared in the OpenAPI metadata.

**The tests.**
- Each rule would fail on a regression:
  - search without the Active filter fails T10-06;
  - a claim without the status condition fails T10-18;
  - a claim made outside the transaction fails `PostgresLive_TheStartHoldsTheRow_APauseWaitsThenLands`, because the pause never waits;
  - a plain read instead of the claim fails `PostgresLive_APauseHoldsTheRow_TheStartWaitsThen409`;
  - a re-read without the removed filter fails the removal test (409, not 404);
  - a status named in the refusal fails `AssertNotTakingNegotiationsAsync`;
  - a wrong database default fails T10-38 on both providers.
- The PostgreSQL filter names both new classes. No new test name contains `secr`, `secsc` or `secn8`. Test parallelization is off for the assembly, so the lock-wait probe cannot see another class's connection.

**Scope.**
- Two changes fall outside the plan's file list:
  - `InternalsVisibleTo` in the domain project. The move-method tests need it.
  - `.gitignore`: `artifacts/` becomes `/artifacts/`. On a checkout that ignores case, the old rule also matched `src/Dealoware.Domain/Artifacts/` and `src/Dealoware.Application/Artifacts/`, so new files there were silently ignored.
- No script, workflow or end-to-end harness writes an `artifacts` folder below the root; they write `test-results/`, which has its own rules. So the change ignores nothing that was ignored before.

**Public safety.**
- The diff, the commit messages and the pull request text hold no email address other than GitHub's and Anthropic's no-reply addresses, no local path and no secret.
- The PostgreSQL password in the workflow is the existing throwaway CI value.

**The plan's review list.**
- Each default is the same at all three levels: yes.
- The claim is the first statement, and nothing else stores a start: yes.
- Search leaves out removed listings and every status but Active: yes.
- No field was renamed, and the search answer is unchanged: yes.
- The refusal does not name the status, and a removed listing is 404: yes.
- Nothing was added to `BaselineSchema` or the frozen lists: yes.

## Findings

| # | Severity | Where | Finding | Fix | Status |
|---|----------|-------|---------|-----|--------|
| 1 | Nit | `EngineUnitOfWork.cs:52-56` | The catch rolls back with the request's token before clearing the tracker. If the rollback throws (an aborted request, a broken connection, or a transaction that a failed commit already ended), its exception replaces the original one, which the 409 middleware matches on, and the tracker is not cleared. `AdminAuditUnitOfWork` has the same pattern, so this is not a regression. It matters more once T10b and T10c send offer writes through this class. | Clear the tracker first. Then roll back with `CancellationToken.None` inside its own `try`/`catch`, which ignores a rollback failure (the disposal rolls back too). Then `throw;`. | **Fixed** in this pull request, as described; the no-claim path also clears first and rolls back without the request's token |
| 2 | Nit | Spec T10-43; `DatabaseMigrationBaselineTests.cs:39`, `:731-732`; `DatabaseCheckPostgresTests.cs:94`; `AdminDeleteConfirmTokenMigrationTests.cs:57-70` | T10-43 says only two existing tests change, both in later pieces. T10a changes three existing test files: the migration list and count, the latest migration's name, and an old-schema test that now writes its listing with raw SQL, because the current model names columns that the old schema lacks. Every migration forces these changes, and each test keeps its assertions. | No code change. They are recorded here. At T10's close, T10-43's wording should make an exception for the pins of the latest migration. | Open |
| 3 | Nit | `ListingMigrationTests.cs:257`, `:260`, `:263`, `:268` | Four EF1003 build warnings: raw SQL built by joining strings. The values are test constants, so there is no risk, but the warnings show in every build. | Pass the values as parameters (`{0}`, ...) as `AdminDeleteConfirmTokenMigrationTests` does. | **Fixed** in this pull request another way: the warning is turned off around that one helper, with a comment. Its values stay literals, so each database coerces them to its own column type (a text parameter is refused by a `uuid` column on PostgreSQL). The Release build now shows no EF1003 warning. |
| 4 | Nit | `ListingMigrationTests.cs:68-78` | Down is run on SQLite only. The PostgreSQL test never migrates back. | In the PostgreSQL test, migrate back to `AdminDeleteConfirmTokens` and check that the six columns are gone. | Open |
| 5 | Nit | Plan §2, "Branch" | The plan names `claude/t10a-listing-status`; the branch is `claude/t10a-listing-fields`. | None. Recorded here. | Open |

## Tests run

| Test | Where | Result |
|------|-------|--------|
| Release build | Windows, .NET SDK 10.0.302 | 0 errors. The warnings include the four in nit 3. |
| `ListingStatusTests`, `ListingMovesTests`, `ListingStartTests`, `ListingRaceStartTests`, `ListingMigrationTests`, `DatabaseMigrationBaselineTests`, `AdminDeleteConfirmTokenMigrationTests`, `ReleaseMigrationRulesTests`, and the artifact, negotiation and search classes | Windows, SQLite | 181 passed, 5 skipped (the PostgreSQL-only facts), 0 failed |
| The five listing classes | Windows, against a throwaway PostgreSQL 16 container | 72 passed, 0 skipped, 0 failed. The four live and parallel race tests are included. |
| One start, with statement logging on | PostgreSQL 16 | The order shown under "The start's claim", above |

CI on `dd5d207`:

| Job | Result |
|-----|--------|
| Build & Test (SQLite) | Pass: 2767 tests, 2735 passed, 32 skipped, 0 failed |
| PostgreSQL Sec Tests | Pass: 436 tests. All 11 `ListingRace` and `ListingMigrationTests` tests passed, including the four live and parallel ones. |
| Database changes since the last release | Pass (the release migration check, required) |
| Upgrade rehearsal from the last release | Pass: release-7 runs on this schema, every seeded record reads back unchanged, and release-7 writes every kind of record |
| New database rehearsal | Pass |
| Image build | Pass |
| Admin UI headless tests (Chromium, Firefox, WebKit) | Pass |

## Verdict

**Merge.** T10a meets plan section 2 and the spec sections it names. The start cannot be stored on a listing that is not Active, on either database. The migration only adds, and the previous release runs on the new schema. The nits can be fixed in this pull request or carried. Nit 1 is best fixed before T10b reuses the unit of work.

## What is not done here

- The content version (T10b); pause, resume and removal through their calls (T10c); the listing limit (T10d).
- T10-41's last clause (the owner pauses, edits and removes an old row), which needs T10b and T10c.
- The release: it waits for the last T10 piece and the owner's recorded OK.
