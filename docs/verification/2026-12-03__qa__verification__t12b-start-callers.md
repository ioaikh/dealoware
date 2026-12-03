# T12b: the callers outside the engine's code start from the listing

| Field | Value |
|-------|-------|
| Scope | T12b of the T12 implementation plan, section 4: spec §11.3 (the README and the Postman collections), §11.4 (the upgrade rehearsal), §11.5 (the speed-proof tool); tests T12-19, T12-21 (its Postman part) and T12-22 |
| Branch | `claude/t12b-start-callers` from `main` at `00e2399` (T12a's merge), pull request #115: `1c93f35`, `c8bc382`, `e2b4c86`, `7866436` |
| Date | 2026-12-03 |
| Review | One independent, adversarial reviewer, who did not write the change. It followed the plan's review list, ran the touched tests on SQLite and on a throwaway PostgreSQL 16, ran both Postman collections with newman against the T12 engine, drove the rehearsal script against a mock engine in 17 scenarios, read both CI rehearsal logs, and tried 15 mutations. |
| Result | **Merge.** No code change needed. One CI check had failed on a flake and is re-run before merging; four nits are recorded. |

## What was built

| Change | Where |
|--------|-------|
| The start example, the expiry example and the walk-through have the buyer start with the new body (`artifactId`, `callerIntent`); a paragraph says what was retired and what to send. Statements T12a made wrong are corrected: the key concepts, the size of the intent table (44 words in 24 pairs), the error list, the example's intents | `README.md` |
| Every start is sent by the buyer with `{{buyerApiKey}}` and the new body, and asserts that the buyer is party A and the seller party B. The non-pairing case sends `sell` on a `sell` listing and expects 400 with the exact message. Before four second starts on the same listing the seller closes the previous negotiation, as one negotiation per caller and listing may be live. 10-Other-Intents creates a `provide` listing and a `rent out` listing of its own and starts on them with `consume` and `rent` | `postman/Dealoware-PoC-Negotiations.postman_collection.json` |
| The buyer starts with the new body; the counterparty read is the seller's | `postman/Dealoware-Inbound-Connectors.postman_collection.json` |
| T12-21: no request body in `postman/`, at any folder depth, in any body mode and any letter case, names `counterpartyParticipantId` or `counterpartyIntent`; a mutated collection proves the scan; descriptions are not flagged | `tests/Dealoware.Api.Tests/PostmanCollectionHygieneTests.cs` |
| T12-19: `start()` sends the new body as the buyer and falls back to the old body, as the buyer naming the seller, only on HTTP 400 whose JSON `errors` holds exactly `Counterparty participant not found or inactive` under `CounterpartyParticipantId`; seed and write use it; `sellerSub` is in the state file; one printed line per start names the body; a failed call reports its status and the answer's text with `dlw_` keys and `eyJ` tokens masked and the raw text kept non-enumerable; a comment marks the fallback for removal after T12's release tag | `scripts/upgrade-rehearsal/records.mjs` |
| T12-22: participant rows for the sampled owners (Sub = the owner ID, Id = the GUID inside it, active; owners with a row left alone); the caller's intent is the first partner from `IntentComplement.PartnersOf`, else `buy`; the start sends only the new body; any answer that is not 201 throws a `ProofException` naming the listing and the status; the listing at the caps uses the same start | `tools/Dealoware.SearchProof/WriteTimer.cs`, `tests/Dealoware.Api.Tests/ListingSearchProofToolTests.cs` |

## What was checked

- **The fallback fires only on the old release's exact refusal.** Release 8 answers the new body with exactly that message under `CounterpartyParticipantId`; the T12 engine never sends it. Against a mock engine it fell back on the exact 400, on a lower-case key and with other messages beside it; it did not fall back on the message under another key, with a full stop added, with 409, only in `detail`, as a string rather than a list, in another letter case, or as plain text. A refusal of the old-body request stops the run.
- **The parties are the same on both paths:** the buyer calls and the seller is the other party, with `buy` and `sell`, so the before-and-after reads compare equal.
- **No key or token reaches the output.** None of 17 mock scenarios printed one, including a key echoed by a 401 from `/auth/token`; Node's printing of an uncaught error shows only the status. The only key-like strings in the CI logs are existing test fixtures.
- **The tool cannot lose a negotiation silently:** anything but 201 throws, 200 included.
- **The README and Postman bodies** match spec §3.2, and each scenario's intents pair under the 24-pair table. The added close requests each come after their scenario's last check, so no scenario's point changes.
- **Nothing private** was added.

## Tests run

| Run | Where | Result |
|-----|-------|--------|
| The whole solution (builder) | SQLite | 3,558 passed, 136 skipped, 6 failed: the 4 Windows-only Postman bash tests, the Windows temp-file lock test, and `SecR2_AdminAuditPostgres…`, which needs PostgreSQL by design |
| Touched classes (builder) | PostgreSQL 16 | `ListingSearchProofToolTests` 37 of 37, `T11_47` with the owner-row check among them |
| Hygiene and proof-tool filters (reviewer) | SQLite / PostgreSQL 16 | 44 passed, 1 skipped, 4 failed (the Windows-only newman tests); all 9 T12 tests pass / `T11_47` 1 of 1 |
| newman against the T12 engine (builder and reviewer) | SQLite | PoC: 47 requests, 94 of 94 assertions; inbound connectors: 33 of 33. The old collections against the same engine failed 30 of 58 and 26 of 32 |
| The speed-proof tool end to end (builder) | 5,000 listings | 140 owner rows written; 200 of 200 negotiations started; every intent paired as spec §11.5 says |
| T12-19, the fallback path | CI on the pull request (run 47032982671), previous release `release-8` | `start: old body (previous release without T12)` twice, then pass |
| T12-19, the new-body path | CI's manual run with `previous_ref` = `00e239989435d5a07226e0a2364badddbe01b11e` (run 47032992779) | `start: new body` twice, then pass |

## Mutations

Caught: any 2xx accepted as a start; the last partner chosen; `counterpartyIntent` sent again; an owner row with a random `Id` (on PostgreSQL); the hygiene scan's raw, upper and mixed case, form, GraphQL and three-folders-deep cases. Correctly not flagged: a retired field named in a description or in a saved example.

Not caught by the repository's tests, see findings 2 to 4: the fallback without its status check, or on any refusal (caught only by the reviewer's mock); the raw text made enumerable (likewise); the owner-row call removed from the timed path; a retired field written as a JSON unicode escape, in a collection variable, or sent from a script.

