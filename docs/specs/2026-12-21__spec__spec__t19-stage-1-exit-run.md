# T19 — Task document: the Stage 1 exit run

| Field | Value |
|-------|-------|
| Step | T19 of the General Plan, version 13 (Stage 1) |
| Implements | High Level Specification, version 14, items **X10** (the scripted run of Stage 1, and the requirements it checks again) and **S7** (identity before accept, tested on every channel that exists in Stage 1), and nothing else |
| General Plan row | General Plan, version 13, row T19. The owner sees the result |
| Depends on | T10 to T18. On `main` (`c3fd9cc`): T10 to T18, T17 merged as pull request #128 and T18 as pull request #130. The run must live within T18's limits (2.6); the build re-checked them on `c3fd9cc` (5.4) |
| Form | One short document in place of the architecture step, the specification and the plan, as for T14 to T18 |
| Source | The General Plan's Stage 1 exit test; the local test `Stage1ExitRun` of the 13 December build (commit `2e21a4f`), which passed locally on 13 December and was never run live, checked against `main` as it is now (section 5.1) |
| Status | Written 21 December 2026. Reviewed independently on 21 December 2026 against `main` and T18's branch, corrected, and re-checked the same day (section 5.2). The owner answered all five questions on 21 December 2026 (section 5.3). Built on branch `claude/t19-exit-run` on 21 December 2026 (US Eastern time, as the commits), merged with `main` at `c3fd9cc`: the tool in `tools/Dealoware.ExitRun` and the offline tests T19-01 to T19-05; what the build added to or changed in this document is listed in 5.4. The live run waits for the receiver's release, T17's release B, T18's release and the owner's OK for the run (2.9) |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 14. **The 13 Dec test** is `tests/Dealoware.Api.Tests/Stage1ExitRun.cs` at commit `2e21a4f`. **The run** is one execution of the exit-run tool against the live engine. **The tool** is the program that performs the run (2.1). **The receiver** is the HTTPS address that takes the engine's callback messages during the run (2.3). **Run ID** is a random 8-character hex value made at the start of each run. **Seller**, **buyer** and **second buyer** are the run's three test participants (2.2, question 2). **Sub** is a participant's public ID (`participant:{uuid}`). **Key** is a participant's API key. **Request key** is T16's `Idempotency-Key`.

## 1. Scope

| Item | In short | Section |
|------|----------|---------|
| The Stage 1 exit test (General Plan, Stage 1) | A script with no hand step runs on the live system: a seller lists; a buyer finds the listing by search and starts a negotiation without being given the owner's ID; offer, counter, accept; both read the other's contact; a callback address receives the signed deal; a second negotiation on the same listing is paused, then closed when the owner completes the listing | 2.4, 2.5 |
| X10 | The run is the stage's exit test, and it checks again LST-1, NEG-3, NEG-4, NEG-6, CON-6, AST-1, AST-14 and DSC-7 (PRD requirement IDs) | 2.5 |
| S7 | No answer, event, cached copy or other channel shows a counterparty's identity or contact details before accept; text users write is checked for contact details; each stage's exit run tests every one of these channels | 2.5, 2.7 |
| The General Plan's Stage 1 note | The verified-email rule of E3.1 is switched on only in T20, so the run uses test participants, and the deal carries the contact email as T14 releases it, without a verified mark | 2.2 |

## 2. What is built

### 2.1 The tool

- **What it is.** A .NET 10 console program, `tools/Dealoware.ExitRun`, beside `tools/Dealoware.SearchProof`. It is a client of the public API only: it sends HTTP requests to the engine and reads what the receiver kept. It makes no database call and no AWS call, and it holds no engine code: it parses the JSON answers itself, so a change in an answer's shape fails the run rather than being hidden by a shared type.
- **Each participant is its own actor.** The tool holds one object per participant, with that participant's key and only what that participant's own answers returned. The buyer's steps use only the buyer's answers: the buyer gets the listing's ID from its own search, never from the seller's answer, and never sees the seller's sub before the start answers it. Only the checker, after a step, compares across actors, and only the checker makes the cross-actor probes: another participant's strategy and listing read with the buyer's or the second buyer's key (C05, C11).
- **Arguments.** `--engine <base URL>`, `--expect-version <short hash>`, `--receiver <base URL>`, `--owner-ok "<where and when the owner gave the OK>"`, `--record <folder>`. The receiver's write and read secrets come from environment variables, `DEALOWARE_EXIT_RUN_WRITE_SECRET` and `DEALOWARE_EXIT_RUN_READ_SECRET`, never from arguments or files in the repository. The exit code is 0 when every check passed, 1 when the run failed or was stopped (its record says where), and 2 when the tool refused to start and sent nothing (the arguments, the secrets, the guard, or a record folder it may not or cannot use). An unknown argument is refused without being repeated in the output.
- **The live guard.** For any engine address that is not a local one, the tool refuses to start without `--owner-ok`, and stops before its first write if `GET /health/ready` does not answer 200 with `version` equal to `--expect-version`. A local engine that answers a released version (a short commit hash) needs `--owner-ok` too. It refuses a receiver at the engine's own host or under `dealoware.com`, and a `--record` folder inside a git work tree (the record names live IDs; the repository is public). It reads `GET /health/ready` again after step 15, so a release that replaced the engine during the run fails C01. It never follows a redirect and uses no proxy. Its time limit for one request is 30 seconds, and an answer larger than 2 MB fails the step.
- **Stopping (Ctrl+C).** The first Ctrl+C stops the steps where they are; clean-up (step 17) then runs without the cancel, so no working key or proved address is left behind, and only its minute's wait before the last reads is cut short. The record ends `stopped`, with exit code 1. A second Ctrl+C ends the process at once; the record, written as the run goes, still names every ID made.
- **What it prints and records** (2.8): never a key, a token, a challenge code, a receiver secret or the receiver's full address.

### 2.2 The test participants

- **Made through the open sign-up** (`POST /auth/register`), as the admin console's first test set was made on the live engine. Open sign-up stays on until T20. Question 3 asks how they are kept or removed afterwards.
- **Three of them** (question 2): the seller, the buyer, and a second buyer for the second negotiation.
- **Marked as test.** Display name `TEST exit run {run ID} seller` (and `buyer`, `second buyer`). Every free-text field of the listing, the offer terms and the strategy starts with `TEST`.
- **Emails.** Set by `PATCH /profile`: contact email `{role}-{run ID}@example.com` and login email `{role}-login-{run ID}@example.com`, where `{role}` is `seller`, `buyer` or `buyer2`. No one of the six addresses contains another, so a search of an answer for one never finds another. All are reserved example addresses that reach no one. The login email is set only so the run can check it never appears anywhere.
- **The search word.** The listing's entity name is `TEST {word}`, where `{word}` is `zq` followed by 10 random lower-case letters, made once per run. It matches no real listing, so the buyer's search for it returns the run's listing only.
- **No verified mark.** The verified-email mark and E3.1's refusal come in T20 (General Plan, Stage 1 note). The deal carries the contact emails as T14 releases them.

### 2.3 The receiver

