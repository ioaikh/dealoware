# T12 — Specification: starting a negotiation from a listing

| Field | Value |
|-------|-------|
| Task | T12 of the General Plan, version 10 (Stage 1): starting a negotiation from a listing, and retiring the call that names the other participant |
| Date | 2026-11-30 |
| Implements | High Level Specification, version 11, items **E3.1** (except the verified-email refusal, T20's, and the suspension refusal, T24's) and **E3.2**, and nothing else |
| Follows | The [T12 architecture step](../architecture/2026-11-30__sa__architecture__t12-start-from-listing.md): fits the General architecture, version 11, whose section 3.8 lists the change to what is built as C16 |
| Followed by | The [T12 implementation plan](../plans/2026-11-30__devplan__plan__t12-start-from-listing.md) |
| The owner's answers | Questions 1 to 7 of the groundwork were answered on 29 November 2026 and are recorded as PRD version 12, decisions 79 to 85 (section 1.3). Question 1 of the architecture step was answered on 2 December 2026 at 15:06 ET: any text, no character rule in T12 (section 1.3). The two known limits were accepted on 3 December 2026 at 07:37 ET (§6.2; architecture step, section 8.3). |
| Where it is kept | In the public engine repository, by General Plan rule 6. The private plan documents are cited by name, version and item or section number only. |

Short names: **HLS** is the High Level Specification, version 11. **GA** is the General architecture, version 11. **GP** is the General Plan, version 10. **PRD** is the Product requirements, version 12. "Architecture step" means the T12 architecture step. Code is cited as `file:line`.

## 1. Scope

### 1.1 What T12 builds

| HLS item | In short | Sections |
|----------|----------|----------|
| E3.2 | The request that names the other participant or the other intent is refused, with a message that says what to send | 3.2, 3.5 |
| E3.1 | The start takes the listing and the caller's own intent; the owner is the other party, with the listing's intent | 3, 6 |
| E3.1 | The caller's own intent: what it may be | 4 |
| E3.1 | The intent rule: the table, its four new entries, and a listing whose intent is not in it | 5 |
| E3.1 | Refused: not Active, the caller's own listing, intents that do not pair, a live negotiation already, an inactive owner (the stand-in for suspended) | 3.5, 6, 7 |
| E3.1 | Two starts at once, and the start against other writers of the listing | 8 |
| E3.1 | The column for the owner's intent widened | 10 |

HLS version 11 splits E3's finish line by task. T12's bullet, in short: a start from a search result works with neither side needing the other's ID first, and the old request shape is refused. Section 14 maps every rule to its tests.

### 1.2 What T12 does not build