## Findings

| # | Severity | Finding | What was done |
|---|----------|---------|---------------|
| 1 | Should fix | The Firefox admin UI check failed on the pull request (`delete.spec.ts:800`, "Execution context was destroyed … navigation"); T12b changes no admin file, and the failure is the known navigation-race flake | Re-run with this record's commit; merged only when all checks pass |
| 2 | Nit | The fallback's condition and the masking have no test in the repository; two mutations of the condition pass both CI rehearsals | Recorded: checked with the reviewer's mock in 17 scenarios. The fallback is removed in the first pull request after T12's release tag |
| 3 | Nit | The hygiene test reads the raw body text, so a JSON unicode escape, a collection variable or a script's `pm.sendRequest` would pass | Recorded; all three are contrived |
| 4 | Nit | Removing the owner-row call from `WriteTimer.TimeAsync` passes every test | Recorded: a real run then fails loudly (409, then a `ProofException` naming the status), so nothing is lost silently |
| 5 | Nit | The token mask covers three-part signed tokens only | Recorded: the engine issues only three-part tokens |

## Departures from the plan, recorded

1. Four close requests were added to the PoC collection: without them the second start on a listing gets 409 under T12a's one-live-negotiation rule.
2. 10-Other-Intents creates its own `provide` and `rent out` listings, so that its starts pair with their listing's intent.
3. The README is corrected beyond the three places the plan names, where it contradicted T12a.
4. The rehearsal's fallback needs the exact JSON 400 that release 8 sends, stricter than "its body holds the message".
5. The proof tool's error names the status, not the answer's body, because a `ProofException` message must hold nothing private.
6. A throwaway PostgreSQL 16 in Docker was used beside CI (the plan's rule 8 says none), for the touched PostgreSQL test and the end-to-end checks; the speed-proof container was not touched and `proof.sh` was not run.
7. Kept as they are: the PoC collection's header still names older endpoint blobs (only the new `NegotiationEndpoints.cs` blob is added in its T12 section), and the PoC scenarios guide's T12a note still says "The Postman collection follows in T12b", a dated note that stays true.
