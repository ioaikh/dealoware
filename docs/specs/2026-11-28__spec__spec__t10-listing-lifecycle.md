# T10 — Specification: listing lifecycle

| Field | Value |
|-------|-------|
| Task | T10 of the General Plan, version 8 (Stage 1) |
| Date | 2026-11-28 |
| Implements | High Level Specification, version 9, items **E1.1, E1.2, E1.3, E1.4, E1.7**, and **A6 for the listing-limit setting only** |
| Follows | The [T10 architecture step](../architecture/2026-11-28__sa__architecture__t10-listing-lifecycle.md): fits the General architecture, version 9, with no change |
| Followed by | The [T10 implementation plan](../plans/2026-11-28__devplan__plan__t10-listing-lifecycle.md) |
| Where it is kept | In the public engine repository, by General Plan rule 6. The private plan documents are cited by name, version and item or section number only. |

Short names: **HLS** is the High Level Specification, version 9. **GA** is the General architecture, version 9. Code is cited as `file:line` under `src/`.

## 1. Scope

### 1.1 What T10 builds

| HLS item | In short | Sections |
|----------|----------|----------|
| E1.1 | Status, kind, category and a US location in three parts (state, city, ZIP) on a listing | 3 |
| E1.4 | The six statuses, the allowed moves, and only Active listings in search | 4 |
| E1.2 | The owner's edit, the stale-edit refusal, the cancelling of open offers, and the version recorded on offers | 5 |
| E1.3 | Pause, resume and remove | 6 |
| E1.7 | A limit on how many listings one participant holds (a *Should* item) | 7 |
| A6, listing limit only | The setting and its per-participant override in the admin console, every change recorded | 8 |

HLS version 9 splits E1's finish line in two. T10's half is met when the owner's five calls (create, edit, pause, resume and remove) work. Section 14 lists the tests for each rule.

### 1.2 What T10 does not build