The live engine delivers only to an `https` address on port 443, with a host name of at least two labels, a valid certificate, and addresses outside the refused ranges (T17, 2.10). Names under `dealoware.com`, and the addresses Dealoware's own names resolve to, are refused, so the receiver cannot sit behind the engine's own host names or load balancer. The caller must read each challenge code at the receiver and send it back (T17, owner's decision 4).

The receiver therefore has to: accept a `POST` on a secret path and answer 2xx within 5 seconds (a slower answer counts as a strike, T17 2.5); keep each request's exact body bytes, its `Dealoware-Message-Id`, `Dealoware-Key-Id` and `Dealoware-Signature` headers, the path it came to and the time it arrived; give these back only to a caller holding a read secret; keep nothing longer than 7 days; and refuse bodies over 64 KB.

Question 1 asks where it runs. The recommended answer is a small receiver in AWS, in a stack of its own, apart from the engine's, with its own release under the owner's OK. The receiver's code and its offline tests are kept in the private infrastructure repository, beside the release scripts. The rest of this document holds for any of the options.

Each participant gets its own address on the receiver: `{receiver}/in/{write secret}/{run ID}/{role}`. A message that arrives at another participant's address fails the run.

**The receiver's interface, as the tool uses it.** The receiver is built in the private infrastructure repository, with its runbook; this is the part the tool relies on. `{receiver}` is the receiver's base address, `https`, without a final `/`; `{role}` is `seller`, `buyer` or `buyer2`; `{run ID}` is the run's 8 lower-case hex characters. The receiver's two secrets are made by its stack, 48 letters and digits each; the tool takes any of 16 to 200 letters, digits, `-` or `_`, and refuses two equal ones.

- **Write.** `POST {receiver}/in/{write secret}/{run ID}/{role}`, from the engine. The receiver keeps the exact body bytes, the three `Dealoware-` headers above (one that did not come is kept as `null`), the run ID, the role and the arrival time, and answers 200. A wrong write secret, or a run ID or role of the wrong form, answers 404 `{"error":"not_found"}` and keeps nothing; a body over 65,536 bytes answers 413 `{"error":"too_large","limit":65536}` and keeps nothing. Each arrival is its own item: the engine's resend after a time-out comes back as another item with the same `Dealoware-Message-Id`, and the tool counts messages by that header (C13, C19).
- **Read.** `GET {receiver}/out/{run ID}?limit=50`, then `GET {receiver}/out/{run ID}?limit=50&after={next}` for each further page, with the header `Authorization: Bearer {read secret}`. `since` is an arrival time in milliseconds since 1970-01-01 UTC (1 to 13 digits): the answer holds what arrived at or after it. The tool leaves `since` out (the receiver's default, 0): the run ID is new for every run, so all of the run's messages are wanted, whatever this machine's clock says. `after` is the `next` of the page before; when it is given, `since` is not used. `limit` is 1 to 50. Each page is 200 with `Content-Type: application/json`:

  ```json
  {"runId":"1a2b3c4d","messages":[{"id":"1766318400000-0123456789abcdef","role":"seller","receivedAt":"2026-12-21T12:00:00.000Z","receivedAtMs":1766318400000,"headers":{"Dealoware-Message-Id":"…","Dealoware-Key-Id":"…","Dealoware-Signature":"…"},"contentType":"application/json; charset=utf-8","size":812,"bodyBase64":"<base64 of the exact body bytes>"}],"next":null}
  ```

  The messages are the whole run's, every role together, in `id` order, which is arrival order; the tool sorts them by `role` itself, and a message at a role that is none of the run's participants fails C13. A page may hold fewer than `limit` and still have a `next`; the tool reads on until `next` is `null`, and fails the step if `next` does not move on, or after 40 pages. The tool takes `role`, `receivedAtMs`, `headers` (a `null` header counts as absent), `bodyBase64` and `size` (which must equal the decoded length), and checks `runId` when present; an answer without them fails the step. A run with no messages answers 200 `{"messages":[]}` (C01's first read). A read with no `Authorization`, another scheme or a wrong read secret, a run ID of the wrong form, or any other path, answers 404 `{"error":"not_found"}`, so a caller without the secret learns nothing (C01 checks this); with the right secret, a `since`, `after` or `limit` of the wrong form answers 400 `{"error":"bad_query"}`, which fails the step. A 429 or 503 is read again as in 2.6.

- **Nothing else.** The tool never deletes at the receiver; the receiver drops what is older than 7 days by itself. The run ID in the path keeps one run's messages apart from another's.

### 2.4 The run, step by step

Each step names the requests it sends and the checks it makes. Check IDs (`C01` and on) are those of 2.5. Every deal action (start, place, counter, accept, decline, close) sends a request key of its own: `t19-{run ID}-{step}-{n}`, where `{n}` counts the step's keyed requests from 1. Only a resend (2.6) and the deliberate repeats of steps 10 and 11 send a key again, with the same route and the same body: T16 holds a key per caller, across every route, and answers 409 to a key reused for another request (`DealIdempotency`), so one key per step would fail step 7's offer.

| No. | Step | Requests | Checks |
|-----|------|----------|--------|
| 1 | Before anything is made | `GET /health/ready`; `GET /events/keys`; a read of the receiver | C01 |
| 2 | Sign-up | Three `POST /auth/register`; three `PATCH /profile`; three `GET /profile` | C02 |
| 3 | Callback addresses | Per participant: `POST /callbacks`; `POST /callbacks/{id}/challenge`; the code read at the receiver; `POST /callbacks/{id}/prove`; `GET /callbacks` | C03 |
| 4 | The listing | Seller: `POST /artifacts` (a single item, intent `sell`, one entity, one property, one fact, a value of 40 USD, a location, a category, a time window of seven days), each value sent in the form the engine keeps (a category name from the engine's list as the list writes it, a two-letter state code in capitals, a city with no spaces around it), so C04 and C17 compare them exactly; `GET /artifacts/{id}` | C04 |
| 5 | The strategy | Seller: `POST /strategies`, `PUT /strategies/{id}`, `GET /strategies/{id}`. Buyer and second buyer: `GET /strategies/{id}`. Seller: `DELETE /strategies/{id}`, then `GET` | C05 |
| 6 | Search | Buyer and second buyer: `GET /search/artifacts?q={word}`, repeated every 2 seconds for at most 30 seconds and at most 15 times until a result named `TEST {word}` appears | C06 |
| 7 | A close before a deal | Buyer: `POST /negotiations` (`artifactId` from its own search, `callerIntent` `buy`, keyed); the same start again with a new request key (refused); `POST /negotiations/{id}/offers` (30 USD, keyed); `POST /negotiations/{id}/close` (keyed). This negotiation is called N0 | C07 |
| 8 | The second negotiation | Second buyer: `POST /negotiations` from its own search (N2, keyed); places 10 USD. Seller: declines it. Second buyer: places 12 USD, which stays open | C08 |
| 9 | The main negotiation | Buyer: `POST /negotiations` with `endsAt` seven days ahead (N1, keyed). Seller: places 40 USD with terms `TEST terms A` (offer O1); a second offer while O1 is open (refused); an accept of its own O1 (refused). Buyer: a counter whose terms hold a test email address (refused); a counter of 35 USD with terms `TEST terms B` (offer O2); an accept of its own O2 (refused) | C09, C10 |
| 10 | Identity before accept | Fresh reads by each participant of every negotiation and offer it is a party to, both lists, the offer history; the buyer's start of N1 repeated with the same request key and the same body (step 9's key, and the same `endsAt` text); the three connector routes on N1, by both parties; the assistant stub. Checker probes: the buyer's and the second buyer's `GET /artifacts/{id}`. Then a wait until every message expected so far has arrived (2.5, C13) | C11, C12 |
| 11 | The accept | Seller: `POST /offers/{O2}/accept` (keyed); the same accept again with the same request key | C14 |
| 12 | Both read the other's contact | Buyer: `GET /negotiations/{N1}`, `GET /offers/{O2}`. Seller: `GET /negotiations/{N1}`, `GET /offers/{O2}`. Second buyer: `GET /negotiations/{N2}`, both lists. Seller: `GET /artifacts/{id}` | C15, C16 |
| 13 | The signed deal | A wait for the `deal` message at the seller's and the buyer's addresses | C17 |
| 14 | Complete | Seller: `POST /artifacts/{id}/complete`. Second buyer: `GET /negotiations/{N2}`. Seller: `POST /negotiations/{N1}/close` (refused). Buyer: an offer on N1 (refused) | C18 |
| 15 | Every message | A wait until every expected message has arrived, at most 10 minutes from the last change; then the full check of what each address received | C13, C19 |
| 16 | By absence | `GET` and `POST` on the paths C20 lists | C20 |
| 17 | Clean-up | Seller, only when the listing is not Completed (the run failed before step 14 completed it): `DELETE /artifacts/{id}`, which takes the listing out of search from any status, ends its Open and Paused negotiations (Closed, or Expired past their end time; an Agreed one stays Agreed) and cancels their open offers. Seller, only when step 5 did not get to delete it: `DELETE /strategies/{id}`. Per participant: `DELETE /callbacks/{id}`, `GET /callbacks`; `POST /auth/revoke` with its own key in the body (`{"apiKey"}`, 204). After 60 seconds, one `GET /profile` with each key | C21 |
| 18 | The record | Written as in 2.8 | — |

Steps 16 and 17 run even when an earlier check failed, as far as the keys still work, so a failed run leaves no working key, no proved address and no listing in search behind. Clean-up waits for step 15, because removing an address drops its pending deliveries. The record is written as the run goes (2.8), so even a crash of the tool, which skips clean-up, leaves the IDs the run made, for the owner to remove in the console.

### 2.5 The checks

A check passes only if every part of it holds. Any request that answers other than its expected status fails the check it belongs to.

| No. | Requirement | What the run checks |
|-----|-------------|---------------------|
| C01 | The run is made against the released engine | `GET /health/ready` answers 200 with the expected version, at the start and again after step 15; `GET /events/keys` lists at least one ES256 key; the receiver answers its read with the read secret, and refuses it without (404). Each part of step 1 that fails stops the run before its first write |
| C02 | Test participants | Each sign-up answers 201 with a sub and a key; each profile shows the contact and login emails set |
| C03 | Callback addresses (E4.2) | Add answers 201, `pending`; the challenge answers 200; the receiver holds one challenge message for that address, signed with a published key (the signature checked as in C17), with `kind` `dealoware.challenge`, the address's `callbackId` and the participant's own sub as `recipient`; prove with its code answers 200, `proved`; the list shows the address proved |
| C04 | LST-1 | The listing answers 201 and reads back with its entity, property, fact, intent, value, location, category, time window, `kind` `single` and status `Active` |
| C05 | AST-1 | The seller creates, edits and reads the strategy; the buyer and the second buyer get 404 on it; after the delete the seller gets 404 too |
| C06 | DSC-7 and the start without the owner's ID | Each search returns exactly one result, whose entity is named `TEST {word}` and whose ID is the run's listing (anything else stops the run; no first-result fallback); no search answer holds the seller's sub, display name, contact email or login email |
| C07 | NEG-6 (a close before a deal) and the one-open-negotiation rule | N0's start answers 201, `Open`, `identitySealed` true, with the buyer as party A and the seller as party B; the second start answers 409 with N0's `negotiationId`; the close answers 200 `Closed`, and N0's offer reads `Cancelled` |
| C08 | NEG-4 (decline) | The decline answers 200 `Declined`; the second offer answers 201 `Open` |
| C09 | NEG-3, NEG-4, NEG-6 (an end time) | N1 has the two parties and the one listing; `endsAt` reads back; O1 answers 201; the second offer by the same side answers 400; an accept of one's own offer answers 404 (only the receiver acts); the counter answers 201, O2 `Open`, O1 `Superseded`, and O2 cannot be accepted by its maker (404) |
| C10 | S7 (text users write is checked) | The counter whose terms hold an email address answers 400, and no offer and no message comes of it |
| C11 | S7 (API answers before accept) | Every answer each participant received from its sign-up up to the accept, and the fresh reads of step 10, hold none of the other participants' display names, contact emails, login emails or callback addresses. The other party appears only as an opaque sub in party and offer fields (CON-1); the buyer's and the second buyer's subs never appear in an answer to the other. Every negotiation and offer answer has `identitySealed` true and no `counterpartyContactEmail`. The paged lists are read in their `{items, nextCursor}` form. The buyer's and the second buyer's `GET /artifacts/{id}` answer 404: only the owner reads a listing in full, with its owner's sub (DSC-7) |
| C12 | S7 (cached copies and the other channels of Stage 1) | N1's start repeated by the buyer with the same key and body returns the stored answer, 201, still sealed. The three inbound connector routes on N1, called by both parties (`POST /connectors/grok/initiate`; `POST /connectors/muse/call` with `get_status` and `list_offers`; `POST /connectors/dot/plugin` with `view` and `interact`), answer 200 with no other participant's sub, display name or email. The assistant (`GET /assistant/capabilities`; `POST /assistant/invoke` with no tool, and once with each listed tool whose name starts with `get_`) returns none of the run's identities. On `main` it is a stub (`StubToolExecutor`) with fixed sample answers and no model; it reads only the caller's own strategy, if one is named, and its budget, and a tool call records one unit of the caller's budget. The capabilities must hold an `availableTools` list |
| C13 | E7.1, E7.2, E7.3 and S7 (events before accept) | Before the accept, each address has received exactly the messages its participant should have (the table below), each signed and checked as in C17, with `kind` `dealoware.event`, `formatVersion` 1, `recipient` the participant's own sub, a `by` that is right for that recipient, and the amount and currency on offer messages. No message holds another participant's sub, display name, contact or login email, callback address, the listing's search word or any offer's terms, looked for in the text as it came and with JSON's escapes decoded. No message of the run comes to an address that is none of its participants', and every copy of a resent message holds the same bytes |
| C14 | The accept, and the request key (E3.4) | The accept answers 200, the offer `Accepted`, `identitySealed` false, the buyer's contact email and display name; the repeat with the same key answers the same status and the same JSON, compared member by member (T16 rebuilds a repeat's body from its receipt, with the contact read again); the history of N1 has exactly one `accepted` entry; no second `deal` message arrives |
| C15 | Both read the other's contact (E4.3) | The buyer's reads of N1 and O2 show the seller's contact email; the seller's show the buyer's; neither shows a login email; the listing reads `Reserved` |
| C16 | S7 (the second buyer after the accept) | N2 reads `Paused`, still sealed; no answer to the second buyer holds the seller's or the buyer's display name or email, nor says who made the deal |
| C17 | The signed deal (E4.4) | The seller's and the buyer's addresses each receive one `deal` message. Its `Dealoware-Signature` checks against the key named by `Dealoware-Key-Id` in `GET /events/keys`, over the exact body bytes; the same body with one byte changed fails the same check (the checker's own control). The `deal` text checks against `dealSignature` with `dealKeyId`. The deal holds `kind` `dealoware.deal`, N1, O2, 35 USD, `TEST terms B`, both subs with the seller as the owner (`ownsListing`), both contact emails, and a copy of the listing whose ID, intent, kind (written `Single`, the enum's name, where the listing's answer says `single`), category, structured location, free-text locations, entity (name, description, facts, properties) and value equal what step 4 sent. The deal's copy holds no time window, and C17 does not look for one. It holds no callback address, no login email and no display name. Both parties received the same `deal` text. The second buyer's address receives no `deal` |
| C18 | NEG-6 (no close after a deal) and the pause, then the close | Complete answers 200 `Completed`; N2 reads `Closed`, and its open offer `Cancelled`; the close of N1 answers 409 with the Agreed sentence; an offer on N1 answers 409 |
| C19 | E7.2 (every message, in order) | After the last change, each address has received exactly its expected messages (the table below), each once by `id` (a repeat with the same `id` is allowed and counted once), and for each negotiation, and for the listing, in the order of the changes. Messages of one change come in the order the engine stages them, as T17-01 pins |
| C20 | CON-6 and AST-14 (by absence) | `GET` and `POST`, with the seller's key, on `/payments`, `/checkout`, `/escrow`, `/chat`, `/messages`, `/negotiations/{N1}/payment`, `/negotiations/{N1}/messages` and `/offers/{O2}/pay` each answer 404. No answer of the run has a JSON member whose name contains `payment`, `escrow`, `checkout` or `chat`, case ignored (`message` is left out: T18's 429 body and the Muse connector use it for other things) |
| C21 | Clean-up | Each address removed (204) and the list empty; the listing's and the strategy's removal, when step 17 makes them, answer 204; each key revoked; one minute later each key answers 401 (the bound of E6.6, once T18 is released) |

The messages each address should receive, by negotiation (or listing), in order. `by` is as the recipient sees it.

| Participant | N0 | N1 | N2 | The listing |
|-------------|----|----|----|-------------|
| Buyer | `negotiation-started` (you), `offer-placed` (you), the close's `negotiation-closed` (`party`, you) and `offer-cancelled` (`negotiation-ended`, you) | `negotiation-started` (you), `offer-placed` (other-party), `offer-countered` (you, with `replacesOfferId`), `offer-accepted` (other-party), `deal` (other-party) | none | none |
| Seller | the same four, with `by` other-party | the same five, with `by` flipped | `negotiation-started` (other-party), `offer-placed` (other-party), `offer-declined` (you), `offer-placed` (other-party), `negotiation-paused` (you), the complete's `negotiation-closed` (`listing-completed`, you) and `offer-cancelled` (`negotiation-ended`, you) | `listing-reserved` (you), `listing-completed` (you) |
| Second buyer | none | none | the same seven as the seller, with `by` flipped | none |

The refused requests of steps 7, 9 and 14 write no event (T17-01). O1's supersession by the counter writes no event of its own; the counter's one `offer-countered` names it in `replacesOfferId`. The review of 21 December checked each row against T17's code on `main` (`EventMessages.By`; the order in which the accept, the close and the complete stage their events; the `offer-cancelled` events of `OfferRepository`'s cancels). T19-01 confirms the table again, and the build corrects it here if it differs.

### 2.6 Within T17's and T18's limits; retries

- **The size of a run.** About 160 requests to the engine in about five minutes (T19-01 counts 156: 35 changing calls by the seller, 25 by the buyer, 13 by the second buyer, one search each, and pins the bounds below), from one network address, plus the waits for deliveries. Three sign-ups (T18: 10 a minute per address), no tokens (the keys are used directly), at most 40 changing calls per participant spread over several minutes (T18: 120 a minute; the connector and assistant calls and the probes of step 16 are `POST`s and count), at most 15 searches per participant in 30 seconds (T18: 30 a minute), one start each for the second buyer and two for the buyer (T18: 100 in any 24 hours). One address and one challenge per participant (T17: 5 addresses, 10 add attempts an hour, 5 challenges an hour per address and 10 per participant). Every body is far under T18's 1 MB.
- **Reruns.** A rerun is a new run: a new run ID, new participants, a new listing and new addresses. Nothing of an earlier run is reused, so T17's hourly limits, which count per participant, never stop a rerun.
- **429 and 503.** The engine did nothing (T18 2.4, 2.6, 2.9; T17 2.7): T18 refuses before the endpoint runs and stores no receipt, and T17's refusals count nothing. The tool waits `Retry-After` (5 seconds if it is missing) and sends the same request again, at most three times; a deal action is sent again with the same request key. A `Retry-After` over 120 seconds is not waited for: T17's hourly limits and T18's start limit (`"error":"start_limit"`) can name waits of up to an hour or a day, which a passing run never meets, so the step fails and clean-up runs.
- **No answer** (a time-out or a lost connection). A deal action is sent again with the same request key: T16 returns the stored answer if the first one committed. Any other write is never sent again blindly: the tool first reads whether it took effect (`GET /artifacts`, `GET /strategies`, `GET /callbacks`, `GET /profile`, the listing's status; for a challenge, the receiver: a code that arrived is used, otherwise a new challenge is sent) and goes on from what it reads. A lost sign-up cannot be read back: the tool signs up again and records that one unused test participant with the run's name may exist; its key was never seen, so it can do nothing.
- **Any other answer** fails the run at that step; clean-up then runs (2.4).

### 2.7 S7: the channels in Stage 1

| Channel (HLS S7) | In Stage 1 | Tested by |
|------------------|------------|-----------|
| API answers | Search, start, negotiation and offer reads, both lists, the history, the accept, the connector reads, the owner-only listing read | C06, C07, C11, C12, C15, C16 |
| Events | Every message to the callback addresses | C13, C17, C19 |
| Cached copies | T16's stored answers, replayed for a repeated request key | C12, C14 |
| Text given to an AI model | The assistant on `main` is a stub with fixed answers; no model is called. It reads only the caller's own strategy, if one is named, and budget | C12 (its answer holds none of the run's identities) |
| Text users write: offer terms | Checked for contact details since T15 | C10 |
| Text users write: a listing, and a negotiation's intents | They exist, and are shown to the other side before accept, but nothing checks them for contact details yet: a listing's fields, its intent among them, take any text up to each field's length; the caller's intent (`callerIntent`, up to 50 characters, shown as a party intent) takes any text whenever the listing's intent is not one of the engine's known pairs, such as `buy` and `sell` (`IntentComplement`; General Plan, Stage 1 note: T12 and T15 accept any text until T61; the listing checks are T23's). The run's own listing is `sell`, so its `callerIntent` is `buy` | Not tested in Stage 1 (question 5) |
| Text users write: photos, public knowledge | Do not exist yet | Not in Stage 1 (question 5) |
| Pages, notices, activity reasons | The website, notices and activity do not exist yet. The API host's static page holds no data of its own | Not in Stage 1 (question 5) |
| Events to the Platform | The Platform's address stays empty until T25 | Not in Stage 1 (T25, T38) |

### 2.8 How a run is started, what it records, and what "passed" means

- **Who runs it.** Claude runs it, only under the owner's recorded OK, because it writes to the live database (question 4). The OK is passed to the tool as `--owner-ok` and written into the record.
- **The record.** One JSON file and one short text summary per run, written as the run goes, each ID as soon as it is made, so a run that stops early still leaves its IDs: the run ID; the start and end time (UTC); the tool's commit; the engine's version as read in C01; the key ID that signed the deal; each check with its result and, on a failure, the step, the route name, the status code and a short reason; each request's route name, status code and time; the IDs the run made (the three subs, the listing, N0, N1, N2, the offers, the callback IDs, the strategy); the messages received, as `id`, `eventId`, `type`, `by`, `negotiationId` or `listingId`, and time of arrival; and the clean-up's result. It never holds a key, a token, a challenge code, a receiver secret, the receiver's full address or a message body other than the deal's (which holds only the run's test data).
- **Where it is kept.** The record goes to the private operations records, beside the release log. The tool refuses to write it inside any git work tree (2.1), the private records' own repository included, so the operator gives `--record` a folder outside every work tree and, after the run, copies the two files into the private operations records. A short verification document in this repository (`docs/verification/`) gives each check's result, the tool's commit and the engine's version, without IDs or host names.
- **Passed.** Every check from C01 to C21 passes in one run, with no step done by hand from the tool's start to its end, against the released engine named in C01. T19 closes when such a run is recorded and the owner has seen the result. A run that fails keeps its record. A fault in the engine is fixed on `main` and released as any fix, with its own OK, and the run is made again; a fault in the tool is fixed, merged and run again (question 4).

### 2.9 The order of what comes first

1. **T17 released.** The live engine runs T16 (`3f053f1`). The place for the signing key and the engine's permission to read it are already in production (the first of T17's two releases, answering T17's question 1). The second fills it with a P-256 key, gives it to the engine as `DEALOWARE_EVENT_SIGNING_KEY` with its `DEALOWARE_EVENT_SIGNING_KEY_ID`, and ships an engine with T17. The Platform's address stays empty. It is a release with the owner's OK.
2. **T18 merged and released.** T18's pull request is reviewed and merged; its release ships with its migration, and its release note states the database connection sum (T18 2.4). It needs a passing restore test and the owner's OK, as every release does. Steps 1 and 2 may be one release if T18 is merged before release B is prepared.
3. **The receiver** (question 1), released with its own OK. It does not depend on 1 or 2, and can go first.
4. **The tool** merged to `main`, with its offline test (section 4) passing in CI.
5. **The owner's OK** for the live run (question 4).
6. **The run.** Then the clean-up the owner chooses in question 3, and the record.

## 3. Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| A console tool that calls only the public API | It runs on the live system with no access the participants do not have; it proves what a caller sees | The 13 Dec in-process test, which replaced the sender and ran the delivery pass on the database directly |
| The tool in the public engine repository; the receiver and the records in the private infrastructure repository | The tool is a client of the public API and holds no secret; its offline test runs in the engine's CI, so it follows the API as it changes. The receiver is hosting, and the records name live IDs | Everything in the infrastructure repository, where the engine's CI could not run the tool's test |
| Its own JSON parsing, no shared engine types | A change in an answer's shape fails the run | Reusing the engine's DTOs |
| One actor per participant | The buyer cannot be handed the seller's ID by mistake; the start without the owner's ID is proved by the code's shape | One client switching keys |
| Signatures checked with the published keys, with a control that a changed byte fails | Proves the deal checks for any receiver, and that the checker is not passing everything | Looking for a field named `signature`, as the 13 Dec test does |
| Request keys on every deal action, and a repeat of the accept | A retry after a lost answer changes nothing; the receipt's replay is a cached copy S7 names | No keys |
| A fresh run ID and new participants for every run | No state carried between runs; T17's hourly limits never block a rerun | Reusing test participants |
| Clean-up of keys and addresses by the run itself | A failed run leaves no working key or proved address | Leaving it to the owner |
| Reserved example addresses for every email | They reach no one, and may appear in a public repository | Real mailboxes |

## 4. Tests

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T19-01 | The tool's whole run passes against the engine in process, with a local test receiver reached through the test hooks T17's tests already use (`PinnedHttpsSender`'s resolver and connection hooks), on SQLite and on PostgreSQL. Event delivery is off for the whole test process (`DEALOWARE_EVENT_DELIVERY_DISABLED`, set in `TestCollection`), so the test runs `EventDeliveryPass` itself whenever the tool waits for messages; the tool's waits and polling intervals are settings, short in the test. The event table of 2.5 is checked here | `ExitRunOfflineTests` (in the test project; added to CI's PostgreSQL filter) |
| T19-02 | Each check fails when it should, on recorded or made-up inputs: a changed byte; an unknown key ID (the set read again once, then a failure); a message to the wrong address; a message holding another participant's sub, name or email; a missing, repeated or out-of-order message; a `deal` at the second buyer; a deal whose listing copy differs | `ExitRunCheckTests` |
| T19-03 | Retries: 429 and 503 wait `Retry-After` (5 seconds when missing) and send again, at most three times, with the same request key on a deal action; a `Retry-After` over 120 seconds fails the step without waiting; each keyed request has its own key; no answer on a deal action sends the same key again; no answer on another write reads back first; a lost sign-up, which cannot be read back, is sent again only after the possible unused participant is recorded; a fault in writing the record never counts as no answer; an answer over 2 MB fails the step | `ExitRunRetryTests` (a stub engine); `ExitRunStopTests` (a record that cannot be written during the sign-ups) |
| T19-04 | The live guard: no `--owner-ok`, or a version other than expected, and nothing is sent after the health read; every failure of step 1 stops the run before any write; a receiver at the engine's host or under `dealoware.com`, a record folder in a git work tree or one that cannot be made, and nothing is sent. A Ctrl+C at any point, in step 17's wait among them, still revokes every key and removes what the run made, and the record ends `stopped` | `ExitRunGuardTests`; `ExitRunStopTests` |
| T19-05 | The record and the output hold no key, token, challenge code, receiver secret or full receiver address, and a passing run's hold no `[withheld]` mark (the filter is a second guard only) | `ExitRunRecordTests` (a scan of the record and the captured output) |
| T19-06 | The receiver keeps the exact bytes and the three headers, answers 2xx quickly, refuses a wrong secret with 404 and a body over 64 KB, and gives back only to the read secret | The receiver's own offline tests, in the infrastructure repository |
| T19-07 | X10 and S7 on the live system | The run's record (2.8) |

## 5. Review findings and the owner's decisions

### 5.1 Where the 13 Dec test falls short

| No. | What the 13 Dec test does | On `main` now | In T19 |
|-----|---------------------------|---------------|--------|
| F1 | It is an xUnit test on an in-process host. It replaces the engine's sender with a probe (`ICallbackProbe`) and calls `EventDeliveryPass.RunAsync` on the database directly. None of this can run against the live engine | `ICallbackProbe` and that call do not exist: T17 sends through `PinnedHttpsSender` from a background service with a lease | A console tool against the public API (2.1); the engine delivers as it does for anyone |
| F2 | Its callback address is `https://example.com/stage1-exit`, which receives nothing | The address rule (T17, S2) and a real receiver are needed | The receiver (2.3, question 1) |
| F3 | The add answer carries a `challenge`, and prove has no body (the engine fetched the address to look for the code) | Add, then `POST /callbacks/{id}/challenge`, then the code read at the receiver and sent to `POST /callbacks/{id}/prove` as `{"code"}` (T17, owner's decision 4) | Step 3, C03 |
| F4 | Only the seller adds an address | The deal goes to each party's proved addresses | All three participants (C13, C17, C19) |
| F5 | "Signed" is checked by finding the text `signature` in a body | ES256 over the exact body, `Dealoware-Signature` and `Dealoware-Key-Id` headers, the deal as a signed string with `dealSignature` and `dealKeyId`, keys at `GET /events/keys` | Both signatures verified, with a control (C17) |
| F6 | Events before accept are checked for the two contact emails only | E7.3: no other party's sub, name, email or callback address; no user-written text; `by` per recipient | C13 |
| F7 | No check of the order, the set or repeats of messages | Order per negotiation (or listing) and destination; an `id` per message; repeats possible | C19 |
| F8 | The paused negotiation's party is not checked for what it sees after the accept | S7 holds for it too | C16 |
| F9 | Contact is read on the negotiation only, and the reads before accept are not checked | The accept's answer, `GET /negotiations/{id}`, `GET /offers/{id}`; every answer before accept sealed | C11, C14, C15 |
| F10 | No request keys, no retries, no handling of 429 or 503 | T16's request keys; T18's 429 with `Retry-After` and its body; T17's 429 and 503 on callback routes | 2.6 |
| F11 | The lists are not read | Paged, `{items, nextCursor}` (T15) | Read in C11 and C16 |
| F12 | No close before a deal; NEG-6 checked only by the refused close after it | NEG-6 also covers a party's close and the end time | C07, C09 |
| F13 | A strategy is made and left; display names `seller-{guid}`; nothing is cleaned up or recorded beyond the test log | Test data on the live system must be marked and cleaned | 2.2, step 17, 2.8 |
| F14 | It searches once and takes the first result | On the live system other listings exist | A unique word, exactly one result, retried for 30 seconds (C06) |

What the 13 Dec test gets right and T19 keeps: the shape of the flow (list, search, start, offer, counter, accept, contact, deal, pause, complete); a third participant for the second negotiation; the maker's refused accept; the refused close of an agreed negotiation; the strategy read by another participant; the probes of absent routes.

### 5.2 The review of this document

An independent review on 21 December 2026 checked every API fact the run relies on against `main` (`ea4deba`) and T18's branch (`claude/t18-speed-limits`), and the release log of the infrastructure repository. It said: accept after fixes. The fixes are made in this version.

Checked and found right: the routes and the shapes of the answers; the callback flow (add 201 `pending`, challenge 200 after the receiver's 2xx, prove with `{"code"}` 200 `proved`, remove 204); the challenge message's members; ES256 over the exact body, the signature in base64url (fixed-field form) and the keys as a JSON Web Key Set at `GET /events/keys`; `deal`, `dealSignature` and `dealKeyId` on the deal message only; the deal's members; `{items, nextCursor}`; the one-live-negotiation 409 with `negotiationId`; a Reserved listing's 409 on a start; the pause of the other negotiations at the accept and their close at the complete; the Agreed sentence on a close and an offer after the deal; 404 for an accept or counter by an offer's maker; 400 for a second open offer and for terms with an email address; the event table of 2.5, row by row, with `by` per recipient; search text written in the create's own transaction (`Artifact.SetContent`), so a listing is found straight after it is made; a revoked key refused at once on `main` (no cache), within 50 seconds on every copy with T18; `/health/ready` reporting the version; the assistant's fixed answers; T17's first release (the place for the signing key) done as release 15; the run's size within every limit of T17 and T18.

| No. | Severity | Finding | Evidence | How it is met |
|-----|----------|---------|----------|---------------|
| R1 | Blocking | One request key per step (`t19-{run ID}-{step}`) makes the second keyed request of a caller in one step a reuse: T16 answers 409 to the buyer's offer in step 7, and the run fails at C07 | `DealIdempotency.cs`, `DealKey.ReplayAsync` (`KeyReused`) | One key per request, `t19-{run ID}-{step}-{n}`; a key is sent again only on a resend and the two deliberate repeats, with the same body (2.4); T19-03 |
| R2 | Should fix | A `Retry-After` was always waited for: T18's start limit can name a day, T17's add and challenge limits an hour; and a 503 without the header (a load balancer's) had no default | T18 2.5; `CallbackEndpoints.cs` (429 with the window's rest, 503 with 5) | Waits over 120 seconds fail the step; 5 seconds when missing (2.6); T19-03 |
| R3 | Should fix | A run that failed before the complete left its listing Active in live search, with open negotiations; a crash left no record of the IDs | Step 17 removed only addresses and keys | The seller removes the listing on such a run (removal works from any status); the record is written as the run goes (2.4, 2.8); question 3 |
| R4 | Should fix | "A copy of the listing equal to what was listed" was not decidable: the deal's copy has no time window and writes the kind as `Single` | `SignedDeal.cs` (the `listing` member); `ArtifactMapper` (`single`) | C17 names the members compared |
| R5 | Should fix | Only the Muse connector was named; there are three connector routes. The assistant "reads no record" was wrong: it reads the caller's own strategy and budget, and a tool call records budget use | `InboundConnectorEndpoints.cs`; `AssistantService.InvokeAsync` | C12 names every route and call; 2.7 corrected |
| R6 | Should fix | C20's "short fixed list" and "payment or chat field" could not be decided | — | C20 names the paths and the member names |
| R7 | Should fix | 2.7 and question 5 said the listing check "does not exist yet" as if the channel did not exist. A listing's text and the caller's intent exist in Stage 1, are shown to the other side before accept, and are not checked for contact details | `NegotiationEndpoints.BodyErrors` (length and null character only); `ArtifactValidator`; General Plan, Stage 1 note | 2.7 and question 5 say so plainly; 5.4 lists it |
| R8 | Should fix | The version was read only at the start; a release during the run would go unnoticed | — | Read again after step 15 (2.1, C01) |
| R9 | Should fix | A non-owner's read of the listing was not among the S7 checks | `ArtifactEndpoints.GetArtifact` (owner only, the answer holds `ownerParticipantId`) | C11, as a checker probe (2.1) |
| R10 | Should fix | T19-01 could not pass as written: event delivery is switched off for the whole test process | `TestCollection.cs` (`DEALOWARE_EVENT_DELIVERY_DISABLED`) | T19-01 runs the delivery pass itself |
| R11 | Nit | The login email contained the contact email as a part | — | `{role}-login-{run ID}@example.com` (2.2) |
| R12 | Nit | A byte compare of the accept's repeat is brittle; the body is rebuilt from the receipt | `OfferEndpoints.AcceptReplayBodyAsync` | C14 compares JSON member by member |
| R13 | Nit | The event table gave no `by` for the listing events and the deal | `EventMessages.By` | Added; the supersession's lack of an event noted |
| R14 | Nit | "At most 20 changing calls" was low (connectors, assistant, probes, clean-up) | T18 2.3 | "At most 40", against T18's 120 a minute (2.6) |
| R15 | Nit | The revoke's body, the cross-actor probes, a lost challenge and the strategy read-back were not stated | `AuthEndpoints.Revoke` | Steps 17, 2.1, 2.6 |

Questions 3, 4 and 5 were completed (R3, R7, and the listing's minutes in live search); no recommendation changed.

**Re-check.** A second independent check on 21 December 2026 read R1 to R15 against `main` (`ea4deba`) and T18's branch, and found each fix right. R1: a receipt is held per caller and key, across every route (`DealKey.ReplayAsync`, `RequestReceipt.SameRequest`), and the start, place, close, accept and decline look for it after their 404 checks and before every refusal, so the repeats of steps 10 and 11 return the stored answers; a refused request stores none. R2: `CallbackEndpoints` and T18 send `Retry-After` on every 429 and 503 of their own. R3: `RemoveArtifact` has no status check; it ends the Open and Paused negotiations and leaves an Agreed one as it is. R4: the members C17 names are those of `SignedDeal.StageAsync`, `values` among them. R7: `BodyErrors` checks only presence, length and the null character, and `ArtifactValidator` has no contact check; but `callerIntent` is free text only when the listing's intent is not one of `IntentComplement`'s pairs. R9: `GetArtifact` answers 404 to anyone but the owner. R5, R6, R8 and R10 to R15 hold as written. Fixed in this pass: 2.7 and question 5 say when the caller's intent is free text, and question 5's title says "and already have their checks"; step 4 sends each listing value in the form the engine keeps, so C04 and C17 can compare exactly (`ArtifactMapper.ToContent` rewrites the category's and the state's case and trims the city); step 10 resends step 9's key with the same `endsAt` text; step 17 says an Agreed negotiation stays Agreed on removal, and deletes a strategy step 5 left; C21 checks those removals; C11 says the two buyers never see each other's sub; question 3 (a) says the five minutes are the owner's time.

### 5.3 The owner's decisions

The owner answered on 21 December 2026, choosing the recommended option in each question:

1. **The receiver:** (a), a small receiver in AWS in a stack of its own, apart from the engine's, with its own public HTTPS address not under `dealoware.com`; it keeps what it receives for 7 days and gives it back only to a caller holding a read secret. It ships in its own infrastructure release, with the owner's OK.
2. **Participants:** (a), three: the seller, the buyer who makes the deal, and a second buyer whose negotiation is paused, then closed.
3. **After the run:** (a), the owner deletes the three participants and then the listing in the admin console after the run.
4. **The OK for the live run:** (a), one OK covers up to three runs of the same tool version against the same engine version within 7 days, each with new test participants; a new engine release or a change to the tool needs a new OK.
5. **S7 scope:** (a), T19 tests every channel that exists in Stage 1 and has its check (section 2.7); the unchecked listing text and intent, and the channels not yet built, are tested by the Stage 2 exit run (T38).

### 5.4 Deviations and limits, as planned

- **Three test participants, not two** (question 2).
- **S7 channels not tested in Stage 1** (section 2.7, question 5): a listing's text and a negotiation's intents exist but have no contact-detail check until T23 and T61; photos, public knowledge, pages, notices, activity reasons and events to the Platform do not exist yet. The Stage 2 exit run (T38) tests them.
- **The verified mark** is not in the deal until T20.
- **What stays in the database.** Whatever the owner chooses in question 3, these records of the run stay, as the engine keeps them for every participant: the offer history (append-only), the events, their deliveries with each message's body (the signed deal with the test emails among them), the delivery attempts, the deal record, the request receipts, the removed callback address rows and their challenge counters. The removed callback rows keep their addresses, and so the receiver's write secret, in the live database: after T19 the receiver's write secret is to be rotated, or the receiver removed (its runbook says how), so the kept addresses lead nowhere. The owner's deletes add audit rows. T18's speed counters and token records are deleted by its clean-up within about two hours.
- **The listing is in live search** for the minutes between its creation and the accept. It is marked `TEST` and found by its random word, and by anyone who searches for the word "test". A real user who starts a negotiation on it in those minutes makes the run fail (an unexpected message, C13 and C19); clean-up then removes the listing if it is not already Completed.
- **One run proves the path once**, on a quiet system. It does not test load, many receivers or a receiver that is down; T17's tests cover those.
- **The receiver is ours.** The run proves delivery to one well-behaved receiver; it does not test receivers of other kinds.
- **The assistant** is a stub on `main`: C12 checks its answer, not a model's input.

**What the build added or settled** (21 December 2026, on `main` at `c3fd9cc`; with the three reviews' fixes):

- **T18 re-checked on merged `main`.** The facts 2.6 relies on hold as T18 merged them: per key 600 requests a minute (the operator's lowest setting 60), per network address 3,000 (lowest 300), changing calls (`POST`, `PUT`, `PATCH`, `DELETE`) 120 a minute per participant (lowest 10), searches 30 a minute (lowest 5), starts 100 in any 24 hours (lowest 1) (`SpeedLimit`); open sign-up 10 a minute per address; a request body at most 1 MB. A refusal answers 429 with `Retry-After` and the body `{"error", "message", "retryAfterSeconds"}` (`"error":"start_limit"` for the start limit); T17's callback routes answer 503 `{"error":"Try again shortly."}` with `Retry-After: 5`. A revoked key is refused on every copy within 50 seconds (`CallerCheck.Keep`), inside C21's minute. `POST /auth/revoke` with `{"apiKey"}` and the key's own `Authorization` answers 204; a token made before T18, which names no key, can revoke only itself (the run uses keys, not tokens, so this does not touch it). No change to 2.4 to 2.6 was needed. **The run assumes the live limits are at T18's defaults.** At the operator's lowest settings a burst of the seller's changing calls in step 10 may meet 429s, which the tool waits for (2.6) but which fail the step if one request is refused four times; a start limit of 1 a day fails C07 or C09 at once. The settings are to be read in the console before the run.
- **The receiver's interface** is written into 2.3 as the tool uses it. The receiver was built in parallel in the private infrastructure repository, and its read API is the one 2.3 now gives: one read per run (`GET /out/{run ID}`), every role together, paged with `since`, `after` and `limit`, each message with its receiver `id`, `role`, arrival time in milliseconds, headers (`null` when absent), `size` and `bodyBase64`. The tool follows it: it reads every page, sorts by role itself, and counts an engine resend (another item, the same `Dealoware-Message-Id`) once. T19-01's receiver stand-in answers in the same form, with pages shorter than asked for so the paging is exercised; T19-02 checks the client on made-up pages. T19-06 tests the receiver itself there.
- **The environment variables and exit codes** are named in 2.1.
- **Which writes are resent after no answer.** The connector calls of step 10 and the probes of step 16 change nothing a participant owns, so the tool treats them as reads and sends them again. The assistant's `invoke` records a unit of budget, so it is not sent again after no answer: the step fails. The complete in step 14 is not one of T16's deal actions; it is read back as the listing's status, as 2.6 says.
- **The seller finds the IDs of its side through its own answers**: N2 and the second buyer's first offer from its open offers (step 8), N1 from its list (the open negotiation on its listing that is not N2, step 9), and in step 10, from its own negotiation and offer lists, N0, N0's offer, O2 and the second buyer's open offer, each then compared with the ID the other participants' answers gave. Every later request of the seller's (its reads, the connectors, the accept, the history, the refused close) uses the IDs it found. The buyer finds O1 from its own read of N1. So no actor uses an ID that only another's answer gave it.
- **The listing's city** is `TEST Albany`, so that every free-text field of the listing starts with `TEST` (2.2); the state is `NY`, the ZIP `12207`.
- **One challenge per address.** C03 and C13 require exactly one `dealoware.challenge` message at each address; a second would mean a challenge the run did not ask for. One case can bring a second: when a challenge's answer is lost and its code has not reached the receiver at the read-back, step 3 asks for a new challenge (2.6); if the first was in fact sent, the address then holds two, and the run fails C03 or C13 and is made again as a new run.
- **The record keeps the deal's text** (2.8 allows it; it holds only test data) and the key ID that signed it. As a second guard beside writing only what 2.8 lists, every line of the record, the summary and the output passes through a filter that replaces each key, challenge code, receiver secret and receiver address the run has seen with `[withheld]`; T19-05 scans for them all the same.
- **T19-01 confirmed the event table of 2.5** against the engine with no change, on SQLite locally and on PostgreSQL in CI. It also pins the request keys (each used once but for the two deliberate repeats) and the run's size (2.6).
- **A missing or an added message** in an otherwise right sequence is reported as such ("message 4 … is missing"), not as the first message that differs.
- **The three reviews of the build** (security, correctness, this document) asked for, and got:
  - a Ctrl+C at any point ends in clean-up and a record `stopped` (2.1), never an unhandled exception;
  - record writes are best effort (a few tries, then one note on the console; the next change tries again), a record fault can never cause a resend, and a message already recorded is not written again;
  - the record folder kept out of every git work tree (the tool refuses one; `.gitignore` names `exit-run-records/` and `exit-run-*.json`, `exit-run-*.txt`);
  - the seller's IDs from its own lists (above);
  - every failure of step 1 stopping the run before its first write (C01);
  - the search taking only a result named `TEST {word}` that is the run's listing, within 15 searches (C06);
  - the receiver read without `since`; `availableTools` required (C12); the receiver's `headers` and `size` required (2.3); resent copies compared byte for byte, a message at no participant's address and escaped JSON text caught (C13);
  - the guard's additions of 2.1 (a released local engine needs the OK; the receiver's host; no proxy; answers capped at 2 MB; unknown arguments not echoed; a record folder that cannot be made gives exit code 2).
- **The re-checks' leftovers:**
  - a listing whose create answer was lost (a Ctrl+C just after the engine committed it) is looked up in step 17 by its name in the seller's own listings, recorded and removed;
  - a sign-up stopped by a cancel records that an unused participant may exist;
  - the work-tree check follows junctions and symbolic links;
  - an escaped backslash is decoded first, so `\\u0040` is not taken for `@`.

## 6. What T19 does not include

| Left out | Step |
|----------|------|
| The verified-email mark and E3.1's refusal | T20 |
| Checks of listing text, photos and public knowledge for contact details | T23, T61, later steps |
| Events to the Platform, pages, notices, activity reasons, the assistant's real moves | T25, T29, T22, Stage 2; tested at T38 |
| A load test of the live system | The growth steps |
| An automatic delete of the test participants through the admin API | Not planned: the admin API needs the owner's own session |

## Questions for the owner

**Question 1. Where should the receiver for the signed deal run during the exit run?**
The live engine only sends to a public `https` address on port 443 with a valid certificate, never under `dealoware.com`, and the run must read each challenge code there. The signed deal it receives holds the test participants' contact emails (reserved example addresses) and the test listing.

- (a) A small receiver in AWS, in a stack of its own, apart from the engine's: one function with its own public HTTPS address (not under `dealoware.com`). It keeps what it receives for 7 days and gives it back only to a caller holding a read secret. Its own infrastructure release, with your OK. Less than $1 a month at this volume. It can stay for the Stage 2 exit run or be removed after T19.
- (b) A receiver the run starts itself, on a machine with a public address, a host name and a certificate: a short-lived server, or a tunnel from this computer through a tunnelling service. No standing stack, but more parts to set up on every run, and a tunnelling service sees every message in clear.
- (c) A third-party request-bin service. No infrastructure and no cost, but an outside company keeps the challenge codes and the signed deals, anyone with the bin's address can read them, and its limits and terms can change.
- (d) No receiver now: T19 waits until the Platform takes events (T25). Not recommended: T20 and T21 wait for T19.

Recommended: (a). It keeps the deal and the codes in our own hosting, costs almost nothing, is set up once, and can be used again at the Stage 2 exit run.

**Question 2. May the run use three test participants instead of two?**
The plan's exit test names two test participants. But the second negotiation on the same listing must be open when the deal is made, so that the deal pauses it, and the engine refuses a second open negotiation by the same caller on the same listing. After the deal the listing is Reserved and takes no new start. So the second negotiation needs a third participant.

- (a) Three: the seller and the buyer who make the deal, and a second buyer whose negotiation is paused, then closed.
- (b) Two, with the second negotiation on a second listing of the same seller. Then nothing is paused, since only a deal on the same single item pauses the others.

Recommended: (a). It is the only way to test the pause and the close on the same listing, as the plan asks.

**Question 3. What happens to the test participants after the run?**
They are made through the open sign-up, as the admin console's first test set was. Their names and every text of the listing, offers and strategy start with `TEST` and the run's ID; their emails are reserved `example.com` addresses. At its end the run removes its callback addresses, deletes its strategy and revokes its keys. A run that fails before the listing is completed also removes its own listing, so it leaves nothing in search; on a passed run the listing is Completed and out of search. Whatever you choose, the records the engine never deletes stay: the offer history, the events and their deliveries (the signed deal among them), the deal record and the request receipts.

- (a) After the run, you delete the three participants and then the listing in the admin console (a soft delete; about five minutes of your time). Your deletes are in the audit log.
- (b) Nothing is deleted: the keys are revoked, the listing is Completed and out of search, and the three participants stay in the console's lists, marked `TEST`.
- (c) Run on a separate test copy of the engine instead of the live system. It is not the exit test the plan asks for, and needs a new test copy.

Recommended: (a). It is what was done with the first test set; it keeps test records out of the console's lists and out of later counts; and the hand step comes after the run, so the run itself has none.

**Question 4. How should your OK for the live run be given?**
The run writes to the live database, so it needs your recorded OK. For about five minutes its listing, marked TEST, is in live search: anyone who searches for the word "test" can see it.

- (a) One OK covers up to three runs of the same tool version against the same engine version within 7 days, each with new test participants. A new engine release or a change to the tool needs a new OK. Each run's record names the OK.
- (b) One OK for each run.

Recommended: (a). A run stopped by a passing cause, such as a network fault, can be made again at once, while any change in what runs comes back to you.

**Question 5. May T19 close having tested only the S7 channels that exist in Stage 1 and already have their checks?**
S7 asks each stage's exit run to test every channel through which an identity could leak. In Stage 1 these exist and are tested: API answers, events, stored answers replayed for a request key, the inbound connectors, the assistant's stub, and the check of offer terms for contact details. These exist but have no check yet: the text of a listing, and the intent a caller sends when starting a negotiation (free text when the listing's own intent is not a common one such as buy or sell). Both are shown to the other side before accept and take any text until their checks come in T23 and T61, as the plan's Stage 1 note accepts; a seller could write an email address into a listing today. These do not exist yet: photos, public knowledge, website pages, notices, activity reasons, an AI model, and events to the Platform.

- (a) Yes. T19 tests every channel that exists and has its check, as listed in section 2.7. The unchecked text and the channels not yet built are tested by the Stage 2 exit run (T38), after the steps that build their checks.
- (b) No. Name the channel T19 must add, and the step that must come first.

Recommended: (a). A channel cannot be tested before it, or its check, is built, and the plan already puts each of them before T38 (T61 among T38's dependencies).
