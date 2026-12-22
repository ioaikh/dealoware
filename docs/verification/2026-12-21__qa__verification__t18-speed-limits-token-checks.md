# T18: speed limits on every endpoint, faster token checks

| Field | Value |
|-------|-------|
| Scope | General Plan step T18, HLS E6.5 and E6.6; the daily start limit (NEG-9); the two T11 limits accepted until T18; the fix of a defect on `main` in revoking a token; keeps T13 to T17 |
| Task document | `docs/specs/2026-12-21__spec__spec__t18-speed-limits-token-checks.md` (one short document for the step, as for T16 and T17) |
| Branch | `claude/t18-speed-limits` from `main` at `3f053f1`, with `main` merged at `ea4deba` (T17); pull request #130; final head `74d6d1c` |
| Source | Rebuilt from the T18 part of the 13 Dec reference (`2e21a4f`), corrected where it falls short of E6.5 and E6.6 (task document 5.1) |
| Reviews | The task document: one independent reviewer, **accept after fixes** (blocking B1: one address flooding the counter row), re-check **accept after fixes** (`3688141`, `94eb58d`). The code: three independent reviewers (security; correctness and concurrency; the specification and its tests) at `7bbff1f`, each **merge after fixes**, none with a blocking finding in the code; fixes up to `ae8830c`; re-checks: security **merge**, correctness and concurrency **merge**, specification and tests **merge after fixes** (the revoke point below and three document sentences); the last fixes in `594e101`, `a5a0ecf` and `74d6d1c` |
| Released | **No.** The release note must check the database's connection limit against the pools (task document 5.4, the release gate), and state the listing count, the largest listing's size and the expected time of the first migrate step's refill |

## The owner's answers (21 Dec 2026)

| Question | Answer |
|----------|--------|
| 1. The numbers | The balanced set: per key 600 calls a minute; per participant 120 changing calls and 30 searches a minute; per address 3,000 calls a minute; sign-up 10 and tokens 30 a minute per address; 100 negotiation starts per participant in any rolling 24 hours; each changeable on the engine settings page |
| 2. What callers see | The README publishes the numbers; a refused call gets 429 with `Retry-After` |
| 3. What is left out | Only `/health`; the admin console is counted per address only |
| 4. T11 limit 1 | A 1 MB cap on a listing and a search page budget (4 MiB or 40,000 stored parts, from the PostgreSQL measurement in 5.5) |
| 5. An edge limit | No WAF rate rule in T18 |
| 6. The limits that stay | All ten accepted |
| 7. Revoking a token that is not the caller's | `POST /auth/revoke` answers 204 for every token ID but revokes only the caller's own |

Two review fixes touch these answers without changing them. The settings page now refuses values below a minimum per limit (60 per key, 300 per address, 10 changing calls, 5 searches, 1 start), so a mistyped value cannot lock every caller and the console out; the defaults the owner chose are unchanged. A token issued before T18 names no key and is refused on the routes that make or change a credential or a callback address; on revoke it is accepted and may revoke only itself, so question 7's answer holds for it too (asking such a token to revoke an API key gets 401, as on rotate).

## The code review (at `7bbff1f`) and its re-checks

Every finding and how it is met is in the task document, 5.6. In short:

- **The CI failure.** Pull request run 50908093136 failed one PostgreSQL test of 1,727 (`AdminPasswordResetTests.TD_ADM_031_SC6_B2_ParallelBadTokenBurst_AtMostTwenty`, 18 of 40 answers where 20 were due). The two missing answers were 500s from the CI test database's connection limit: its log holds ten `FATAL: sorry, too many clients already` at the burst's moment, and the results file holds two admin-host requests failing to open a connection. T18 adds a counter pool to each test host, which raised the test process's connections. Fixed by letting CI's test server take 300 connections (`f480d73`); in production each copy's pools are bounded at 20 + 16. The correctness re-check confirmed the cause from the log and the results file.
- **Security:** an old token could make a new permanent key on rotate (S1); the operator could lock every caller and the console out (S2); five nits.
- **Correctness and concurrency:** the CI failure; eight nits (a deadlock between the clean-up and the counter, `Retry-After` one second over the window, a lagging copy's ended window, the clean-up's age against configured windows, the connection sum, the first migrate step's refill, the refill's log line, a test of two racing first changes).
- **Specification and tests:** the auth limit tests at a window's edge; the before-and-after suite comparison; six nits.
- **Re-check fixes:** revoke accepts a token that names no key, to revoke only itself (question 7); the copy's memory gives a count back only when no counter connection was obtained; the memory's window end never exceeds one window; three document sentences brought in line with the fixes.

## CI

At `74d6d1c`:

- CI run 50958742855: every job passed (build and tests, PostgreSQL, the upgrade rehearsal from the last release, the new database rehearsal, the database changes since the last release, the image build).
- Admin UI CI run 50958742847: chromium, firefox and webkit passed.

The PostgreSQL job's results file: 1740 tests, 1738 run, 1738 passed, 0 failed (the two not run are SQLite-only, as before T18). The SQLite-only class `SpeedMemoryTests` runs in the build and tests job. Per class, all passed:

| Class | Passed |
|-------|--------|
| `SpeedLimitTests` | 9 |
| `SpeedLimitPostgresTests` | 4 |
| `SpeedFloodTests` | 1 |
| `SpeedCounterSqlTests` | 6 |
| `SpeedCleanupTests` | 3 |
| `SpeedAddressTests` | 8 |
| `StartLimitTests` | 3 |
| `StartLimitPostgresTests` | 3 |
| `CallerCheckTests` | 9 |
| `CallerCheckPostgresTests` | 4 |
| `TokenRevokeTests` | 4 |
| `AdminSpeedSettingsTests` | 15 |
| `BodySizeTests` | 2 |
| `ListingSearchPageBudgetTests` | 6 |
| `CallbackSpeedTests` | 3 |
| `ListingSearchRefillTests` | 23 |
| `AdminPasswordResetTests` | 9 |
| `DatabaseRolesPostgresTests` | 12 |
| `DatabaseCheckPostgresTests` | 8 |

Earlier runs: 50908093136 (the burst test, above); 50916799973 on `f51b506` (the new database rehearsal expected the old refill line, fixed in `ae8830c`); 50919518640 on `ae8830c`, green.

## Known limits

See the task document, 5.4 and 5.6: the IPv6 /48 against the /64 address bucket; the deadlock retry without a test; `POST /auth/token` counted against its key in the database only; the three small behaviours recorded unchanged; the release gates for connections and the first migrate step; the Postman collections not reaching any speed limit (after T18, the negotiations collection's `15-Speed-Limits-and-Token-Checks` shows the shared 429 body on the callback add's own hourly limit, and covers the revoke rules and the 413; the counted limits stay out of a run's reach).
