# T17 — Task document: events, callback addresses, the signed deal, delivery

| Field | Value |
|-------|-------|
| Step | T17 of the General Plan, version 13 (Stage 1) |
| Implements | High Level Specification, version 14, items **E7.1**, **E7.2**, **E7.3**, **E4.2**, **E4.4**, **S2** and the event part of **S3** |
| General Plan row | General Plan, version 13, row T17 |
| Depends on | T13, T14, T15 and T16, all on `main` (`3f053f1`, T16 merged as pull request #127) |
| Form | One short document in place of the architecture step, the specification and the plan, as for T16 |
| Source | The T17 part of the 13 December build (commit `2e21a4f`, migration `20261213154258_T17Events`), corrected where it fails an HLS item, and rebuilt on `main` |
| Status | Built on branch `claude/t17-events`. Section 2 is the design as built. Section 5 lists where the 13 Dec code falls short, the review of this document, the owner's decisions of 21 December 2026 (the recommended answer to each of the five questions of section 8), and the deviations and notes as built (5.4) |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 14. **The 13 Dec code** is commit `2e21a4f`. **Event** is a row of the new table `EngineEvents`: one fact, written with the change that caused it. **Message** is what one recipient receives about one event. **Delivery** is one message on its way to one destination: the Platform, or one callback address. **Sub** is a participant's public ID. **Party** is one of the two participants of a negotiation. **Hold** is a conditional update that changes nothing (`Version` set to itself) but takes the row locks, as T13's `HoldPausedOfListingAsync` and T16's offer cancels do.

The 13 Dec commit holds T14 to T24, T47, T49, T53 and T61 together. T17 takes only its own part. Where the 13 Dec event code is interleaved with a later step (the verified-email rule, speed limits, field checks, the assistant doorway, reports, ratings), that part is left out and named in section 7. T17 needs no code from those steps.

## 1. Scope

| HLS item | In short | Section |
|----------|----------|---------|
| E7.1 | An event is written in the same transaction as the change that caused it, for each change the item lists | 2.1, 2.2 |
| E7.2 | A background task delivers each event, signed, to the Platform and to the recipient's proved callback addresses; retries for up to 24 hours; every attempt recorded; give-ups listed for the operator; order per negotiation; an ID, a time and a format version on each | 2.4, 2.5, 2.6 |
| E7.3 | No event shows a counterparty's identity before accept | 2.3 |
| E4.2 | Callback addresses: add, prove, list, remove; under the address rule; ownership proved by a challenge | 2.7 |
| E4.4 | The signed deal, sent to each party's proved callback addresses: a fixed copy of what was agreed, never a callback address, signed with a named key that can be replaced | 2.8, 2.9 |
| S2 | The address rule: HTTPS only, no redirects, one lookup and the connection only to that address, private and metadata ranges and Dealoware's own hosts refused, checked at save and on every call | 2.10 |
| S3 (events) | Delivered at least once, applied once: an ID for the receiver to ignore a repeat, and delivery under a database lease | 2.5, 2.6 |

The rest of S3 (one assistant decision at a time, one key for a decision, its move and its charge) belongs to the assistant and credits steps (HLS P5.1, P6.3). The move's key is T16's `Idempotency-Key`, already on `main`.

## 2. What is built

### 2.1 Events written with their change (E7.1)

Code: `EngineEvent`, `IEngineEventLog` (one method, `Stage`), the repositories and endpoints named in 2.2.

- **Same transaction.** Every path stages its events on the same database context, inside the same unit of work, as the change. They commit or roll back together. A path that runs its own transaction (the end-time task, the pause-limit task, the expiry on read, the operator's edits) saves its events before its commit, as T16 does for history entries.
- **A replayed request writes nothing.** A repeat with T16's `Idempotency-Key` returns the stored answer and runs nothing, so it writes no second event.
- **Bulk changes report what they moved, by ID and by outcome.** Every bulk path first holds the rows it may move, then reads the held rows' IDs (and what decides each one's outcome), then moves them by ID, one statement per outcome, and returns the IDs per outcome. A row another writer moved first is not held, not moved and not reported, so no row gets two events and none is missed. No path matches rows by a time of change (T16 review N2), and no bulk path reports by reading the status again after its update (the pause-limit task reads only its own single row, which it holds). The paths on `main` and what T17 changes:

| Path (on `main`) | Called by | Today | In T17 |
|------------------|-----------|-------|--------|
| `NegotiationRepository.EndLiveNegotiationsOfListingAsync` | The owner's removal of a listing | Two plain updates (lapsed to Expired, the rest to Closed); returns a count | Hold the listing's Open and Paused rows; read their IDs and end times; expire the lapsed, close the rest, by ID; return both lists |
| `NegotiationRepository.PauseOthersOnListingAsync` | Accept on a single item | One plain update; returns a count | Hold the other Open, not lapsed rows; read; pause by ID; return the IDs |
| `NegotiationRepository.ExpireLapsedOthersOnListingAsync` | Accept on a single item | Reads the lapsed, updates, then reads again the rows now Expired, so a row the end-time task or the expiry on read expired in between is reported as its own | Hold the other lapsed Open rows; read; expire by ID; return the held IDs |
| `NegotiationRepository.EndPausedOfListingAsync` | Complete (`ArtifactEndpoints`, the complete route) | Holds, then ends; returns one list of ended IDs | The same hold; returns the Expired and the Closed IDs apart |
| `NegotiationRepository.ResumePausedOfListingAsync` | Reopen | Holds, then expires, closes (paused past the limit) and resumes; returns only the ended IDs, not split | Returns the Expired, the Closed and the Resumed IDs apart |
| `NegotiationPauseLimitPass` (one row per transaction) | The pause-limit task | Sets Expired or Closed in one statement, by the row's end time | Reads the row's outcome inside its transaction, after its update, while the row is held |
| `OfferRepository.CancelOpenOffersOfListingAsync`, `CancelOpenOffersOfNegotiationsAsync` | A material edit, a removal, a close, an expiry, an accept, the tasks, the operator's close and expiry | Already hold, read and cancel by ID (T16) | Gain a `reason` parameter; stage one `offer-cancelled` per ID, with that reason, beside the history entry |

  Single-row paths (a party's moves, the end-time task, the expiry on read, the operator's close, expiry and cancel) know their row and outcome from their own conditional write.
- **Order.** `EngineEvents.Sequence` is a 64-bit number the database assigns on insert. Every writer of a negotiation's events first takes that negotiation's row (a move, a hold or a claim), and every writer of a listing's events first takes the listing's row; each stages its events after that. The paths that change a negotiation through a version-checked save rather than a conditional update (the expiry on read, the operator's edits) save that change first, then add their events in a second save in the same transaction; a save that loses to another writer fails on the moved version and rolls back the whole transaction, events included, so no event is numbered before its row is taken. So for one negotiation, and for one listing, the numbers follow the commit order. Within one change, events are staged in the order of the moves. A test pins that both databases assign ascending numbers in staging order (section 4).
- **The 24-hour warning** (`negotiation-expiring`) is written by the end-time task, in a transaction per negotiation: it first claims the negotiation row (`Version` set to itself, while Open or Paused, with the end time it read), then stages the event with a dedupe key (`expiring:{negotiation}:{end time}`) under a unique index. A move that got in first makes the claim match nothing, and nothing is written. Two copies of the task, or two passes, write it once.

### 2.2 The events

| Type | Written by | Recipients | Extra fields |
|------|------------|------------|--------------|
| `negotiation-started` | Start | Both parties | |
| `offer-placed` | Place | Both parties | `amount`, `currency` (question 5) |
| `offer-countered` | Counter | Both parties | `offerId` is the new offer; `replacesOfferId` the one it replaces; `amount`, `currency` |
| `offer-accepted` | Accept | Both parties | `amount`, `currency` |
| `offer-declined` | Decline | Both parties | |
| `offer-withdrawn` | Withdraw | Both parties | |
| `offer-cancelled` | Every path that cancels an open offer (T16's `cancelled` and `operator-correction` entries) | Both parties | `reason`: `listing-changed` (a material edit), `listing-removed`, `negotiation-ended` (a close, an expiry, the pause limit, a complete), `other-offer-accepted`, `operator` (the operator's cancel of one offer, and the offers cancelled by the operator's close or expiry) |
| `negotiation-closed` | A party's close; the operator's close; the listing's removal; complete; reopen (paused past the limit); the pause-limit task | Both parties | `reason`: `party`, `operator`, `listing-removed`, `listing-completed`, `pause-limit` (the task, and the reopen's close of negotiations paused past the limit) |
| `negotiation-expired` | The end-time task; the expiry on read; the accept's expiry of lapsed others; the listing's removal; complete; reopen; the pause-limit task; the operator's expiry | Both parties | |
| `negotiation-expiring` | The end-time task, once per end time, when the end is within 24 hours | Both parties | `endsAt` |
| `negotiation-paused` | Accept on a single item, for the other live negotiations | Both parties of each | |
| `negotiation-resumed` | Reopen | Both parties of each | |
| `listing-reserved` | Accept on a single item | The owner | |
| `listing-completed` | Complete | The owner | |
| `listing-reopened` | Reopen | The owner | |
| `listing-removed` | The owner's removal | The owner | |
| `deal` | Accept | Both parties | The signed deal (2.8) |

No event is written for: the operator's deletes (a negotiation, a participant, a listing, or a single open offer: a deleted record is not one of the changes E7.1 lists), and the owner's pause and resume of a listing (not in E7.1). Section 5.4 lists them. The events E7.1 lists that wait for later steps are in section 6.

### 2.3 What a message holds (E7.2, E7.3)

One message per event and recipient. Its body is JSON, built once and signed once (2.9), then sent unchanged on every try:

| Field | Value |
|-------|-------|
| `kind` | `dealoware.event` (the challenge is `dealoware.challenge`; the deal inside is `dealoware.deal`), so a signed body of one kind can never pass as another |
| `id` | The message ID. A receiver ignores a repeat by it |
| `eventId` | The event's ID, the same for both parties |
| `type` | The event type (2.2) |
| `formatVersion` | `1` |
| `time` | When the change happened (UTC, milliseconds) |
| `recipient` | The recipient's own sub |
| `by` | `you`, `other-party`, `engine` or `operator` |
| `negotiationId`, `offerId`, `replacesOfferId`, `listingId`, `reason`, `endsAt`, `amount`, `currency` | As the type uses them; otherwise absent |
| `deal`, `dealSignature`, `dealKeyId` | On `deal` only (2.8) |

- **`by`, per recipient.** The event row stores who moved: a sub, `engine` or `operator`. For each recipient: the recipient's own sub is `you`; the other party of this negotiation is `other-party`; `operator` stays `operator`; anything else is `engine`. So a sub that is not a party to this negotiation (buyer 1's accept that pauses buyer 2's negotiation) is `engine` for buyer 2.
- **No identity before accept** (E7.3). The stored sub is never sent. A message never holds the other party's sub, display name, contact email or callback address. The only message with identities is `deal`, written at the accept.
- **Little else** (question 5, recommended answer). Besides IDs, offer messages carry the amount and currency, and the warning its end time. An offer with no amount sends no `amount` or `currency` field. No free text written by a user (no listing title, no terms) is ever in a message: it goes to every receiver and is checked for contact details only from T61 on. The rest is read through the API, where the privacy rules apply.
- **The Platform** receives the same message as the participant, one per recipient. It learns whom to notify from `recipient`, which is that participant's own sub.
- **What a receiver must check:** the signature with the key named (2.9); `kind` and `type`; that `recipient` is the participant it serves; that it has not seen `id` before (keep IDs for at least 48 hours); and that `time` is not older than it accepts (at least 25 hours, as tries go on for 24).

### 2.4 Destinations, expansion and the Platform (E7.2)

- **Expansion.** The delivery task takes events not yet expanded, in `Sequence` order. For each event, one transaction: renew the lease (2.6; lost, roll back and stop); claim the event (`ExpandedAt` set where it is still null; nothing matched, skip it); write its deliveries; commit. For each recipient: one delivery to the Platform (when its address is set), and one to each of the recipient's callback addresses that is proved and not removed at that moment. A soft-deleted recipient gets none. A recipient with no destination gets nothing, and the event still counts as handled.
- **Never two copies.** The claim and the unique index on (`EventId`, `RecipientSub`, `Destination`) of `EventDeliveries` mean a copy that lost its lease, or a second pass, can never write a second delivery of the same message with another message ID.
- **The Platform's address** is a deployment setting, `DEALOWARE_EVENTS_PLATFORM_URL` (question 2, recommended answer). Empty means off: no Platform deliveries are written, and events recorded while it is off are never sent to it. At start only its form is checked (2.10), with no name lookup on the start path; a bad form stops the start. The lookup and the address checks run on every call, as for every destination, except the refusal of Dealoware's own names and of the addresses they resolve to, since the Platform is one of Dealoware's own hosts.
- **A removed callback address.** Its pending deliveries are marked dropped. They are not tried again and not listed for the operator.

### 2.5 Delivery, retries, order, records (E7.2, S3)

Code: `EventDeliveryService` (a background service, as the end-time task), `EventDeliveryPass`, `PinnedHttpsSender`.

- **The pass** starts every 15 seconds on each copy of the engine; only the copy holding the lease (2.6) goes on. It expands new events, gives up what is too old, then sends due deliveries for at most 60 seconds.
- **Sending.** An HTTPS `POST` of the message body, with `Content-Type: application/json`, `Dealoware-Message-Id`, `Dealoware-Key-Id` and `Dealoware-Signature` (2.9). Success is any 2xx answer within the time limit. Anything else is a failure: a 3xx (redirects are never followed), a 4xx, a 5xx, a refused address, a time-out, a TLS error.
- **Checked again before each send.** The callback address is still proved and not removed, and the recipient is not deleted; otherwise the delivery is dropped and nothing is sent.
- **Order per order group and destination.** A delivery's order group is its negotiation, or, for a listing event, its listing. A delivery is sent only when no earlier delivery (lower `Sequence`) of the same order group to the same destination is still pending.
- **Fair across destinations, one send at a time.** The pass works in rounds. In each round it takes, for each destination with something due, the first due delivery of one of its order groups, and sends them one after another; destinations last tried longest ago go first. A destination that fails is skipped for the rest of the pass. So a dead destination costs at most one try (10 seconds) per pass, and cannot hold back the others. Sends are not run in parallel: one send at a time keeps the lease and the records simple, and Stage 1's volume needs no more (section 5.4).
- **Retries.** After failed try *n*, the next is due after 1, 2, 4, 8, 16 minutes, then every 30 minutes.
- **A pause per destination, across passes.** Each destination also has its own next-try time and failure count (in `DeliveryDestinations`). After a failure at a destination, no delivery to it is due before that time, on the same 1, 2, 4, 8, 16, then 30-minute steps; a success resets it. So a dead destination with many order groups costs one try per step, not one try every pass.
- **Recovery.** A receiver that is down for an hour gets its messages within about 30 minutes of coming back (the HLS E7 finish line; test T17-24).
- **24 hours.** No try is made once the event is more than 24 hours old. At the start of each pass, every pending delivery past that line is marked given up, whether it failed or was waiting behind an earlier one. A given-up delivery no longer blocks the later ones of its group.
- **Every attempt is recorded** in `DeliveryAttempts`: the delivery, the time, the HTTP status if any, and the outcome (`delivered`, `failed`, `refused`, `timeout`). No body or header of the answer is kept. The record and the delivery's new state are saved in one transaction that first renews the lease; a copy that has lost the lease saves nothing (the message may then be sent again, which receivers ignore by its ID).
- **Logs** name the delivery, the callback ID and the host, never the full address: its path or query may hold the receiver's token.
- **Listed for the operator.** `GET /admin/api/events/undelivered` (route name `AdminListUndeliveredEvents`), behind the admin session gate, the CoreOwner only. Up to 200 given-up deliveries, newest first, each with the delivery and message IDs, the event's ID, type and time, the destination kind (`platform` or `callback`), the callback ID and host (never the full address), the number of tries, the last status and when it was given up. A read: no audit row. No console page and no resend.
- **Off switch.** `DEALOWARE_EVENT_DELIVERY_DISABLED=true` stops the service (tests). Events are still written.

### 2.6 The lease (S3)

- **Its own table,** `EventDeliveryLease`: one row, seeded by the migration, with the holder (a random ID per process) and the time it lapses. It is not an engine setting: the operator's settings page never shows it.
- **Taking and renewing it.** One conditional update that matches only when the row is free, lapsed or already this holder's, and sets this holder and a new lapse time. The times are the database's clock on PostgreSQL (`now()`), so two copies with different clocks agree; on SQLite, used in tests only, the engine's clock.
- **Keeping it.** The lease lasts 2 minutes. It is renewed in the transaction of each expansion and of each delivery's record (2.4, 2.5). A pass that fails to renew stops at once. One send lasts at most 10 seconds (2.10), so a living holder never lets it lapse.
- **Repeats can still happen** (a copy dies after a send and before its record). That is why every message has an ID and receivers ignore repeats (S3).

### 2.7 Callback addresses (E4.2)

Code: `CallbackEndpoints`, `CallbackAddress`. Each route is behind the participant's sign-in (no valid sign-in: 401, no body). The proof below is the recommended answer to question 4, (b).

| Action | Route | Answer |
|--------|-------|--------|
| Add | `POST /callbacks`, body `{"url": "..."}` | 201, `Location: /callbacks/{id}`, `{id, url, status: "pending", createdAt}` |
| Send a challenge | `POST /callbacks/{id}/challenge` | 200, `{id, challengeSentAt}` |
| Prove | `POST /callbacks/{id}/prove`, body `{"code": "..."}` | 200, `{id, url, status: "proved", provedAt}` |
| List | `GET /callbacks` | 200, the caller's addresses not removed: `id`, `url`, `status`, `createdAt`, `provedAt` |
| Remove | `DELETE /callbacks/{id}` | 204 |

- **Add.** The address must pass the rule (2.10), checked with a fresh lookup. Refused: 400, `{"error":"A callback address must be an https address with a host name."}` for the form, and `{"error":"This address cannot be used."}` for every other refusal, a name that does not resolve included, so the answer does not tell what a name resolves to. At most 5 addresses per participant that are not removed: 409, `{"error":"You already have 5 callback addresses. Remove one first."}`. The same address twice: 409, `{"error":"This callback address is already added."}`.
- **Send a challenge.** The engine makes a fresh random code (128 bits, hex), keeps only its hash and an expiry of one hour, and sends the address one signed message: `kind: "dealoware.challenge"`, `id`, `time`, `formatVersion`, `callbackId`, `recipient` (the caller's sub) and `code`. Any 2xx answer counts as sent; its body is not read. The caller then reads the code at its receiver and proves with it. A new challenge replaces the old code. The plain code exists only in that one message: it is never stored, never logged, and never written to `EventDeliveries.Body` or an attempt record (the challenge is sent directly, not through the event tables). A challenge on an address already proved: 409, `{"error":"This callback address is already proved."}`, nothing sent or counted.
- **Prove.** The sent code is hashed and compared with the stored hash by `CryptographicOperations.FixedTimeEquals`. The right code, before it expires: proved. A wrong or expired code: 422, `{"error":"The code is wrong or has expired. Send a new challenge."}`. Wrong codes are counted by a conditional update (`WrongCodes` raised while below 5, and only while the code is the one compared), so parallel guesses cannot pass the limit; at 5 the stored code is void. Already proved: 200, nothing changes.
- **Limits on outbound calls** (each challenge is one call the engine makes for the caller). Each is taken by a conditional update before the call, so parallel requests cannot all pass:
  - per address: 5 challenges per hour (a counter and window on the address row);
  - per participant: 10 challenges per hour across all its addresses, removed ones included (a counter row per participant in `CallbackChallengeWindows`), so adding and removing addresses gives no more calls; the participant's first challenge inserts that row, and of two first challenges at once the one that breaks the key reads the row again and takes its count by the conditional update;
  - per engine copy: at most 4 challenge calls at once (a semaphore); over that: 503 with `Retry-After: 5`, `{"error":"Try again shortly."}`, and nothing is counted.
  Over the address or the participant limit: 429 with `Retry-After`.
  The windows are fixed hours, so up to twice a limit can be sent across the boundary of two windows; that is accepted.
- **The rule at challenge time.** The address is checked again (form, lookup, call). Refused, a name that no longer resolves included: 422, `{"error":"This address cannot be used."}`, the same sentence as at add; the try is counted and the address stays pending. A failed call (time-out, non-2xx, TLS): 422, `{"error":"The address did not accept the challenge."}`, counted.
- **Not the caller's, removed or unknown:** 404, no body, on every route.
- **Remove** marks the address removed (the row stays, for the attempt records and the limits) and drops its pending deliveries.
- **Who sees an address.** Only its owner, through these routes. It is never in an event, a deal, a negotiation answer or the other party's view. The operator's list shows its host only.

### 2.8 The signed deal (E4.4)

Code: `DealRecord`, the accept path in `OfferEndpoints`, `IArtifactRepository.GetForDealCopyAsync`, `ContactRelease.ForGrantAsync`.

- **When.** In the accept's transaction, after the offer is accepted and the two accept grants are made, the engine builds the deal, signs it with the current key (2.9) and stores it in `DealRecords` (one per negotiation), with the `deal` event.
- **The emails, from the grants just made.** On `main` the accept only adds its grants to the context; they are saved with the commit, and `ContactRelease` finds grants by a database read, so a deal built in the transaction would read none. T17 adds `ContactRelease.ForGrantAsync(grant)`, which only calls the existing, unchanged `ContactRelease.FromGrantorAsync(participants, fieldPolicy, grant.GranteeSub, grant.GrantorSub, ...)`: the grantee as the principal, the `ForAcceptedNegotiation` context, the `ShareOutbound` action on the contact email, and a deleted grantor sealed (no email), because `GetBySubAsync` does not find a deleted participant. It is the step the existing reads run after they find their grant in the database. The accept passes it the two grants it has just made. One rule, no extra save. Test T17-26 checks both emails are in the deal.
- **What it holds.** `kind: "dealoware.deal"`; `formatVersion`; `negotiationId`, `offerId`; `agreedAt`; the accepted offer's `amount`, `currency` and `terms`; both parties' subs, as `partyA` and `partyB`, with which one owns the listing; each party's contact email as T14's rule releases it to the other, or null when not released; and a copy of the listing as it stood at the accept: ID, intent, kind, category, location fields, entities with their facts and properties, values.
- **What it never holds.** A callback address, a login email, a display name.
- **The verified mark** does not exist until T20 (HLS E4.1). Until then the deal carries the contact email as T14 releases it, as the General Plan's Stage 1 note says. T20 adds the condition that the email is verified.
- **How it is sent.** The `deal` message carries the deal as the exact signed text (`deal`, a JSON string), with `dealSignature` and `dealKeyId`. A receiver can keep these three and check the deal on its own, apart from the message.
- **Kept.** The record is never changed. The API's login may only read and add it.

### 2.9 Signing (E4.4, E7.2)

Code: `EventSigner`, `EventSigningKeys`, `EventSigningKeyValidator`, `GET /events/keys`.

- **Algorithm.** ECDSA on the P-256 curve with SHA-256 (ES256). The signature is over the exact bytes of the body sent. It is sent as base64url of the 64-byte `r||s` form. A receiver checks it with the public key; no receiver holds a secret that could forge a message.
- **The key's name.** Each key has an ID (`Dealoware-Key-Id`), for example `2026-12`. The deal stores the ID of the key that signed it.
- **The public keys** are at `GET /events/keys`, without sign-in, as a JSON Web Key Set (`kty` `EC`, `crv` `P-256`, `alg` `ES256`, `use` `sig`, `kid`), cacheable for 5 minutes. It lists the current key and every retired key still configured. A receiver that meets a key ID it does not know fetches the set again (at most once a minute), then checks.
- **Settings.** `DEALOWARE_EVENT_SIGNING_KEY`: the current private key, PKCS#8 PEM. `DEALOWARE_EVENT_SIGNING_KEY_ID`: its ID. `DEALOWARE_EVENT_RETIRED_KEYS`: optional JSON list of `{kid, publicKeyPem}`, published so old deals and messages still check.
- **Where the private key lives in production:** question 1. The engine does not ship with any key.
- **Fail closed.** Outside Development the API process refuses to start (exit 1, as for the token key) when the key is missing, not a P-256 private key, or has no ID, or when a retired key repeats the current ID. The one-shot commands (migrate, roles, check, the setup link) return before this check and do not need the key. In Development, with no key set, the engine makes a new key at each start with the ID `dev-` and a random suffix, and logs that it did. Tests set a fixed test key in the test host. There is no built-in fallback key.
- **Replacing the key.** Put the new private key and ID in place, add the old key's public half to the retired list, deploy. Receivers pick up the new key on its first unknown ID. Messages already built keep their old signature and key ID, so the old public key must stay listed for at least 24 hours; deals keep theirs for as long as receivers may check them.

### 2.10 The address rule (S2)

Code: `AddressRule` (the form and the ranges), `PinnedHttpsSender` (the call). One rule for callback addresses now and for a user's own AI address later.

**The form, at save and before every call:**

- An absolute URL of at most 500 characters. Scheme `https`. Port 443 (written or implied). No user name or password in it. No fragment.
- The host must be a DNS name of at least two labels. An IP written as the host is refused in every form: dotted, decimal (`2130706433`), octal, hex (`0x7f.1`), short (`127.1`), percent-encoded, and IPv6 in brackets. A name whose last label is all digits, or looks like a hex number, is refused for the same reason. A single-label name (`intranet`) is refused.
- The name is compared in lower case, in its ASCII (IDN) form, after percent-decoding, with a final dot removed. Refused names: `dealoware.com` and every name under it; `localhost` and every name under it; and the names in the setting `DEALOWARE_ADDRESS_RULE_REFUSED_HOSTS` (a list, empty by default).

**The lookup and the connection, on every call:**

- The name is looked up once per call, with a 5-second limit. Every address returned must be allowed; one refused address refuses the call. The addresses that Dealoware's own names (`dealoware.com`, `api.core.dealoware.com`, `admin.core.dealoware.com`) resolve to at that moment are also refused.
- The check runs inside the connection callback of the HTTP handler: the callback does the lookup, checks the addresses, connects to an allowed one, and checks the socket's remote address again before it returns. The connection can only go to an address that was just checked. A DNS answer that changes between calls (rebinding) is checked again on the next call.
- HTTP/1.1 only, with the exact-version policy (`RequestVersionExact`). HTTP/3 is never used: it runs over QUIC, which does not pass through the connection callback.
- No connection is reused (each call opens its own), so each call checks again. No proxy is used. No cookies are sent or kept. Redirects are off.
- TLS is checked as usual against the name: a valid certificate for that name, TLS 1.2 or later, no override.
- Time limits: 5 seconds to connect, 10 seconds for the whole call.
- Answer size: only the status line and headers are read (at most 16 KB of headers), never the body.

**Refused addresses** (IPv4-mapped IPv6 is checked as the IPv4 it holds):

| Family | Refused |
|--------|---------|
| IPv4 | `0.0.0.0/8`, `10.0.0.0/8`, `100.64.0.0/10`, `127.0.0.0/8`, `169.254.0.0/16` (cloud metadata `169.254.169.254` and the container metadata addresses among them), `172.16.0.0/12`, `192.0.0.0/24`, `192.0.2.0/24`, `192.88.99.0/24`, `192.168.0.0/16`, `198.18.0.0/15`, `198.51.100.0/24`, `203.0.113.0/24`, `224.0.0.0/4`, `240.0.0.0/4` (with `255.255.255.255`) |
| IPv6 | Everything outside `2000::/3`, which refuses `::`, `::1`, the IPv4-compatible and IPv4-mapped forms (the mapped ones checked as IPv4 first), `64:ff9b::/96` and `64:ff9b:1::/48` (NAT64), `100::/64`, `fc00::/7` (the cloud metadata address `fd00:ec2::254` among them), `fe80::/10`, `fec0::/10`, `ff00::/8`. Inside `2000::/3`: `2001::/23` (Teredo among them), `2001:db8::/32`, `2002::/16` (6to4) and `3fff::/20` |

**Who calls it.** Add (form and lookup), challenge (form, lookup, call), every delivery (form, lookup, call). The Platform's address: the form at start, then the same checks on every call except Dealoware's own names and their addresses (2.4).

### 2.11 What a caller sees, together

- Callback addresses: `https` on port 443 only; a host name, never an IP address; at most 5 per participant.
- Challenges: 5 per address and 10 per participant per hour, removed addresses counted; a code lasts one hour and 5 wrong codes void it.
- One refusal message for any address problem.
- Messages: signed with ES256; public keys at `GET /events/keys`, open to anyone; IDs plus the amount and currency of offers, never free text.
- Tries for 24 hours; order kept per negotiation (or listing) and destination; repeats possible, to be ignored by message ID.

### 2.12 The database change

Migration `20261213154258_T17Events` (the 13 Dec ID, in `main`'s style), additions only:

| Table | Columns | Indexes |
|-------|---------|---------|
| `EngineEvents` | `Sequence` bigint key, assigned by the database; `Id` Guid; `Type` text ≤ 40; `FormatVersion` int; `CreatedAt`; `NegotiationId`, `OfferId`, `ReplacesOfferId`, `ArtifactId` Guid null; `Reason` text ≤ 40 null; `EndsAt` null; `Amount` decimal(18,2) null; `Currency` text ≤ 3 null; `ActorKind` text ≤ 20; `ActorSub` text ≤ 200 null; `DedupeKey` text ≤ 200 null; `ExpandedAt` null | `Id` unique; `DedupeKey` unique; `ExpandedAt`, `Sequence` |
| `EventDeliveries` | `Id` Guid key; `MessageId` Guid; `EventId` Guid; `EventSequence` bigint; `OrderGroup` text ≤ 40 (`n:{id}` or `l:{id}`); `RecipientSub` text ≤ 200; `Destination` text ≤ 60 (`platform` or `callback:{id}`); `CallbackId` Guid null; `Body` text; `Signature` text ≤ 128; `KeyId` text ≤ 40; `AttemptCount` int; `NextAttemptAt`; `LastTriedAt`, `DeliveredAt`, `GaveUpAt`, `DroppedAt` null; `CreatedAt` | (`EventId`, `RecipientSub`, `Destination`) unique; (`Destination`, `OrderGroup`, `EventSequence`); `NextAttemptAt`; `GaveUpAt` |
| `DeliveryAttempts` | `Id` Guid key; `DeliveryId` Guid; `At`; `StatusCode` int null; `Outcome` text ≤ 20 | `DeliveryId` |
| `CallbackAddresses` | `Id` Guid key; `OwnerSub` text ≤ 200; `Url` text ≤ 500; `Host` text ≤ 255; `Status` text ≤ 20; `CreatedAt`; `ProvedAt`, `RemovedAt` null; `CodeHash` text ≤ 64 null; `CodeExpiresAt` null; `WrongCodes` int; `Challenges` int; `ChallengeWindowStart` null | `OwnerSub` |
| `CallbackChallengeWindows` | `OwnerSub` text ≤ 200 key; `Challenges` int; `WindowStart` | |
| `DeliveryDestinations` | `Destination` text ≤ 60 key; `Failures` int; `NextTryAt` null | |
| `DealRecords` | `Id` Guid key; `NegotiationId`, `OfferId` Guid; `Body` text; `Signature` text ≤ 128; `KeyId` text ≤ 40; `CreatedAt` | `NegotiationId` unique |
| `EventDeliveryLease` | `Id` int key; `Holder` text ≤ 64 null; `LapsesAt` null. One row, inserted by the migration | |

No foreign keys, no raw SQL, no row security, no trigger. `DatabaseTableGrants`: `DeliveryAttempts` and `DealRecords` read and add; the other six may change. `DatabaseCheck.CreatedColumns`, `SqliteDateTimeOffsetRewrite` and the migration pins (count 21) gain the new tables.

## 3. Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| Events in a table, written in the change's transaction, delivered by a background task | The HLS and the General Architecture ask for it; the engine already sends admin email this way | A message queue service |
| Hold, read, move by ID, per outcome, on every bulk path | Each moved row gets exactly one event, even when another writer gets there first | Plain updates returning a count; reading the status again after the update |
| A database sequence for order, after the row of the negotiation or listing is taken | Commit order for one negotiation or listing, whatever the clocks of two copies say | The 13 Dec order by time, then by a random ID |
| One message per recipient, built and signed once | A per-recipient `by` keeps identity out (E7.3); a retry sends the same bytes | One body for all, with the actor's sub (the 13 Dec code) |
| A `kind` in every signed body | A signed body of one kind can never be replayed as another | Relying on the type alone |
| Order per (order group, destination) | One broken address does not hold back the other party or other negotiations | Order per negotiation across all receivers (the 13 Dec code) |
| One send at a time, in rounds across destinations, a failed destination skipped for the pass | Fair, bounded, and simple to reason about under one lease | Parallel sends, kept for later if volume needs it |
| Status kept per delivery | A failure at one address does not re-send to the others; the operator sees which destination failed | One status per event (the 13 Dec code) |
| Expansion claimed per event, deliveries unique per (event, recipient, destination) | A lost lease or a second pass never makes two messages of one | Expansion by an unconditioned write |
| Retries 1, 2, 4, 8, 16, then every 30 minutes, none after 24 hours | Quick after a short outage; within 30 minutes after an hour's outage; the HLS's 24 hours | The 13 Dec 5 to 60 minute steps checked only when due |
| ECDSA P-256 (ES256), public keys at `GET /events/keys`, refetched on an unknown key ID | Any receiver can check; none can forge; built into .NET on every platform; a new key needs no notice | An HMAC with one engine-wide secret (the 13 Dec code), which every receiver would have to hold and could forge with; Ed25519, not built into .NET; publishing the next key a release ahead |
| The API refuses to start without a valid signing key | The same rule as the token key; nothing is ever signed with a known key | The 13 Dec fallback to a fixed development key |
| The lease in its own seeded table, on the database clock, renewed in every write of the pass | Not shown or edited as a setting; a long pass cannot outlive it; a copy that lost it writes nothing | A row of the engine settings, renewed once per pass (the 13 Dec code) |
| The check inside the connection callback, HTTP/1.1 only, no reused connections, no proxy | The address checked is the address connected to, on every call | An address pinned through a request-wide value with pooled connections (the 13 Dec code); HTTP/3, which bypasses the callback |
| Host names of two labels or more, port 443 only | Number forms of IP addresses and internal short names cannot slip past the form check; no port scanning through the engine | Any host and port |
| One refusal message for every address problem | The answer does not reveal what a name resolves to inside the network | A message per reason |
| Challenge limits per address, per participant and per copy, taken before the call | Bounds what a caller can make the engine send, before T18's limits, also under parallel requests and churn | No limit (the 13 Dec code) |
| The deal's emails by T14's rule, applied to the grants in hand | One rule for who sees an email after accept; correct inside the accept's transaction | Reading the participants' rows directly (the 13 Dec code) |
| `DealRecords` read and add for the API login | A fixed copy is never changed by the engine | Forced row security (the 13 Dec code), which T16's review rejected |
| The undelivered list as an admin API route | The smallest form, as T16's history | A console page |

**Release and rollback.** The migration adds eight new tables and changes none, so the previous release runs on the new schema. Its migrate step refuses a database holding tables in neither of its lists, as with T13's to T16's tables; a rollback skips that step. During a deploy overlap or after a rollback, the previous release makes moves without events, and nothing fills those holes later. The new release's API refuses to start without the signing key, so the key must be in place before the release (question 1).

## 4. Tests

| No. | Requirement | Proved by |
|-----|-------------|---------------------|
| T17-01 | Each event of 2.2 is written by each of its paths (every row of 2.1's table and every single-row path), once, in the change's transaction, with the right reason; a refused or rolled-back move writes none | `EventWriteTests.T17_01_EachPath_WritesItsEvents_Once_InTheOrderOfItsMoves` (a theory over 16 paths), `T17_01_ARefusedOrRolledBackMove_WritesNoEvent` |
| T17-02 | The operator's close, expiry and cancel write their events; the operator's deletes and the owner's listing pause and resume write none | `AdminEventTests.T17_02_TheOperatorsCloseAndExpiry_WriteTheirEvents`, `T17_02_TheOperatorsCancelOfAnOffer_WritesItsEvent`, `T17_02_AnEndTimeChange_ARefusedAction_AndTheDeletes_WriteNoEvent`; `EventWriteTests.T17_02_TheOwnersPauseAndResumeOfAListing_AndAPlainEdit_WriteNoEvent` |
| T17-03 | A move repeated with the same `Idempotency-Key` writes no second event | `EventWriteTests.T17_03_AKeyedRepeat_WritesNoSecondEvent` |
| T17-04 | A counter's event names the new offer and the one it replaces | `EventWriteTests.T17_04_Counter_NamesTheNewOffer_AndTheOneItReplaces` |
| T17-05 | PostgreSQL races on the bulk paths: each moved row gets exactly one event. The accept's expiry of lapsed others against the end-time task and against the expiry on read; the removal against a party's close; complete and reopen against the pause-limit task; two overlapping expiries on read | `EventRacePostgresTests` (six races, five rounds each) |
| T17-06 | `negotiation-expiring` once per end time, with two passes at once, and not at all when a move claims the negotiation first | `ExpiryWarningPostgresTests.T17_06_TwoPassesAtOnce_WriteTheWarningOnce`, `T17_06_AMoveThatClaimsTheNegotiationFirst_LeavesNoWarning`; `EventWriteTests.T17_06_TheWarning_OncePerEndTime_OnlyWithin24Hours` |
| T17-07 | Events staged in one change get ascending `Sequence` in staging order, on both databases | `EventOrderTests` (both databases) |
| T17-08 | No message before accept holds the other party's sub, name, email or callback address, nor any user-written text; `by` is right per recipient, including `engine` for a sub not a party to that negotiation | `EventPrivacyTests` (a scenario writing every type, both recipients, the Platform and callback addresses) |
| T17-09 | Expansion: the Platform (when set) and each proved address, per recipient; none for a pending or removed address or a deleted recipient | `EventExpansionTests` |
| T17-10 | Expansion stays single: two passes at once, and a copy that lost its lease, write each delivery once | `EventDeliveryPostgresTests` |
| T17-11 | Platform address empty: no Platform deliveries; a bad form: the API does not start; no name lookup at start | `EventExpansionTests.T17_11_…`; `EventStartupTests.T17_11_…` (the form, and the process exiting 1) |
| T17-12 | Order per (order group, destination); one failing address does not hold back the other party; a dead destination is tried at most once per pass and others still go; a dead destination with many order groups is not tried again before its own next-try time, across passes, on the 1, 2, 4, 8, 16, 30-minute steps, and a success resets it; listing events ordered per listing | `EventDeliveryOrderTests.T17_12_…` |
| T17-13 | Before a send: a removed address, an unproved one or a deleted recipient drops the delivery | `EventDeliveryOrderTests.T17_13_…` |
| T17-14 | Retry steps; no try after 24 hours; waiting deliveries given up too; a give-up unblocks the next; every attempt recorded | `EventRetryTests.T17_14_…` (test clock) |
| T17-15 | The operator's list: given-up deliveries only, the host and never the full address; CoreOwner only | `AdminUndeliveredEventsTests` |
| T17-16 | The lease: one holder on the database clock; a lapsed lease is taken over; a pass that loses it stops and records nothing more | `DeliveryLeasePostgresTests` |
| T17-17 | Callback routes: add, challenge, prove, list, remove; 401, 404, the 409s, the limit of 5 | `CallbackAddressTests.T17_17_…` |
| T17-18 | Proof: the code sent proves; a wrong, expired or replaced code does not; 5 wrong codes void it, also under parallel guesses; a challenge on a proved address is 409; the challenge is refused by the rule at challenge time, an unresolvable name included, with its 422; the plain code is in no table and no log | `CallbackAddressTests.T17_18_…` (test receiver) |
| T17-19 | Challenge limits: 5 per address and 10 per participant per hour, held under 10 parallel requests and under add and remove churn; two first challenges at once create one window row; 4 at once per copy | `CallbackChallengeLimitPostgresTests` (the limits one at a time and the gate on both databases; the parallel races on PostgreSQL, against three copies of the engine) |
| T17-20 | The address rule's form: http, user info, IP hosts in every number form, percent-encoded and IDN hosts, single-label names, bracketed IPv6, a port other than 443, own names with case and a final dot | `AddressRuleTests.T17_20_…` (theories) |
| T17-21 | The ranges: every refused IPv4 and IPv6 range of 2.10, mapped forms, and allowed public examples | `AddressRuleTests.T17_21_…` (theories) |
| T17-22 | A name resolving to a refused address is refused at add and at delivery; a name that changes to a refused address after proof is refused on the next call; the socket's address is checked | `PinnedHttpsSenderTests.T17_22_…` (test resolver); `CallbackAddressTests` (at add and at challenge time) |
| T17-23 | HTTP/1.1 with the exact policy, never HTTP/2 or 3; no redirect followed; a time-out after 10 seconds; no body read; no proxy; no reused connection; the full address never logged | `PinnedHttpsSenderTests.T17_23_…` (local test receiver, reached only through the hooks and the resolver a test puts in); the full address never logged: `CallbackAddressTests.T17_18_ThePlainCode_IsInNoTableAndNoLog_AndTheLogHoldsTheHostOnly` |
| T17-24 | The HLS E7 finish line: every change of 2.2 produces one signed message that reaches a test receiver set as the Platform and the right callback addresses, and a receiver down for one hour gets every message, in order, once it is back | `EventEndToEndTests.T17_24_EveryChange_ReachesThePlatform_AndTheRightAddresses_Once_Signed_InOrder`, `EventRetryTests.T17_24_AReceiverDownForAnHour_…` |
| T17-25 | Signatures check with the published key; a changed byte fails; `kind` differs per kind; the key ID is sent; retired keys are listed | `EventSigningTests`; the `kind` per kind and the headers in `EventPrivacyTests` and `CallbackAddressTests` |
| T17-26 | The deal: stored at accept with its signature and key ID; both parties' emails present, by T14's rule; a grantor deleted before the accept's commit gives a null email for that party; the listing copy, the offer, both subs; never a callback address, login email or display name; sent to both parties' proved addresses | `DealRecordTests` (both databases); its delivery in `EventEndToEndTests.T17_26_TheDeal_IsSentToBothPartiesProvedAddresses_AsTheStoredSignedText` |
| T17-27 | Start-up: the API refuses a missing, wrong-curve or ID-less key outside Development; the one-shot commands run without it; Development makes its own key | `EventStartupTests.T17_27_…` |
| T17-28 | The migration: last in every pinned list; the lease row seeded; no pending model change; the grants; the routes pinned | `EventsMigrationTests`, the migration-pin tests (count 21), `DatabasePendingModelChangesTests`, `DatabaseRolesPostgresTests`, `AdminRouteTable` |

CI's PostgreSQL job adds `EventRacePostgresTests`, `ExpiryWarningPostgresTests`, `EventDeliveryPostgresTests`, `DeliveryLeasePostgresTests`, `CallbackChallengeLimitPostgresTests`, `EventOrderTests`, `DealRecordTests` and `EventsMigrationTests` to its filter (`DatabaseRolesPostgresTests` is already in it).

**What "reaches the Platform" means in T17.** E7's finish line says each event reaches the Platform. The Platform does not exist until T25. T17 proves it with a test receiver set as the Platform's address (T17-24). The check against the real Platform waits for T25 and the Stage 2 exit run (T38).

## 5. Review findings and the owner's decisions

### 5.1 Where the 13 Dec code falls short

| No. | Item | What the 13 Dec code does | On `main` |
|-----|------|---------------------------|-----------|
| F1 | E7.3, S7 | Every message carries `actor`, the sub of the party that moved. A `negotiation-started` or `offer-placed` sent to the other party names who moved, before accept. Its test checks the email only | `by` per recipient; the sub is never sent (2.3) |
| F2 | E4.4, E7.2 | Signs with HMAC-SHA256 and one engine-wide secret. A receiver cannot check without that secret, and any receiver holding it could forge messages and deals for everyone | ES256 with published public keys (2.9) |
| F3 | E4.4 | With no key set, signs with a fixed development key, in any environment | The API refuses to start outside Development (2.9) |
| F4 | E7.2 | Nothing is sent to the Platform | A Platform destination, off until set (2.4, question 2) |
| F5 | E7.2 | Order is kept per negotiation across all receivers: one party's broken address holds back the other party's messages for up to 24 hours | Order per (order group, destination) (2.5) |
| F6 | E7.2 | Takes the 50 oldest due events, then skips the blocked ones: 50 blocked events stop all delivery | Rounds across destinations (2.5) |
| F7 | E7.2 | Events of one change are ordered by time, then by a random ID | A database sequence (2.1) |
| F8 | E7.2 | One status per event: when one address fails, all addresses get it again | One status per delivery (2.5) |
| F9 | E7.2 | A blocked event is never given up while it waits; the 24 hours is checked only when an event comes due | Everything past 24 hours given up at the start of each pass (2.5) |
| F10 | E7.2 | The operator's list is per event; it does not say which destination failed | Per delivery, with the host (2.5) |
| F11 | S3 | The lease is a row of the engine settings (the operator's settings page) and is renewed only when a pass starts; 50 events at 5 seconds per address can outlast its 5 minutes | Its own table, renewed in each write (2.6) |
| F12 | E7.1 | The operator's close, expiry and offer cancel write no event | Written (2.2) |
| F13 | E7.1 | No event on `main`'s expiry on read (the 13 Dec code has no such path) | Written (2.2) |
| F14 | E7.1 | A counter's event names the offer it replaced and not the new one | Both named (2.2) |
| F15 | E7.1 | Bulk changes find the rows they moved by their time of change (rejected by T16's review N2) | Hold, read, move by ID (2.1) |
| F16 | E7.1 | The 24-hour warning is deduplicated by a read; two copies of the task can write it twice | A claim and a unique dedupe key (2.1) |
| F17 | E4.2 | The engine gives the challenge code to the caller, then fetches the address with GET to see it. A page that shows what is in its own URL passes. The code never expires; tries are unlimited | Question 4; limits on every outbound call (2.7) |
| F18 | S2 | Not refused: `100.64.0.0/10`, `192.0.0.0/24`, `198.18.0.0/15`, the documentation ranges; IPv6 `::`, multicast `ff00::/8`, NAT64, 6to4, Teredo, IPv4-compatible forms | The ranges of 2.10 |
| F19 | S2 | Own hosts by name only, so a final dot (`dealoware.com.`) or another name for the same address passes; user info and any port are allowed; IP hosts are allowed | 2.10 |
| F20 | S2 | The pinned address travels in a request-wide value, while connections are pooled by host, so a call can reuse a connection made for an earlier lookup; the default proxy is on | The check in the connection callback; no reuse; no proxy (2.10) |
| F21 | S2 | Answers are read whole: a challenge answer of any size, and every delivery answer buffered | No body read (2.10) |
| F22 | E4.4 | The deal's emails are read from the participants' rows, not by T14's release rule | T14's rule (2.8) |
| F23 | E4.4 | `DealRecords` and `DeliveryAttempts` use forced row security, which T16's review rejected | Read-and-add grants (2.12) |
| F24 | E7.2 | A send can take the whole 5-second limit at each of several stages, and the name lookup has no limit of its own | 5 seconds to look up, 5 to connect, 10 in all (2.10) |

What the 13 Dec code gets right and T17 keeps: events staged on the change's context inside the unit of work; mostly-ID messages; the deal's listing copy and its fields; no callback address in the deal; redirects off; HTTPS only; the 2xx rule; a record per attempt; the operator's route name.

### 5.2 The review of this document's first version

The independent review of the first version (commit `03ce667`) said: accept after fixes.

| Finding | What it said | How it is met |
|---------|--------------|---------------|
| R1 | The bulk paths, checked against `main`: name every path and every event it writes; `ExpireLapsedOthersOnListingAsync` reports a row expired in between by another writer; `ResumePausedOfListingAsync` returns neither the resumed IDs nor the split; two paths are plain updates. Require hold, read, move by ID, per outcome; T17-01 must cover every path | 2.1's table names each path and its change; 2.2 completed; T17-01 covers every path; T17-05 races them on PostgreSQL |
| R2 | At accept the grants are only in the context, while `ContactRelease` reads the database, so the deal would carry no emails | `ContactRelease.ForGrantAsync` on the grants in hand (2.8); T17-26 |
| R3 | Expansion must be idempotent, and a copy that lost its lease must never make a second message | The claim on `ExpandedAt`, the unique index, the lease renewed in the same transaction (2.4); T17-10 |
| R4 | A dead destination must not block everyone; order fairly or in parallel; check the address and recipient again before a send | Rounds across destinations, a failed one skipped for the pass, one send at a time, with the reason (2.5); the check before each send; T17-12, T17-13 |
| R5 | Proof limits per participant across all addresses, removed ones included; a cap on concurrent calls; counters taken before the call; the answer when the rule refuses at proof time | 2.7; T17-18, T17-19 |
| R6 | Pin the HTTP version, never HTTP/3; check only the Platform address's form at start | 2.10, 2.4; T17-11, T17-23 |
| R7 | The warning must claim the negotiation row before its event gets its number; define the order of listing events | 2.1; order groups per listing (2.5) |
| R8 | Put question 4 fairly and add a per-address secret option; ask whether messages carry IDs only; drop the network condition from question 1; say how "reaches the Platform" is proven | Section 8, questions 1, 4 and 5; section 4's last paragraph |
| R9 | Add tests: the bulk races, single expansion under a lost lease, proof limits under parallel requests and churn, the HTTP version, a keyed repeat, the warning racing a move, the deal's emails; name the PostgreSQL classes | T17-03, T17-05, T17-06, T17-10, T17-19, T17-23, T17-26; the CI filter list |
| Nits | A reason on `negotiation-closed`; `by` for a sub not a party; the operator's delete of an offer and the listing pause and resume as deviations; a `kind` field; key rotation for receivers; the key check for the API process only; single-label names; no full address in logs; percent-encoded and IDN hosts; the database clock for the lease; records conditional on the lease; the lease row seeded; the erase path covering `EventDeliveries.Body`; the caller-visible limits together | 2.2, 2.3, 2.5, 2.6, 2.9, 2.10, 2.11, 5.4; T17-20 |

The re-check of the second version (commit `f317768`) said: accept after fixes.

| Finding | What it said | How it is met |
|---------|--------------|---------------|
| R4 again | A dead destination with many order groups still takes one 10-second try every pass, indefinitely | A pause per destination that carries across passes, on the same steps, reset by a success (2.5, table `DeliveryDestinations` in 2.12); T17-12 |
| R2 again | Say exactly what `ForGrantAsync` calls; test a deleted grantor | It calls the unchanged `FromGrantorAsync` with the grantee as principal (2.8); T17-26 |
| Nits | Codes compared in fixed time and wrong codes counted by a conditional update; the plain code never stored or logged; the same sentence for an unresolvable name at challenge time; a challenge on a proved address; 200 for the challenge; the window row's insert race; the boundary burst; no amount field for an offer without one; the reasons for the reopen's close and the operator's cancels, with a `reason` parameter on the cancel methods; "no bulk path" reads its status again; how the paths that save by version keep the order; question 1's network sentence; question 4's line on E4.2 | 2.1, 2.2, 2.3, 2.7, 2.8; section 8; T17-18, T17-19 |

### 5.3 The owner's decisions of 21 December 2026

| No. | Question (section 8) | Answer | Built |
|-----|----------------------|--------|-------|
| 1 | Where does the signing key live in production? | (a) A Secrets Manager secret (recommended). The hosting change (the secret, its entry in the task definition, the start-up role's read permission) is a separate later step, with the owner's OK; T17 changes no infrastructure. In the engine: the private key is read from configuration at start, as the token key is; outside Development the API process refuses to start without a valid key; the migrate, roles, check and setup-link commands need none; tests and Development use a generated key | 2.9 |
| 2 | Delivery to the Platform before T25 | (a) A deployment setting for the Platform's address, off until set; built and tested now with a test receiver (recommended) | 2.4 |
| 3 | Close T17 without the approval, held, released and suspended events? | (a) Yes: later steps add them (recommended) | Section 6 |
| 4 | How a callback address is proved | (b) A fresh code sent to the address, read back by the caller: `POST /callbacks/{id}/challenge`, then `POST /callbacks/{id}/prove` with `{"code"}`; only the code's hash is kept, for one hour (recommended) | 2.7 |
| 5 | What a message says besides IDs | (b) IDs, plus the amount and currency on offer messages and the end time on the warning; no text a user wrote (recommended) | 2.3 |

### 5.4 Deviations and limits

- E7.1's approval, held, released and suspended events are left to the steps that make those changes (section 6, question 3).
- No event for the operator's deletes, the operator's delete of a single open offer included, nor for the owner's pause and resume of a listing (2.2).
- The undelivered list is an API route, with no console page and no resend.
- A participant with no proved callback address does not receive the signed deal; there is no read route for it.
- Events, deliveries and attempts are kept with no time limit. No clean-up job.
- The deal keeps both parties' emails, read and add only, in `DealRecords` and in the `Body` of its deliveries. The erase path that comes with data requests (HLS P11) must cover both.
- One copy delivers, one send at a time. Enough for Stage 1; a later step can send in parallel per destination.
- Events recorded before the Platform's address is set are never sent to it.
- During a deploy overlap or after a rollback, the previous release writes no events.

As built (21 December 2026):

- **Commit order.** Signing and the signed deal were built before callbacks and delivery, because a delivery and a challenge are signed.
- **The pause-limit task** decides each negotiation's outcome by one conditional write per outcome (lapsed: expired; otherwise: closed), not by reading the row again after one update. Each write matches only a row still in the state it read, so each moved row gets exactly one event of its outcome.
- **The operator's close, expiry and cancel** stage their events after the row claims, in the one save of their change (the rows are already held), not in a second save.
- **The expiry on read** saves the change and then its events in a second save, in one transaction that on SQLite is begun deferred (`LateTransaction`): a plain begin on SQLite takes the write lock at once, which held other writers back for the whole read and broke three race tests. PostgreSQL takes a normal transaction.
- **Prove counts every try,** the right code included, before it compares (2.7 counts wrong codes). The count is taken by the conditional update first, so parallel guesses cannot pass the limit and the compare never runs without a counted try. The right code on the fifth try still proves; after five tries the code is void.
- **The add looks the name up before its transaction,** so no row is held during a lookup; the participant's row is then held while the count and the duplicate are checked.
- **A percent-encoded host is refused as the form.** .NET's URL parser does not take a percent-encoded name as a DNS name, so `https://%64ealoware.com/` is refused with the form's sentence rather than decoded and compared. This refuses more than 2.10, never less.
- **The connect limit** is applied inside the connection callback, so the handler's own connect time-out is the lookup's 5 seconds plus the connect's 5; the call's 10 seconds still bound the whole call.
- **Destinations within a round** go in the order of the chosen delivery's own last try (none first), an approximation of "last tried longest ago" that needs no extra column.
- **Events older than 24 hours** that were never expanded (the task was off) are expanded like any other and their deliveries are then given up by the same pass; they appear in the operator's list.
- **The lease on PostgreSQL** is taken by one raw `UPDATE` with `now()`; on SQLite (tests only) by the same condition through EF with the engine's clock.
- **The Platform's host in the operator's list** is the host of the address set now; with the setting removed, a Platform row shows no host.
- **HTTP/1.1 only.** With one protocol the sender offers no ALPN list; a receiver that offers HTTP/2 first still talks HTTP/1.1 to it (`PinnedHttpsSenderTests`).
- **Postman.** The collections do not yet cover the callback routes or `GET /events/keys`: a challenge needs a receiver the collection cannot provide. The README lists the routes (known limit, as T16's).

## 6. Events left to later steps

| Event (HLS E7.1) | Why not now | Step |
|------------------|-------------|------|
| Approval needed, approval answered | Waiting accepts do not exist on `main` | T22 |
| Listing held, listing released | Holding a listing does not exist on `main` | T23 (the prohibited list), T61 (field checks) |
| Participant suspended | Suspension does not exist on `main` | T24 |

Each of those steps writes its event through `IEngineEventLog.Stage`, in its own change's transaction. Nothing else in T17 changes for them.

## 7. What T17 does not include

| Left out | Step |
|----------|------|
| Speed limits on the callback routes beyond 2.7's own limits | T18 |
| The verified mark on the deal's emails; the Platform as a caller; bots with their own callback addresses | T20 |
| The 13 Dec events of the assistant doorway (`approval-*`, `doorway-stopped`) | T22 |
| The 13 Dec `participant-suspended` and the operator's listing removal from a report | T24 |
| The 13 Dec `deal-feedback` event | T49 |
| The field check in the start path the 13 Dec code wraps around the event | T61 |
| A receiver on the internet for the live Stage 1 exit run | T19 |
| The Platform's own intake of events, and the live check that events reach it | T25, T38 |
| A console page for undelivered events; a clean-up of old events | Not planned here |

## 8. Questions for the owner

**Question 1. Where does the engine's signing key live in production?**
Every event and every signed deal is signed with one private key. Production needs it before T17 is released, because the engine will refuse to start without it. This is a new secret and a change to the hosting stack, so it needs your OK.
- (a) A new secret in Secrets Manager, holding the private key, handed to the engine at start as the token key is today. About $0.40 a month. It needs the secret, one entry in the engine's task definition, and read permission for the engine's start-up role. No network change: the engine already calls out (its security group allows all outbound). You put the key in yourself, from a command I give you, as with the owner address secret.
- (b) A key in AWS KMS that never leaves KMS; the engine asks KMS for every signature. About $1 a month plus a small charge per signature, a new permission for the engine's role, and a call to KMS on every accept and every delivery.
- (c) No key in production: T17 is merged but not released until a later step.

Recommended: (a). It is the pattern already used for the token key, the cheapest, and adds no outside call to the accept.

**Question 2. What does T17 do about delivery to the Platform, which is built in T25?**
- (a) A deployment setting for the Platform's address, off until T25 sets it. While it is off, nothing is queued for the Platform, and events recorded before it is set are never sent to it.
- (b) Queue every event for the Platform from T17 on, and send them when the address is set. Everything older than 24 hours is given up and fills the operator's list.
- (c) Build no Platform delivery in T17; T25 adds it.

Recommended: (a). The delivery to the Platform is built and tested now, with a test receiver in its place, and T25 only sets the address.

**Question 3. May T17 close without the four events whose changes do not exist yet?**
E7.1 also lists approval needed and answered, listing held and released, and participant suspended. Nothing on `main` makes these changes yet.
- (a) T17 builds the event machinery and every event whose change exists. T22, T23, T61 and T24 each add their own event when they build the change, and E7's finish line is checked in full at the Stage 2 exit run (T38).
- (b) T17 stays open until those steps are built.

Recommended: (a). An event cannot be written for a change that does not exist, and the plan puts those steps after T17.

**Question 4. How does a callback address prove it belongs to the caller?**
- (a) The engine sends a fresh code to the address, and the address answers with that code. One call. It proves only that some receiver speaking this format answers there: anyone could add and "prove" another participant's receiver, or a vendor's shared receiver, and have their own events sent to it.
- (b) The engine sends a fresh code to the address; the caller reads it at the receiver and sends it back through the API. Two steps. It proves the caller can read what arrives at the address. The engine keeps only the code's hash, for one hour.
- (d) At add, the engine gives the caller a secret for that address, once. The engine sends a fresh code, and the address must answer with a keyed hash of the code made with that secret. One call. It proves the receiver holds the caller's secret. The engine has to keep that secret in a form it can use, and every receiver has to store and use it.
- (c) As in the 13 Dec build: the engine gives the caller the code, then fetches the address to see it there. A page that shows what is in its own address passes. Not recommended.

Recommended: (b). It proves what matters, that the caller reads what the address receives, and it leaves the engine no secret to keep. The cost is one extra call by the caller, once per address. (d) is as strong in one call, but adds a stored secret per address on both sides. (b) still meets E4.2's "a challenge the address must answer": the address receives the challenge, and the caller relays its code.

**Question 5. What may a message say besides IDs?**
Messages go to every receiver, and their format is public. With IDs only, a notice (T29) cannot say "a new offer of 500 USD" without a signed-in read, and the Platform's pass for a user exists only while that user is signed in.
- (a) IDs only: the type, the IDs, the time, `by` and the reason.
- (b) IDs plus a small fixed set of details that identify no one: the amount and currency on offer messages, and the end time on the warning. No text a user wrote (no listing title, no terms), since it is checked for contact details only from T61 on.
- (c) IDs plus the listing's title and the offer's terms.

Recommended: (b). Notices can say what happened and for how much, and nothing a user wrote, which could hold contact details, goes out in an event.
