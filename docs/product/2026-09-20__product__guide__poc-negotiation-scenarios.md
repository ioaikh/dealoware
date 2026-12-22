# PoC Negotiation Scenarios

| Field | Value |
|-------|-------|
| **Date** | 2026-09-20 |
| **Type** | Guide |
| **Scope** | PoC API validation |
| **Companion** | [Postman Collection](../../postman/Dealoware-PoC-Negotiations.postman_collection.json) |

> **T12 note, 2 December 2026.** A negotiation now starts from a listing (T12 specification, `docs/specs/2026-11-30__spec__spec__t12-start-from-listing.md`). The participant who is not the listing's owner starts it, sending `artifactId` and `callerIntent` only (and `startsAt` and `endsAt` if wanted). The owner is always the other party, party B, with the listing's intent. `counterpartyParticipantId` and `counterpartyIntent` are retired: a request that carries either with any value but `null` is refused with 400. The owner cannot start on their own listing (409), and a caller with a live negotiation on the listing is refused (409, naming it). The intent table gains four pairs, and a listing whose intent is not in the table takes the caller's own intent. The scenarios and the catalog below follow. The Postman collection follows in T12b.

> **T13 note, 3 December 2026.** An accept now makes the deal (T13 specification, `docs/specs/2026-12-03__spec__spec__t13-agreed-state.md`). The negotiation becomes `Agreed`, a final status: nothing more can be offered, accepted, declined, countered or closed in it (409). On a single item (a listing's kind is `single` unless it is made `repeatable`) the accept also reserves the listing and pauses the buyer's rivals: their negotiations become `Paused`, with their open offers kept, frozen, and can only be closed until the owner completes or reopens the listing. S6 below follows. The README and the Postman collection follow in T13c.

## Purpose

This document catalogs all negotiation scenarios for the Dealoware PoC, mapping happy paths and important error/edge cases to real API endpoints. Use this alongside the [Postman collection](../../postman/Dealoware-PoC-Negotiations.postman_collection.json) to exercise the full negotiation flow.

## Prerequisites

1. **Run the API locally:**
   ```bash
   dotnet run --project src/Dealoware.Api
   ```

2. **Verify health:**
   ```bash
   curl http://localhost:5287/health
   # Expected: {"status":"ok"}
   ```

3. **Base URL:** `http://localhost:5287`

4. **Authentication:** All protected endpoints require `Authorization` header:
   - `Authorization: ApiKey dlw_...` (API key)
   - `Authorization: Bearer eyJ...` (JWT)

## Complementary Intent Pairs

When a listing's intent is in the table below, the participant who starts from it must send one of its partners as `callerIntent`. All built pairs are **directional**: one party expresses a seeker/acquirer intent, and the other the complementary provider/offerer intent.

For example:
- A buyer (`buy`) negotiates with a seller (`sell`)
- A tenant seeking to rent (`rent`) negotiates with a landlord offering to rent out (`rent out`)
- A visitor (`visit`) negotiates with a host (`host`)

**Implementation note:** both intents are put in normal form (trimmed, then lower-cased by the invariant culture; inner spaces kept, so `rent  out` with two spaces is not `rent out`) and compared exactly. The catalog below is the engine's fixed table (`IntentComplement`).

### Directional Pairs Catalog (24 pairs, 44 intent tokens)

#### Commerce/Goods

| Seeker Intent | Provider Intent | Use Case |
|---------------|-----------------|----------|
| `buy` | `sell` | Product purchase |
| `order` | `fulfill` | E-commerce / fulfillment |
| `acquire` | `dispose` | Asset transfer |
| `import` | `export` | International trade |

#### Services

| Seeker Intent | Provider Intent | Use Case |
|---------------|-----------------|----------|
| `consume` | `provide` | Service consumption (e.g., consulting) |
| `receive` | `deliver` | Delivery services (packages, food) |
| `commission` | `perform` | Creative/professional work (art, gigs) |

#### Rentals & Temporary Use

| Seeker Intent | Provider Intent | Use Case |
|---------------|-----------------|----------|
| `rent` | `rent out` | Short-term rental (apartment, car) |
| `lease` | `lease out` | Long-term lease (commercial space, equipment) |
| `borrow` | `lend` | Temporary possession (tools, books) |
| `hire` | `hire out` | Equipment/vehicle hire (crane, boat) |

#### Hospitality & Space

| Seeker Intent | Provider Intent | Use Case |
|---------------|-----------------|----------|
| `visit` | `host` | Hospitality (guest ↔ host) |
| `stay` | `accommodate` | Lodging (traveler ↔ property) |
| `book` | `list` | Reservations (booker ↔ listing owner) |

#### Attention & Visibility

| Seeker Intent | Provider Intent | Use Case |
|---------------|-----------------|----------|
| `see` | `show` | Demos, showings, viewings |
| `watch` | `stream` | Video/live streaming content |
| `attend` | `present` | Events, presentations, conferences |

#### Access & Permissions

| Seeker Intent | Provider Intent | Use Case |
|---------------|-----------------|----------|
| `access` | `grant` | Permission-based access (API, facility) |
| `subscribe` | `publish` | Content subscriptions (newsletters, feeds) |

#### General

| Seeker Intent | Provider Intent | Use Case |
|---------------|-----------------|----------|
| `seek` | `offer` | General-purpose negotiation fallback |

#### Added in T12 (decisions 80 and 84)

| Intent | Partner | Use Case |
|--------|---------|----------|
| `rent in` | `rent out` | Renting, said with its direction |
| `lease in` | `lease out` | Leasing, said with its direction |
| `exchange` | `exchange` | A trade of one thing for another: each side exchanges |
| `swap` | `swap` | The same, in other words |

### Summary

The table holds **24 pairs**, **44 intent tokens** and **46 ordered (intent, partner) entries**. Each pair works both ways:
- A listing whose intent is `sell` takes `callerIntent: "buy"`; a listing whose intent is `buy` takes `callerIntent: "sell"`.
- `rent out` has two partners, in this order: `rent`, then `rent in`. `lease out` has `lease`, then `lease in`. `rent in` has only `rent out`; `lease in` has only `lease out`.
- `rent` and `rent in` are not partners of each other, nor are `lease` and `lease in`. `exchange` and `swap` pair with themselves, not with each other.
- Intents like `rent` and `rent out` are distinct tokens — `rent` ↔ `rent` is **not** valid.
- When the caller's intent is not a partner, the start is refused with 400 under `callerIntent`, naming the listing's intent and its partners: `Intents are not complementary. This listing's intent is "rent out"; send callerIntent "rent" or "rent in".`

**A listing intent not in the table** (for example `barter`, or `Exchange my bike for a laptop`): the caller's own intent is taken as given and the start is not refused for the intents (decision 80). The caller's intent must not be blank, must not contain U+0000, and must be at most 50 characters after trimming. The owner's intent stored is the listing's whole intent in normal form, up to 256 characters.

### MVP+ (Future — Document Only)

**Not implemented in PoC.** In MVP+, an intent may have multiple valid complements to support richer matching scenarios:

| Intent | Potential Complements | Scenario |
|--------|----------------------|----------|
| `visit` | `host`, `transport`, `show` | A visitor might negotiate with a host (lodging), a transport provider, or someone offering a tour/showing |
| `attend` | `present`, `host`, `stream` | An attendee might negotiate with a presenter, event host, or streaming provider |

**Future matching concern:** Weighted complement ranking `{intent, complementary-intent, weight}` may be needed to prioritize matches when multiple complements are valid. This is out of scope for PoC.

**Constraint today:** the table is fixed. Since T12, `rent out` and `lease out` have two partners each; every other intent has one. Weighted or suggested complements are deferred (T60).

---

## Scenario Catalog

### S1: Bootstrap — Register Seller and Buyer

**Goal:** Create two participants (Seller and Buyer) and capture their credentials.

**Actors:** None (bootstrap)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 1.1 | POST | `/auth/register` | None | `{"displayName":"Seller"}` | 201, returns `sub`, `apiKey` |
| 1.2 | POST | `/auth/register` | None | `{"displayName":"Buyer"}` | 201, returns `sub`, `apiKey` |

**Notes:**
- `apiKey` is shown only once — store securely
- `sub` format: `participant:{uuid}`
- Capture both `sellerApiKey`, `sellerSub`, `buyerApiKey`, `buyerSub` for subsequent scenarios

**Example Response:**
```json
{
  "sub": "participant:550e8400-e29b-41d4-a716-446655440000",
  "displayName": "Seller",
  "apiKey": "dlw_AbCdEfGh_...",
  "apiKeyPrefix": "AbCdEfGh",
  "createdAt": "2026-09-20T10:00:00Z"
}
```

---

### S2: Seller Creates Sell Artifact

**Goal:** Seller creates an artifact representing an item for sale.

**Actors:** Seller

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 2.1 | POST | `/artifacts` | Seller | See below | 201, returns artifact with `id` |

**Request Body:**
```json
{
  "entities": [
    {
      "name": "2020 Toyota Camry",
      "description": "Well-maintained sedan, single owner",
      "properties": [
        {"name": "mileage", "type": "number", "value": "45000"},
        {"name": "color", "type": "string", "value": "silver"}
      ],
      "facts": ["Clean title", "Regular maintenance"]
    }
  ],
  "intent": "sell",
  "values": [{"amount": 22000.00, "currency": "USD"}],
  "locations": ["Los Angeles, CA"]
}
```

**Notes:**
- `ownerParticipantId` is set from authenticated principal's `sub`
- Capture `artifactId` for negotiation creation

---

### S3: Create Negotiation (Buy ↔ Sell)

**Goal:** The Buyer starts a negotiation from the Seller's listing (T12).

**Actors:** Buyer (initiator), Seller (the listing's owner, the other party)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 3.1 | POST | `/negotiations` | Buyer | See below | 201, returns negotiation with `status: "Open"` |

**Request Body:**
```json
{
  "artifactId": "{{artifactId}}",
  "callerIntent": "buy"
}
```

**Response (key fields):**
```json
{
  "id": "...",
  "artifactId": "...",
  "partyAParticipantId": "{{buyerSub}}",
  "partyBParticipantId": "{{sellerSub}}",
  "partyAIntent": "buy",
  "partyBIntent": "sell",
  "status": "Open",
  "identitySealed": true
}
```

**Notes:**
- The caller becomes `partyA`; the listing's owner is always `partyB`, with the listing's intent. Neither side needs the other's ID first.
- The Seller cannot start on their own listing: 409, `You cannot start a negotiation on your own listing.`
- A second start by the Buyer on this listing while the first is live: 409, `You already have an open negotiation on this listing.`, with its `negotiationId`
- The old body, with `counterpartyParticipantId` or `counterpartyIntent`, is refused with 400 under each retired field's name
- `identitySealed: true` — no contact PII exposed (PoC stub)
- Capture `negotiationId` for offers

---

### S4: Seller Places Offer

**Goal:** Seller places the first offer in the negotiation.

**Actors:** Seller

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 4.1 | POST | `/negotiations/{{negotiationId}}/offers` | Seller | See below | 201, returns offer with `status: "Open"` |

**Request Body:**
```json
{
  "amount": 22000.00,
  "currency": "USD",
  "terms": "Cash only, as-is condition"
}
```

**Response (key fields):**
```json
{
  "id": "...",
  "negotiationId": "...",
  "fromParticipantId": "participant:...",
  "toParticipantId": "participant:...",
  "status": "Open",
  "amount": 22000.00,
  "currency": "USD",
  "terms": "Cash only, as-is condition",
  "identitySealed": true
}
```

**Notes:**
- `fromParticipantId` = Seller, `toParticipantId` = Buyer
- Only one open offer per side allowed
- Capture `offerId` for accept/decline/counter

---

### S5: Buyer Counters

**Goal:** Buyer counters the Seller's offer with a lower price.

**Actors:** Buyer (offer recipient)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 5.1 | POST | `/offers/{{offerId}}/counter` | Buyer | See below | 201, returns new counter-offer with `status: "Open"` |

**Request Body:**
```json
{
  "amount": 18000.00,
  "currency": "USD",
  "terms": "Financing available, inspection required"
}
```

**Outcome:**
- Original offer → `status: "Superseded"`
- New counter-offer created with `status: "Open"`
- Counter-offer `fromParticipantId` = Buyer, `toParticipantId` = Seller

**Notes:**
- Only the offer recipient (`toParticipantId`) can counter
- Capture `counterOfferId` for accept

---

### S6: Seller Accepts Counter (Deal Path)

**Goal:** Seller accepts the Buyer's counter-offer, completing the deal.

**Actors:** Seller (counter-offer recipient)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 6.1 | POST | `/offers/{{counterOfferId}}/accept` | Seller | None | 200, returns offer with `status: "Accepted"` |
| 6.2 | GET | `/negotiations/{{negotiationId}}` | Seller | None | 200, negotiation with `status: "Agreed"` and the accepted offer in `offers[]` |

**Outcome:**
- Accepted offer → `status: "Accepted"`
- All other open offers in negotiation → `status: "Cancelled"`
- Negotiation → `status: "Agreed"` (T13): the deal is made, and nothing more can be offered, accepted, declined, countered or closed in it
- On a single-item listing, the listing is reserved and every other live negotiation on it is `Paused`

**Notes:**
- Only the offer recipient (`toParticipantId`) can accept
- **No contact/PII released** — PoC stub; contact exchange is MVP (P7/A9)
- `identitySealed: true` remains on response

---

### S7: Alternate — Buyer Declines Offer

**Goal:** Buyer declines the Seller's offer without countering.

**Actors:** Buyer (offer recipient)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 7.1 | POST | `/offers/{{offerId}}/decline` | Buyer | None | 200, returns offer with `status: "Declined"` |

**Outcome:**
- Offer → `status: "Declined"`
- Negotiation remains `Open` — parties can place new offers

**Notes:**
- Only the offer recipient can decline
- After decline, either party can place a new offer

---

### S8: Alternate — Close Negotiation

**Goal:** Either party closes the negotiation, canceling all open offers.

**Actors:** Seller or Buyer

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 8.1 | POST | `/negotiations/{{negotiationId}}/close` | Seller | None | 200, returns negotiation with `status: "Closed"` |

**Outcome:**
- Negotiation → `status: "Closed"`
- All open offers → `status: "Cancelled"`
- Post-close mutations → 409 Conflict

---

### S9: Negative — Non-Complementary Intents → 400

**Goal:** Verify that non-complementary intents are rejected.

**Actors:** Buyer

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 9.1 | POST | `/negotiations` | Buyer | See below | 400, validation error |

**Request Body (invalid — the listing sells, and the caller also wants to sell):**
```json
{
  "artifactId": "{{artifactId}}",
  "callerIntent": "sell"
}
```

**Expected Error:**
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "callerIntent": ["Intents are not complementary. This listing's intent is \"sell\"; send callerIntent \"buy\"."]
  }
}
```

---

### S10: Negative — Non-Party GET → 404

**Goal:** Verify that a non-party cannot view a negotiation (no information leak).

**Actors:** Third party (not Seller or Buyer)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 10.1 | POST | `/auth/register` | None | `{"displayName":"Observer"}` | 201 |
| 10.2 | GET | `/negotiations/{{negotiationId}}` | Observer | None | 404 (not 403) |

**Notes:**
- Returns 404 (not 403) to prevent information leakage about existence
- Same behavior for offers: non-recipient cannot see or act on offers

---

### S11: Negative — Second Open Offer Same Side → 400

**Goal:** Verify that a party cannot have two open offers simultaneously.

**Actors:** Seller

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 11.1 | POST | `/negotiations/{{negotiationId}}/offers` | Seller | First offer | 201 |
| 11.2 | POST | `/negotiations/{{negotiationId}}/offers` | Seller | Second offer | 400, validation error |

**Expected Error:**
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "errors": ["You already have an open offer in this negotiation"]
  }
}
```

