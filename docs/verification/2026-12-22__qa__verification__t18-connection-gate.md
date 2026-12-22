# T18 gate: the migrate step checks the database's connection limit

| Field | Value |
|-------|-------|
| Scope | T18's release gate for the connection pools (task document `docs/specs/2026-12-21__spec__spec__t18-speed-limits-token-checks.md`, 2.4 "Connections in all" and 5.4 "The main pool"), enforced by the engine's `migrate` step instead of a step in the release note |
| Decisions | The owner, 22 Dec 2026: "Go with the built-in connection check (a)". Then, after two reviews of the first build, the owner, 22 December 2026, option (a): "one copy and smaller pools": the infra pins the engine service's autoscaling to `maxTaskCount` 1 (the infra pin, checked in the infra repo's CI; a separate infra change), and the engine's pools shrink to main 12 and speed counter 8 |
| Branch | `claude/t18-connection-gate` from `main` at `3d60645`; pull request #133. The gate at `7dc137f`; the smaller pools at `8521ec1`; the review fixes to the PostgreSQL tests at `4eaafc2` and `749963d`; the task document at `9101c69`; this record after them (it changes nothing else) |
| Hosting | **None touched.** Nothing here calls AWS or the live service. The check first runs in production at the next release's migrate step, which waits for the owner's recorded OK as every release does |

## The design

- **Where.** `DatabaseConnectionGate` (`src/Dealoware.Infrastructure/Persistence/DatabaseConnectionGate.cs`), called by `DatabaseMigrateCommand` (`DatabaseMigrateCommand.cs:120`) right after the login check and before `ApplyMigrationsAsync` (`:126`). The login check and this one only read; nothing is written before both pass.
- **When.** On PostgreSQL unless `ASPNETCORE_ENVIRONMENT` or `DOTNET_ENVIRONMENT` says Development: `ShouldCheckConnections` (`DatabaseMigrateCommand.cs:72`), the same rule as the login check. It is close to, not exactly, the rule under which the engine sets its strict main pool size: the engine asks `IsDevelopment()`, in which `ASPNETCORE_ENVIRONMENT` wins over `DOTNET_ENVIRONMENT`, while migrate skips the check if either says Development. The two differ only when the variables disagree; production's tasks set `ASPNETCORE_ENVIRONMENT=Production`. SQLite and Development skip it.
- **What it reads.** `SHOW max_connections`, `SHOW superuser_reserved_connections`, `SHOW reserved_connections`. The last came with PostgreSQL 16; on an older server PostgreSQL answers "unrecognized configuration parameter" (SQLSTATE 42704), which is read as 0 and shown as `reserved_connections 0 (not on this server)`. A value that is not a whole number, or any error, fails closed.
- **The rule.** usable = `max_connections` − `superuser_reserved_connections` − `reserved_connections`; needed = copies × (main pool + speed counter pool) + migrate + restore check + margin. Enough when usable ≥ needed (the margin is inside needed, so the limit is then exceeded by at least the margin).
- **Pass.** One line in the migrate task's log, through the migrate step writer, for example on CI's test server:
  `migrate: connections: usable 297 (max_connections 300 - superuser_reserved_connections 3 - reserved_connections 0), needed 52 (2 copies x (main pool 12 + speed counter 8) + migrate 1 + restore check 1 + margin 10): ok`
- **Too few.** The same numbers, then `failed (TOO FEW: nothing was changed and the release stops here; the owner decides between a larger database class (its max_connections follows its memory) and smaller pools)`, then `migrate: stopped at the first failure; nothing after it ran`, exit 1. The release's RunMigrations step fails, CloudFormation rolls the release back, and the running copy keeps serving.
- **Cannot read.** `migrate: connections: the server's connection limit could not be read: failed (<error code or type>; the check fails closed: nothing was changed and the release stops here)`, the same last line, exit 1. As in every migrate step line, never the driver's message, a host or a password.
- **Rollbacks.** Once the gated image is live, a rollback re-runs the previous image's gated migrate, so a database that shrank in between could fail the rollback.
- **The test seam.** `DatabaseMigrateCommand.RunAsync(db, output, getEnv, needs)` is `internal` (the API project lets its test project see internals). The command line's path passes `DatabaseConnectionGate.Production` and nothing else; no setting or environment variable changes the sum.

