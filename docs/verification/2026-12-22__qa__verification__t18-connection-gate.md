# T18 gate: the migrate step checks the database's connection limit

| Field | Value |
|-------|-------|
| Scope | T18's release gate for the connection pools (task document `docs/specs/2026-12-21__spec__spec__t18-speed-limits-token-checks.md`, 2.4 "Connections in all" and 5.4 "The main pool"), enforced by the engine's `migrate` step instead of a step in the release note |
| Decision | The owner, 22 Dec 2026: "Go with the built-in connection check (a)" |
| Branch | `claude/t18-connection-gate` from `main` at `3d60645`; pull request #133; the code at `7dc137f`, this record in the next commit (it changes nothing else) |
| Hosting | **None touched.** Nothing here calls AWS or the live service. The check first runs in production at the next release's migrate step, which waits for the owner's recorded OK as every release does |

## The design

- **Where.** `DatabaseConnectionGate` (`src/Dealoware.Infrastructure/Persistence/DatabaseConnectionGate.cs`), called by `DatabaseMigrateCommand` right after the login check and before `ApplyMigrationsAsync`. The login check and this one only read; nothing is written before both pass.
- **When.** On PostgreSQL outside Development: `ShouldCheckConnections`, the same rule as the login check (`ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT` not `Development`), which is also the rule under which the engine sets its strict main pool size. SQLite and Development skip it.
- **What it reads.** `SHOW max_connections`, `SHOW superuser_reserved_connections`, `SHOW reserved_connections`. The last came with PostgreSQL 16; on an older server PostgreSQL answers "unrecognized configuration parameter" (SQLSTATE 42704), which is read as 0 and shown as `reserved_connections 0 (not on this server)`. A value that is not a whole number, or any error, fails closed.
- **The rule.** usable = `max_connections` − `superuser_reserved_connections` − `reserved_connections`; needed = copies × (main pool + speed counter pool) + migrate + restore check + margin. Enough when usable ≥ needed (the margin is inside needed, so the limit is then exceeded by at least the margin).
- **Pass.** One line in the migrate task's log, through the migrate step writer, for example on CI's test server:
  `migrate: connections: usable 297 (max_connections 300 - superuser_reserved_connections 3 - reserved_connections 0), needed 84 (2 copies x (main pool 20 + speed counter 16) + migrate 1 + restore check 1 + margin 10): ok`
- **Too few.** The same numbers, then `failed (TOO FEW: nothing was changed and the release stops here; the owner decides between a larger database class (its max_connections follows its memory) and smaller pools)`, then `migrate: stopped at the first failure; nothing after it ran`, exit 1. The release's RunMigrations step fails, CloudFormation rolls the release back, and the running copy keeps serving.
- **Cannot read.** `migrate: connections: the server's connection limit could not be read: failed (<error code or type>; the check fails closed: nothing was changed and the release stops here)`, the same last line, exit 1. As in every migrate step line, never the driver's message, a host or a password.
- **The test seam.** `DatabaseMigrateCommand.RunAsync(db, output, getEnv, needs)` is `internal` (the API project now lets its test project see internals). The command line's path passes `DatabaseConnectionGate.Production` and nothing else; no setting or environment variable changes the sum.

## The numbers

| Part | Value | Source |
|------|-------|--------|
| Copies | 2 | `DatabaseConnectionGate.DeployCopies` (`DatabaseConnectionGate.cs:27`): one engine service (it also serves the admin console), one copy; the ECS deployment's `maximumPercent` 200 starts the new copy before the old one stops |
| Main pool | 20 | `DatabaseProviderSelector.StrictMainPoolMaxSize` (`DatabaseProviderSelector.cs:51`). Production's engine connects through `DB_*` (`DB_HOST` set); on that path the selector always sets this size, and a connection string's own size is read only when `DB_HOST` is not set. The migrate task cannot see the service's settings anyway (its own task definition and login), so the constant is the right number |
| Speed counter pool | 16 | `SpeedCounter.MaxConnections` (`SpeedCounter.cs:79`), set on the counter's data source whatever the connection string says |
| Migrate | 1 | `DatabaseConnectionGate.MigrateConnections` (`DatabaseConnectionGate.cs:37`). Every part of the step (login check, this check, migrations, search-text refill, rights) runs on the one connection of its `DealowareDbContext`, one statement after another; the process starts no hosted service and never takes the speed counter. EF Core opens a second, short connection to the maintenance database only to create a database that does not exist, which a release never does. Measured: the PostgreSQL test samples `pg_stat_activity` while the whole step runs and saw at most 1 backend of `dealoware_migrate` |
| Restore check | 1 | `DatabaseConnectionGate.RestoreCheckConnections` (`DatabaseConnectionGate.cs:44`). The restore test runs `dbcheck` against the live database with one unpooled connection (`DatabaseCheckCommand.cs:85` `Pooling = false`, `:96` one connection); its other `dbcheck` runs on the copy restored to another server |
| Margin | 10 | `DatabaseConnectionGate.Margin` (`DatabaseConnectionGate.cs:51`): RDS's own `rdsadmin` sessions (they count against `max_connections`), an operator's `psql`, the `dbroles` one-shot, a connection not yet freed |
| **Needed** | **84** | 2 × (20 + 16) + 1 + 1 + 10 |

Production (RDS PostgreSQL 16.9, db.t3.micro, `default.postgres16`): `max_connections` = LEAST(DBInstanceClassMemory / 9531392, 5000), at most about 112; `superuser_reserved_connections` 3; `reserved_connections` 0. At 112 that is usable 109 against 84, 25 to spare. The check passes while `max_connections` is at least 87, that is while DBInstanceClassMemory is at least about 829 MB (87 × 9531392 bytes). Real peak use over the last 7 days was 5 connections.