**Notes:**
- One-open-per-side rule enforced
- Party must wait for their offer to be accepted/declined/countered before placing another

---

### S12: Negative — Mutate After Close → 409

**Goal:** Verify that closed negotiations reject mutations.

**Actors:** Seller, Buyer

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 12.1 | POST | `/negotiations/{{negotiationId}}/close` | Seller | None | 200 |
| 12.2 | POST | `/negotiations/{{negotiationId}}/offers` | Buyer | Any | 409 Conflict |
| 12.3 | POST | `/negotiations/{{negotiationId}}/close` | Seller | None | 409 Conflict |

**Expected Error:**
```json
{
  "error": "Negotiation is Closed, cannot place offer"
}
```

---

### S13: Optional — Expiration via EndsAt

**Goal:** Verify that negotiations expire when `endsAt` is reached.

**Actors:** Seller, Buyer

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 13.1 | POST | `/negotiations` | Buyer | Include `endsAt` in past | 201 (or set short window) |
| 13.2 | POST | `/negotiations/{{negotiationId}}/offers` | Seller | Any | 409, "Negotiation has expired" |
| 13.3 | GET | `/negotiations/{{negotiationId}}` | Seller | None | 200, `status: "Expired"` |

**Create with short expiration:**
```json
{
  "artifactId": "{{artifactId}}",
  "callerIntent": "buy",
  "endsAt": "2026-09-20T00:00:00Z"
}
```