## The numbers

| Part | Value | Source |
|------|-------|--------|
| Copies | 2 | `DatabaseConnectionGate.DeployCopies` (`DatabaseConnectionGate.cs:31`). One engine service (it also serves the admin console) at one copy at steady state, because the infra pins the service's autoscaling to `maxTaskCount` 1 (the infra pin, checked in the infra repo's CI; the owner, 22 December 2026, option (a)); plus one more during a deploy, which is blue-green with `maximumPercent` 200 and starts the new copy before the old one stops. Before the pin, the infra allowed up to 4 copies (8 during a deploy), which no sum on this server could hold (ops review, finding 1). Should the pin ever allow more copies, this number must follow it |
| Main pool | 12 | `DatabaseProviderSelector.StrictMainPoolMaxSize` (`DatabaseProviderSelector.cs:52`), 20 before the owner's option (a). Production's engine connects through `DB_*` (`DB_HOST` set); on that path the selector always sets this size, and a connection string's own size is read only when `DB_HOST` is not set. The migrate task cannot see the service's settings anyway (its own task definition and login), so the constant is the right number |
| Speed counter pool | 8 | `SpeedCounter.MaxConnections` (`SpeedCounter.cs:84`), 16 before the owner's option (a); set on the counter's data source whatever the connection string says |
| Migrate | 1 | `DatabaseConnectionGate.MigrateConnections` (`DatabaseConnectionGate.cs:41`). Every part of the step (login check, this check, migrations, search-text refill, rights) runs on the one connection of its `DealowareDbContext`, one statement after another; the process starts no hosted service and never takes the speed counter. EF Core opens a second, short connection to the maintenance database only to create a database that does not exist, which a release never does. Proved on PostgreSQL: while the step runs, the migrate login has `CONNECTION LIMIT 1`, so a second connection would be refused by the server and the step would fail; and a sampler of `pg_stat_activity` saw at most 1 backend |
| Restore check | 1 | `DatabaseConnectionGate.RestoreCheckConnections` (`DatabaseConnectionGate.cs:48`). The restore test runs `dbcheck` against the live database with one unpooled connection (`DatabaseCheckCommand.cs:85` `Pooling = false`, `:96` one connection); its other `dbcheck` runs on the copy restored to another server |
| Margin | 10 | `DatabaseConnectionGate.Margin` (`DatabaseConnectionGate.cs:55`): RDS's own `rdsadmin` sessions (they count against `max_connections`), an operator's `psql`, the `dbroles` one-shot, a connection not yet freed |
| **Needed** | **52** | 2 × (12 + 8) + 1 + 1 + 10 (84 with the pools of 20 and 16) |

**Production** (RDS PostgreSQL 16.9, db.t3.micro, `default.postgres16`). `max_connections` = LEAST(DBInstanceClassMemory / 9531392, 5000). DBInstanceClassMemory is the memory left after the operating system and RDS take their share, below the class's 1 GiB, so the live value is **not known**; the estimate is about 79 to 87. `superuser_reserved_connections` is 3; `reserved_connections` is not confirmed (PostgreSQL's default is 0). With needed 52 the check passes while usable ≥ 52, that is while `max_connections` ≥ 55 + `reserved_connections`, which the estimate meets with room (about 24 to 32 to spare at `reserved_connections` 0). With the pools of 20 and 16 (needed 84) it would have needed `max_connections` ≥ 87, at the top of the estimate, so the release would most likely have stopped at migrate. The first production migrate line shows the real values. Real peak use over the last 7 days was 5 connections.

**What the smaller pools change.** Found by reading the code; none changes a result in the tests.