## Tests

| Test | Where | What |
|------|-------|------|
| `MigrateConnectionGateTests` (36, theory cases counted) | Both CI jobs (no database needed) | The production sum comes from the pool constants and is pinned at 84; usable and the decision across ten servers, the edge (usable 84 passes, 83 does not) and `reserved_connections` absent; the exact line; the TOO FEW text; a setting that is not a whole number fails closed (8 cases); the rule for when the check runs (8 cases, the same as the login check's); an unreachable server fails closed with one line and no host or password; the source order (login check, then this check, then the migrations, with `return 1` between) and the command line passing `Production`; on SQLite, outside Development and with a sum no server meets, migrate exits 0 with no connections line |
| `MigrateConnectionGatePostgresTests` (5) | CI's PostgreSQL job (`max_connections` 300) | (a) a new database after `dbroles`, migrate as `dealoware_migrate` in Production: exit 0, the lines in order (connect, login, connections, "Database migrations applied."), `migrate: every step ok`, the line compared with the server's own settings and, on CI's server, with the exact text; at most 1 backend of the migrate login while it runs. (b) the same with more copies than the server holds: the TOO FEW line with the numbers, exit 1, no history table and no table at all. (c) Development: no connections line, exit 0, with the same impossible sum. A session the server ended: fails closed. The reader against `current_setting`, `reserved_connections` present on PostgreSQL 16 |
| `scripts/new-database-rehearsal.sh` | CI's "New database rehearsal" (PostgreSQL 16 over TLS, `max_connections` 100, Production) | migrate's log must hold the connections line ending `: ok` |

Changed tests: `ListingSearchRefillTests.T11_54_TheMigrateStep_RunsThePassRightAfterTheMigrations_AndStopsWhenItFails` looks for `RefillSearchTextAsync(db, output)` (the step now writes to its given writer, `Console.Out` on the command line); `DatabaseRolesPostgresTests`' set-up helpers are `internal`, reused by the new PostgreSQL class. CI's PostgreSQL filter gains `FullyQualifiedName~MigrateConnectionGate` (both classes).

Local: Windows, SQLite, the new classes and the migrate, roles and baseline classes: 194 tests, 176 passed, 18 skipped (PostgreSQL only), 0 failed. No local PostgreSQL 16 was available; the PostgreSQL tests ran in CI.

## CI

At `7dc137f` (the code; the next commit adds only this record):

- CI run 51045715135 (dispatched on the branch) and CI run 51048289093 (the pull request): every job passed (build and tests, PostgreSQL, the upgrade rehearsal from the last release, the new database rehearsal, the database changes since the last release, the image build).
- Admin UI CI run 51048289135: webkit and firefox passed; chromium failed one sign-in page test (`sign-in.spec.ts:1432`, `page.goto: net::ERR_ABORTED` on loading the page; 40 of 41 passed, the same test passed on the other two browsers). Nothing here touches the admin console's pages. Its run again was cancelled by the next push; the runs at `87489d9` below passed on all three browsers.

At `87489d9` (this record added): CI run 51050683686 and Admin UI CI run 51050683714, every job passed, chromium included: the pull request's 9 checks.

The results files (`.trx`), the same in all three CI runs (51045715135, 51048289093, 51050683686):

| Job | Tests | Run | Passed | Failed |
|-----|-------|-----|--------|--------|
| PostgreSQL (`postgres-sec-test-results`) | 1790 | 1788 | 1788 | 0 |
| Build and tests, SQLite (`test-results`) | 4550 | 4333 | 4333 | 0 (217 not run: PostgreSQL only) |

Per class, all passed:

| Class | PostgreSQL job | SQLite job |
|-------|----------------|------------|
| `MigrateConnectionGateTests` | 36 | 36 |
| `MigrateConnectionGatePostgresTests` | 5 | not run (needs `DB_HOST`) |
| `DatabaseRolesPostgresTests` | 12 | not run |
| `ListingSearchRefillTests`, the migrate step's four `T11_54_TheMigrateStep_*` | 4 | 4 |

The PostgreSQL test's own output (run 51045715135): `Server: max_connections 300, superuser_reserved_connections 3, reserved_connections 0`, the line above, and `Peak backends of dealoware_migrate during the step: 1`.

The new database rehearsal (PostgreSQL 16 over TLS, `ASPNETCORE_ENVIRONMENT=Production`, the server's default of 100 connections), migrate's log in run 51045715135:

`migrate: connections: usable 97 (max_connections 100 - superuser_reserved_connections 3 - reserved_connections 0), needed 84 (2 copies x (main pool 20 + speed counter 16) + migrate 1 + restore check 1 + margin 10): ok`

## Questions for the owner

Each has a recommended default, which is what is built; nothing changes without the owner's answer.

1. **RDS's own reserve.** Some RDS for PostgreSQL versions also keep connections for `rds_superuser` through an RDS-only setting (`rds.rds_superuser_reserved_connections`). The check subtracts only PostgreSQL's two settings, as asked; the facts given for production say `reserved_connections` is 0. Nothing in this repository shows whether 16.9 on `default.postgres16` holds such a reserve. *Recommended:* leave it; the margin of 10 covers a reserve of 2 or 3, and the first production migrate line shows the three values read. The other choice is to read that setting too, as 0 where absent.
2. **Equal is enough.** The task document says `max_connections` must "exceed" the sum "with a margin". The check passes when usable equals needed, the margin included, so the limit is still exceeded by 10. *Recommended:* keep.
3. **The line's last word.** The pass line ends `: ok` and the refusal `: failed (TOO FEW: ...)`, the migrate step writer's form for every step (the rehearsal script and the tests match it), rather than `: OK`. *Recommended:* keep.