**Notes:**
- Expiration is checked on any mutating operation (place, accept, decline, counter, close)
- GET still works — parties can view expired negotiations
- All open offers → `Cancelled` on expiration

---

### S14: Optional — Alternative Intent Pairs

**Goal:** Verify various complementary intent pairs work beyond buy/sell. In each, the listing holds the provider's intent and the other participant starts from it with the partner (T12).

**Actors:** Various (see each sub-scenario)

#### S14.1: Provide ↔ Consume (Service)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 14.1 | POST | `/negotiations` | Consumer | On a `provide` listing: `callerIntent: "consume"` | 201 |

#### S14.2: Rent ↔ Rent Out (Rental)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 14.2 | POST | `/negotiations` | Tenant | On the landlord's `rent out` listing: `callerIntent: "rent"` (or `"rent in"`) | 201 |

**Note:** `rent` ↔ `rent` is NOT valid. Use `rent` or `rent in` (tenant seeking) ↔ `rent out` (landlord offering).

#### S14.3: See ↔ Show (Viewing/Demo)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 14.3 | POST | `/negotiations` | Viewer | On a `show` listing: `callerIntent: "see"` | 201 |

#### S14.4: Lease ↔ Lease Out (Long-term)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 14.4 | POST | `/negotiations` | Tenant | On a `lease out` listing: `callerIntent: "lease"` (or `"lease in"`) | 201 |