- *Speed counter, 8 per copy.* Each counter statement holds its connection only for that one statement (`SpeedCounter.cs` `TakeOnPostgresAsync`; a retry after a deadlock takes a new one after the first is returned), and the once-a-minute settings read likewise; no path holds a counter connection across another wait. A statement queued on a locked row can hold its connection up to its 2-second limit; 8 such at once (a flood's row, or the clean-up's delete meeting the counter) fill the pool, and any other request that cannot get a counter connection within 1 second is answered 503, as 2.4 designs. With 16 that took twice as many queued statements. The copy's memory bounds a flood to its limit plus one statements per subject and window.
- *Main pool, 12 per copy.* The hosted services (event delivery, expiry, pause limit, search warm-up, search-text refill, speed clean-up, admin mail) share it with requests and the admin console; no code path holds one main connection while waiting for a second (each hosted service opens one scope, and the counter has its own pool), so there is no pool deadlock. Above 12 database calls at once in one copy, the rest wait for a pooled connection, up to Npgsql's 15-second default, then fail. `Search:Places` may be set as high as 16 (`ListingSearchOptions.MostPlaces`), above the pool; its default and today's setting are 1. Peak use in production is 5.

## Tests

| Test | Where | What |
|------|-------|------|
| `MigrateConnectionGateTests` (37, theory cases counted) | Both CI jobs (no database needed) | The production sum comes from the pool constants and is pinned at 52 (2, 12, 8, 1, 1, 10); usable and the decision across eleven servers: the production estimate's ends (79 and 87), the edge (usable 52 passes, 51 does not, with `reserved_connections` absent too, and taken off when present); the exact line; the TOO FEW text; a setting that is not a whole number fails closed (8 cases); the rule for when the check runs (8 cases, the same as the login check's); an unreachable server fails closed with one line and no host or password; the source order (login check, then this check, then the migrations, with `return 1` between) and the command line passing `Production`; on SQLite, outside Development and with a sum no server meets, migrate exits 0 with no connections line |
| `MigrateConnectionGatePostgresTests` (6) | CI's PostgreSQL job (`max_connections` 300) | (a) a new database after `dbroles`, migrate as `dealoware_migrate` in Production with the login's `CONNECTION LIMIT 1`: exit 0, the lines in order (connect, login, connections, "Database migrations applied."), `migrate: every step ok`, the line compared with the server's own settings and, on CI's server, with the exact text; a sampler that samples before the step starts and once after it ends, while its connection is still open, saw 1 backend. (b) the same with more copies than the server holds: the TOO FEW line with the numbers, exit 1, no history table, no table at all, and the test logins' roles, memberships and every right in the database (database, schemas, relations, default rights) equal before and after. (c) Development: no connections line, exit 0, with the same impossible sum. (d) a session the server ended: the gate fails closed. (e) the same through the migrate step itself (`RunAsync`): the server ends the step's session right after the login check's line, and the step exits 1 with the read-failure line and nothing applied. (f) the reader against `current_setting`, `reserved_connections` present on PostgreSQL 16 |
| `scripts/new-database-rehearsal.sh` | CI's "New database rehearsal" (PostgreSQL 16 over TLS, `max_connections` 100, Production) | migrate's log must hold the connections line ending `: ok` |

Tests changed for the smaller pools, none loosened: `SpeedCounterSqlTests` pins 8 (`T18_10_..._8Connections_...`) and holds the whole pool of 8 before the 9th statement is refused (`T18_10_OnPostgres_A9thStatementAtOnce_...`); `SpeedLimitTests.T18_11` holds all 8; `DatabaseProviderSelectionTests` pins 12, and its case of a connection string naming its own size now names 7, since 12 would no longer tell a kept size from the strict one. Earlier changes: `ListingSearchRefillTests.T11_54_TheMigrateStep_RunsThePassRightAfterTheMigrations_AndStopsWhenItFails` looks for `RefillSearchTextAsync(db, output)` (the step writes to its given writer, `Console.Out` on the command line); `DatabaseRolesPostgresTests`' set-up helpers are `internal`, reused by the new PostgreSQL class. CI's PostgreSQL filter has `FullyQualifiedName~MigrateConnectionGate` (both classes).

Local: Windows, SQLite, the classes `MigrateConnectionGate*`, `SpeedCounter*`, `SpeedLimit*`, `AuthRateLimit*`, `DatabaseProviderSelection*` and `DatabaseRolesPostgres*`: 122 tests, 99 passed, 23 skipped (PostgreSQL only), 0 failed. No local PostgreSQL 16 was available; the PostgreSQL tests ran in CI.

## CI

The runs of the first build (at `7dc137f`, `87489d9` and `2091485`: CI runs 51045715135, 51048289093, 51050683686 and 51053081223, every job passed) checked the pools of 20 and 16; they are replaced by the runs below.