The [architecture step, section 5](../architecture/2026-11-28__sa__architecture__t10-listing-lifecycle.md#5-boundaries) lists each item left out and the task that builds it. In short: photos and the listing checks (T23), search filters and the index (T11), public reads (T39), starting from a listing (T12), Reserved, Completed and the Agreed state (T13), events (T17), key scopes (T20), the other A6 settings (T22).

## 2. Words used here

| Word | Meaning |
|------|---------|
| Listing | What the code calls an *artifact* (`src/Dealoware.Domain/Artifacts/Artifact.cs:3-7`). The routes keep the name `/artifacts`. |
| Owner | The participant who created the listing (`src/Dealoware.Domain/Artifacts/Artifact.cs:11-17`). |
| Status | Where a listing is in its life: Active, Paused, Held, Reserved, Completed or Removed. |
| Kind | `single` (one item, agreed once) or `repeatable` (can be agreed many times). |
| Open offer | An offer whose status is Open (`src/Dealoware.Domain/Negotiations/OfferStatus.cs:6-11`). |
| Material change | An edit that changes what the listing offers. The material fields are listed in section 5.4. |
| Version | The listing's existing concurrency number (`src/Dealoware.Domain/Artifacts/Artifact.cs:61-64`). After T10 it moves on every write to the listing row. |
| Content version | A new counter on the listing. It moves only on a material change. Each new offer records it. |
| Claim | An update inside a transaction that changes nothing and matches only while a row is still as expected. When it matches, it holds the row until the transaction ends. The admin code uses it (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:967-978`). |
| Transaction | A group of database writes that are stored together or not at all. |
| ETag and If-Match | HTTP headers. A read gives the listing's version in `ETag`. An edit sends it back in `If-Match`, to say which version it was prepared against. |
| Core owner | The one person who signs in to the admin console (the operator). |
| Soft delete | A removal that keeps the row and sets its `DeletedAt` time. Reads then treat the row as gone (`src/Dealoware.Domain/Artifacts/Artifact.cs:56-59`). |
| Concurrency check | A save that fails when the row's `Version` changed after it was read (`src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:63-65`). The column checked is the row's concurrency token. |
| Field policy, field class | The engine's one rulebook of who may read or write each field. A field class is one named group of fields in it (`src/Dealoware.Domain/FieldAcl/FieldPolicy.cs:23-46`). |
| Deadlock | Two transactions each waiting for a row the other holds. PostgreSQL ends one of them. |
| Serialization failure | PostgreSQL ending a transaction because it could not be run as if it were alone. The engine treats it like a deadlock. |
| Seed data | Rows that the migration writes when it creates a table. |
| Wrapped point | A step of a write (its transaction, a save or a commit) that a test wraps, so that a second request runs at exactly that moment. |

## 3. Status, kind, category and location (E1.1)

### 3.1 Rules

1. A new listing starts **Active**. (Held, for a doubtful listing, comes with the listing checks in T23.)
2. Kind defaults to **single**; the owner may ask for `repeatable`. In T10 the kind is stored and shown. It has an effect only from T13. From then on it decides what happens to the listing after a deal (HLS E3.6).
3. A new listing is in category **other** unless the request names another category.
4. The structured location is optional. The free-text `locations` list stays exactly as it is (`src/Dealoware.Domain/Artifacts/Artifact.cs:36-40`).

### 3.2 Kind

- Request field `kind`: `"single"` or `"repeatable"`. Read without regard to case. Left out or `null` means `single`.
- Response field `kind`: always lower case.
- Stored as an integer: single 0, repeatable 1.

### 3.3 Category

- The managed list is fixed in code: **goods, vehicles, property, services, rentals, other** (the categories of the Product requirements, version 10, LST-6).
- Request field `category`: one of these keys, read without regard to case. Left out or `null` means `other`.
- Response field `category`: always lower case.
- Adding a category is a code change, made through a task specification.
- The invite beta's category is still Ivan's to choose (GA §14, open point O9). If his choice is not one of these keys, a specification change adds it.

### 3.4 Location

Request and response field `location`: an object `{ "state": ..., "city": ..., "zip": ... }`, or `null`.

| Part | Rule | Stored as |
|------|------|-----------|
| `state` | A two-letter code of one of the 50 states or the District of Columbia (the list below). Read without regard to case. | Upper case, 2 characters |
| `city` | 1 to 100 characters after trimming spaces at both ends | Trimmed text |
| `zip` | Exactly 5 digits, `0` to `9` | 5 characters |

- `state` is required when `city` or `zip` is given. A state alone is allowed.
- An empty or all-space string counts as left out. An object with all three left out is the same as no location.
- The 51 codes: AL, AK, AZ, AR, CA, CO, CT, DE, DC, FL, GA, HI, ID, IL, IN, IA, KS, KY, LA, ME, MD, MA, MI, MN, MS, MO, MT, NE, NV, NH, NJ, NM, NY, NC, ND, OH, OK, OR, PA, RI, SC, SD, TN, TX, UT, VT, VA, WA, WV, WI, WY. Territories are not in the list.
- The three parts are plain columns, not JSON, so T11 can index and filter them.

### 3.5 Refusals

A refused create or edit is the create's existing 400 reply: a validation problem with an `errors` list (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:69-77`). The new messages:

| Case | Message |
|------|---------|
| Unknown kind | `Kind must be single or repeatable.` |
| Unknown category | `Category must be one of: goods, vehicles, property, services, rentals, other.` |
| State not in the list | `Location state must be the two-letter code of a US state or DC.` |
| City or ZIP without a state | `Location state is required when a city or ZIP is given.` |
| City too long | `Location city must be at most 100 characters.` |
| ZIP not 5 digits | `Location ZIP must be 5 digits.` |

## 4. Statuses and the moves between them (E1.4)

### 4.1 The six statuses

| Status | Kept as | Reachable in T10 |
|--------|---------|------------------|
| Active | Status column, value 0 | Yes: every new listing, and resume |
| Paused | Status column, value 1 | Yes: pause |
| Held | Status column, value 2 | No: entered by the listing checks (T23) |
| Reserved | Status column, value 3 | No: entered by a single-item accept (T13) |
| Completed | Status column, value 4 | No: entered by the owner after a deal (T13) |
| Removed | The existing soft-delete marker, `DeletedAt` (`src/Dealoware.Domain/Artifacts/Artifact.cs:56-59`) | Yes: remove |

- Removed is never written to the Status column. When a listing is removed, its Status column keeps the status it had, and `DeletedAt` is set. The domain reports the status as Removed whenever `DeletedAt` is set.
- Every query that already leaves out soft-deleted listings keeps doing so (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:27`, `:38`, `:49`, `:79`).

### 4.2 The move table

One table in the domain lists every allowed move. A domain method that asks for any other move returns false and changes nothing, like the negotiation's own moves (`src/Dealoware.Domain/Negotiations/Negotiation.cs:204-214`).

| From | To | Made by | Built in |
|------|----|---------|----------|
| Active | Paused | The owner (pause) | T10 |
| Paused | Active | The owner (resume) | T10 |
| Active | Held | The listing checks | T23 |
| Held | Active | The operator releases it | T23 |
| Held | Removed | The operator removes it | T23 |
| Active | Reserved | A single-item accept | T13 |
| Reserved | Completed | The owner, after the deal | T13 |
| Reserved | Active | The owner reopens it | T13 |
| Active, Paused, Held, Reserved, Completed | Removed | The owner (remove); later also the operator | T10 for the owner |

That is 12 allowed moves out of the 36 pairs of statuses. There is no move from a status to itself, and none out of Removed.

### 4.3 Search

Search returns only listings that are Active and not removed. The filter is added to the existing search query (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:78-79`). Nothing else about search changes in T10. The search answer's fields stay as they are (`src/Dealoware.Application/Artifacts/Mapping/ArtifactMapper.cs:87-118`).

## 5. The owner's edit (E1.2)

### 5.1 The call

`PUT /artifacts/{id}` replaces the listing's content.

- The body is the create body (section 9.2). The same validator checks it (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:16-92`).
- It is a full replace. A field left out takes its create default: no entities is refused as on create; no values, locations or time periods means none; kind `single`; category `other`; no structured location. A caller reads the listing, changes it and sends it back whole.
- The child rows (entities, properties, values, time periods) are replaced: the old rows are deleted and new ones are written. Their ids in the answer are new after each edit that changes something. Section 10.1 says what this means for the database check behind the restore test.
- The success answer is 200 with the listing (section 9.3) and its new `ETag`.

### 5.2 The stale-edit check

- `GET /artifacts/{id}`, `POST /artifacts`, and the edit, pause and resume answers carry `ETag: "<version>"`, for example `ETag: "3"`.
- `PUT` must carry `If-Match` with exactly one such value. A `W/` prefix (a "weak" ETag) is dropped, as the admin console allows.
- The owner's edit has its own reader of `If-Match`. It keeps the admin reader's rules for a missing and a malformed header (`src/Dealoware.Api/Admin/AdminEditToken.cs:106-121`), but not its shape. The admin shape is a version, a dash and 16 hex digits (`src/Dealoware.Api/Admin/AdminEditToken.cs:122-123`, `:175-176`), so the admin reader would refuse `"3"`. The owner's shape is 1 to 10 digits, read as a whole number with no sign. A number above 4,294,967,295, the largest version (`src/Dealoware.Domain/Artifacts/Artifact.cs:61-64`), is malformed.
- No `If-Match`: **428**. More than one value, `*`, or a value that is not a version number: **400**. A version that is not the listing's version now: **409**. In each case nothing is written. This is the admin edit's rule (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:33-40`).
- The version is enough for the owner's edit because every write that changes the listing row moves it (section 11, rule R1). Party actions on offers and negotiations never change the listing row: their claims set a column to itself (section 11.3).

### 5.3 Who may edit, and when

- Only the owner. Anyone else gets 404, as for a read (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:104-109`).
- The owner cannot be changed. The create body has no owner field (`src/Dealoware.Application/Artifacts/Dtos/CreateArtifactRequest.cs:10-41`), and an `ownerParticipantId` sent in the body is ignored.
- A listing can be edited while it is **Active, Paused or Held**. The edit does not change its status. A Held listing stays Held after an edit, so that only the operator can release it (A2, T23).
- **Reserved or Completed**: 409 with the reason in section 9.4. Nothing is written.
- Removed: 404, as for a read.

### 5.4 The material fields

| Field | Material | Why |
|-------|----------|-----|
| An entity's name | Yes | Named by E1.2 |
| An entity's description | Yes | Named by E1.2 |
| An entity's properties (name, type, value) | Yes | Named by E1.2 |
| An entity's facts | Yes | **An interpretation.** E1.2 does not name facts. But they describe what the listing offers, as properties do: the Product requirements, version 10, put facts beside the name, description and properties of what a listing is (LST-1), and LST-10 is about edits to that offered content. |
| Adding or removing an entity, a property, a fact or a value | Yes | The listing then offers something else |
| Intent | Yes | Named by E1.2 |
| A value's amount and currency | Yes | Named by E1.2. The "unit" of a value is its currency field in the code (`src/Dealoware.Domain/Artifacts/ArtifactValue.cs:3-16`). |
| Kind, category, the structured location, the free-text locations, the time periods | No | E1.2 does not name them |

### 5.5 How content is compared

The comparison must give the same answer whatever order the database returns rows in, and on both databases.

- **Entities and properties have no stored order.** A subject entity has no position field (`src/Dealoware.Domain/Artifacts/SubjectEntity.cs:8-24`). The reads load entities and properties with no ordering (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:22-39`), and the admin code already notes that the order is not fixed (`src/Dealoware.Api/Admin/AdminEditToken.cs:50`). So entities are compared as a multiset: both sides are sorted by a fixed key (name, then description, then the entity's sorted properties, then its facts), and the sorted lists are compared. An entity's properties are compared the same way, sorted by name, then type, then value. A multiset is a set that can hold the same item more than once, so two identical entities count as two.
- **Facts keep their order.** An entity's facts are one JSON list in one column, so their order is stored (`src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:93-101`). They are compared in order.
- **Text** is compared exactly, as stored.
- **Values** are compared as a set keyed by currency, because there is at most one value per currency (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:168-189`). Currencies compare upper-cased, as stored (`src/Dealoware.Domain/Artifacts/ArtifactValue.cs:20-28`).
- **Amounts** compare as numbers after rounding to 4 decimal places, half away from zero. The column keeps 4 decimal places (`src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:132-133`). PostgreSQL rounds 10.12345 to 10.1235 when it stores it; SQLite keeps every digit sent. Rounding both sides first gives one answer on both. So 100, 100.00 and 100.00001 are the same. Amounts with more than 4 decimal places are not refused, because the live engine accepts them today.
- **Fields that are not material** are compared the same way, so that an edit that changes nothing is seen as such (section 5.7): the free-text locations in order (one JSON list), the time periods as a multiset of start and end, and kind, category and the three location parts as values.
- So reordering entities, properties, values or time periods is not a change. Reordering an entity's facts is a material change. Reordering the free-text locations is a change, but not a material one. When in doubt, the rule cancels: an offer must match what the listing says.

### 5.6 What a material edit does

In the edit's one transaction:

1. The content version goes up by 1.
2. Every Open offer in every negotiation on the listing becomes **Cancelled**. Each one's version goes up by 1 and its time of last change is set. Nothing else on the offer changes: amount, currency, terms, sender, receiver and sent time stay byte for byte.
3. Offers in any other status are not touched. An accepted offer stays Accepted.
4. The negotiations stay as they are. The parties can place new offers, which record the new content version.

E1.2 also asks that the parties affected hear of it. In T10, each party sees the offer as Cancelled when it reads the negotiation or the offer. The event for open offers that a listing change cancels is in E7.1 since HLS version 9, and is built in T17.

### 5.7 What every edit does

- The listing's version goes up by 1 and its time of last change is set (`src/Dealoware.Domain/Artifacts/Artifact.cs:108-115`). An admin edit page open on the listing then goes stale, because the admin token covers both (`src/Dealoware.Api/Admin/AdminEditToken.cs:46-59`).
- An edit that changes nothing writes nothing. It answers 200 with the listing as it is, its version unchanged.
- An edit that changes only fields that are not material moves the version but not the content version, and touches no offer.

### 5.8 Each offer records the content version

- A new column, `Offers.ArtifactVersion`, holds the listing's content version that the offer was made against. The name follows E1.2, which asks each offer to note the listing's version. What the column holds is the content version.
- **An interpretation.** E1.2 asks for the listing's version on each offer. The content version is used, because it changes exactly when E1.2's cancel rule applies. A pause, a resume or an edit of fields that are not material does not make an offer look stale.
- The content version counts the owner's material edits only. The operator's correction of a name or a description does not move it (section 5.10).
- Placing an offer and countering set it (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:213`; `src/Dealoware.Api/Endpoints/OfferEndpoints.cs:288`), from the value they claim on the listing row (section 11).
- It is `null` for offers made before T10, and for offers made by the previous release during a rollback. A material edit cancels those like any other Open offer.
- It is not shown in the offer's answers in T10. T17 decides where it is shown, with the deal's copy of the listing (E4.4).

### 5.9 The validator lined up with the database

The edit reuses the create validator, so the validator must refuse what the database cannot hold. Today three inputs pass the validator but do not fit their column, and on PostgreSQL the save fails with a server error instead of a 400:

| Field | Validator today | Column | T10's rule | New message |
|-------|-----------------|--------|------------|-------------|
| Intent | up to 4,096 characters (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:13`, `:42`) | 256 (`src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:25-27`) | at most 256 | `Intent exceeds maximum length of 256 characters.` |
| A value's currency | no length check (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:176-187`) | 16 (`src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:135-137`) | at most 16 | `Values[i]: Currency exceeds maximum length of 16 characters.` |
| A value's amount | no range check | precision 18, scale 4 (`src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:132-133`): the size must stay below 10^14 | size below 100,000,000,000,000 after rounding to 4 decimal places (section 5.5) | `Values[i]: Amount must be smaller than 100,000,000,000,000 in size.` |

This is part of the edit work, because the edit call reuses the validator. Inputs refused by the new rules already fail on PostgreSQL, so nothing that works on the live engine stops working. On SQLite, which does not enforce lengths, such inputs used to be stored and are now refused.

### 5.10 The operator's edit is not the owner's edit

**An interpretation, which Ivan is asked to confirm** (architecture step, section 8.2, question 2). His answer is needed before the T10 release; until then T10b is built and merged on this recommended answer, which keeps what T05 built. The rule that a change cancels open offers covers the owner's edit, which is what E1.2 is about (Product requirements, version 10, LST-10). The admin console's edit of a listing's name, description or owner stays as T05 built it (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:247-410`):

- it does not cancel offers;
- it does not move the content version, because the admin path only moves the version and the time of last change (`src/Dealoware.Domain/Artifacts/Artifact.cs:108-115`, called at `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:360-372`);
- its changes are already in the audit log, with the value before and after.

So offers made before and after an operator's correction can carry the same content version. A note for T17: the deal's copy of the listing (E4.4) is taken from the listing as it stands at the accept, and does not rely on the content version alone.

Moving the content version on an operator's correction, without cancelling offers, was considered and left out. It would leave Open offers with an older content version than the listing, which breaks rule R5 (section 11.2) and test T10-37.

### 5.11 The check again on edit

E1.2 asks for the listing checks again on every edit. Those checks are E1.6, which already says they run on create and on edit, and they are built in T23. T10 leaves one path that create and edit share: the same validator and the same mapping from request to listing. T23 adds its check there, once, for both. T10 writes no placeholder code for it.

## 6. Pause, resume and remove (E1.3)

### 6.1 Pause

`POST /artifacts/{id}/pause`, no body.

- Only the owner (others 404). Only from Active.
- Result: status Paused, version up by 1, time of last change set. Answer 200 with the listing and its `ETag`.
- From any other status: 409 with the reason in section 9.4.
- While paused, it is left out of search and refuses new negotiations (sections 4.3 and 6.4).

### 6.2 Resume

`POST /artifacts/{id}/resume`, no body.

- Only the owner. Only from Paused, and always back to Active.
- Answer 200 with the listing and its `ETag`. From any other status: 409.
- A resume is never refused by the listing limit (section 7.3).

### 6.3 Remove

`DELETE /artifacts/{id}`, no body.

- Only the owner (others 404). From any status. A second removal is 404.
- In one transaction:
  1. The listing gets `DeletedAt`, its version goes up by 1, its time of last change is set (`src/Dealoware.Domain/Artifacts/Artifact.cs:117-133`).
  2. Every negotiation on the listing that is still Open is ended. One whose end time has passed becomes Expired, as reading it would make it (`src/Dealoware.Domain/Negotiations/Negotiation.cs:180-198`). The others become Closed. Each one's version goes up by 1 and its time of last change is set.
  3. Every Open offer in those negotiations becomes Cancelled, as closing a negotiation does (`src/Dealoware.Domain/Negotiations/Negotiation.cs:200-214`). Each one's version goes up by 1 and its time of last change is set.
  4. Negotiations that were already Closed or Expired, and offers in any status but Open, are not touched.
- Answer **204**, no body. After it, the owner's read and list, and search, behave as for any soft-deleted listing: not found (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:27`, `:38`, `:49`, `:79`).
- The parties see their negotiation as Closed or Expired, and their open offers as Cancelled, when they read them. The event for a removed listing is T17's.

### 6.4 No new negotiation unless the listing is Active

The existing start call, `POST /negotiations`, checks today only that the listing exists and is not removed (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:106-108`). T10 adds: the listing must be **Active**. Otherwise 409 with the reason in section 9.4, and no negotiation is stored. A removed listing stays 404, as today. T12 keeps this rule when it builds the start from a listing.

### 6.5 Negotiations already open on a paused listing go on

Placing an offer, countering, declining, accepting and closing all work on a Paused listing exactly as on an Active one. T10 adds no status check to those calls.

### 6.6 What pause and resume do not change

They do not change the content version, any offer or any negotiation.

## 7. The listing limit (E1.7)

### 7.1 What is counted

The owner's listings that are **not Completed and not removed**: Active, Paused, Held and Reserved all count.

This is an interpretation. E1.7 limits active listings. Read as only the status named Active, a paused listing would free a place and resuming it would break the limit. So the count is every listing still in play.

### 7.2 The limit that applies

The participant's override if it is set, otherwise the setting (section 8.2). The setting is 100 by default.

### 7.3 When it is checked

On create only. A resume, an edit, and later an operator's release or an owner's reopen are never refused by it.

### 7.4 The refusal

Create at or over the limit: **409**, nothing stored, with the reason in section 9.4. The reason names the limit in force.

### 7.5 A lowered limit

Lowering the setting or an override below what a participant already holds removes nothing. That participant cannot create a listing until the count is below the limit.

The same holds when the operator hands a listing to another participant in the admin console (`src/Dealoware.Domain/Artifacts/Artifact.cs:102-106`, called at `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:365`). That can put the new owner over the limit. It is allowed, because the limit is checked on create only (section 7.3), and the console's edit does not claim the participant row.

### 7.6 Two creates at once

The create's transaction first claims the owner's participant row, then counts, then stores. Two creates by one owner therefore run one after the other, and the second one counts the first (section 11).

## 8. The setting and the override in the admin console (A6, listing limit only)

### 8.1 The engine settings table

A new table, `EngineSettings`, one row per setting:

| Column | Meaning |
|--------|---------|
| `Id` | A fixed Guid per setting, written in the code, so its audit rows point at one record (the audit row's record id is a Guid: `src/Dealoware.Infrastructure/Persistence/BaselineSchema.cs:181`) |
| `Key` | The setting's name, unique, up to 64 characters |
| `Value` | The value as text, up to 256 characters, read by the code for that key |
| `Version` | Concurrency number, as on the other records |
| `UpdatedAt` | Time of last change, or none |

- It is listed in `DatabaseTableGrants.MayChange` (`src/Dealoware.Infrastructure/Persistence/DatabaseTableGrants.cs:26-59`). The migrate step refuses a database with a table in neither list (`src/Dealoware.Infrastructure/Persistence/DatabaseTableGrants.cs:7-10`).
- T22 adds its three settings as more rows of this table. It only adds rows.

### 8.2 The listing-limit row

- Key `listing-limit`. Value a whole number from **1 to 10,000**. Default **100**.
- The row is part of the model's seed data, so a migrated database and a test database both have it.
- The seeded value never changes in the model after this migration. If it did, a later migration would write the new seed over the operator's value. A different default is a code change to the fallback below, not to the seed.
- If the row is ever missing, the engine uses 100.

### 8.3 The settings screen

| What | Route |
|------|-------|
| The page, screen **S-E1** "Engine settings" (new in this specification), in the console's nav | `GET /admin/settings/engine` |
| Read the setting, with its edit token in `ETag` | `GET /admin/api/settings/engine/listing-limit` |
| Change it | `PATCH /admin/api/settings/engine/listing-limit`, body `{ "value": 150 }`, with `If-Match` |

- Behind the signed-in session, the Origin gate and the anti-forgery token, like every admin route.
- The admin edit's replies (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:33-40`): 200 with the setting and its new `ETag`; 428 without `If-Match`; 409 when stale; 400 with a `fields` map when the value breaks the rule. Message: `The listing limit must be a whole number from 1 to 10,000.`
- The edit token names the row, its version, its time of last change and its value, in the form the admin console already uses (`src/Dealoware.Api/Admin/AdminEditToken.cs:27-30`).
- The write claims the row (as `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:974-978` does), moves its version, and adds one `entity_edit` audit row in the same transaction (`src/Dealoware.Infrastructure/Admin/AdminAuditUnitOfWork.cs:28-55`). The audit row's record type is `EngineSetting`, its id the row's id, and its before and after hold the value and the version.
- The audit viewer offers `EngineSetting` as a record type, linked to the settings page (`src/Dealoware.Api/Admin/AdminAuditPages.cs:193-201`).

### 8.4 The per-participant override

- A new nullable column, `Participants.ListingLimitOverride`. `null` means the setting applies.
- Edited through the existing participant edit, `PATCH /admin/api/participants/{id}`, as a new key `listingLimitOverride` (beside `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:108-112`). The value is `null` or a whole number from **1 to 10,000**. A stop for one participant is suspension (E6.7, T24), so 0 is refused. Message: `Leave empty to use the listing limit setting, or give a whole number from 1 to 10,000.`
- The participant's claim and edit token are not changed. Only an admin write changes the override, and every admin write moves the participant's `Version`, which the token and the claim already check (`src/Dealoware.Api/Admin/AdminEditToken.cs:37-44`; `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:223`, `:233-241`). So a change between read and write is still a 409, and an edit page left open across the release keeps working.
- It is shown on the participant's detail read and on the participant edit page (screen S-B6). It is not in the participant list rows. It is never in the engine's own answers to participants.
- Each change has its `entity_edit` audit row, as the participant's other fields do.

### 8.5 Two new field classes

| Field class | Core owner | Every other caller |
|-------------|------------|--------------------|
| `EngineSettingValue` | read, list, write | denied |
| `ParticipantListingLimit` | read, list, write | denied |

Both are registered in the one field policy (`src/Dealoware.Domain/FieldAcl/FieldPolicy.cs:23-46`) and given Core owner rules (`src/Dealoware.Domain/FieldAcl/FieldPolicy.cs:80-127`). Every other caller is denied, as for any class without a rule for them (`src/Dealoware.Domain/FieldAcl/FieldPolicy.cs:147-162`).

### 8.6 What the console does not gain

No item of T10 asks the console to show a listing's status, kind, category or location, so it does not. An owner-removed listing shows in the console as deleted, through the existing "show deleted" lists.

## 9. API contract

### 9.1 Calls

| Call | Route | Success | Refusals |
|------|-------|---------|----------|
| Create | `POST /artifacts` | 201, the listing, `ETag` | 400, 401, **409 at the limit** |
| Read | `GET /artifacts/{id}` | 200, the listing, `ETag` | 401, 404 |
| List own | `GET /artifacts` | 200, the listings | 401 |
| **Edit** | `PUT /artifacts/{id}` | 200, the listing, `ETag` | 400, 401, 404, 409 (stale, or Reserved or Completed), 428 |
| **Pause** | `POST /artifacts/{id}/pause` | 200, the listing, `ETag` | 401, 404, 409 |
| **Resume** | `POST /artifacts/{id}/resume` | 200, the listing, `ETag` | 401, 404, 409 |
| **Remove** | `DELETE /artifacts/{id}` | 204 | 401, 404, 409 (the listing changed during the removal; retry) |
| Search | `GET /search/artifacts` | 200, Active listings only | as today |
| Start a negotiation | `POST /negotiations` | 201, as today | as today, plus **409 when the listing is not Active** |
| Place an offer | `POST /negotiations/{id}/offers` | 201, as today | as today, plus **409 when the listing changed during the request** |
| Counter | `POST /offers/{id}/counter` | 201, as today | as today, plus **409 when the listing changed during the request** |

The 409 and 428 answers use the engine's `{ "error": "..." }` shape (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:198-202`). A claim that matches nothing returns a count of 0; it does not throw. Section 11.3 says how each write turns that into its answer. The 400 answers of create and edit use the create's validation shape (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:69-77`).

### 9.2 Request fields added to create and edit

All optional. Every existing field keeps its name, type and rule, apart from the three length and size rules in section 5.9.

| Field | Type | Left out |
|-------|------|----------|
| `kind` | `"single"` or `"repeatable"` | `single` |
| `category` | one of the six keys | `other` |
| `location` | `{ "state", "city", "zip" }`, each a string or `null` | no location |

### 9.3 Response fields added to the listing

Added to the listing answer (`src/Dealoware.Application/Artifacts/Dtos/ArtifactResponse.cs:8-33`). Nothing is removed or renamed.

| Field | Type | Values |
|-------|------|--------|
| `version` | number | The listing's version |
| `contentVersion` | number | The content version |
| `status` | string | `Active`, `Paused`, `Held`, `Reserved` or `Completed`, written like the negotiation and offer statuses (`src/Dealoware.Application/Negotiations/Mapping/NegotiationMapper.cs:24`). `Removed` is not returned in T10, because a removed listing is not found. |
| `kind` | string | `single` or `repeatable` |
| `category` | string | one of the six keys |
| `location` | object or `null` | `{ "state": "TX", "city": "Austin", "zip": "78701" }`; `city` and `zip` may be `null` |

### 9.4 Reasons

| Case | Code | `error` |
|------|------|---------|
| Edit without `If-Match` | 428 | `Send If-Match with the listing's version from your last read.` |
| Edit with a malformed `If-Match` | 400 | `If-Match must be one version, as the ETag gave it.` |
| Edit with an old version; a place or counter that lost to a listing change | 409 | `The record was changed by another request. Read it again and retry.` (the engine's existing message, `src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:34`) |
| Edit of a Reserved or Completed listing | 409 | `This listing is <status> and cannot be edited.` |
| Pause when not Active | 409 | `Only an Active listing can be paused. This listing is <status>.` |
| Resume when not Paused | 409 | `Only a Paused listing can be resumed. This listing is <status>.` |
| Start a negotiation on a listing that is not Active | 409 | `This listing is not taking new negotiations.` |
| Create at the limit | 409 | `You have reached your limit of <n> listings. Listings that are not completed or removed count toward it. Remove one to add another.` |

## 10. Database changes

| Table | Column | Type | Null | Default | Piece |
|-------|--------|------|------|---------|-------|
| Artifacts | `Status` | integer | no | 0 (Active) | T10a |
| Artifacts | `Kind` | integer | no | 0 (single) | T10a |
| Artifacts | `Category` | text, up to 32 | no | `'other'` | T10a |
| Artifacts | `LocationState` | text, 2 | yes | none | T10a |
| Artifacts | `LocationCity` | text, up to 100 | yes | none | T10a |
| Artifacts | `LocationZip` | text, 5 | yes | none | T10a |
| Artifacts | `ContentVersion` | the type of `Version` | no | 0 | T10b |
| Offers | `ArtifactVersion` | the type of `Version` | yes | none | T10b |
| Participants | `ListingLimitOverride` | integer | yes | none | T10d |
| EngineSettings (new) | the five columns of section 8.1; unique index on `Key`; one seeded row | | | | T10d |

Rules for every migration:

1. **Additions only.** No drop, rename, type change or narrowing. No check constraint, unique index or foreign key on a table the previous release writes. The release migration check enforces this (its rules are listed at `tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:11-36`).
2. **A database default on every new column that cannot be null**, so the previous release's inserts, which do not name the new columns, still work. The defaults are set in the model, so the database has them. They follow the pattern of `src/Dealoware.Infrastructure/Persistence/Migrations/20261006000100_AddAdminTablesAndSoftDelete.cs:34-38`.
3. **One code path for both providers**, so the same migration runs on SQLite (tests) and PostgreSQL (production), as the existing migrations do (`src/Dealoware.Infrastructure/Persistence/Migrations/20261126000600_AdminDeleteConfirmTokens.cs:11-14`).
4. **`BaselineSchema` is frozen and is not edited** (`src/Dealoware.Infrastructure/Persistence/BaselineSchema.cs:43-47`). New tables are incremental after the stamp (`src/Dealoware.Infrastructure/Persistence/DealowareDbContext.cs:70-74`).
5. The SQLite model must show no pending changes (`src/Dealoware.Infrastructure/Persistence/DealowareDbContext.cs:107-114`).
6. Existing rows become Active, single item, category `other`, no structured location, content version 0. Existing offers get a `null` `ArtifactVersion`.

### 10.1 The lists that must follow the schema

Some engine code keeps a list of every table, or makes an assumption about how rows change. T10 keeps each one true.

| List or assumption | Where | T10's change | Piece | What enforces it |
|--------------------|-------|--------------|-------|------------------|
| Each table and its creation column | `src/Dealoware.Infrastructure/Persistence/DatabaseCheck.cs:44-78` | `EngineSettings` with no creation column (`null`) | T10d | `DatabaseCheckCommandTests` (every model table listed). Its pinned list of tables that cannot be cut by time gains `EngineSettings`. |
| Each table's change-time columns | `DatabaseCheck.cs:86-109` | `EngineSettings` with `UpdatedAt` | T10d | `DatabaseCheckCommandTests` (each `UpdatedAt` and `DeletedAt` column listed) |
| The tables the engine deletes rows from | `DatabaseCheck.cs:117-126` | `SubjectEntities`, `EntityProperties`, `ArtifactValues` and `TimePeriods` | T10b | `DatabaseCheckCommandTests`, which scans the source for deletes and their cascades |
| A listing's content rows are written only when it is created | the comment at `DatabaseCheck.cs:129-135`, and the count at `:269`, `:276` | The owner's edit breaks it. See below. | T10b | A new test in `DatabaseCheckPostgresTests` (T10-44) |
| Each SQLite time column | `src/Dealoware.Infrastructure/Persistence/SqliteDateTimeOffsetRewrite.cs:23-89` | `("EngineSettings", "UpdatedAt")`, in its sorted place | T10d | `TD_ADM_066_SqliteRewrite_ColumnsMatchModel` |
| The tables each database login may change | `src/Dealoware.Infrastructure/Persistence/DatabaseTableGrants.cs:26-59` | `EngineSettings` | T10d | The grants test and the PostgreSQL logins test (T10-42) |

**The content rows and the restore test.** The restore test compares the live database with a copy restored to an earlier moment, the cutoff. Today a listing's content rows (entities, properties, values, time periods) are counted through the listing's creation time only (`DatabaseCheck.cs:269`, `:276`). After T10, an owner's edit made after the cutoff deletes those rows and writes new ones. The live count could then be higher or lower than the copy's, and the restore test would report a mismatch that is not real. T10b changes three things:

1. The edit deletes the old rows with an explicit delete on their tables in the repository (`SubjectEntities`, `ArtifactValues`, `TimePeriods`; `EntityProperties` go with their entity by cascade, `src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:88-91`). The source scan then finds the deletes, and the four tables are added to the delete list.
2. The check counts a content row only while its listing has not changed since the cutoff: each of the listing's change times is empty or at or before the cutoff. The known-record query already uses this filter (`DatabaseCheck.cs:285`). An edit after the cutoff can then only lower the live count. The restore test already allows a lower live count for a table on the delete list (`DatabaseCheck.cs:111-116`).
3. The comment at `DatabaseCheck.cs:129-135` is corrected.

The check's output keeps its shape: the restore test, kept in the private infrastructure repository, reads it. The cost is a weaker count for these four tables: a listing paused, edited or removed after the cutoff drops out of the count on the live side. The cost is small, because the check runs on the live database only minutes after the cutoff (`DatabaseCheck.cs:14-15`), so few listings change in between. Their known records are still compared.

One existing test changes its expectation: `DbCheck_TheArtifactsChildren_AreCutThroughTheirArtifact` (`tests/Dealoware.Api.Tests/DatabaseCheckPostgresTests.cs`) edits a listing on the live side after the cutoff and today expects its content rows to be counted there. After T10b they are not counted on the live side (0, not 1), and the copy still counts them.

Two other ways were weighed and left out. Keeping the count as it is would let the live count rise above the copy's when an edit adds an entity, which the restore test does not allow. A creation time on each content row would keep the count exact, but it adds a column to four tables for the sake of one check.

## 11. Race safety

Two requests can land at the same moment: an edit and an accept, a removal and a counter, a pause and a start. These rules decide every such case. They are designed in, not added later.

### 11.1 Why the existing version numbers are not enough

A negotiation's and an offer's version do not move when a party accepts, declines, counters or closes (`src/Dealoware.Domain/Negotiations/Offer.cs:135-187`; `src/Dealoware.Domain/Negotiations/Negotiation.cs:204-214`). The admin code says so, and uses claims instead (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:47-56`). A T10 write that cancelled offers it had loaded earlier could therefore save Cancelled over an Accepted offer. And placing an offer or countering never reads the listing row (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:174-233`; `src/Dealoware.Api/Endpoints/OfferEndpoints.cs:239-312`), so an offer made against the old content could survive an edit.

### 11.2 The rules

| # | Rule |
|---|------|
| R1 | **Every write that changes a listing row moves its version and its time of last change:** edit, pause, resume, removal, and the admin edit and delete that already do (`src/Dealoware.Domain/Artifacts/Artifact.cs:108-133`). This keeps the owner's `If-Match` and the admin edit token sound. |
| R2 | **The listing row is the lock point.** A write that depends on the listing's state takes the listing row first, as the first statement of its transaction, with a claim (table 11.3). |
| R3 | **Cancels and closes are conditional updates** that change only rows still Open. They are never written through a copy of the row loaded earlier. An accepted offer therefore cannot be overwritten. |
| R4 | **Each row a cancel or close changes gets its version moved.** A party action that loaded that row earlier then fails its save on the row's concurrency check (`src/Dealoware.Infrastructure/Persistence/OfferEntityConfiguration.cs:49-51`; `src/Dealoware.Infrastructure/Persistence/NegotiationEntityConfiguration.cs:55-57`). The engine answers 409 and stores nothing of it (`src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:51-61`). |
| R5 | **An offer records the content version it claimed.** So when a material edit has committed, every Open offer on the listing carries the new content version, or was cancelled by the edit. |
| R6 | **One order for every writer:** the listing, then negotiations, then offers, as the admin delete does (`src/Dealoware.Api/Admin/AdminDeleteEndpoints.cs:52-59`). If PostgreSQL still finds a deadlock, it ends one transaction, and the engine answers 409 (`src/Dealoware.Infrastructure/Persistence/DatabaseErrors.cs:43-64`). |

### 11.3 Who claims the listing row, and on what

| Write | Claim matches only while the listing is | When the claim matches nothing |
|-------|------------------------------------------|--------------------------------|
| Owner's edit | the owner's, not removed, at the `If-Match` version, and in an editable status | Read again: 404 if gone, 409 otherwise |
| Owner's removal | the owner's, not removed, at the version just read | 409; the owner retries |
| Pause, resume | (one row only) the listing's own concurrency check on its version | 409 |
| Start a negotiation | not removed, and Active | Read again: 404 if removed, 409 otherwise |
| Place an offer, counter | not removed, at the content version just read | 409 |
| Create (limit) | the owner's participant row is claimed instead, while it is active and not deleted | 401, nothing stored. Sign-in checked the participant (`src/Dealoware.Api/Auth/AuthHelper.cs:89-93`, `:110-111`), but an admin soft delete or deactivation can land between sign-in and the claim. |

The claim is an update that sets a column to itself, as the admin code does (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:384-391`). It changes no value, so the admin edit's own claim on the same row still matches after it.

A claim that matches nothing returns 0; it does not throw. The engine's 409 middleware answers only a `DbUpdateConcurrencyException` or a PostgreSQL collision (`src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:51-61`). So:

- **Place an offer, counter, removal.** A failed claim throws `DbUpdateConcurrencyException` inside the engine's transaction. The transaction rolls back, and the middleware answers 409 with its message (`src/Dealoware.Api/Endpoints/EngineWriteConflictMiddleware.cs:34`).
- **Edit, start.** The endpoint rolls back, reads the listing again and answers 404 or 409 itself, as the table says.
- **Pause, resume.** The listing's own concurrency check fails the save with `DbUpdateConcurrencyException`, and the middleware answers 409.
- **Create.** The endpoint rolls back and answers 401.

### 11.4 How it works on each database

**PostgreSQL** (production). The engine uses PostgreSQL's default isolation, read committed; it sets no other (`src/Dealoware.Infrastructure/Admin/AdminAuditUnitOfWork.cs:38` opens a plain transaction, and so will T10's). Three properties of that default are what the rules rely on:

1. A claim, like any update, locks the row until its transaction ends.
2. A second claim or update of that row waits. When the first transaction commits, the waiting statement checks its conditions again against the row as committed. If they no longer hold, it matches nothing.
3. Each statement sees everything committed before it starts. A cancel that runs after the edit's claim therefore sees every offer whose writer held the claim before.

**SQLite** (tests and local runs). The test store runs whole write transactions one at a time, so two writes never overlap (`tests/Dealoware.Api.Tests/PostgresOnlyFactAttribute.cs:3-10`). The claims still run, so SQLite tests the same code. A claim made after another write has committed sees its result. The overlap tests run only on PostgreSQL.

### 11.5 What each race ends in

| Race | Which goes first | Result |
|------|------------------|--------|
| Material edit and placing an offer, or countering | The offer write | The edit waits. Its cancel then sees the new offer and cancels it. |
| | The edit | The offer write waits, then its claim fails: 409, nothing stored. A retry records the new content version. A counter that lost leaves the original offer Cancelled, not Superseded. |
| Material edit and accept | The accept (it holds the offer row) | The edit's cancel waits, then skips the offer: Accepted stands. Other open offers are cancelled. |
| | The edit | The accept's save fails (R4): 409. The offer stays Cancelled. No contact grant is stored. |
| Removal and placing an offer, counter or accept | Either | As for the edit, and the negotiation ends Closed or Expired. No Open offer and no Open negotiation remain on a removed listing. |
| Removal and starting a negotiation | The start | The removal waits, then closes the new negotiation. |
| | The removal | The start waits, then 404. |
| Pause and starting a negotiation | The start | The pause waits, then succeeds. The negotiation stays open and goes on (section 6.5). |
| | The pause | The start waits, then 409. |
| Two owner writes, or an owner write and an admin edit, on one listing | Either | One succeeds. The other gets 409 and writes nothing. |
| Two creates by one owner at one below the limit | Either | The second waits on the participant row, counts the first, and gets 409. |
| A party's read of a negotiation past its end time, which expires it as it reads (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:163-168`), against a removal or a material edit | The T10 write | The read's save fails its concurrency check (R4) and the read answers 409, as it already can against an admin write. Reading again shows the result. |
| | The read | The T10 write's conditional updates wait, then skip the rows that are no longer Open. |

An accept that committed before a removal stands. In T10 its negotiation is still Open, because the Agreed state comes with T13, so the removal closes it. T13 settles this case (architecture step, section 6).

## 12. Details the HLS leaves to this task (HLS §6)

| Point HLS §6 leaves open | T10's answer |
|--------------------------|--------------|
| Field and call names | Sections 3, 6 and 9. Routes keep `/artifacts`. |
| Size of the listing limit | 100 by default; a setting from 1 to 10,000; an override from 1 to 10,000, or none (sections 7 and 8) |
| The category list | goods, vehicles, property, services, rentals, other; `other` by default (section 3.3) |
| What a signed-out reader sees of a Paused, Reserved or Removed listing | **Nothing changes in T10.** There is no signed-out read: a listing read is the owner's only (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:104-109`), and search needs a signed-in caller (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:60-66`). Another participant sees a listing only in search, and search shows only Active listings. The owner sees their own Paused listing with its status. A Removed listing is not found, for the owner too. Public reads are T39's (E2.2). |
| Wording of each refusal | The reasons in sections 3.5, 5.9, 8.3, 8.4 and 9.4 |

## 13. Compatibility

### 13.1 API callers

- Every new request field is optional. A request of the previous release is accepted and gets the defaults.
- Every new response field is added. None is removed, renamed or given a new type. The `ETag` header is new.
- What a caller of the previous release can newly meet:
  - search leaves out paused listings (none exist before T10);
  - a start on a listing whose status is not Active is 409 (only after a pause);
  - placing an offer or countering can be 409 when the listing changed during the request (retry);
  - after an owner's removal or a material edit, a party's accept, decline, close, or read that expires a negotiation can be 409 when it had read a negotiation or an offer that the removal or edit then changed (rule R4; read again and retry);
  - an intent over 256 characters, a currency over 16 characters, or an amount too large is 400 (section 5.9);
  - the 101st listing is refused (section 7).
- Until T20 adds key scopes, any key of the owner can call edit, pause, resume and remove, because a key carries only its owner (`src/Dealoware.Api/Auth/AuthHelper.cs:98-114`). T20 must deny them to an assistant key (GA §5, who can act).

### 13.2 The previous release

The previous release (the last `release-*` tag; release-7 on the date of this specification) must keep working on the new schema, because a rollback redeploys it and the schema is not rolled back (General Plan, "When a task is closed", item 4; GA §12).

- Its inserts do not name the new columns. The database defaults fill them (section 10, rule 2).
- Its reads do not select the new columns.
- Its offers get a `null` `ArtifactVersion`, which section 5.8 allows.
- While it runs, the T10 rules are not applied: search shows paused listings, they take new negotiations, and the limit is not checked. No data is lost, and rolling forward again restores the rules.
- Releasing T10 to production needs Ivan's OK, as a separate step after the pieces merge (implementation plan, section 7).

## 14. Tests that prove T10 done

Each HLS item has at least one test (General Plan, "When a task is closed", item 2). Tests run on SQLite in the main CI job. Tests marked **PG** run in CI's PostgreSQL job, which must name their classes. **Rehearsal** is CI's upgrade rehearsal from the last release.

### Each rule and its tests

Each rule of T10's items, in short, and the tests that prove it. Two rules are built by later tasks; they are named here so that nothing is missed.

| Item | Rule, in short | Tests |
|------|----------------|-------|
| E1.1 | Status, kind, category and the three-part US location, with the free-text locations kept | T10-01, T10-02, T10-03, T10-07 |
| E1.1 | Single item is the default kind | T10-01, T10-02 |
| E1.1 | The kind decides what happens after a deal | T13 (E3.6). T10 stores and returns the kind: T10-02 |
| E1.2 | The owner's edit call | T10-08, T10-11 |
| E1.2 | The owner field is the only one that cannot change | T10-08, T10-10 |
| E1.2 | An edit against an old version is refused | T10-09, T10-35 |
| E1.2 | The listing checks run again on edit | T23 (E1.6). T10 leaves one shared path for create and edit (section 5.11) |
| E1.2 | Changing the material fields (section 5.4) cancels the offers still open | T10-12, T10-13, T10-29, T10-30, T10-31 |
| E1.2 | The parties hear of the cancellation | T17 (E7.1). In T10 both parties read the offers as Cancelled: T10-12 |
| E1.2 | Each offer notes the content version it answered | T10-14, T10-37 |
| E1.2 | No edit while Reserved or Completed | T10-11 |
| E1.3 | The owner's pause, resume and remove calls | T10-17, T10-20, T10-22 |
| E1.3 | Paused listings are out of search | T10-06 |
| E1.3 | No new negotiation on a paused listing | T10-18, T10-33 |
| E1.3 | Open negotiations on a paused listing go on | T10-19 |
| E1.3 | Removal ends each open negotiation and cancels the offers still open in it | T10-20, T10-21, T10-32, T10-34 |
| E1.4 | The six statuses | T10-05, T10-07 |
| E1.4 | Only the moves of section 4.2 | T10-05, T10-17, T10-22 |
| E1.4 | Search shows Active listings only | T10-06 |
| E1.7 | A cap on each participant's listings | T10-23, T10-36 |
| E1.7 | The cap is an engine setting, not a constant | T10-24, T10-25 |
| E1.7 | A different cap for one participant, set by the operator | T10-24, T10-26 |
| A6, listing limit | The setting is edited in the admin console | T10-25, T10-27, T10-28 |
| A6, listing limit | Each change has an audit row | T10-25, T10-26 |

### E1.1: status, kind, category, location

1. **T10-01** A create body of the previous release, with no new field: 201. The listing is Active, `single`, `other`, with no location, version 0 and content version 0. The answer carries `ETag: "0"`. Every field the previous release returned is there with the same name, type and value.
2. **T10-02** A create with `kind` `Repeatable`, `category` `VEHICLES` and location `tx` / ` Austin ` / `78701`: stored and returned as `repeatable`, `vehicles`, `TX` / `Austin` / `78701`. The free-text locations given beside it come back unchanged. A location with a state alone is accepted, with `city` and `zip` `null`. A location object with all three parts left out or empty is accepted and stored as no location.
3. **T10-03** Each refusal of section 3.5 gives 400 with its message, and nothing is stored: an unknown kind; an unknown category; the states `PR`, `XX` and `Tex`; a city or a ZIP without a state; the ZIPs `7870`, `78701-1234` and `7870a`; a city of 101 characters. Empty strings count as left out.
4. **T10-04** The rules of section 5.9, on create and on edit: an intent of 257 characters, a currency of 17, an amount of 10^14, and an amount of 99,999,999,999,999.99995 (which rounds to 10^14) each give 400. An intent of 256, a currency of 16 and an amount of 99,999,999,999,999.9999 are stored and read back, on SQLite and on **PG**. An amount with 5 decimal places is still accepted.

### E1.4: statuses and moves

5. **T10-05** The move table, in the domain: all 36 pairs of statuses are tried, and exactly the 12 moves of section 4.2 are allowed.
6. **T10-06** Search over six listings that match the same word, one in each status (Held, Reserved and Completed set directly in the database), returns only the Active one. After the paused one is resumed, it is returned too.
7. **T10-07** The owner's read and list show the status. The read carries the listing's version in `ETag`. After a removal, the owner's read is 404, the Status column still holds the last status, and `DeletedAt` is set.

### E1.2: the owner's edit

8. **T10-08** An edit with the right `If-Match`: 200. Every field is replaced, the version goes up by 1, the `ETag` is new, and a read shows the same. Fields left out take their create defaults. The same edit sent with `If-Match: W/"n"` also succeeds.
9. **T10-09** No `If-Match`: 428. `*`, two values, `abc`, `-1`, an admin-shaped token, and `4294967296` (one above the largest version): 400. An old version: 409. Nothing changes in any of them, checked against the database.
10. **T10-10** An `ownerParticipantId` of another participant in the body leaves the owner as it was. Another participant's edit is 404. An edit of a removed listing is 404.
11. **T10-11** Active and Paused listings can be edited, and a Paused one stays Paused. A Held listing (set in the database) can be edited and stays Held. Reserved and Completed (set in the database) give 409 with the reason, and nothing changes.
12. **T10-12** A material edit on a listing with two negotiations: every Open offer becomes Cancelled, with its version moved and its time of last change set. Accepted, Declined and Superseded offers are not touched. The negotiations stay Open. The content version goes up by 1. Every offer's amount, currency, terms, sender, receiver and sent time are byte-identical. Both parties' `GET /negotiations/{id}` and `GET /offers/{id}` show the cancelled offers as Cancelled.
13. **T10-13** Each material field of section 5.4, changed alone, cancels the open offers. Each field that is not material, changed alone, cancels nothing, leaves the content version as it was, and moves the version. Sending back the same content with entities, properties, values and time periods in another order is no change: 200, nothing written. Reordering an entity's facts is a material change. An amount sent again with a fifth decimal place that rounds to the stored amount is no change, on SQLite and on **PG**.
14. **T10-14** Placing an offer and countering record the content version. After a material edit, new offers record the new one. Pause and resume leave the content version as it was. An Open offer with a `null` version is cancelled by a material edit.
15. **T10-15** An edit that changes nothing: 200, version and time of last change unchanged, no offer touched.
16. **T10-16** The admin console's edit of a listing's name still cancels no offer (section 5.10).

### E1.3: pause, resume, remove

17. **T10-17** Pause from Active: 200, Paused, version moved, content version unchanged, and the new version in `ETag`. Pause again: 409. Resume from Paused: 200, Active, with its `ETag`. Resume from Active: 409. Another participant: 404. A removed listing: 404.
18. **T10-18** Starting a negotiation on a Paused listing, and on Held, Reserved and Completed ones (set in the database): 409 with the reason, and no negotiation stored. On an Active listing: 201. On a removed one: 404. After a resume: 201.
19. **T10-19** On a Paused listing, placing an offer, countering, declining, accepting and closing all succeed.
20. **T10-20** A removal: 204. The listing is gone from the owner's read and list and from search. Its Open negotiations are Closed, and one whose end time has passed is Expired. Their Open offers are Cancelled. Accepted offers, and negotiations already Closed or Expired, are not touched. The offers' sent fields are byte-identical. Both parties' `GET /negotiations/{id}` show Closed or Expired, and their `GET /offers/{id}` show the open offers as Cancelled.
21. **T10-21** A removal is one transaction: a fault made to happen after the negotiations are ended and before the commit leaves the listing, the negotiations and the offers exactly as they were.
22. **T10-22** Removal from Paused, and from Held, Reserved and Completed (set in the database): 204. A second removal: 404. Another participant's removal: 404, and the listing, its negotiations and its offers are unchanged in the database.

### E1.7: the listing limit

23. **T10-23** With the default of 100: 100 creates succeed and the 101st is 409 with the reason, naming 100. Paused, Held and Reserved listings count. Completed and removed ones do not. After one removal, a create succeeds. With the setting row deleted from the database, the limit is 100.
24. **T10-24** An override of 2 refuses the third create. Clearing it brings back the setting. A new setting applies at the next create. Listings above a lowered limit stay, and their resume and edit still succeed.

### A6: the setting and the override

25. **T10-25** The setting's read shows 100, with an `ETag`. A change with `If-Match`: 200, a new `ETag`, and one `entity_edit` audit row with record type `EngineSetting` and the value and version before and after. No `If-Match`: 428. Stale: 409, with no audit row. The values 0, 10001, `"100"`, 1.5 and `null`: 400 with the message, and nothing written.
26. **T10-26** The override set to 5: 200, and an audit row from `null` to 5. `null` clears it. 0, 10001 and `"5"`: 400. A change sent with a stale participant token: 409, and no audit row. It is on the participant's detail read, and not in the list rows or in any engine answer to a participant.
27. **T10-27** The new page and the two new admin routes are rows of the console's route table and pass every denial check of their class (`tests/Dealoware.Api.Tests/AdminRouteTable.cs`). Screen S-E1 is in the screen list. The audit viewer offers `EngineSetting`. The offer-history test runs both new admin writes, and their refused versions, without changing any offer.
28. **T10-28** The two new field classes let the Core owner read, list and write, and deny every other caller.

### Races (section 11)

These follow the placements of the admin race tests (`tests/Dealoware.Api.Tests/AdminEditApiTests.Races.cs`): the second request between the first's read and its write; inside the first's write, at a wrapped point; and both live at once, one holding the row while the other is seen to wait (**PG**).

29. **T10-29** Material edit against placing an offer, in both orders, with the results of table 11.5.
30. **T10-30** Material edit against countering, in both orders. When the edit is first, the original offer is Cancelled and no counter row exists.
31. **T10-31** Material edit against accepting, in both orders. When the accept is first, it stands. When the edit is first, the accept is 409 and no contact grant row exists.
32. **T10-32** Removal against placing an offer, countering and accepting, in every order: no Open offer and no Open negotiation remain on the removed listing. An accept that committed first stands.
33. **T10-33** Pause against starting a negotiation, in both orders.
34. **T10-34** Removal against starting a negotiation, in both orders.
35. **T10-35** Owner edit against owner pause; owner edit against an admin edit of the same listing; owner removal against an admin delete. Exactly one wins each time, and the other is 409 (or 404 for the later removal), with nothing lost.
36. **T10-36** Two creates by one owner at once, one below the limit: exactly one 201 and one 409 (**PG**).
37. **T10-37** After every race test in which an offer is placed, countered or accepted (T10-29 to T10-32): every Open offer on the listing has an `ArtifactVersion` equal to the listing's content version. The start and limit races (T10-33, T10-34, T10-36) make no offer, so the check has nothing to read there.

### Migration and compatibility

38. **T10-38** The migrations apply on SQLite and on **PG**. The SQLite model shows no pending change. Existing rows get the values of section 10, rule 6. The setting row exists with 100.
39. **T10-39** The release migration check passes for T10's migrations (`tests/Dealoware.Api.Tests/ReleaseMigrationRulesTests.cs`). `BaselineSchema` and the baseline lists are unchanged.
40. **T10-40** **Rehearsal** from the last release passes: the previous release's seeded records read back unchanged after T10's migrations, and the previous release writes a listing, a negotiation and an offer on the new schema and reads them back (`scripts/upgrade-rehearsal/run.sh`).
41. **T10-41** Rows written with only the previous release's columns (a listing, a negotiation and an offer, inserted with those columns named, on SQLite and on **PG**) read back through the new code with the defaults. The owner can then pause, edit and remove that listing.
42. **T10-42** `EngineSettings` is in the grants list, in the database check's two column lists and in the SQLite time-column list (section 10.1). The grants test, the PostgreSQL logins test (`tests/Dealoware.Api.Tests/DatabaseRolesPostgresTests.cs`), the database check's list tests (`tests/Dealoware.Api.Tests/DatabaseCheckCommandTests.cs`) and `TD_ADM_066_SqliteRewrite_ColumnsMatchModel` pass.
43. **T10-43** Every existing test class for listings, search, negotiations, offers, the admin console and the database check passes. Existing tests change only where a new migration, column, table or console page forces it, and none of their assertions is weakened. For example: the pinned migration list, count and newest migration; old-schema inserts that must name only the old columns; the console's navigation and page pins; the snapshots of every table's rows, which now include the new table and column; and the two named in section 10.1 (the pinned list of tables that cannot be cut by time gains `EngineSettings`, and the database check's test of content rows under a listing changed after the cutoff expects 0 on the live side). Each piece's verification record lists its changes. (Reworded at T10's close: the first wording allowed only the two.) The Postman collections pass their hygiene test.
44. **T10-44** The database check after an owner's edit (section 10.1), on **PG**: two databases hold the same data at the cutoff; on one of them the owner then edits a listing, adding and dropping an entity. The live count of each of the four content tables is not above the copy's, the four tables are marked as tables that lose rows, and the other tables' counts are the same on both. A copy that lost the content rows of a listing not changed after the cutoff still shows a lower count than the live side. The source scan finds the edit's deletes.

## 15. Left to later tasks

The architecture step, [section 6](../architecture/2026-11-28__sa__architecture__t10-listing-lifecycle.md#6-points-recorded-for-later-tasks), records what T10 leaves for T11, T12, T13, T17, T20, T22, T23 and T39. Two of them bear on the move table: E1.4 has no move from Paused to Reserved (T13), and none from Paused to Held or into Held at creation (T23). This specification builds E1.4 exactly as written. Ivan is asked to accept that deferral before T10 closes (architecture step, section 8.2, question 1); the pieces follow the recommended answer until then.
