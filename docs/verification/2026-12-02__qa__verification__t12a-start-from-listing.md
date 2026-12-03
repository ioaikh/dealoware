# T12a: starting a negotiation from a listing

| Field | Value |
|-------|-------|
| Scope | T12a of the T12 implementation plan (rules 1 to 9): spec §3 (the call, its body and the refusal table §3.5), §4 (the intents), §5 (the table of pairs), §6 (the owner), §8 (the order of checks and the races), §10 (the migration), §12 (the existing tests); tests T12-01 to T12-18 and T12-20. T12b follows: the README, the Postman collections and their hygiene check (T12-21's Postman part), the upgrade rehearsal (T12-19) and the speed-proof tool (T12-22). |
| Branch | `claude/t12a-start-from-listing` from the T12 documents with `main` merged (`3ca0342`), pull request #113: `c9e6cf9` to `0992371`; review nits fixed with this record |
| Date | 2026-12-02 |
| Review | One independent, adversarial reviewer, who did not write the change: correctness against the spec, concurrency, security and privacy, migration safety, tests and CI. It ran the start classes on SQLite and on a throwaway PostgreSQL 16, compared the flipped tests old against new, read CI's PostgreSQL results, and tried 30 mutations. |
| Result | **Merge.** No blocker and no should-fix. Nits 1, 4 and 5 are fixed with this record; nit 2 is recorded; nit 3 was not part of this change. |

## What was built

| Change | Where |
|--------|-------|
| One list of the 24 intent pairs; the ordered entries and each word's partners are built from it; one normal form (trim, then lower-case in the invariant culture) used by every lookup and by both intents a negotiation stores | `src/Dealoware.Domain/Negotiations/IntentComplement.cs` |
| `Negotiation.StartFromListing`, beside `Create`: own listing, then the intents (only when the listing's intent is in the table), then the times; its refusal as a value with no text | `Negotiation.cs`, `StartRefusal.cs` (new) |
| The two retired body fields typed `JsonElement?` so that any value but JSON `null` reaches row 2 of §3.5 | `CreateNegotiationRequest.cs` |
| The start in the order of §3.5 and §8.1: sign-in; row 2; rows 3 to 6 in one 400; the 404 check; then in one transaction the claim of the listing's row, the read of owner and intent, the owner's state (row 10), the factory (rows 9, 11 and 6) and the live check (row 12); every message a named constant | `NegotiationEndpoints.cs`, `ArtifactRepository.GetOwnerAndIntentAsync`, `NegotiationRepository.FindLiveNegotiationAsync` |
| `PartyBIntent` widened to 256 characters on PostgreSQL; `PartyAIntent` stays 50 | migration `20261130000200_NegotiationOwnerIntentLength`, the entity configuration and the model snapshot |
| CI's PostgreSQL filter gains `NegotiationStart` | `.github/workflows/ci.yml` |
| About 150 existing starts flipped to the new body, the counterparty starting: 90 inline bodies in 15 files and about 60 calls through the T10 helpers; the migration list pins name the new migration | `tests/Dealoware.Api.Tests/` |
| The PoC scenarios guide: a dated T12 note, the new pairs, the rule for an intent not in the table, and S3, S9, S13 and S14 starting from the listing | `docs/product/2026-09-20__product__guide__poc-negotiation-scenarios.md` |
| New test classes, each test carrying its T12 number: `NegotiationStartTableTests`, `…CallTests`, `…RefusalTests`, `…IntentTests`, `…LiveTests`, `…RaceTests`, `…PrivacyTests`, `…MigrationTests`, with the shared `NegotiationStartHelper` | `tests/Dealoware.Api.Tests/` |

## What was checked

- **The order and the wording.** The checks run as listed above; rows 8 and 10 are byte-identical; after a failed claim the listing is read again, so a removal in the meantime gives row 7; every message equals the spec's text, and row 11 names one or two partners in the table's order.
- **An intent not in the table** is never refused for the intents. The whole listing intent is stored, up to 256 characters, in normal form.
- **Concurrency on PostgreSQL (read committed).** There is no unique index. One live negotiation per caller and listing rests on the per-listing row lock that the claim (`UPDATE … SET Version = Version WHERE Active AND not removed`) holds until commit. The start is the only route that inserts negotiations, and it claims first (T12-17 pins the routes). After a claim waits, the live check is a new statement and sees the rival's commit. The owner's edit and the operator's move claim the same row. This is what spec §8 promises. The owner's deactivation is not serialized, as spec §6.2 accepts.
- **Privacy.** No refusal names the owner or any participant; the owner's ID appears only in the 201 (PRD CON-1). The retired-field and body checks run before any database read, so they cannot probe listings. 404 (missing or removed) against 409 (not Active) is kept from T10, as the spec says.
- **The migration.** On PostgreSQL, Up is exactly `ALTER TABLE "Negotiations" ALTER COLUMN "PartyBIntent" TYPE character varying(256);` and Down the same back to 50; both do nothing on SQLite; no raw SQL; the baseline is untouched; the SQLite model has no pending change. Migrate, Down and Up ran on the reviewer's PostgreSQL. The release-migration check against `release-8` (38 of 38) and CI's upgrade rehearsal pass.
- **The flipped tests.** Old against new for `NegotiationEndpointTests`, `IdentitySealTests`, `PocNegotiationScenarioTests`, the inbound connector tests, the admin delete and edit races, `ListingPauseRemoveTests` (rule 5, further participants), `ListingLargestReadTests` (rule 8) and the T10 helpers: party letters swap only with the roles, no assertion was dropped, and every setup start now asserts 201.
- **CI's filter.** `NegotiationStart` matches no older test; T12a adds no name containing `secr` (the filter's `SecR` is case-insensitive).

## Mutations

30 tried, in a separate working copy; 29 caught. Among them: the own-listing check, the live check, the owner's state or the claim dropped; the checks reordered (intents before own listing, live check before the owner's state, the owner's state after the factory, the 404 check before the body checks); the retired fields accepted, accepted as an empty string, or refused only as strings; the intent check skipped, or intents not in the table refused; either intent stored raw or untrimmed; the length checked before trimming; U+0000 checked only at the start; the live check on party A only, or ignoring removal, status or end time, or naming the newest; partners reversed in the message; row 6 dropped; `lease in` dropped from the table; owner and intent read before the claim, or the live check only before the claim (both caught on PostgreSQL; the first survives on SQLite, where there is no row lock, as expected).

Survived: an extra live check before the claim, with the one after it kept. It is redundant, not a defect; the order change it causes is caught on SQLite by T12-15.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| The whole suite (builder) | SQLite | 3,519 passed, 127 skipped, 5 failed: the known Windows-only ones (the temp-file lock test and the 4 Postman bash tests) |
| CI's PostgreSQL filter (builder) | PostgreSQL 16 | 1,325 passed, 2 skipped (SQLite only), 1 failed (the same Windows temp-file lock test); the 11 flipped classes outside the filter, 263 of 263 |
| `NegotiationStart` (reviewer) | SQLite / PostgreSQL 16 | 165 passed, 7 skipped (PostgreSQL only) / 172 passed, 0 skipped |
| CI on `0992371` | GitHub | all nine checks passed; the PostgreSQL job 1,326 passed, 2 not run (SQLite only), every `NegotiationStart` test among them |
| After the nit fixes: `NegotiationStart`, `NegotiationEndpointTests`, `PocNegotiation` | SQLite | 253 passed, 7 skipped |

## Findings

| # | Severity | Finding | What was done |
|---|----------|---------|---------------|
| 1 | Nit | `IntentComplement.GetPairs()` returned the private array, which a caller could cast back and change | Fixed: it returns `Array.AsReadOnly(PairList)`. `GetPairs` and `IsInTable` are public for the tests; spec §5.2 does not list them |
| 2 | Nit | A T10 theory in `ListingStartTests.cs` (lines 37–49) had the owner start on non-Active listings; started by the buyer it now repeats the theory at lines 55–66 | Recorded. The owner on a Paused listing is covered by T12-06; the owner on Held, Reserved and Completed listings is no longer tested, which is harmless: on a listing that is not Active the owner gets row 8, as anyone does, before the own-listing check |
| 3 | Nit | A change to `AdminEditApiTests.cs` (the end date) lies outside spec §12 | Not part of T12a: it is #111, already on `main`; the branch's file equals `main`'s |
| 4 | Nit | A body naming a retired field twice (`"counterpartyIntent":"sell","counterpartyIntent":null`) passes row 2, as the last key wins | Harmless, as the value is never read; said so in `CreateNegotiationRequest`'s comment |
| 5 | Nit | `Negotiation.Create` normalised its intents inline rather than by the one normal-form function | Fixed: it calls `IntentComplement.Normalize` |
| 6 | Information | A lone UTF-16 surrogate in `callerIntent` is accepted and stored as U+FFFD on PostgreSQL, with no 500 | Consistent with "any text" (spec §4.3) and decision 86: the field checks come with T61 |

## Departures from the plan, recorded

1. No Designer file for the migration: the repository's migrations have none but the baseline's, and the migration ran on PostgreSQL.
2. The engine change came before the new tests, because about 150 existing starts break between the two.
3. A local PostgreSQL in Docker was used for the runs, beside CI's.
4. The inbound connector tests read the counterparty through the owner, who is now the counterparty, to keep each test's point.
5. The admin delete test of a deleted participant compares a deleted owner with an unknown owner, set through a database update.
6. T12-07 deactivates and removes the owner through direct database updates; the real admin delete of an owner is covered in `AdminDeleteApiTests.Engine`.
7. T12-14 uses the real admin console edit (session, anti-forgery, If-Match).
8. Each race also has a placement where the other write lands before the start's transaction, which runs on both databases.
9. Test method names were kept, except the renamed own-listing test; `S3_1_SellerCreatesNegotiation_Returns201Open` keeps its name, as `tests/ScenarioMap.md` and the QA guide name it.
10. T12-02 also covers an empty `counterpartyIntent`, and one field null with the other set.