#### S14.5: Visit ↔ Host (Hospitality)

| Step | Method | Endpoint | Auth | Body | Expected |
|------|--------|----------|------|------|----------|
| 14.5 | POST | `/negotiations` | Guest | On a `host` listing: `callerIntent: "visit"` | 201 |

---

## Quick Reference: Status Codes

| Code | Meaning |
|------|---------|
| 200 | Success (GET, accept, decline, close) |
| 201 | Created (register, create artifact/negotiation/offer, counter) |
| 400 | Validation error (non-complementary intents, duplicate open offer) |
| 401 | Unauthorized (missing or invalid auth) |
| 404 | Not found OR not a party (no information leak) |
| 409 | Conflict (closed, expired, offer not open) |

## Quick Reference: Offer Status Transitions

```
Open → Accepted (recipient accepts)
Open → Declined (recipient declines)
Open → Superseded (recipient counters → creates new Open offer)
Open → Cancelled (negotiation closed/expired, or another offer accepted)
```

## Quick Reference: Negotiation Status Transitions

```
Open → Closed (party calls close)
Open → Expired (endsAt reached on any operation)
```

---

## Postman Collection

Import the [Postman collection](../../postman/Dealoware-PoC-Negotiations.postman_collection.json) to run these scenarios interactively:

1. **Import:** File → Import → select `postman/Dealoware-PoC-Negotiations.postman_collection.json`
2. **`baseUrl`:** leave the collection default `http://localhost:5287`. The only route to the live Core API is the LIVE override environment `postman/Dealoware-api-core.postman_environment.json`; a live run needs Ivan's go through BM (T-G-08) every time.
3. **Run folders in order:**
   - `00-Health`
   - `01-Auth` (captures credentials)
   - `02-Artifact`
   - `03-Negotiation`
   - `04-Offer`
   - `05-Counter`
   - `06-Accept-or-Decline` (full negotiation → accept)
   - `07-Close`
   - `08-Negative-Cases`
   - `09-Expiration`
   - `10-Other-Intents`
   - `11-Optional-Rotate-and-Revoke`
   - `12-Single-Item-Deal` (two buyers on a single item: the accept reserves it, the other negotiation is Paused, then complete)
   - `13-Request-Keys-and-History` (T16: deal actions repeated with an `Idempotency-Key`, then the offer history)
   - `14-Callbacks-and-Event-Keys` (T17: the public signing keys; a callback address added, listed and removed)
   - `15-Speed-Limits-and-Token-Checks` (T18: tokens that name their key, revoke by `jti` only the caller's own, the 413 for a large body, and a 429 with `Retry-After` on the callback add's hourly limit)

The collection uses Tests scripts to automatically capture and propagate IDs between requests.

---

## Out of Scope (PoC)

- **Contact release on accept** — MVP P7/A9, not PoC
- **Real PII vault** — MVP
- **Participant data isolation (#18)** — MVP+
- **Strategy CRUD** — MVP P3
- **Cognito/SSO integration** — post-MVP

See [README Local Run](../../README.md#local-run) for setup instructions.
