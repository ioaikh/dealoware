# Listing reads load each collection by its own statement

| Field | Value |
|-------|-------|
| Scope | A fault already on `main`, found while building T11a and confirmed by its review: a listing was read with one joined statement, which returns one row for each combination of a property, a value and a time period. Approved by the owner on 29 November 2026 at 15:25 ET, as its own pull request. |
| Branch | `claude/listing-split-reads` from `main` at `2d726e4` (pull request #101): `276e572`, `d9b993a`, `d8c4dbb`; review fixes `242e98d`; `main` at `ab43db1` (T11b, #102) merged in |
| Date | 2026-11-29 |
| Review | One independent, adversarial reviewer, who did not write the change. It ran the tests on SQLite and on a throwaway PostgreSQL 16, put the old reads back in a scratch copy to prove the new tests fail, measured the refill's read, and re-reviewed the fixes. |
| Result | **Merge.** No blocker. Should-fix 1 and nits 2 to 4 are fixed in `242e98d`; nit 5 is recorded. |

## The fault

For a listing at the validator's limits (50 entities of 50 properties, 20 values, 50 time periods), the joined read returned 2,500 × 20 × 50 = 2,500,000 rows, each repeating the entity's facts and the listing's locations. Measured on PostgreSQL 16: about 55 s and 1.2 GB per read with short text; with long text it did not finish. It was reachable by the owner through every listing call, by any participant through a negotiation start, and by any searcher through the search on `main`. A few such requests at once could use up the connection pool.

## What was built

| Change | Where |
|--------|-------|
| One shared read, `WithContent()`: the listing rows, then each collection by its own statement (a split query), each ordered by key. Five statements for any number of listings. Used by the owner's read, the owner's list and today's search (until T11b replaced it) | `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs` |
| The owner's read and the owner's list run in one repeatable-read transaction on PostgreSQL (reads only, so they cannot fail for a write conflict), unless a transaction is already open; unchanged on SQLite | `ArtifactRepository.cs` |
| The negotiation start checks only that the listing exists (`ExistsAsync`: the same condition the old read had), instead of loading all of it; the answers and the order of checks are unchanged | `IArtifactRepository.cs`, `ArtifactRepository.cs`, `NegotiationEndpoints.cs` |
| The search-text refill reads an entity's properties by their own statement, so property rows no longer repeat the entity's facts (about 1 GB for the largest listing before) | `SearchTextRefill.cs` |
| Tests: the owner's read, list, edit, a negotiation start and a search on a listing at every limit at once, each whole, in key order, in a fixed number of statements, within 30 s; T11-55 edits from the true largest listing, as the T11 specification writes it; the CI PostgreSQL job runs the new class | `tests/Dealoware.Api.Tests/ListingLargestReadTests.cs` (new), `ListingSearchTextTests.cs`, `.github/workflows/ci.yml` |
| T10-21's "fault at the commit" hook fires at the commit of the transaction that made the last write, since the owner's read now commits a transaction of its own first; no assertion changed | `ListingPauseRemoveTests` support |

## What was checked

- **Answers and order.** Every caller's answer is unchanged in content and order: entities, each entity's properties and the values by id, as the joined statement ordered them; the list re-sorted by creation time, as before. Time periods, which had no order, now come by id.
- **The snapshot.** It runs only on PostgreSQL and only when no transaction is open, so no caller gets a nested transaction or a different isolation; no write runs inside it; it is released on an exception or a cancellation. On SQLite, and in search, a read that races an edit can show content from both versions once, under the old version; no write is made from it, since every write checks the version it read.
- **The negotiation start.** On `2d726e4` the loaded listing was used only for its null check; `ExistsAsync` has exactly the old read's condition; the status is still checked by the listing claim, unchanged.
- **The refill.** The version is still read first in the listing's own transaction; an edit that commits between any two of its reads moves the version, so the conditional write matches nothing and mixed content never gets a current mark. T11-54 still proves the order.
- **The tests can fail.** With the old reads put back, both new tests fail (1 statement instead of 5) after almost 2 minutes on SQLite.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| The CI filter and the listing, negotiation, offer, artifact and admin classes (builder) | PostgreSQL 16 in Docker | 1,130 tests: all passed except the known Windows temp-file lock test |
| The full suite (builder) | SQLite | 3,058 passed; 6 failed, none related (the Windows lock, a test that needs a PostgreSQL server, four tests that need `/bin/chmod`) |
| Listing, negotiation, offer, admin, discovery classes (reviewer) | SQLite / PostgreSQL 16 | 2,300 passed / 2,347 passed; the failures are environment-only and fail the same way on `main` |
| The fixes at `242e98d` (re-review) | SQLite / PostgreSQL 16 | 588 passed, 51 skipped / 639 passed, 0 failed |
| After merging `main` (T11b) | SQLite | `ListingLargestRead`, T11-55 and the negotiation classes: 172 passed, 7 skipped, 0 failed |
| CI on `d8c4dbb` | GitHub | the PostgreSQL job: 794 passed, including both new tests, all four T10-21 cases and T11-55 |

## Findings

| # | Severity | Where | Finding | What was done |
|---|----------|-------|---------|---------------|
| 1 | Should fix | `ArtifactRepository.cs` | Today's search still loaded matched listings with the joined statement, the widest door of the fault | Fixed in `242e98d` with `WithContent()`; the largest-listing test searches for it (0.07 s). T11b (#102) has since replaced that search with its own split load |
| 2 | Nit | `SearchTextRefill.cs` | The refill's read repeated each entity's facts on every property row | Fixed: split read |
| 3 | Nit | `NegotiationEndpoints.cs` | The negotiation start loaded the whole listing to check that it exists | Fixed: `ExistsAsync`; a test pins one listing statement |
| 4 | Nit | `ArtifactRepository.cs` | The owner's list could show one mixed read | Fixed: the same snapshot as the owner's read |
| 5 | Nit | `WithContent()` | Time periods now come by id, where they had no order | Recorded |

## Merging `main`

T11b (#102) changed the same file and test. In the merge: `ArtifactRepository.cs` takes T11b's search (its store and split load) and keeps this change's reads; `ListingSearchTextTests.cs` keeps T11b's search step in T11-55 and this change's edit from the true largest listing; the CI filter keeps both sets of classes.

## Reaching production

This change reaches the live engine only through a release, with the owner's OK.