The [architecture step, section 5](../architecture/2026-11-30__sa__architecture__t12-start-from-listing.md#5-boundaries) lists each item left out and the task that builds it. In short: the verified-email refusal and refusing an assistant key (T20), suspension and blocking (T24), the daily start limit and speed limits (T18), open negotiations after an owner move (T13, GA O14), the Agreed and Paused states (T13), a request key (T16), the expiry task and paged lists (T15), the event and the owner's notice (T17, T29), the website's button (T28), strategies on a listing (T21), and suggested counter-intents (T60). The assistant doorway gains no start action (section 9).

### 1.3 The owner's answers

All seven groundwork questions were answered on 29 November 2026. The four higher documents were accepted at 21:47 ET. A rule that rests on an answer is marked **(decision n)** where it is stated.

| Question | Answer, and time (ET) | PRD decision | Rules here that rest on it |
|----------|-----------------------|--------------|----------------------------|
| 1. Retire the call that names the other participant | At once. A request in the old form is refused with a clear message saying what to send (20:40) | 79 | 3.2, 3.5 row 2 |
| 2. A listing intent with no partner in the table | Any intent is allowed. The table gains direction pairs; exchange and swap pair with themselves; when the listing's intent is not in the table the buyer's own intent is taken and the start is not refused for it. AI suggestions later, as their own step (20:45 and 20:48) | 80 | 5 |
| 3. Open negotiations when the operator moves a listing | Decided in T13. T12 leaves it as built (20:52) | 81 | 8.2 |
| 4. NEG-9's daily limit | With T18's speed limits; T12 does not build it (21:24) | 82 | 1.2 |
| 5. The changes to built behaviour, and the documents | Yes (21:27): the old shape refused; the owner always the other party; no start on one's own listing; a second open negotiation between the same buyer and listing refused; changed refusals; any intent, with the direction pairs | 83 | 3, 5, 6, 7 |
| 6. The exact pairs | Keep and add: the built pairs stay, and rent in and lease in are added as further partners of rent out and lease out (about 21:36) | 84 | 5.2 |
| 7. Does the invite beta wait for T60 | No (about 21:37) | 85 | none |

**Question 1 of the architecture step** (what the buyer's own intent may contain) was answered by the owner on 2 December 2026 at 15:06 ET: any text for T12, with no character rule. The check comes later and wider: every field of a listing and of a negotiation (subject, intent, location, value, time period and the others) is checked when it is created and at every update. Contact details are the first rule, and meaning is the second (for example, an intent should be a feasible verb), by a new General Plan step placed beside T23 (architecture step, section 8.2), now T61. Rules here that rest on it: 4.1 and 4.3.

## 2. Words used here

| Word | Meaning |
|------|---------|
| Listing | What the code calls an *artifact*. The request field keeps the name `artifactId`. |
| The start | `POST /negotiations` (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:46-52`, `:102-180`). |
| Caller | The signed-in participant who sends the start. Their ID is the `sub` the sign-in helper returns (`src/Dealoware.Api/Auth/AuthHelper.cs:28-60`). |
| Owner | The participant whose ID is the listing's `OwnerParticipantId` (`src/Dealoware.Domain/Artifacts/Artifact.cs:17`) when the start reads it, after its claim. |
| Listing's intent | The listing's `Intent` (`src/Dealoware.Domain/Artifacts/Artifact.cs:28`): free text of up to 256 characters, stored as sent. |
| Character (in a length) | One UTF-16 unit, as the engine's length checks count today. |
| White space | A character for which .NET's `char.IsWhiteSpace` is true, the set `string.Trim()` removes. |
| Trimmed | With every white-space character removed from both ends, and none removed inside. |
| Blank | Null, empty, or only white space. |
| Null character | U+0000. |
| Normal form (of an intent) | The intent trimmed, then lower-cased by the invariant culture (`ToLowerInvariant`). This is the comparison the table makes today (`src/Dealoware.Domain/Negotiations/IntentComplement.cs:147-150`) and the form negotiations store (`src/Dealoware.Domain/Negotiations/Negotiation.cs:148-149`). |
| The table | The engine's fixed list of intents that pair (`src/Dealoware.Domain/Negotiations/IntentComplement.cs`), section 5.2. |
| Partner | Of a word in the table: a word it pairs with. |
| Live | Said of a negotiation that is Open, not removed by the operator (`DeletedAt` is null), and whose end time is null or later than now (section 7.1). |
| Claim | An update that changes nothing and holds a row until its transaction ends (T10 specification, section 2). |
| PG | PostgreSQL, CI's PostgreSQL job. Tests marked **PG** run there; others run on SQLite in the main job, and also on PG when their class is named in the job's filter. |

## 3. The call

### 3.1 Route and sign-in

`POST /negotiations`, kept. A signed-in caller only, as today: **401** with no body for anyone else. The answers the route declares stay 201, 400, 401, 404 and 409 (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:46-52`).

### 3.2 The body

JSON, read as today: property names without regard to case, unknown properties ignored.

| Field | Type | Rule | Left out |
|-------|------|------|----------|
| `artifactId` | GUID | The listing. Kept. | Treated as the empty GUID, which is no listing: 404, as today |
| `callerIntent` | text | Required. Section 4. Kept, with new checks. | 400 |
| `startsAt` | date and time | Optional, kept. Stored in UTC. | none |
| `endsAt` | date and time | Optional, kept. Must be after `startsAt` when both are given. Stored in UTC. | none |
| `counterpartyParticipantId` | any JSON value | **Retired** (decision 79). Any value but JSON `null` is refused (row 2 of 3.5). | accepted |
| `counterpartyIntent` | any JSON value | **Retired** (decision 79). Any value but JSON `null` is refused (row 2). | accepted |

- The two retired properties stay on `CreateNegotiationRequest` only so that a request carrying them can be seen and refused (`src/Dealoware.Application/Negotiations/Dtos/CreateNegotiationRequest.cs:17`, `:29`). They are typed `JsonElement?`, not `string`, so that any JSON value (a string, a number, `true`, an object, an array) reaches row 2. As strings, a number or an object would be refused by the web framework with a bare 400 before sign-in. Their comments say so. The engine never reads their values for anything else.
- An empty string counts as present and is refused. A JSON `null` cannot be told from a property left out, and is accepted as left out.
- A body the web framework cannot read (not JSON, a GUID that does not parse, a date that does not parse, a string where an object is expected) is refused by the framework with 400 before the engine's code runs, as today. That is the one check that comes before sign-in.

### 3.3 How the checks run

1. The checks run in the order of the table in section 3.5. The first that fails is the answer, with one exception: rows 3 to 6 are body checks, and every one of them that fails is reported in one 400 together, as the built start reports its factory's errors together (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:147-152`).
2. Rows 1 to 6 send nothing to the database beyond sign-in.
3. Rows 8 to 12 run inside one transaction whose first statement is the claim on the listing row (section 8.1). A refusal there rolls the transaction back; nothing is stored.
4. Rows 9 to 12 are run by one method of the endpoint, in this order. The endpoint looks the owner up (row 10) before it calls the factory, which applies rows 9 and 11 (section 6.3); a caller who owns the listing is active, so row 10 can never hide row 9, and a caller always meets the table's order. The live check (row 12) comes last. T20 adds the verified-email refusal for both parties, and T24 adds suspension and blocking, each as one line of that method (architecture step, section 4.4).

### 3.4 The answer

**201**, `Location: /negotiations/{id}`, and the negotiation, exactly as today (`src/Dealoware.Application/Negotiations/Dtos/NegotiationResponse.cs:13-43`, built by `NegotiationMapper.ToResponse` with `includeOffers: false`):

| Field | Value |
|-------|-------|
| `id` | The new negotiation's ID |
| `artifactId` | The listing |
| `partyAParticipantId` | The caller. Always. |
| `partyBParticipantId` | The owner. Always. An opaque ID (PRD CON-1). |
| `partyAIntent` | The caller's intent, in normal form |
| `partyBIntent` | The listing's intent, in normal form |
| `status` | `Open` |
| `startsAt`, `endsAt` | As sent, in UTC, or `null` |
| `createdAt` | The time of the start |
| `identitySealed` | `true` |
| `offers` | `null`, as today on create |

No field is added, removed or renamed.

### 3.5 Refusals

Row 1 has no body. Rows 2 to 6 and 11 use the route's existing 400 shape, a validation problem with an `errors` map (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:124-128`). The others use `{ "error": "..." }` (`:121`, `:174`). The wording is exact, including where a built message has no full stop. `<L>` is the listing's intent in normal form; `<p>` are its partners, each in double quotes, in the order of section 5.2.

| # | Case | Code | Key in `errors`, or the body | Message |
|---|------|------|------------------------------|---------|
| 1 | No sign-in, or one that is not valid | 401 | (no body) | |
| 2 | The body carries `counterpartyParticipantId` or `counterpartyIntent` with a value other than `null` (decision 79) | 400 | One entry for each retired property present, under its own name: `counterpartyParticipantId`, `counterpartyIntent` | `This field is retired. A negotiation starts from a listing: send artifactId and callerIntent, and startsAt and endsAt if you want them. The listing's owner is the other party, with the listing's intent.` |
| 3 | `callerIntent` blank | 400 | `callerIntent` | `callerIntent is required: your own intent, such as buy.` |
| 4 | `callerIntent`, after trimming, holds the null character (U+0000) | 400 | `callerIntent` | `callerIntent must not contain the null character (U+0000).` |
| 5 | `callerIntent` longer than 50 characters after trimming | 400 | `callerIntent` | `callerIntent must be at most 50 characters.` |
| 6 | `startsAt` and `endsAt` both given, and `endsAt` not after `startsAt` | 400 | `errors` | `EndsAt must be after StartsAt` (kept, `src/Dealoware.Domain/Negotiations/Negotiation.cs:136-137`) |
| 7 | No listing with that ID, or the listing is removed | 404 | `{ "error": ... }` | `Artifact not found` (kept) |
| 8 | The claim matches nothing: the listing is not Active. Read again: removed meanwhile is row 7. | 409 | `{ "error": ... }` | `This listing is not taking new negotiations.` (kept, `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:35`) |
| 9 | The caller owns the listing | 409 | `{ "error": ... }` | `You cannot start a negotiation on your own listing.` |
| 10 | The owner is not found, is removed, or is not active (the stand-in for suspended, until T24) | 409 | `{ "error": ... }` | `This listing is not taking new negotiations.` The same body, byte for byte, as row 8. |
| 11 | The listing's intent is in the table and the caller's intent, in normal form, is not one of its partners | 400 | `callerIntent` | One partner: `Intents are not complementary. This listing's intent is "<L>"; send callerIntent "<p1>".` Two partners: `Intents are not complementary. This listing's intent is "<L>"; send callerIntent "<p1>" or "<p2>".` |
| 12 | A live negotiation exists on the listing in which the caller is a party (section 7) | 409 | `{ "error": ..., "negotiationId": "<id>" }` | `You already have an open negotiation on this listing.` |
| 13 | The transaction lost a race in the database (a deadlock or a serialization failure) | 409 | `{ "error": ... }` | `The record was changed by another request. Read it again and retry.` (kept, `src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:47`) |

**Why these codes.** 400 is a request the caller can correct by changing what they send. 409 depends on the state of the listing, its owner or the caller's negotiations, which can change without the request changing. Row 11 is 400 because the caller fixes it by sending the intent the message names.

**Why rows 8 and 10 share their words.** A caller must not learn that an owner is inactive. Rows 8 and 10 give the same status and the same body. One residue stays until T24: an inactive or removed owner's listings stay Active and in search, so a listing that search shows but that answers row 8's words points to such an owner. T24 ends it by leaving those listings out of search (architecture step, section 6).

**What no refusal holds.** No refusal names the owner, the owner's ID or state, or any participant. Row 11 names the listing's intent, which search already shows. Row 12 names a negotiation the caller is a party to.

**The messages that go.** `Cannot negotiate with yourself`, `Counterparty participant not found or inactive`, `PartyAIntent is required`, `PartyBIntent is required` and the factory's message for intents that do not pair (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:123-136`; `src/Dealoware.Domain/Negotiations/Negotiation.cs:125-134`) are no longer sent by the start. The factory keeps them for its other callers (section 6.3).

### 3.6 What is stored

One row in `Negotiations`, as the built factory writes it: a new ID; the listing; party A the caller; party B the owner; party A's intent the caller's in normal form; party B's intent the listing's in normal form, whole, up to 256 characters; status Open; start and end times in UTC; the creation time; version 0. Nothing else is written. The listing row is not changed: the claim sets a column to itself.

## 4. The caller's own intent

### 4.1 Rules

1. Required: not blank (row 3).
2. No null character, U+0000, after trimming (row 4). PostgreSQL refuses U+0000 in text with an error; without this rule it would end as a server error. That is the only technical need, so it is the only character refused: every other character is allowed, so that "any text" (question 1) holds.
3. At most 50 characters after trimming (row 5). A text of 50 characters with white space around it is accepted.
4. Stored in normal form.
5. When the listing's intent is in the table, rule 11 of section 3.5 applies after these. When it is not, these rules are all there is (decision 80).

### 4.2 Why 50

It is the width the negotiation's column for party A's intent already has (`src/Dealoware.Infrastructure/Persistence/NegotiationEntityConfiguration.cs:26-28`), so party A's column does not change. The longest word of the table has 11 characters. A typed intent is a word or a few: trade, barter, take for free. HLS §6 leaves exact sizes to the task.

### 4.3 Not checked in T12

The caller's own intent is not checked for contact details or for meaning, or for any character beyond rules 2 and 3 (the project owner's answer to question 1, 2 December 2026, 15:06 ET). A buyer can type any text of 1 to 50 characters. The owner reads it in the negotiation before any accept.

The check comes with a new General Plan step that the owner placed beside T23: T61 of the General Plan, from version 11. In it, every field of a listing and of a negotiation (subject, intent, location, value, time period and the others) is checked when it is created and at every update. Contact details are the first rule, and meaning is the second (for example, an intent should be a feasible verb). Rules in the engine for obvious contact details come first, then an outside decision model for meaning, after an accuracy test and his OK on the data terms. The owner also asked, on 2 December 2026, that the check be a chain of adapters (dynamic accept and deny term lists, a decision engine, an LLM, always-allow and always-deny), designed in that step, T61. The caller's own intent is one of those fields. T12 builds no part of it, and keeps the start's body checks in one place (section 3.3, rule 1), where that step can add its check.

## 5. The intent rule

### 5.1 How intents are compared

1. Both the caller's intent and the listing's intent are put in normal form: trimmed, then lower-cased by the invariant culture.
2. Inner white space is kept exactly. `rent  out` (two spaces) and `rent\tout` are not `rent out`, and are not in the table.
3. Two intents in normal form match when they are equal, character for character (ordinal).
4. The listing's intent in normal form is looked up in the table. Then section 5.3 or 5.4 applies.

### 5.2 The table

One list of pairs in `IntentComplement`, from which both lookups are made: whether a word is in the table, and its partners. No second copy is kept. Each pair works both ways, so the pair (a, b) makes a a partner of b and b a partner of a. A pair of one word with itself makes that word its own partner.

**The 20 built pairs, kept (decision 84):**

| # | Pair | # | Pair |
|---|------|---|------|
| 1 | buy – sell | 11 | hire – hire out |
| 2 | order – fulfill | 12 | visit – host |
| 3 | acquire – dispose | 13 | stay – accommodate |
| 4 | import – export | 14 | book – list |
| 5 | provide – consume | 15 | see – show |
| 6 | deliver – receive | 16 | watch – stream |
| 7 | perform – commission | 17 | attend – present |
| 8 | rent – rent out | 18 | access – grant |
| 9 | lease – lease out | 19 | subscribe – publish |
| 10 | borrow – lend | 20 | seek – offer |

**The four added pairs (decisions 80 and 84):**

| # | Pair |
|---|------|
| 21 | rent in – rent out |
| 22 | lease in – lease out |
| 23 | exchange – exchange |
| 24 | swap – swap |

So the table holds 24 pairs, 44 words and 46 ordered (word, partner) entries. The partners of each word are listed in the order of the pairs: built pair first. So `rent out` has the partners `rent`, then `rent in`; `lease out` has `lease`, then `lease in`. `rent in` has only `rent out`; `lease in` has only `lease out`. `rent` and `rent in` are not partners of each other, nor are `lease` and `lease in`. `exchange` and `swap` are not partners of each other.

`IntentComplement` keeps `AreComplementary` (now over the 46 entries) and `GetAllIntents` (now the 44 words). It gains `PartnersOf(intent)`, the partners in the order above, empty for a word not in the table. `GetComplement` is removed: it can give only one partner, and nothing outside the file calls it (`src/Dealoware.Domain/Negotiations/IntentComplement.cs:157-165`). The file's comments, and the catalog of the PoC scenarios guide, are brought in line.

### 5.3 The listing's intent is in the table

The caller's intent in normal form must be one of the listing's intent's partners. Otherwise row 11, which names the partners. Every start that a built pair allowed today with the owner's intent being the listing's is still allowed (decision 84: nothing that works today changes).

### 5.4 The listing's intent is not in the table

The caller's intent is taken as given, under section 4 alone. The start is not refused for the intents (decision 80). The owner's intent stored is the listing's whole intent in normal form, whatever its length up to 256 (section 10).

### 5.5 Worked examples

| Listing's intent, as stored | Caller's intent, as sent | Result | Party A's intent, party B's intent |
|-----------------------------|--------------------------|--------|-------------------------------------|
| `sell` | `buy` | 201 | `buy`, `sell` |
| `Sell` | ` BUY ` | 201 | `buy`, `sell` |
| `sell` | `sell` | 400, row 11: `... intent is "sell"; send callerIntent "buy".` | |
| `Rent Out` | `rent in` | 201 | `rent in`, `rent out` |
| `rent out` | `rent` | 201 | `rent`, `rent out` |
| `rent out` | `lease` | 400: `... intent is "rent out"; send callerIntent "rent" or "rent in".` | |
| `rent in` | `rent` | 400: `... send callerIntent "rent out".` | |
| `exchange` | `exchange` | 201 | `exchange`, `exchange` |
| `exchange` | `swap` | 400: `... send callerIntent "exchange".` | |
| `barter` | `buy` | 201 | `buy`, `barter` |
| `rent  out` (two spaces) | `sell` | 201: not in the table | `sell`, `rent  out` |
| `Exchange my bike for a laptop` | `trade` | 201: not in the table | `trade`, `exchange my bike for a laptop` |

## 6. The owner as the other party

### 6.1 Rules

1. The owner is read from the listing row after the claim, in the start's transaction, with the listing's intent. Never from the request.
2. The read loads the two columns and nothing of the listing's content (no entities, properties, values or time periods). A new repository method beside `GetContentVersionAsync` (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:160-165`), filtered on the listing's ID and `DeletedAt` null.
3. The caller's ID equals the owner's ID: row 9.
4. The owner is looked up by ID among participants that are not removed (`src/Dealoware.Infrastructure/Persistence/ParticipantRepository.cs:26-30`), by the endpoint, before it calls the factory. Not found, or not active: row 10.
5. Party A is the caller, party B the owner, always.

### 6.2 What is not checked against the owner

The owner's row is read, not claimed. A deactivation by the operator that commits after the read and before the start's commit lets that one start through. That is accepted until T24, which brings suspension (architecture step, section 7); the project owner accepted it on 3 December 2026 at 07:37 ET (architecture step, section 8.3).

### 6.3 The domain

- **Kept:** `Negotiation.Create` (`src/Dealoware.Domain/Negotiations/Negotiation.cs:100-158`), with its rules, including that both intents must pair, now over the table of section 5.2. The admin test seeds call it.
- **Added:** a second factory for the start from a listing. It takes the listing's ID, the caller's ID and intent, the owner's ID, the listing's intent, and the optional times. It applies, in this order: the own-listing rule (row 9), the intent rule (row 11), and the times (row 6, which the endpoint has already checked; the factory checks it again so that it never builds a bad negotiation). It returns the negotiation, or the refusal as a value the endpoint turns into rows 9 and 11. It never throws for a refusal. It stores both intents in normal form. The class comment's invariant "parties must have complementary intents at creation" is reworded: they must when the listing's intent is in the table.
- The owner's activity (row 10) and the live check (row 12) are read from the database, so the endpoint does them, in the order of section 3.5.

## 7. Live negotiations

### 7.1 What is live

A row of `Negotiations` with all of:

- `ArtifactId` the listing;
- `DeletedAt` null;
- `Status` Open;
- `EndsAt` null, or later than now. "Now" is taken once per start, in UTC. An end time equal to now is not live, as the domain's own test says (`src/Dealoware.Domain/Negotiations/Negotiation.cs:190`, `:237-238`);
- the caller is party A or party B, whichever side started it.

`StartsAt` plays no part: a negotiation that has not begun yet is live. Closed and Expired negotiations are not live. A negotiation that is Open in its row but past its end time is not live, and the start does not change it; reading it later expires it, as today.

### 7.2 The check

One query, after the checks of rows 9 to 11, inside the transaction. When live negotiations exist, row 12 names the one created first (by `CreatedAt`, then by ID). The indexes on the negotiation's listing and parties serve it (`src/Dealoware.Infrastructure/Persistence/NegotiationEntityConfiguration.cs:48-50`); no index is added.

### 7.3 Old negotiations

Negotiations made before T12 are not touched, including those the old call made without the owner as a party. One in which the caller is a party counts as live for the caller like any other. One in which the caller is not a party does not count.

## 8. Race safety

### 8.1 The order inside the transaction

1. Claim the listing row while it is Active and not removed (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:127-130`), as the first statement. No match: roll back, read again, row 7 or 8.
2. Read the owner and the listing's intent from that row.
3. Rows 9, 10, 11, then the live check (row 12).
4. Insert; commit.

The engine's transaction runs at read committed on PostgreSQL (`src/Dealoware.Infrastructure/Persistence/EngineUnitOfWork.cs:21-27`). The claim holds the listing row to the commit. Every other writer of the owner or the intent claims the same row first: the owner's edit (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:140-150`) and the operator's edit, which can move the owner (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:386`, `:405-412`). So steps 2 and 3 read values that cannot change before the commit. Each of steps 2 and 3 is a new statement, so it sees everything committed before it starts.

### 8.2 What each race ends in

| Race | Which goes first | Result |
|------|------------------|--------|
| Two starts by the same caller on one listing | Either | The second claim waits for the first commit. Its live check then sees the first negotiation: 409 row 12, with the first's ID. One row is stored. |
| Two starts by different callers on one listing | Either | The second waits, then succeeds. One negotiation each. |
| A start and the owner's edit that changes the intent | The start | The edit waits. The negotiation holds the old intent. |
| | The edit | The start waits, then reads the new intent and judges the caller's intent against it. |
| A start and the operator's move of the listing to another owner | The start | The move waits. The negotiation keeps the old owner as party B, as built (decision 81; GA O14). |
| | The move | The start waits, then reads the new owner. If the new owner is the caller: row 9. |
| A start and a pause, or a removal | Either | As T10 built it (T10 specification, section 11.5): kept. |
| A start and the caller's own close of their live negotiation on the listing | The close commits first | The start succeeds. |
| | The start's live check runs first | 409 row 12. The close does not claim the listing, so neither waits. The caller retries. |
| A start and the operator's deactivation of the owner | Either | Not serialized (section 6.2). |

On SQLite the test store runs write transactions one at a time, so the same code runs with no overlap. The overlap tests run on PG only.

## 9. Other doors

- **The assistant doorway.** It has no action that starts a negotiation: its seven tools are `get_profile`, `get_negotiation`, `get_strategy`, `share_contact_email`, `list_artifacts`, `create_offer` and `accept_offer` (`src/Dealoware.Domain/AgentGateway/ToolAllowlist.cs:27-71`), answered with sample data (`src/Dealoware.Infrastructure/AgentGateway/StubToolExecutor.cs:18-30`). HLS E5.3 lists no start action. T12 adds none and changes nothing there. If one is ever asked for, it calls the same start code.
- **The inbound connectors** only read negotiations the caller is a party to (`src/Dealoware.Api/Endpoints/InboundConnectorEndpoints.cs:88`, `:142`, `:213`). Unchanged.
- **The engine's simple web page** does not start negotiations (`src/Dealoware.Api/wwwroot/app.js:288-340`). Unchanged.
- **The admin console** has no start. Its negotiation views keep "Participant A" and "Participant B" (`src/Dealoware.Api/Admin/AdminConsoleCopy.cs:177-178`). Unchanged.
- **No other route creates a negotiation.** The start is the only call that adds a row to `Negotiations` outside the admin tests' direct seeds.

## 10. Database change

### 10.1 The migration

One migration, `<n>_NegotiationOwnerIntentLength`, where `<n>` is the next free number after the newest migration on `main` when T12a is built (`20261130000200` if none is added before).

- **Up, on PostgreSQL only:** `Negotiations.PartyBIntent` from 50 to 256 characters, written as EF's own column operation (`AlterColumn<string>`, `maxLength: 256`, `oldMaxLength: 50`, not null before and after, no column type named), skipped on SQLite in the pattern of `src/Dealoware.Infrastructure/Persistence/Migrations/20261006000380_AdminAuditLogAppendOnly.cs:19-22`. SQLite stores text with no length, so it needs nothing.
- **Down, on PostgreSQL only:** back to 50. It fails if a longer intent is stored; that is right, because a narrower column would lose data.
- **The model:** `NegotiationEntityConfiguration` gives `PartyBIntent` a length of 256 (`src/Dealoware.Infrastructure/Persistence/NegotiationEntityConfiguration.cs:30-32`). `PartyAIntent` stays 50. The model snapshot follows.
- **No other change:** no index, no table, no data written. Old rows are not touched.

### 10.2 Rules

1. **Only longer.** The release migration check refuses a shorter length, a type change and raw SQL with `ALTER ... TYPE` (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:57-58`, `:205-232`). This migration has no raw SQL, names no column type, and only lengthens, so it passes. If the check is found to refuse it, the plan stops and the question comes back to this specification; the check is not loosened to let it pass.
2. **`BaselineSchema` is frozen and is not edited.**
3. **The SQLite model shows no pending change.**
4. **The previous release runs on it.** Its inserts write intents of the table, at most 11 characters. Its reads do not check lengths.
5. **On PostgreSQL** the change takes a brief lock on the table and does not rewrite it, because a longer `character varying` keeps the stored values as they are.

### 10.3 The lists that must follow the schema

No table is added, so the table lists of the database check, the grants and the SQLite time columns do not change. The tests that pin the list and the newest of the migrations change with it: `tests/Dealoware.Api.Tests/DatabaseMigrationBaselineTests.cs:26-43`, `:743`; `tests/Dealoware.Api.Tests/DatabaseCheckPostgresTests.cs:97`; `tests/Dealoware.Api.Tests/ListingSearchSchemaTests.cs:337`; `tests/Dealoware.Api.Tests/ListingSearchWordStatisticsTests.cs:34`.

## 11. Compatibility

### 11.1 What callers see change

1. A request that names `counterpartyParticipantId` or `counterpartyIntent` is refused with 400, row 2 (decision 79). Every caller of the old call must move to the new body.
2. Party A is always the caller and party B the owner. A caller can no longer name who the other party is.
3. An owner cannot start a negotiation on their own listing: 409, row 9.
4. A second live negotiation between the same caller and listing is refused: 409, row 12.
5. The refusals of section 3.5, "the messages that go", are replaced. Body checks now come before the 404, so a request with a blank intent on a missing listing is 400, not 404.
6. Rent in, lease in, exchange and swap now pair. A listing whose intent is not in the table can be negotiated with any intent of the caller's (section 5.4). Every pair that worked still works.
7. An inactive or removed owner gives the 409 of a listing that is not taking negotiations.
8. The answer is unchanged, field for field.

### 11.2 The previous release

The previous release (the last `release-*` tag) must keep working on the new schema, because a rollback redeploys it and the schema stays (GP, "When a task is closed", item 4).

- It reads and writes `PartyBIntent` in the longer column unchanged.
- While it runs, the old call is back, with its hole, and the new rules are not applied. No data is lost. Rolling forward closes the call again. The release note says so.

### 11.3 Callers of the old body inside the repository

| Caller | Change | Piece |
|--------|--------|-------|
| The engine's tests | Section 12 | T12a |
| The PoC scenarios guide (`docs/product/2026-09-20__product__guide__poc-negotiation-scenarios.md:33-108`, `:193-224`, `:375`, `:478`, `:502-528`), which `PocNegotiationScenarioTests` follows (`tests/Dealoware.Api.Tests/PocNegotiationScenarioTests.cs:10-13`) | The buyer starts with the new body; the catalog gains the four pairs and the rule of section 5.4 | T12a, with the tests |
| `README.md:251-266`, `:372-382`, `:410-421` | The new body; the buyer starts in the walk-through | T12b |
| `postman/Dealoware-PoC-Negotiations.postman_collection.json`: the description at `:535` and the bodies at `:538`, `:1046`, `:1199`, `:1362`, `:1465`, `:1555`, `:1709`, `:1904`, `:2059`, `:2111` | Each start is sent by the buyer, with the buyer's key, with the new body. Line `:1362`, the case of intents that do not pair, keeps its purpose: the buyer sends `sell` on a `sell` listing and gets 400. | T12b |
| `postman/Dealoware-Inbound-Connectors.postman_collection.json:269` | The same | T12b |
| `scripts/upgrade-rehearsal/records.mjs:50-53`, `:85-88` | Section 11.4 | T12b |
| `tools/Dealoware.SearchProof/WriteTimer.cs:88-94`, `:122-123`, `:216-226` | Section 11.5 | T12b |
| The September plans, specifications and verification records | Not changed: they are dated records | none |

### 11.4 The upgrade rehearsal

The script of each commit runs against the *previous* release (`scripts/upgrade-rehearsal/run.sh:10-16`, `:143-162`). It must work both against a release without T12 and against one with it.

1. **The buyer starts**, in the seed and in the write steps, so that the parties are the same whatever the release: party A the buyer, party B the seller.
2. **The new body first.** `{ artifactId, callerIntent: "buy" }`, with the buyer's token.
3. **The old body only on the old release's own refusal.** When the answer is 400 and its body holds `Counterparty participant not found or inactive` (what a release before T12 answers to the new body, `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:130-136`), the script sends the old body *as the buyer*, naming the seller: `{ artifactId, counterpartyParticipantId: <seller>, callerIntent: "buy", counterpartyIntent: "sell" }`. Any other refusal fails the step, as every failed call does today.
4. **The seller's ID** is written to the state file by the seed step, so that the write step can name the seller in the fallback.
5. **The rest is unchanged.** The seller places the offer in the seed; in the write step the seller places the offer and the buyer declines it; the reads are by the seller, who is a party. The before-and-after reads stay byte-identical, because both are made by the same script on the same records.
6. **A failed call** reports its status and the body's text, so that the fallback's condition can be read in the log. No key or token is printed.
7. **The script prints which body each start used**, one line each: `start: new body` or `start: old body (previous release without T12)`. T12b's verification record cites these lines from its CI run and from the manual run (T12-19).
8. **The fallback is removed** in the first pull request after T12's release tag, when the previous release has T12. The General Plan's private tracker carries it as an open item until then.

### 11.5 The speed-proof tool

The write timings start a negotiation on each of 200 sampled listings of the filled table, and on the listing at the caps, then time an offer in each (`tools/Dealoware.SearchProof/WriteTimer.cs:88-94`, `:122-123`). Today they name a participant who does not own those listings, and they drop a failed start without an error (`:216-226`).

1. The sample query also returns each listing's intent and owner (`:229-237`).
2. **The owners get participant rows.** The filled table's owners have none: the data maker writes listings with an owner ID only (`tools/Dealoware.SearchProof/DataMaker.cs:56-70`; `tools/Dealoware.SearchProof/ListingPlanner.cs:325-326`), and the sample leaves out the one owner who has a row, the calling participant (`tools/Dealoware.SearchProof/WriteTimer.cs:235`). After T12 every start would meet row 10. So before the starts, the tool writes one active participant row for each sampled listing's owner that has none, with the owner ID as its `Sub` and the ID inside it as its `Id`, straight to the database as it already writes participants (`tools/Dealoware.SearchProof/DataMaker.cs:174-186`). These rows are part of the write timings' setup and are not timed.
3. The start sends the new body, with `callerIntent` the first partner of the listing's intent in normal form (section 5.2), or `buy` when the intent is not in the table. For the data's intents (`tools/Dealoware.SearchProof/ProofDataSpec.cs:97-101`): `sell` → `buy`, `buy` → `sell`, `rent` → `rent out`, `offer` → `seek`, `exchange` → `exchange`, `swap` → `swap`, `lease` → `lease out`; `trade`, `barter` and `gift` → `buy`. The choice is made by the engine's own `IntentComplement.PartnersOf`, so it cannot drift from the table.
4. A start that is not 201 is an error that stops the step, naming the status: the timings never silently lose their negotiations.
5. The tool's change does not touch a proof run already under way on its own copy.

## 12. Existing tests that change

About 90 starts are written inline: 88 in 13 test files and one in each of T10's two helper files, so 15 files in all. About 58 more go through T10's helpers in 11 files (`tests/Dealoware.Api.Tests/ListingTestHarness.cs:94-101`, `:188-194`; `tests/Dealoware.Api.Tests/ListingTestHarness.PauseRemove.cs:63-72`) and three private helpers (`tests/Dealoware.Api.Tests/AdminDeleteApiTests.Races.cs:502`; `tests/Dealoware.Api.Tests/AdminDeleteApiTests.Engine.cs:267-273`; `tests/Dealoware.Api.Tests/InboundConnectorEndpointTests.cs:52`). Every one changes. The rules:

1. **One shared helper** sends the start's new body and, in its form for setup, asserts 201 and returns the ID. The helpers' counterparty parameter is removed, so the compiler names every call that must be looked at. A start made as a test's setup that did not check its status now does.
2. **A start sent by the owner** moves to the other participant, who sends the partner of the listing's intent. The test's other steps stay as they are.
3. **Party letters swap with the roles.** What a test asserted of the seller as party A it now asserts of the seller as party B, and the same for the buyer. No assertion is dropped, loosened or made to accept more than before.
4. **A start sent by a participant who is not the owner** keeps its caller. It drops the retired fields and sends the partner of the listing's intent where it did not (for example T10's helper, which sends `sell` on a `sell` listing, `tests/Dealoware.Api.Tests/ListingTestHarness.cs:99`).
5. **A second live negotiation between the same two participants on one listing** is now refused. A test that makes one uses another participant for it, or ends the first before it, whichever keeps what the test proves. Each such change is listed in the piece's verification record. Known cases:
   - `ListingPauseRemoveTests` (`tests/Dealoware.Api.Tests/ListingPauseRemoveTests.cs:377-400`): `open` (the buyer) and `withAccept` (the third) stay live, so `lapsed` (the buyer), `closed` (the third) and `expired` (the buyer) would each be refused. One fourth participant starts all three in turn: `lapsed` has lapsed before `closed` starts, and `closed` is closed before `expired` starts. The offers in them are placed by the fourth participant where the buyer or the third placed them, and the read that expires `expired` (`:403`, by the buyer today) is made by the fourth participant too.
   - `ListingRaceRemoveTests` (`tests/Dealoware.Api.Tests/ListingRaceRemoveTests.cs:63-71`): `DealAsync` already holds a live negotiation between the owner and the buyer (`:1017-1022`), so `lapsed`, `closed` and `future` each get one other participant, in turn, as above.
   The builder looks for any further case and lists it.
6. **Tests whose subject is retired behaviour** move to the new rule, by an approved change (C16, item 5), and are listed: `NegotiationEndpointTests.CreateNegotiation_SamePartyAAndB_Returns400` becomes the own-listing refusal, 409 (T12-06); `CreateNegotiation_NonComplementaryIntents_Returns400` and `PocNegotiationScenarioTests.S9_*` keep their intent pairs, with the listing holding the second word and the other participant sending the first, and still assert 400 and the word "complementary"; `CreateNegotiation_AllComplementaryPairs_Succeed` and `PocNegotiationScenarioTests.S14_*` keep their pairs the same way; `InboundConnectorEndpointTests.CreateNegotiation_CounterpartyGetsCorrectIntents` keeps its two intents, with the parties' letters swapped by rule 3.
7. **Pins forced by the migration** (section 10.3).
8. **Statement counts.** `ListingLargestReadTests` counts the statements that read a listing's tables (`IsListingRead`, `tests/Dealoware.Api.Tests/ListingLargestReadTests.cs:77-79`). The start now reads the listing twice: the existence check, outside any transaction, and the owner-and-intent read, inside the start's transaction (section 6.1). The new assertions: the start sends exactly 2 listing reads, for the largest and the small listing alike (`:148-149`); neither reads `EntityProperties` or any other content table, and the second reads only `Artifacts`; in the second test the reads after the reset are 2 for the start plus the search's (`:186`, `:189`), and every read has no transaction except the owner-and-intent read, which is in the start's own transaction, read committed on PostgreSQL (`:190`; the class runs on SQLite too). The point of the test, that the start never loads the listing's content, is kept.
9. **`ListingStartTests.T10_18_TheExistingChecks_StillComeFirst`** (`tests/Dealoware.Api.Tests/ListingStartTests.cs:122-133`): the owner starting on their own Paused listing is now 409, row 8, not the 400 it asserted. Its point, that a refused body is answered before the listing's status, is kept with a body fault: the buyer starts on the Paused listing with a blank `callerIntent`, and the test asserts 400 with row 3's message and no negotiation stored.
10. Nothing else changes. Every other assertion of every existing class stays and passes.

## 13. Details the HLS leaves to this task (HLS §6)

| Point | T12's answer |
|-------|--------------|
| Names of fields and calls | The route stays `POST /negotiations`. The body keeps `artifactId`, `callerIntent`, `startsAt`, `endsAt`. The answer keeps every field. |
| Exact sizes | The caller's own intent: 1 to 50 characters after trimming (section 4.2), not checked for contact details or meaning (section 4.3). The owner's intent column, `Negotiations.PartyBIntent`: widened from 50 to 256, the listing's own limit (section 10); `PartyAIntent` stays 50. |
| The wording of every refusal | Section 3.5 |
| How intents are compared | Section 5.1: the built rule, trim and lower-case, inner spaces kept |

## 14. Tests that prove T12 done

Each HLS item has at least one test (GP, "When a task is closed", item 2). New test classes are named `NegotiationStart...` so that CI's PostgreSQL job can name them all with one term (plan, section 1).

### Each rule and its tests

| Item | Rule, in short | Tests |
|------|----------------|-------|
| E3.1 | The start takes the listing and the caller's own intent | T12-01, T12-16 |
| E3.1 | The owner is set as the other party, with the listing's intent | T12-01, T12-10, T12-14 |
| E3.1 | The listing must be there (404 kept) | T12-04 |
| E3.1 | Refused: the listing is not Active | T12-05 |
| E3.1 | Refused: the caller owns it | T12-06, T12-14 |
| E3.1 | Refused: the intents are not complementary, when the listing's intent is in the table | T12-08, T12-09 |
| E3.1 | Refused: the caller already has a live negotiation on it | T12-11, T12-12 |
| E3.1 | Refused: either party suspended | T24. The stand-in for the owner: T12-07. An inactive caller is refused at sign-in, as existing tests prove. |
| E3.1 | Refused: either party without a verified email | T20 |
| E3.1 | The fixed table; the 20 built pairs stay; nothing that works today changes | T12-08, T12-09, T12-21 |
| E3.1 | Rent in and lease in added as partners of rent out and lease out; exchange and swap pair with themselves | T12-08, T12-09 |
| E3.1 | A listing intent not in the table: the caller's own intent is taken, not refused for the intents | T12-10 |
| E3.1 | The caller's own intent: what it may be (any text; not checked for contact details or meaning in T12) | T12-03 |
| E3.1 | Two starts at once, and against the other writers of the listing | T12-12, T12-13, T12-14 |
| E3.1 | The owner's whole intent is stored (the widened column); the previous release still runs | T12-10, T12-18, T12-19 |
| E3.1 | Negotiations made by the old call are left as they are | T12-20 |
| E3.2 | The old call is retired at once; a request in the old form is refused with a message saying what to send | T12-02 |
| E3.2 | Every caller of the old body in the repository moves to the new one | T12-19, T12-21, T12-22 |
| E3.2 | A negotiation can only start from a listing | T12-02, T12-17 |
| E3, finish line (T12) | Started from a search result, without either side learning the other's ID in advance | T12-15, T12-16 |

### The call

1. **T12-01** A participant who is not the owner starts on an Active listing whose intent is `sell`, with `callerIntent` `buy`: 201, `Location` `/negotiations/{id}`, and every field of section 3.4, with party A the caller and party B the owner. The stored row matches section 3.6. The listing row's version and time of last change are unchanged.
2. **T12-02** The retired fields: `counterpartyParticipantId` set to the owner's ID, to a third participant's, to the caller's own and to `""`; `counterpartyIntent` alone; both together; the names written in other letter cases; each retired field set to a number, `true`, an object and an array (each reaches row 2, never a bare framework 400). Each: 400, row 2's message under each retired name present, and no negotiation stored. Each retired field set to JSON `null`: treated as left out, 201. Without sign-in: 401, not 400. With a missing listing: 400, not 404.
3. **T12-03** The body: a blank, an all-space and a missing `callerIntent`; one holding U+0000 inside, and one ending in U+0000 (not white space, so trimming keeps it); one of 51 characters after trimming: each 400 with its message, under `callerIntent`. One holding U+0007 or U+0085 inside: accepted, 201 (only U+0000 is refused). One of 50 characters with spaces around: accepted. On a listing whose intent is not in the table, `call 555 0100`, `me@example.test` and `trade-in` are each accepted, 201: T12 checks no characters beyond these rules (section 4.3). `endsAt` equal to and before `startsAt`: 400, row 6. A blank intent and a bad time together: one 400 with both. No database statement beyond sign-in is sent for rows 2 to 6, read through the test host's statement list. Nothing stored. Run on SQLite and on **PG** (the U+0000 case must not reach PostgreSQL).
4. **T12-04** No listing with the ID, the empty GUID, and a removed listing: 404 `Artifact not found`.
5. **T12-05** Paused, Held, Reserved and Completed listings (set in the database): 409, row 8, nothing stored. After a resume of the paused one: 201. (T10-18, with the buyer starting.)
6. **T12-06** The owner starts on their own Active listing, with the partner of its intent and with any other intent: 409, row 9, nothing stored. On their own Paused listing: 409, row 8, because the claim comes first.
7. **T12-07** The owner deactivated, and the owner removed by the operator: 409, and the body is byte-identical to row 8's on a paused listing. Nothing stored. After the owner is made active again: 201.

### The intent rule

8. **T12-08** The table, in the domain: exactly the 24 pairs of section 5.2, the 44 words, and the 46 ordered entries; `PartnersOf` gives each word's partners in the stated order and nothing for a word not in it; `AreComplementary` is true for exactly the 46 entries and false for, at least, `rent`/`rent in`, `lease`/`lease in`, `exchange`/`swap`, `rent`/`rent`, `buy`/`buy`, `lend`/`lend`; normal form applies (`" Rent Out "`, `"RENT IN"`); inner spaces are kept (`"rent  out"` is not in the table). `Negotiation.Create` accepts each of the 46 and refuses the non-pairs. Each of the 40 built ordered entries is still accepted (decision 84).
9. **T12-09** Over HTTP: for each of the 44 words as a listing's intent, each of its partners as `callerIntent`: 201, with both intents stored in normal form. For each word, one intent that is not a partner: 400, row 11, with the exact message (one or two partners). The listing's intent `"  Rent Out "` with `callerIntent` `" RENT IN "`: 201, stored `rent in` and `rent out`. The examples of section 5.5, each.
10. **T12-10** Listing intents not in the table: `barter`, `rent  out` (two spaces), `Exchange my bike for a laptop`, and one of exactly 256 characters. With `callerIntent` `sell`, `buy`, `barter` and a text of 50 characters: each 201. Party B's intent is the whole listing's intent in normal form, 256 characters stored and read back on SQLite and on **PG** (the widened column).

### Live negotiations

11. **T12-11** A second start by the same caller on the same listing: 409, row 12, carrying the first's ID. After the first is closed: 201. After the first's end time has passed (its row still Open): 201, and the first row is not changed by the start. A different participant on the same listing: 201. A negotiation seeded with the caller as party B on the listing (the old call's shape, owner not a party): 409 with its ID. A soft-deleted live negotiation, and a live negotiation of the caller on another listing: not counted. A live negotiation whose `startsAt` is in the future: counted. With two live ones seeded, the one created first is named.
12. **T12-12** Two starts by the same caller on one listing at once (**PG**): exactly one 201 and one 409 with the stored one's ID; one row. The second is seen waiting on the listing row while the first holds it, in the placements of the T10 race tests (`tests/Dealoware.Api.Tests/ListingRaceStartTests.cs`).
13. **T12-13** A start against the owner's edit that changes the intent from `sell` to `rent out`, with `callerIntent` `buy` (**PG**, both orders): start first, the negotiation holds `sell` and the edit succeeds; edit first, the start gets 400 row 11 naming `rent out`.
14. **T12-14** A start against the operator's move of the listing to the caller (**PG**, both orders): move first, 409 row 9; start first, the negotiation has the old owner as party B, the move then succeeds, and the negotiation is not changed by it (decision 81).

### Identity and doors

15. **T12-15** With marker values in every participant's display name and emails: the 201 answer and the body of every refusal of section 3.5 hold none of them, and no refusal holds the owner's ID. Row 10's body equals row 8's.
16. **T12-16** From search, as GP's Stage 1 exit test runs it: a second participant searches, takes the listing's ID from the result (which holds no owner), starts with the partner of the result's intent, and gets 201 with the owner as party B. Neither side was given the other's ID before the start.
17. **T12-17** The doorway's allowlist is exactly the seven tools of section 9, none of which starts a negotiation. The engine's endpoint list holds exactly one route that can make a negotiation, `POST /negotiations`, named `CreateNegotiation` (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:46-47`); the test pins the list of routes under `/negotiations` and `/assistant`, so that a new one is seen.

### Database, rehearsal and compatibility

18. **T12-18** On **PG** after the migrations, `PartyBIntent` is `character varying(256)` and `PartyAIntent` `character varying(50)`. The migration migrates down and up again on an empty table. The SQLite model shows no pending change. `BaselineSchema` is unchanged. The release migration check passes for the migration (`tests/Dealoware.Api.Tests/ReleaseMigrationRulesTests.cs`).
19. **T12-19** CI's upgrade rehearsal from the last release passes, through the fallback of section 11.4. One manual run of the rehearsal with `previous_ref` set to T12a's merge commit passes through the new body. T12b's verification record cites, from each run, the script's lines that say which body each start used (section 11.4, rule 7).
20. **T12-20** A negotiation inserted with the previous release's columns, made the old way with the owner not a party, still reads, takes an offer, a counter, an accept and a close, for its parties, as before.
21. **T12-21** Every existing test class passes. Existing tests change only by the rules of section 12, and none of their assertions is weakened. Each piece's verification record lists the changed tests by class, with the rule each follows. The Postman collections pass their hygiene test, and no request body in `postman/` names a retired field (a new check in `PostmanCollectionHygieneTests`).
22. **T12-22** The speed-proof tool's intent choice gives the answers of section 11.5, rule 3, for every intent of the data, from the engine's table; and a start that is not 201 stops the write step with an error naming the status. On a small made data set (the tool's existing **PG** test at 5,000 listings), the participant rows of section 11.5, rule 2, are written for the sampled owners, each active and with the owner's ID as its `Sub`.

## 15. Left to later tasks

The architecture step, [section 6](../architecture/2026-11-30__sa__architecture__t12-start-from-listing.md#6-points-recorded-for-later-tasks), records what T12 leaves for T13, T15, T16, T17, T18, T20, T22, T23, T24 and T60. Two bear on this specification's rules: T13 adds Paused to "live" in the one query of section 7.2, and T20 and T24 add their refusals to the ordered list of section 3.5, rows 9 to 12.
