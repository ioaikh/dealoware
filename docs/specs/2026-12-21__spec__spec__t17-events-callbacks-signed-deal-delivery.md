# T17 — Task document: events, callback addresses, the signed deal, delivery

| Field | Value |
|-------|-------|
| Step | T17 of the General Plan, version 13 (Stage 1) |
| Implements | High Level Specification, version 14, items **E7.1**, **E7.2**, **E7.3**, **E4.2**, **E4.4**, **S2** and the event part of **S3** |
| General Plan row | General Plan, version 13, row T17 |
| Depends on | T13, T14, T15 and T16, all on `main` (`3f053f1`, T16 merged as pull request #127) |
| Form | One short document in place of the architecture step, the specification and the plan, as for T16 |
| Source | The T17 part of the 13 December build (commit `2e21a4f`, migration `20261213154258_T17Events`), corrected where it fails an HLS item, and rebuilt on `main` |
| Status | To be built on branch `claude/t17-events`. Section 2 is the design to build. Section 5 lists where the 13 Dec code falls short. Section 8 holds the questions for the owner; nothing that depends on them is built before he answers |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 14. **The 13 Dec code** is commit `2e21a4f`. **Event** is a row of the new table `EngineEvents`: one fact, written with the change that caused it. **Message** is what one recipient receives about one event. **Delivery** is one message on its way to one destination: the Platform, or one callback address. **Sub** is a participant's public ID. **Party** is one of the two participants of a negotiation.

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

Code: `EngineEvent`, `IEngineEventLog` (one method, `Stage`), the repositories and endpoints named below.

- **Same transaction.** Every path stages its events on the same database context, inside the same unit of work, as the change. They commit or roll back together. A path that runs its own transaction (the end-time task, the pause-limit task, the expiry on read, the operator's edits) saves its events before its commit, as T16 does for history entries.
- **Which rows moved.** A bulk change writes one event per row it changed, by the IDs it changed, never by matching a time of change (T16 review N2). On `main`, `CancelOpenOffersOfListingAsync`, `CancelOpenOffersOfNegotiationsAsync` and `ResumePausedOfListingAsync` already return or hold their IDs. `PauseOthersOnListingAsync` and `EndLiveNegotiationsOfListingAsync` return a count today; T17 changes them to return the IDs they moved.
- **Beside the history.** Every path that writes a T16 history entry also stages the matching offer event, in the same place. Every path that moves a negotiation's status stages the matching negotiation event.
- **Order.** `EngineEvents.Sequence` is a 64-bit number the database assigns on insert. The moves of one negotiation are serialized by its row (and its listing's row), and each move stages its events after its claim, so for one negotiation the numbers follow the commit order. Within one change, events are staged in the order of the moves. A test pins that both databases assign ascending numbers in staging order (section 4).
- **One warning per end time.** `negotiation-expiring` is written by the end-time task with a dedupe key (`expiring:{negotiation}:{end time}`) under a unique index. Two copies of the task, or two passes, write it once.

### 2.2 The events

| Type | Written by | Recipients | Extra fields |
|------|------------|------------|--------------|
| `negotiation-started` | Start | Both parties | |
| `offer-placed` | Place | Both parties | |
| `offer-countered` | Counter | Both parties | `offerId` is the new offer; `replacesOfferId` the one it replaces |
| `offer-accepted` | Accept | Both parties | |
| `offer-declined` | Decline | Both parties | |
| `offer-withdrawn` | Withdraw | Both parties | |
| `offer-cancelled` | Every path that cancels an open offer (the T16 table of `cancelled` and `operator-correction` entries) | Both parties | `reason`: `listing-changed` (a material edit), `listing-removed`, `negotiation-ended` (a close, an expiry, the pause limit, a complete), `other-offer-accepted`, `operator` |
| `negotiation-closed` | A party's close; the operator's close; the listing's removal; complete; the pause-limit task | Both parties | |
| `negotiation-expired` | The end-time task; the expiry on read; the accept's expiry of lapsed others; the operator's expiry | Both parties | |
| `negotiation-expiring` | The end-time task, once per end time, when the end is within 24 hours | Both parties | `endsAt` |
| `negotiation-paused` | Accept on a single item, for the other live negotiations | Both parties of each | |
| `negotiation-resumed` | Reopen | Both parties of each | |
| `listing-reserved` | Accept on a single item | The owner | |
| `listing-completed` | Complete | The owner | |
| `listing-reopened` | Reopen | The owner | |
| `listing-removed` | The owner's removal | The owner | |
| `deal` | Accept | Both parties | The signed deal (2.8) |

The operator's deletes write no event: a deleted record is not one of the changes E7.1 lists. The events E7.1 lists that wait for later steps are in section 6.

### 2.3 What a message holds (E7.2, E7.3)

One message per event and recipient. Its body is JSON, built once and signed once (2.9), then sent unchanged on every try:

| Field | Value |
|-------|-------|
| `id` | The message ID. A receiver ignores a repeat by it |
| `eventId` | The event's ID, the same for both parties |
| `type` | The event type (2.2) |
| `formatVersion` | `1` |
| `time` | When the change happened (UTC, milliseconds) |
| `recipient` | The recipient's own sub |
| `by` | `you`, `other-party`, `engine` or `operator` |
| `negotiationId`, `offerId`, `replacesOfferId`, `listingId`, `reason`, `endsAt` | As the type uses them; otherwise absent |
| `deal`, `dealSignature`, `dealKeyId` | On `deal` only (2.8) |

- **IDs only.** Apart from the deal, a message names what changed and nothing more: no amount, no terms, no names. The recipient reads the details through the API, where the privacy rules already apply.
- **No identity before accept** (E7.3). The actor's sub is stored on the event row for the engine's own use and is never sent. The `by` field is computed per recipient. A message never holds the other party's sub, display name, contact email or callback address. The only message with identities is `deal`, which is written at the accept.
- **The Platform** receives the same message as the participant, one per recipient. It learns whom to notify from `recipient`, which is that participant's own sub.

### 2.4 Destinations, expansion and the Platform (E7.2)

- **Expansion.** The delivery task takes events not yet expanded, in `Sequence` order, and writes their deliveries in one transaction per batch: for each recipient, one delivery to the Platform (when its address is set) and one to each of the recipient's callback addresses that is proved and not removed, at that moment. A soft-deleted recipient gets none. A recipient with no destination gets nothing, and the event still counts as handled.
- **The Platform's address** is a deployment setting, `DEALOWARE_EVENTS_PLATFORM_URL`. Empty means off: no Platform deliveries are written, and events recorded while it is off are never sent to the Platform (question 2). When set, it must pass the address rule at start and on every call (2.10), except the refusal of Dealoware's own names and of the addresses they resolve to, since the Platform is one of Dealoware's own hosts; the engine refuses to start when it fails.
- **A removed callback address.** Its pending deliveries are marked dropped. They are not tried again and not listed for the operator.

### 2.5 Delivery, retries, order, records (E7.2, S3)

Code: `EventDeliveryService` (a background service, as the end-time task), `EventDeliveryPass`, `PinnedHttpsSender`.

- **The pass** starts every 15 seconds on each copy of the engine; only the copy holding the lease (2.6) goes on. It expands new events, gives up what is too old, then sends up to 100 due deliveries, one at a time.
- **Sending.** An HTTPS `POST` of the message body, with `Content-Type: application/json`, `Dealoware-Message-Id`, `Dealoware-Key-Id` and `Dealoware-Signature` (2.9). Success is any 2xx answer within the time limit. Anything else is a failure: a 3xx (redirects are never followed), a 4xx, a 5xx, a refused address, a time-out, a TLS error.
- **Order per negotiation and destination.** A delivery is sent only when no earlier delivery (lower `Sequence`) of the same negotiation to the same destination is still pending. One party's broken address never holds back the other party's messages, and one blocked negotiation never holds back the others: the pass picks the first pending delivery of each (destination, negotiation) and sends those that are due.
- **Retries.** After failed try *n*, the next is due after 1, 2, 4, 8, 16 minutes, then every 30 minutes. A receiver that is down for an hour gets its messages within about 30 minutes of coming back (the HLS E7 finish line; test T17-24).
- **24 hours.** No try is made once the event is more than 24 hours old. At the start of each pass, every pending delivery past that line is marked given up, whether it failed or was waiting behind an earlier one. A given-up delivery no longer blocks the later ones of its destination.
- **Every attempt is recorded** in `DeliveryAttempts`: the delivery, the time, the HTTP status if any, and the outcome (`delivered`, `failed`, `refused`, `timeout`). No body or header of the answer is kept.
- **Listed for the operator.** `GET /admin/api/events/undelivered` (route name `AdminListUndeliveredEvents`), behind the admin session gate, the CoreOwner only. Up to 200 given-up deliveries, newest first, each with the delivery and message IDs, the event's ID, type and time, the destination kind (`platform` or `callback`), the callback ID and host (never the full address), the number of tries, the last status and when it was given up. A read: no audit row. No console page and no resend.
- **Off switch.** `DEALOWARE_EVENT_DELIVERY_DISABLED=true` stops the service (tests). Events are still written.

### 2.6 The lease (S3)

- **Its own table,** `EventDeliveryLease`: one row, the holder (a random ID per process) and the time it lapses. It is not an engine setting: the operator's settings page never shows it.
- **Taking it.** A conditional update that matches only when the row is free, lapsed or already this holder's; the first copy to start inserts the row, and a second insert breaks the key and loses.
- **Keeping it.** The lease lasts 2 minutes and is renewed before each send. A pass that fails to renew stops at once. One send lasts at most 10 seconds (2.10), so a living holder never lets it lapse.
- **Repeats can still happen** (a copy dies after a send and before it records it). That is why every message has an ID and receivers ignore repeats (S3).

### 2.7 Callback addresses (E4.2)

Code: `CallbackEndpoints`, `CallbackAddress`. Routes, each behind the participant's sign-in (no valid sign-in: 401, no body):

| Action | Route | Answer |
|--------|-------|--------|
| Add | `POST /callbacks`, body `{"url": "..."}` | 201, `Location: /callbacks/{id}`, `{id, url, status: "pending", createdAt}` |
| Prove | `POST /callbacks/{id}/prove` | 200, `{id, url, status: "proved", provedAt}` |
| List | `GET /callbacks` | 200, the caller's addresses not removed: `id`, `url`, `status`, `createdAt`, `provedAt` |
| Remove | `DELETE /callbacks/{id}` | 204 |

- **Add.** The address must pass the rule (2.10), checked with a fresh lookup. Refused: 400, `{"error":"A callback address must be an https address with a host name."}` for the form, and `{"error":"This address cannot be used."}` for every other refusal, a name that does not resolve included, so the answer does not tell what a name resolves to. At most 5 addresses per participant that are not removed: 409, `{"error":"You already have 5 callback addresses. Remove one first."}`. The same address twice: 409, `{"error":"This callback address is already added."}`.
- **Prove** (question 4). The engine makes a fresh random code (128 bits, hex) and sends the address one signed message, `type: "callback-challenge"`, with `callbackId` and `challenge`. The address proves itself by answering 2xx with a body that is exactly the code (spaces around it ignored, at most 1 KB). The code is not stored, is never shown to the caller, and is good for that one call. A generic echo fails, because it answers with the whole message, not the code alone. Failed: 422, `{"error":"The address did not answer the challenge."}`. At most 5 tries per address per hour: 429 with `Retry-After`. Not the caller's, removed or unknown: 404, no body. Already proved: 200, nothing sent.
- **Remove** marks the address removed (the row stays, for the attempt records) and drops its pending deliveries.
- **Who sees an address.** Only its owner, through these routes. It is never in an event, a deal, a negotiation answer or the other party's view. The operator's list shows its host only.

### 2.8 The signed deal (E4.4)

Code: `DealRecord`, the accept path in `OfferEndpoints`, `IArtifactRepository.GetForDealCopyAsync`.

- **When.** In the accept's transaction, after the offer is accepted, the engine builds the deal, signs it with the current key (2.9) and stores it in `DealRecords` (one per negotiation), with the `deal` event.
- **What it holds.** `formatVersion`; `negotiationId`, `offerId`; `agreedAt`; the accepted offer's `amount`, `currency` and `terms`; both parties' subs, as `partyA` and `partyB`, with which one owns the listing; each party's contact email as T14 releases it (`ContactRelease`: the accept grant and the field policy), or null when not released; and a copy of the listing as it stood at the accept: ID, intent, kind, category, location fields, entities with their facts and properties, values.
- **What it never holds.** A callback address, a login email, a display name.
- **The verified mark** does not exist until T20 (HLS E4.1). Until then the deal carries the contact email as T14 releases it, as the General Plan's Stage 1 note says. T20 adds the condition that the email is verified.
- **How it is sent.** The `deal` message carries the deal as the exact signed text (`deal`, a JSON string), with `dealSignature` and `dealKeyId`. A receiver can keep these three and check the deal on its own, apart from the message.
- **Kept.** The record is never changed. The API's login may only read and add it.

### 2.9 Signing (E4.4, E7.2)

Code: `EventSigner`, `EventSigningKeys`, `EventSigningKeyValidator`, `GET /events/keys`.

- **Algorithm.** ECDSA on the P-256 curve with SHA-256 (ES256). The signature is over the exact bytes of the body sent. It is sent as base64url of the 64-byte `r||s` form. A receiver checks it with the public key; no receiver holds a secret that could forge a message.
- **The key's name.** Each key has an ID (`Dealoware-Key-Id`), for example `2026-12`. The deal stores the ID of the key that signed it.
- **The public keys** are at `GET /events/keys`, without sign-in, as a JSON Web Key Set (`kty` `EC`, `crv` `P-256`, `alg` `ES256`, `use` `sig`, `kid`), cacheable for 5 minutes. It lists the current key and every retired key still configured.
- **Settings.** `DEALOWARE_EVENT_SIGNING_KEY`: the current private key, PKCS#8 PEM. `DEALOWARE_EVENT_SIGNING_KEY_ID`: its ID. `DEALOWARE_EVENT_RETIRED_KEYS`: optional JSON list of `{kid, publicKeyPem}`, published so old deals and messages still check.
- **Where the private key lives in production:** question 1. The engine does not ship with any key.
- **Fail closed.** Outside Development the engine refuses to start (exit 1, as for the token key) when the key is missing, not a P-256 private key, or has no ID, or when a retired key repeats the current ID. In Development, with no key set, the engine makes a new key at each start with the ID `dev-` and a random suffix, and logs that it did. Tests set a fixed test key in the test host. There is no built-in fallback key.
- **Replacing the key.** Put the new private key and ID in place, add the old key's public half to the retired list, deploy. Messages already built keep their old signature and key ID, so the old public key must stay listed for at least 24 hours; deals keep theirs for as long as receivers may check them.

### 2.10 The address rule (S2)

Code: `AddressRule` (the form and the ranges), `PinnedHttpsSender` (the call). One rule for callback addresses now and for a user's own AI address later.

**The form, at save and before every call:**

- An absolute URL of at most 500 characters. Scheme `https`. Port 443 (written or implied). No user name or password in it. No fragment.
- The host must be a DNS name. An IP written as the host is refused in every form: dotted, decimal (`2130706433`), octal, hex (`0x7f.1`), short (`127.1`), and IPv6 in brackets. A name whose last label is all digits, or looks like a hex number, is refused for the same reason.
- The name is compared in lower case, in its ASCII form, with a final dot removed. Refused names: `dealoware.com` and every name under it; `localhost` and every name under it; and the names in the setting `DEALOWARE_ADDRESS_RULE_REFUSED_HOSTS` (a list, empty by default).

**The lookup and the connection, on every call:**

- The name is looked up once per call, with a 5-second limit. Every address returned must be allowed; one refused address refuses the call. The addresses that Dealoware's own names (`dealoware.com`, `api.core.dealoware.com`, `admin.core.dealoware.com`) resolve to at that moment are also refused.
- The check runs inside the connection callback of the HTTP handler: the callback does the lookup, checks the addresses, connects to an allowed one, and checks the socket's remote address again before it returns. The connection can only go to an address that was just checked. A DNS answer that changes between calls (rebinding) is checked again on the next call.
- No connection is reused (each call opens its own), so each call checks again. No proxy is used. No cookies are sent or kept. Redirects are off.
- TLS is checked as usual against the name: a valid certificate for that name, TLS 1.2 or later, no override.
- Time limits: 5 seconds to connect, 10 seconds for the whole call.
- Answer size: a delivery reads only the status line and headers (at most 16 KB of headers) and never the body. A challenge reads at most 1 KB of body; more is a failure.

**Refused addresses** (IPv4-mapped IPv6 is checked as the IPv4 it holds):

| Family | Refused |
|--------|---------|
| IPv4 | `0.0.0.0/8`, `10.0.0.0/8`, `100.64.0.0/10`, `127.0.0.0/8`, `169.254.0.0/16` (cloud metadata `169.254.169.254` and the container metadata addresses among them), `172.16.0.0/12`, `192.0.0.0/24`, `192.0.2.0/24`, `192.88.99.0/24`, `192.168.0.0/16`, `198.18.0.0/15`, `198.51.100.0/24`, `203.0.113.0/24`, `224.0.0.0/4`, `240.0.0.0/4` (with `255.255.255.255`) |
| IPv6 | Everything outside `2000::/3`, which refuses `::`, `::1`, the IPv4-compatible and IPv4-mapped forms (the mapped ones checked as IPv4 first), `64:ff9b::/96` and `64:ff9b:1::/48` (NAT64), `100::/64`, `fc00::/7` (the cloud metadata address `fd00:ec2::254` among them), `fe80::/10`, `fec0::/10`, `ff00::/8`. Inside `2000::/3`: `2001::/23` (Teredo among them), `2001:db8::/32`, `2002::/16` (6to4) and `3fff::/20` |

**Who calls it.** Add (form and lookup), prove (form, lookup, call), every delivery (form, lookup, call). The Platform's address takes the same checks except Dealoware's own names and their addresses (2.4).

### 2.11 The database change

Migration `20261213154258_T17Events` (the 13 Dec ID, in `main`'s style), additions only:

| Table | Columns | Indexes |
|-------|---------|---------|
| `EngineEvents` | `Sequence` bigint key, assigned by the database; `Id` Guid; `Type` text ≤ 40; `FormatVersion` int; `CreatedAt`; `NegotiationId`, `OfferId`, `ReplacesOfferId`, `ArtifactId` Guid null; `Reason` text ≤ 40 null; `EndsAt` null; `ActorKind` text ≤ 20; `ActorSub` text ≤ 200 null; `DedupeKey` text ≤ 200 null; `ExpandedAt` null | `Id` unique; `DedupeKey` unique; `ExpandedAt`, `Sequence` |
| `EventDeliveries` | `Id` Guid key; `MessageId` Guid; `EventSequence` bigint; `NegotiationId` Guid null; `RecipientSub` text ≤ 200; `Destination` text ≤ 60 (`platform` or `callback:{id}`); `CallbackId` Guid null; `Body` text; `Signature` text ≤ 128; `KeyId` text ≤ 40; `AttemptCount` int; `NextAttemptAt`; `DeliveredAt`, `GaveUpAt`, `DroppedAt` null; `CreatedAt` | (`Destination`, `NegotiationId`, `EventSequence`); `NextAttemptAt`; `GaveUpAt` |
| `DeliveryAttempts` | `Id` Guid key; `DeliveryId` Guid; `At`; `StatusCode` int null; `Outcome` text ≤ 20 | `DeliveryId` |
| `CallbackAddresses` | `Id` Guid key; `OwnerSub` text ≤ 200; `Url` text ≤ 500; `Host` text ≤ 255; `Status` text ≤ 20; `CreatedAt`; `ProvedAt`, `RemovedAt` null; `ProveTries` int; `ProveWindowStart` null | `OwnerSub` |
| `DealRecords` | `Id` Guid key; `NegotiationId`, `OfferId` Guid; `Body` text; `Signature` text ≤ 128; `KeyId` text ≤ 40; `CreatedAt` | `NegotiationId` unique |
| `EventDeliveryLease` | `Id` int key (one row); `Holder` text ≤ 64; `LapsesAt` | |

No foreign keys, no raw SQL, no row security, no trigger. `DatabaseTableGrants`: `DeliveryAttempts` and `DealRecords` read and add; the other four may change. `DatabaseCheck.CreatedColumns`, `SqliteDateTimeOffsetRewrite` and the migration pins (count 21) gain the new tables.

## 3. Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| Events in a table, written in the change's transaction, delivered by a background task | The HLS and the General Architecture ask for it; the engine already sends admin email this way | A message queue service |
| A database sequence for order | Commit order for one negotiation, whatever the clocks of two copies say | The 13 Dec order by time, then by a random ID |
| One message per recipient, built and signed once | A per-recipient `by` keeps identity out (E7.3); a retry sends the same bytes | One body for all, with the actor's sub (the 13 Dec code) |
| IDs only in messages, except the deal | Nothing private can leak through an event; the API already applies the privacy rules | Amounts and terms in each message |
| Order per (destination, negotiation) | One broken address does not hold back the other party or other negotiations | Order per negotiation across all receivers (the 13 Dec code) |
| Status kept per delivery | A failure at one address does not re-send to the others; the operator sees which destination failed | One status per event (the 13 Dec code) |
| Retries 1, 2, 4, 8, 16, then every 30 minutes, none after 24 hours | Quick after a short outage; within 30 minutes after an hour's outage; the HLS's 24 hours | The 13 Dec 5 to 60 minute steps checked only when due |
| ECDSA P-256 (ES256), public keys at `GET /events/keys` | Any receiver can check; none can forge; built into .NET on every platform | An HMAC with one engine-wide secret (the 13 Dec code), which every receiver would have to hold and could forge with; Ed25519, not built into .NET |
| The engine refuses to start without a valid signing key | The same rule as the token key; nothing is ever signed with a known key | The 13 Dec fallback to a fixed development key |
| The lease in its own table, renewed before each send | Not shown or edited as a setting; a long pass cannot outlive it | A row of the engine settings, renewed once per pass (the 13 Dec code) |
| The check inside the connection callback, no reused connections, no proxy | The address checked is the address connected to, on every call | An address pinned through a request-wide value with pooled connections (the 13 Dec code) |
| Host names only, port 443 only | Number forms of IP addresses cannot slip past the form check; no port scanning through the engine | Any host and port |
| One refusal message for every address problem | The answer does not reveal what a name resolves to inside the network | A message per reason |
| At most 5 addresses per participant, 5 proof tries per address per hour | Each proof is an outbound call; this bounds what a caller can make the engine send before T18's limits | No limit |
| The deal's emails by T14's release rule | One rule for who sees an email after accept | Reading the participants' rows directly (the 13 Dec code) |
| `DealRecords` read and add for the API login | A fixed copy is never changed by the engine | Forced row security (the 13 Dec code), which T16's review rejected |
| The undelivered list as an admin API route | The smallest form, as T16's history | A console page |

**Release and rollback.** The migration adds six new tables and changes none, so the previous release runs on the new schema. Its migrate step refuses a database holding tables in neither of its lists, as with T13's to T16's tables; a rollback skips that step. During a deploy overlap or after a rollback, the previous release makes moves without events, and nothing fills those holes later. The new release refuses to start without the signing key, so the key must be in place before the release (question 1).

## 4. Tests

| No. | Requirement | Proved by (planned) |
|-----|-------------|---------------------|
| T17-01 | Each event of 2.2 is written by its path, once, in the change's transaction; a refused or rolled-back move writes none | `EventWriteTests` (a theory over every path) |
| T17-02 | The operator's close, expiry and cancel write their events; the operator's deletes write none | `AdminEventTests` |
| T17-03 | The expiry on read writes its events once; two overlapping readers write one set | `EventWriteTests.ExpiryOnRead_…` (PostgreSQL too) |
| T17-04 | A counter's event names the new offer and the one it replaces | `EventWriteTests.Counter_…` |
| T17-05 | Bulk changes write one event per row changed, by ID | `EventWriteTests.ListingEditAndRemove_…`, `Accept_OnASingleListing_…` |
| T17-06 | `negotiation-expiring` once per end time, with two passes at once | `ExpiryWarningTests` (PostgreSQL) |
| T17-07 | Events staged in one change get ascending `Sequence` in staging order, on both databases | `EventOrderTests` |
| T17-08 | No message before accept holds the other party's sub, name, email or callback address; `by` is right per recipient | `EventPrivacyTests` (every type, both recipients) |
| T17-09 | Expansion: the Platform (when set) and each proved address, per recipient; none for a pending or removed address or a deleted recipient | `EventExpansionTests` |
| T17-10 | Platform address empty: no Platform deliveries; set but failing the rule: the engine does not start | `EventExpansionTests`, `EventStartupTests` |
| T17-11 | Order per (destination, negotiation); one failing address does not hold back the other party; a blocked negotiation does not hold back another | `EventDeliveryOrderTests` |
| T17-12 | Retry steps; no try after 24 hours; waiting deliveries given up too; a give-up unblocks the next | `EventRetryTests` (test clock) |
| T17-13 | Every attempt recorded with its outcome | `EventRetryTests` |
| T17-14 | A removed address's pending deliveries dropped, not listed | `EventExpansionTests` |
| T17-15 | The operator's list: given-up deliveries only, the host and never the full address; CoreOwner only | `AdminUndeliveredEventsTests` |
| T17-16 | The lease: one holder; a lapsed lease is taken over; a pass that loses it stops | `DeliveryLeaseTests` (PostgreSQL, two passes at once) |
| T17-17 | Callback routes: add, list, prove, remove; 401, 404, the 409s, the limit of 5 | `CallbackAddressTests` |
| T17-18 | Prove: the right code proves; a wrong code, an echo of the whole message, a redirect, a body over 1 KB fail; 5 tries per hour | `CallbackAddressTests` (test receiver) |
| T17-19 | The address rule's form: http, user info, IP hosts in every number form, bracketed IPv6, port other than 443, own names with case and a final dot | `AddressRuleTests` (theory) |
| T17-20 | The ranges: every refused IPv4 and IPv6 range of 2.10, mapped forms, and allowed public examples | `AddressRuleTests` (theory) |
| T17-21 | A name resolving to a refused address is refused at add and at delivery; a name that changes to a refused address after proof is refused on the next call; the socket's address is checked | `PinnedHttpsSenderTests` (test resolver) |
| T17-22 | No redirect followed; a time-out after 10 seconds; no body read on delivery; no proxy; no reused connection | `PinnedHttpsSenderTests` (local test receiver, allowed by a resolver injected by the test host only) |
| T17-23 | Signatures check with the published key; a changed byte fails; the key ID is sent; retired keys are listed | `EventSigningTests` |
| T17-24 | The HLS E7 finish line: a receiver down for one hour gets every message, in order, once it is back | `EventRetryTests.AReceiverDownForAnHour_…` |
| T17-25 | Start-up refuses a missing, wrong-curve or ID-less key outside Development; Development makes its own key | `EventStartupTests` |
| T17-26 | The deal: stored at accept with its signature and key ID; holds the listing copy, the offer, both subs, the emails by T14's rule; never a callback address, login email or display name; sent to both parties' proved addresses | `DealRecordTests` |
| T17-27 | The migration: last in every pinned list; no pending model change; the grants; the routes pinned | The migration-pin tests (count 21), `DatabasePendingModelChangesTests`, `DatabaseRolesPostgresTests`, `AdminRouteTable` |

CI's PostgreSQL job adds `ExpiryWarningTests`, `DeliveryLeaseTests`, `EventWriteTests` and `EventOrderTests` to its filter.

## 5. Review findings and the owner's decisions

### 5.1 Where the 13 Dec code falls short

| No. | Item | What the 13 Dec code does | On `main` |
|-----|------|---------------------------|-----------|
| F1 | E7.3, S7 | Every message carries `actor`, the sub of the party that moved. A `negotiation-started` or `offer-placed` sent to the other party names who moved, before accept. Its test checks the email only | `by` per recipient; the sub is never sent (2.3) |
| F2 | E4.4, E7.2 | Signs with HMAC-SHA256 and one engine-wide secret. A receiver cannot check without that secret, and any receiver holding it could forge messages and deals for everyone | ES256 with published public keys (2.9) |
| F3 | E4.4 | With no key set, signs with a fixed development key, in any environment | Start-up refuses outside Development (2.9) |
| F4 | E7.2 | Nothing is sent to the Platform | A Platform destination, off until set (2.4, question 2) |
| F5 | E7.2 | Order is kept per negotiation across all receivers: one party's broken address holds back the other party's messages for up to 24 hours | Order per (destination, negotiation) (2.5) |
| F6 | E7.2 | Takes the 50 oldest due events, then skips the blocked ones: 50 blocked events stop all delivery | The first pending delivery of each (destination, negotiation) (2.5) |
| F7 | E7.2 | Events of one change are ordered by time, then by a random ID | A database sequence (2.1) |
| F8 | E7.2 | One status per event: when one address fails, all addresses get it again | One status per delivery (2.5) |
| F9 | E7.2 | A blocked event is never given up while it waits; the 24 hours is checked only when an event comes due | Everything past 24 hours given up at the start of each pass (2.5) |
| F10 | E7.2 | The operator's list is per event; it does not say which destination failed | Per delivery, with the host (2.5) |
| F11 | S3 | The lease is a row of the engine settings (the operator's settings page) and is renewed only when a pass starts; 50 events at 5 seconds per address can outlast its 5 minutes | Its own table, renewed before each send (2.6) |
| F12 | E7.1 | The operator's close, expiry and offer cancel write no event | Written (2.2) |
| F13 | E7.1 | No event on `main`'s expiry on read (the 13 Dec code has no such path) | Written (2.2) |
| F14 | E7.1 | A counter's event names the offer it replaced and not the new one | Both named (2.2) |
| F15 | E7.1 | Bulk changes find the rows they moved by their time of change (rejected by T16's review N2) | By the IDs moved (2.1) |
| F16 | E7.1 | The 24-hour warning is deduplicated by a read; two copies of the task can write it twice | A unique dedupe key (2.1) |
| F17 | E4.2 | The engine gives the challenge code to the caller, then fetches the address with GET to see it. A page that shows what is in its own URL passes. The code never expires; tries are unlimited | A fresh code sent to the address, which must answer with it; 5 tries per hour (2.7, question 4) |
| F18 | S2 | Not refused: `100.64.0.0/10`, `192.0.0.0/24`, `198.18.0.0/15`, the documentation ranges; IPv6 `::`, multicast `ff00::/8`, NAT64, 6to4, Teredo, IPv4-compatible forms | The ranges of 2.10 |
| F19 | S2 | Own hosts by name only, so a final dot (`dealoware.com.`) or another name for the same address passes; user info and any port are allowed; IP hosts are allowed | 2.10 |
| F20 | S2 | The pinned address travels in a request-wide value, while connections are pooled by host, so a call can reuse a connection made for an earlier lookup; the default proxy is on | The check in the connection callback; no reuse; no proxy (2.10) |
| F21 | S2 | Answers are read whole: a challenge answer of any size, and every delivery answer buffered | Delivery reads no body; challenge at most 1 KB (2.10) |
| F22 | E4.4 | The deal's emails are read from the participants' rows, not by T14's release rule | T14's rule (2.8) |
| F23 | E4.4 | `DealRecords` and `DeliveryAttempts` use forced row security, which T16's review rejected | Read-and-add grants (2.11) |
| F24 | E7.2 | A send can take the whole 5-second limit at each of several stages, and the name lookup has no limit of its own | 5 seconds to look up, 5 to connect, 10 in all (2.10) |

What the 13 Dec code gets right and T17 keeps: events staged on the change's context inside the unit of work; IDs-only messages; the deal's listing copy and its fields; no callback address in the deal; redirects off; HTTPS only; the 2xx rule; a record per attempt; the operator's route name.

### 5.2 The owner's decisions

None yet. The four questions are in section 8. Until they are answered, T17 builds everything that does not depend on them, and the release waits for question 1.

### 5.3 Deviations and limits

- E7.1's approval, held, released and suspended events are left to the steps that make those changes (section 6, question 3).
- The undelivered list is an API route, with no console page and no resend.
- A participant with no proved callback address does not receive the signed deal; there is no read route for it.
- Events, deliveries and attempts are kept with no time limit. No clean-up job.
- The deal keeps both parties' emails, read and add only. An erase path comes with data requests (HLS P11).
- One copy delivers, one delivery at a time. Enough for Stage 1; a later step can send in parallel per destination.
- Events recorded before the Platform's address is set are never sent to it.
- During a deploy overlap or after a rollback, the previous release writes no events.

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
| The Platform's own intake of events | T25 onward |
| A console page for undelivered events; a clean-up of old events | Not planned here |

## 8. Questions for the owner

**Question 1. Where does the engine's signing key live in production?**
Every event and every signed deal is signed with one private key. Production needs it before T17 is released, because the engine will refuse to start without it. This is a new secret and a change to the hosting stack, so it needs your OK.
- (a) A new secret in Secrets Manager, holding the private key, handed to the engine at start as the token key is today. About $0.40 a month. It needs the secret, one entry in the engine's task definition, read permission for the engine's start-up role, and, only if the engine's network rules do not already allow it, outbound HTTPS on port 443 to the internet. You put the key in yourself, from a command I give you, as with the owner address secret.
- (b) A key in AWS KMS that never leaves KMS; the engine asks KMS for every signature. About $1 a month plus a small charge per signature, a new permission for the engine's role, and a call to KMS on every accept and every delivery.
- (c) No key in production: T17 is merged but not released until a later step.

Recommended: (a). It is the pattern already used for the token key, the cheapest, and adds no outside call to the accept.

**Question 2. What does T17 do about delivery to the Platform, which is built in T25?**
- (a) A deployment setting for the Platform's address, off until T25 sets it. While it is off, nothing is queued for the Platform, and events recorded before it is set are never sent to it.
- (b) Queue every event for the Platform from T17 on, and send them when the address is set. Everything older than 24 hours is given up and fills the operator's list.
- (c) Build no Platform delivery in T17; T25 adds it.

Recommended: (a). The delivery to the Platform is built and tested now, and T25 only sets the address.

**Question 3. May T17 close without the four events whose changes do not exist yet?**
E7.1 also lists approval needed and answered, listing held and released, and participant suspended. Nothing on `main` makes these changes yet.
- (a) T17 builds the event machinery and every event whose change exists. T22, T23, T61 and T24 each add their own event when they build the change, and E7's finish line is checked in full at the Stage 2 exit run (T38).
- (b) T17 stays open until those steps are built.

Recommended: (a). An event cannot be written for a change that does not exist, and the plan puts those steps after T17.

**Question 4. How does a callback address prove it belongs to the caller?**
- (a) The engine sends a fresh secret code to the address in a signed message, and the address must answer with that code alone. One call. A service that echoes back whatever it receives fails, because it answers with the whole message.
- (b) The engine sends the code to the address, and the caller reads it there and sends it back through the API. Two steps; even an echo service cannot pass.
- (c) As in the 13 Dec build: the engine gives the caller the code, then fetches the address to see it there. A page that shows what is in its own address passes, so this is not recommended.

Recommended: (a). It is what E4.2 describes, it is common practice for webhooks, and it needs one call.