At `9101c69` (the smaller pools, the review fixes and the task document): CI run 51067699561 (dispatched on the branch) and 51067690632 (the pull request) passed every job but the PostgreSQL tests, where the new rights snapshot of the forced-fail test failed on its own query (`42725: operator is not unique: text || "char"`); fixed at `749963d` by casting the two `"char"` columns to text. Admin UI CI run 51067690670: firefox and webkit passed; chromium failed one sign-in page test (`sign-in.spec.ts:1162`, `page.goto: net::ERR_ABORTED` on loading the page; 40 of 41 passed), the same page-load failure as on the first build; nothing here touches the admin console's pages.

At `749963d` (the code as it stands; the next commit adds only this record's CI section): CI run 51070609287 (dispatched on the branch) and CI run 51070620547 (the pull request), every job passed: build and tests, PostgreSQL, the upgrade rehearsal from the last release, the new database rehearsal, the database changes since the last release, the image build. Admin UI CI run 51070620572: chromium, firefox and webkit passed. With them, the pull request's 9 checks passed. The pull request's checks at the commit that adds this section run again; it changes nothing but this record.

The results files (`.trx`) of CI run 51070609287:

| Job | Tests | Run | Passed | Failed |
|-----|-------|-----|--------|--------|
| PostgreSQL (`postgres-sec-test-results`) | 1792 | 1790 | 1790 | 0 |
| Build and tests, SQLite (`test-results`) | 4552 | 4334 | 4334 | 0 (218 not run: PostgreSQL only) |

Per class, all passed:

| Class | PostgreSQL job | SQLite job |
|-------|----------------|------------|
| `MigrateConnectionGateTests` | 37 | 37 |
| `MigrateConnectionGatePostgresTests` | 6 | not run (needs `DB_HOST`) |
| `DatabaseRolesPostgresTests` | 12 | not run |
| `SpeedCounterSqlTests` | 6 | 3 (3 not run: PostgreSQL only) |
| `DatabaseProviderSelectionTests` | not in the job's filter | 36 |

The PostgreSQL tests' own output (run 51070609287): `Server: max_connections 300, superuser_reserved_connections 3, reserved_connections 0`, the line above, and `Peak backends of dealoware_migrate during the step: 1`, with the migrate login's `CONNECTION LIMIT 1` in force. The read failure through the migrate step printed `migrate: connections: the server's connection limit could not be read: failed (PostgreSQL error 57P01; the check fails closed: nothing was changed and the release stops here)` and `migrate: stopped at the first failure; nothing after it ran`, exit 1.

The new database rehearsal and the upgrade rehearsal (PostgreSQL 16, `ASPNETCORE_ENVIRONMENT=Production`, the server's default of 100 connections), migrate's log in run 51070609287:

`migrate: connections: usable 97 (max_connections 100 - superuser_reserved_connections 3 - reserved_connections 0), needed 52 (2 copies x (main pool 12 + speed counter 8) + migrate 1 + restore check 1 + margin 10): ok`

## Questions for the owner

Each has a recommended default, which is what is built; nothing changes without the owner's answer.

1. **RDS's own reserve.** Older RDS for PostgreSQL versions also keep connections for `rds_superuser` through an RDS-only setting (`rds.rds_superuser_reserved_connections`). AWS's RDS for PostgreSQL parameter page says that setting is only in versions 15 and earlier and points to `reserved_connections`, which the check already subtracts on 16.9. *Recommended:* leave it; the first production migrate line shows the three values read.
2. **Equal is enough.** The task document says `max_connections` must "exceed" the sum "with a margin". The check passes when usable equals needed, the margin included, so the limit is still exceeded by 10. *Recommended:* keep.
3. **The line's last word.** The pass line ends `: ok` and the refusal `: failed (TOO FEW: ...)`, the migrate step writer's form for every step (the rehearsal script and the tests match it), rather than `: OK`. *Recommended:* keep.
4. **Seeing the line at release time** (ops review, finding 3; not in this change). The release script does not read the migrate task's log, so a stop at migrate would show only as an automatic rollback. *Recommended:* the release script reads the `migrate: connections:` line on pass and on failure and puts it in the release note and log row; a later infra change.
