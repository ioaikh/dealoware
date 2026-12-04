# T13c: the README and the Postman collection for the agreed state

| Field | Value |
|-------|-------|
| Scope | T13c of the T13 implementation plan (`docs/plans/2026-12-03__devplan__plan__t13-agreed-state.md` §5): spec §16.3 (the README's and the Postman collection's rows) and T13-38 (its Postman part). T13a and T13b built the engine; this piece changes no engine code. |
| Branch | `claude/t13c-deal-callers` from `main` at `6303ee4` (T13b's merge), pull request #122 |
| Date | 2026-12-03 |
| Review | One independent, adversarial reviewer: **merge after fixes** at `6c058a8` (one should-fix, five nits), all fixed in the commit that adds this section. Section "The review" |

## What was built

| Change | Where |
|--------|-------|
| T13-38: the collection's `02-Artifact / Create Sell Artifact (Seller)` is a `POST {{baseUrl}}/artifacts` whose raw body, read as JSON, has `intent` `sell` and `kind` `repeatable` | `tests/Dealoware.Api.Tests/PostmanCollectionHygieneTests.cs` (`T13_38_TheNegotiationsCollection_CreatesTheSellListingRepeatable`) |
| The sell listing is created `"kind": "repeatable"`, and its test asserts `kind` `repeatable` and `status` `Active`, so the folders after the deal start on it again | The collection, `02-Artifact` |
| `Seller Accepts Counter`'s description says the negotiation becomes Agreed. `View Final Negotiation State` asserts `status` `Agreed`, the Accepted offer, and no Open offer | `06-Accept-or-Decline` |
| `Decline setup: Close the Deal Negotiation` becomes `Close the Agreed Negotiation → 409`: 409 and `error` equal to spec §12 row 4 word for word. The buyer then starts the next negotiation on the same listing without a close: an Agreed negotiation is not live | `06-Accept-or-Decline` |
| A new folder, `12-Single-Item-Deal`, 13 requests: the seller lists a `single` item; a second buyer registers; both buyers start on it; the seller offers it to each; the first buyer accepts (200, Accepted); the listing is `Reserved`; the deal's negotiation `Agreed`; the second buyer's `Paused`, its offer still `Open`; the second buyer's accept of that offer 409 with row 3 word for word; the seller completes (200, `Completed`, `ETag` equal to the quoted `version`); the second buyer's negotiation `Closed`, its offer `Cancelled` | The collection |
| Five new variables, all empty in the file: `secondBuyerApiKey` and `secondBuyerSub`, which the hygiene matcher counts as secrets, and `singleListing`, `secondBuyerNegotiation` and `frozenOffer`, which it does not (departure 1) | The collection's `variable` |
| The collection's description: a section "The agreed state (T13)" with the endpoint blobs on `main` at T13b's merge, the accept, `kind`, the single item, complete and reopen, closing after a deal; the start paragraph says each negotiation is ended "by a deal or a close"; the folder list ends with `12-Single-Item-Deal` | The collection's `info.description` |
| Key concepts: the deal and the two kinds. A table of the five negotiation statuses (Open, Paused, Agreed, Closed, Expired), with what a party can do in each; how a Paused negotiation ends (complete, reopen, the pause limit, its end time); the five listing statuses | `README.md`, "Negotiation API" |
| Create Artifact: the answer's `status` and `kind`; `kind` is `single` (the default) or `repeatable`, any letter case, anything else 400 | `README.md`, "Artifact API" |
| Place, decline and counter: 409 also when Paused or Agreed | `README.md` |
| Accept: 200 with the counterparty's contact fields, as built; the negotiation Agreed; on a single item the listing Reserved and the other live negotiations Paused, the owner a party and the listing Active or Paused required; on a repeatable one nothing else; a table of its 409 refusals with each message as the code has it; two accepts on one single item at once (departure 2) | `README.md`, "Accept Offer (D8)" |
| Close: a Paused negotiation can be closed, its frozen offers cancelled; **closing after a deal is refused** with row 4; a Closed and an Expired negotiation's messages | `README.md`, "Close Negotiation (D9)" |
| Expiry: Open or Paused; an Agreed negotiation never expires; the message | `README.md`, "Negotiation Expiration (D10)" |
| A new section "Complete or Reopen a Reserved Listing (T13)": both calls with examples, what each does to the listing, the Paused negotiations and their offers, the Agreed negotiation; rows 7 and 8; 401, 404, the engine's 409 | `README.md` |
| The walk-through: the listing left `single`; after the accept the negotiation `Agreed`, the listing `Reserved`; step 9 completes it | `README.md`, "Exercise Full Negotiation Flow" |
| The folder order ends `→ 12-Single-Item-Deal`, with what the repeatable listing and the new folder are for | `README.md`, "Quick Postman Setup" |
| The 409 list: a Reserved listing's start, Paused and Agreed negotiations, the accept's refusals, complete and reopen of a listing not Reserved, a lost race with the engine's message | `README.md`, "Negotiation Error Responses" |

## Tests written first

`T13_38_TheNegotiationsCollection_CreatesTheSellListingRepeatable` was committed alone (`604d17b`) and run on the unchanged collection: it failed with "the sell listing's create body must send kind". The class ran 13: 8 passed, 5 failed (T13-38 and the 4 tests of this machine that need `/bin/chmod`). After the collection's change (`89b6532`): 9 passed, the same 4 failed.

## How the collection and the README were checked against the code

- **The collection, run.** newman 6 against the engine of this branch (Development, SQLite, a new database, `http://localhost:5399`), every folder in order: **60 requests, 118 assertions, 0 failed**. The collection as it was on `main`, against the same engine: 47 requests, 21 of 98 assertions failed, starting at `Decline setup: Close the Deal Negotiation` (409, row 4) and following from it.
- **The collection, read.** Each request's route, method, header, body and expected status was read against `ArtifactEndpoints.cs`, `NegotiationEndpoints.cs` and `OfferEndpoints.cs`, folder by folder in order. The two messages it asserts are the constants `OfferEndpoints.PausedRefusal` and `OfferEndpoints.AgreedRefusal`, copied, and the run proves them equal. The fields it reads (`status`, `kind`, `version`, `offers[].id`, `offers[].status`, `partyAParticipantId`, `includesContactEmail`, `error`) are those of `ArtifactResponse`, `NegotiationResponse`, `OfferResponse` and `AcceptOfferResponse`.
- **The README's walk-through, run.** Its bash block, unchanged but for the port, against the same engine: the accept answers `Accepted` with the contact fields; the negotiation reads `Agreed`; the listing `Reserved`; the complete answers `Completed`.
- **The README's other statements, run.** A script against the same engine checked 31 of them, all as written: `kind` refused when it is neither word, read in any letter case, `single` when left out; rows 7 and 8 on an Active listing, word for word; the accept on a single item (Reserved, the other negotiation Paused with its offer Open); place, accept, decline and counter in a Paused negotiation, each row 3; a start on a Reserved listing 409 `This listing is not taking new negotiations.`; place in an Agreed negotiation, row 4; reopen (200, `Active`, the `ETag`; the Paused negotiation Open with its offer Open; the Agreed one Agreed; a new start 201; a second deal reserving it again); a party's close of a Paused negotiation; on a repeatable listing the accept leaving the listing Active and the other negotiation Open, and the same buyer starting again; close of an Agreed negotiation, row 4; `Negotiation has expired` for a close of a lapsed and of an Expired negotiation and a place on an Expired one; `Cannot close negotiation in status Closed`; `Negotiation is Closed, cannot accept offer`.
- **Read only, not run:** row 6 (a Held or Completed listing, or an owner who is not a party, needs the operator's console), the engine's 409 of a lost race, the pause limit, and the race of two accepts. Each was read in `OfferEndpoints.AcceptOffer`, `LostRaceAnswerAsync`, `EngineWriteConflictMiddleware.Message`, `ArtifactEndpoints.ReservedMoveAsync` and T13a's and T13b's records.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| `PostmanCollectionHygieneTests`, first (`604d17b`) | SQLite | 13: 8 passed, 5 failed (T13-38; the 4 `/bin/chmod` tests) |
| `PostmanCollectionHygieneTests`, after the collection (`89b6532`) | SQLite | 13: 9 passed, 4 failed (the 4 `/bin/chmod` tests) |
| The whole suite (`88705af`) | SQLite | 3,886: 3,700 passed, 180 skipped (PostgreSQL only), 6 failed, all of this machine, failing the same way without this change: the 4 `/bin/chmod` tests, `AdminTotpTests.SecSc6_NewServiceInstanceKeepsFactorLock`, `AdminAuditPostgresAppendOnlyTests` (needs `DB_HOST`) |
| newman, the collection of this branch | SQLite, Development | 60 requests, 118 assertions, 0 failed |
| newman, the collection on `main` | SQLite, Development | 47 requests, 21 of 98 assertions failed |
| CI on the pull request, head `88705af` (run 47263804216) | GitHub | Build & Test, SQLite (`test-results.trx`): 3,883: 3,703 passed, 180 skipped (PostgreSQL only), 0 failed, T13-38 and the 4 newman-script tests among the passed. PostgreSQL Sec Tests (`postgres-sec-results.trx`): 1,553: 1,551 passed, 2 skipped, 0 failed (T13c adds no PostgreSQL test). The other checks pass; the record's commit runs them again |

## The review

One independent, adversarial reviewer, who did not write the change, read the whole diff and checked every route, status code, refusal message, field and status value against the code at `6303ee4`. It reproduced the collection's run (newman 6, a Development build on SQLite with a fresh database outside the repository): **60 requests, 118 assertions, 0 failed**, the same figure. It then sent the README's claims to the same engine: every answer matched, rows 3, 4, 7 and 8 word for word. It found no wrong route, status code or field name; T13-38 fails if the sell listing is not repeatable (missing `kind`, `single`, or the request renamed, duplicated or moved); nothing private is added; the three endpoint blob hashes in the collection's description equal those at `6303ee4`. It accepted all five departures (on the second buyer's variables: no filled value is committed, and the key and sub stay secret slots, which is stricter than the plan's literal sentence).

| # | Severity | Finding | How it was closed |
|---|----------|---------|-------------------|
| 1 | Should fix | The README's Identity Seal section still said the accept returns state only, and that every Offer response has `identitySealed: true`, against the accept text this pull request adds (the accept answers `false` with the counterparty's contact) | The section now says Decline, Counter and Close return state only, and the accept returns the counterparty's contact (`counterpartyContactEmail`, `counterpartyDisplayName`, `includesContactEmail`) with `identitySealed: false` |
| 2 | Nit | "anything else is refused with 400" was wrong for a blank `kind`, which is taken as left out | "a blank `kind` is the same as leaving it out" |
| 3 | Nit | The accept on a single item: a lapsed live negotiation becomes Expired, not Paused | "(or `Expired`, if it is past its `endsAt`)" |
| 4 | Nit | The walk-through's buyer has a display name only, so the accept's contact email is `null` | "the buyer's display name, and contact email if any" |
| 5 | Nit | The collection's description: the pause limit's boundary ("paused for the limit or longer") and complete's lapsed negotiations (Expired) | Both corrected, as the README has them |
| 6 | Nit | The scenarios guide's folder list did not name `12-Single-Item-Deal` | Added. The QA guide has no folder list (it says to run the folders in order), so it needs no change |

## Departures, recorded

1. **The second buyer's variables.** The plan says the second buyer "uses a variable that the hygiene test does not count as a secret, empty in the file, as the keys are". Read here as: the folder's own handles that the matcher does not count as secrets (`singleListing`, `secondBuyerNegotiation`, `frozenOffer`, none ending in `Id` or `Sub`) are empty in the file like the keys. The second buyer's key and subject are `secondBuyerApiKey` and `secondBuyerSub`, which the matcher does count, also empty. The hygiene test passes; no check of the non-secret variables was added, as the plan allows T13c one new check.
2. **The README describes what is built where the spec differs.** Of T13a's two spec errata, T13-11's is in the README: of two accepts on one single item at once, the loser gets row 5, or row 3 when its negotiation was already Paused when it was read. The other, the owner's removal racing an accept, is not in the README, which does not describe the removal.
3. **The accept's contact line.** The README's accept said "NO contact/PII in response". The accept answers with the counterparty's contact (`counterpartyContactEmail`, `counterpartyDisplayName`, `includesContactEmail`), as the collection already asserted; the line is corrected, because the accept's block was being rewritten and every field it names must match the code.
4. **`12-Single-Item-Deal` comes after `11-Optional-Rotate-and-Revoke`.** Folder 11 changes only its own participant's keys, so the seller's and the buyer's keys still work. The new folder reuses `negotiationId` and `offerId` for the first buyer's deal, as the other folders do.
5. **The run used port 5399 and a database file outside the repository**, so no other engine and no repository file was touched; `newman` was installed outside the repository, not by `scripts/run-newman.sh`, which would add it to the repository's `node_modules`.

## Not done

- An older line of the README, the collection's description and `scripts/run-newman.sh` name a person as the one who approves a live run. Older than this piece and outside its rows; not changed.
- T13's closing pull request (the plan's §7), with T13a's spec errata.
