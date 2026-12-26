# T49 — Task document: ratings in the engine

| Field | Value |
|-------|-------|
| Step | T49 of the General Plan, version 19 (engine) |
| Implements | High Level Specification, version 20, items **E6.1** (power 4), **E10.1**, **E10.2**, **E10.3** and **E10.4**; PRD version 20, RAT-1, RAT-3, RAT-4, RAT-5, RAT-6 and RAT-9 as far as the engine holds them; the engine's half of **X13** for power 4 |
| General Plan row | General Plan, version 19, row T49. T50, T51 and T52 build on it |
| Depends on | T20 (the Platform's first three powers) and T13 (the agreed state), both closed. Written at `main` `701bcf8`, after T22 and T63; T64's first pull request (#177) was merged into the branch before this step's own pull request |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T22, T53, T62 and T63 |
| Source | The plan items above; `main` as it is now; the task documents of T13, T17, T20, T22 and T63 in `docs/`. The build of 13 December 2026 was read as a reference only (section 7, point S) |
| Status | Written 26 December 2026; two independent reviews the same day, their findings applied. The one question for the owner is settled by the owner's answer of 26 December 2026: the four levels Low, New, Known and Trusted, as recommended (section 8). No question is open |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only |

Short names: **HLS** is the High Level Specification, version 20; **GA** the General architecture, version 19; **PRD** the Product requirements, version 20. **The owner** is the owner of the product; the **owner** of a bot or a listing is the participant who holds it. A **subject** is what a rating is about: a participant, a bot or a listing. A **set** is one use of power 4. **Standing** is a participant's own level with its reasons. The **giver** is the party who gives feedback. **Platform-made** means `Participants.PlatformRef` is set (T20).

## 1. Scope

| Plan item | In short | Section |
|-----------|----------|---------|
| E6.1, power 4 | One signed call rates one subject (2.3), with a record row for each call | 2.3 |
| E10.1 | One rating is kept for each subject. Only the Platform writes it. A participant with none is at New | 2.2, 2.3 |
| E10.2 | One feedback answer per side of an agreed negotiation, with its event; hidden from the other side | 2.5, 2.6 |
| E10.3 | A participant reads its own level and reasons, and nobody else's | 2.4 |
| E10.4 | A bot's level is never above its participant's | 2.3 |
| X13 | Power 4, the new event and the two new calls get their fixed examples in `contracts/platform/v1` | 3.4 |

**Not here:** gathering and scoring, the record of changes and the pages people see (T50); search order, limits by level and the review queue (T51); deleting and exporting ratings and feedback on a data request (T52).

**Fit with the GA:** it fits with no change. T49 relies on GA C2 (one rulebook), C9 (the events), section 5 (what the engine holds), the Ratings part of section 6, section 9 (what is kept and deleted), section 11 and Flow H. Nothing in the PRD, the HLS or the General Plan changes.

**Handed to T49 by earlier steps, and where each is met:**

| From | What | Met in |
|------|------|--------|
| T13 architecture, section 6 (`docs/architecture/2026-12-03__sa__architecture__t13-agreed-state.md:190`) | An agreed negotiation whose listing was later reopened is still a deal for feedback | 2.5, test T49-24 |
| T17 task document (`:486`) | The `deal-feedback` event | 2.6 |
| T20 task document (`:32`, `:351`, `:582`) | Power 4 | 2.3 |
| T20 task document (`:377`) | The "bot cap" of this row is a bot's level, not the number of bots | 2.3 |
| T15 task document (`:200`) | Standings | 2.4 |

## 2. Design

### 2.1 What exists on `main`

- **The powers.** `src/Dealoware.Api/Platform/PlatformEndpoints.cs`: the routes under `/platform` (`:70`), mapped only when a Platform identity is set (`src/Dealoware.Api/Program.cs:566`). `Power.BeginAsync` (`:528`) checks the signature (401), the field policy (403), the body (400) and the nonce (401). `Power.RunAsync` (`:581`) does the work and writes one `PlatformUses` row in the same transaction; a refused or not-found call writes the row alone. `PlatformParticipantIdAsync` (`:632`) finds only Platform-made participants that are not deleted.
- **The record of uses.** `src/Dealoware.Domain/Platform/PlatformUse.cs`: the names of the powers (`:38`), the four outcomes, `ParticipantId`, `BotId` and `PassJti` (`:54`); nothing names a listing. It is append-only. The operator reads the newest 200 at `GET /admin/api/platform-uses` (`src/Dealoware.Api/Admin/AdminPlatformUseEndpoints.cs`).
- **The rulebook.** `src/Dealoware.Domain/FieldAcl/FieldPolicy.cs`: classes are registered at `:29`; the Platform's rule is at `:122` (it reads nothing and writes four classes), the operator's at `:137`, everyone else's at `:229`. An unregistered class is denied to everyone. No class is about ratings.
- **The assistant gate.** `src/Dealoware.Api/Auth/CallerScopeGate.cs` refuses an assistant key (403) on every route not marked for the doorway.
- **The agreed state.** `NegotiationStatus.Agreed` (`src/Dealoware.Domain/Negotiations/NegotiationStatus.cs:37`) is final. A reopened or completed listing does not change it.
- **Reads and holds.** `NegotiationRepository.GetByIdForPartyAsync` (`:27`) answers null for a non-party and for a removed negotiation. `HoldAnyStatusAsync` (`:279`) takes the row without changing a value. `ParticipantRepository.ClaimForNewListingAsync` (`:42`) does the same for an active participant.
- **Rows by side.** `NegotiationSideGoals` (T63, `src/Dealoware.Domain/Strategies/NegotiationSideGoal.cs`) is keyed by the negotiation and the side `a` or `b`, with no foreign key and no participant column.
- **Events.** `src/Dealoware.Domain/Events/EngineEvent.cs`: 21 types (`:96`); `IsToItsActorOnly` (`:334`) names the events told to one person. `src/Dealoware.Api/Events/EventDeliveryPass.cs` reads what a `deal` message needs when it expands the event (`:358`) and finds the recipients (`:408`); for a one-person event whose actor is not a party it sends nothing. `EventMessages.Build` (`src/Dealoware.Api/Events/EventMessages.cs:57`) writes the body.
- **Migrations.** 27, the last `20261225170111_T63DefaultStrategies`. T64's `20261226110454_T64DoorwayMoveMark` (28) was merged while T49 was built.

### 2.2 The data

**Migration 29, `20261226112752_T49Ratings`:** two new tables and one new nullable column. Additions only, no raw SQL, no trigger, no row written. It is hand-written in the repository's form (`[Migration(MigrationId)]` in the class, and the model snapshot updated). T64's migration merged first, so T49's is the 29th; its ID already sorts after T64's and was kept. If another step's migration merges before this one, the ID is made again when it would not sort last, and the pins below move by one; nothing else depends on the number.

**`Ratings`**, one row per rated subject:

| Column | Type | Meaning |
|--------|------|---------|
| `Kind` | text, at most 16 | `participant`, `bot` or `listing` (`CK_Ratings_Kind`) |
| `SubjectId` | uuid | `Participants.Id`, `Bots.Id` or `Artifacts.Id`. Primary key with `Kind`. No foreign key, as it points to three tables |
| `Score` | int | 0 to 1000 (`CK_Ratings_Score`) |
| `Level` | text, at most 16 | One of `RatingLevels.All`. **No database check**, so the names can change without a migration (GA open point O7) |
| `ReasonsJson` | text | The 1 to 5 reasons, a JSON array of strings, in the order given |
| `CreatedAt`, `UpdatedAt`, `Version` | as in `Bots` | As elsewhere. `UpdatedAt` is null until the first change |

**`DealFeedbacks`**, one row per side that gave feedback:

| Column | Type | Meaning |
|--------|------|---------|
| `NegotiationId`, `Side` | uuid, text of 1 | Primary key: once per side. `Side` is `a` (`PartyAParticipantId`) or `b` (`PartyBParticipantId`) (`CK_DealFeedbacks_Side`). No foreign key and no participant column, as `NegotiationSideGoals` |
| `WentThrough` | bool | Did the deal go through |
| `Thumb` | text, at most 8 | `up` or `down` (`CK_DealFeedbacks_Thumb`) |
| `CreatedAt` | time | When it was given |

**`PlatformUses.ArtifactId`**, uuid, null: the listing a set was about.

The checks are part of each table's own create, so they narrow nothing that exists.

**The levels** are one ordered list in code, `RatingLevels.All`, lowest first: `low`, `new`, `known`, `trusted` (question 1, settled: section 8). A level stands above another when it is later in the list.

**A stored name that is not on the list** (after a later step changed the list) ranks below every listed name for a participant, so no set of its bots passes the cap, and above every listed name for a bot, so the next set of its participant lowers it. The standing reads it as `new` with no reasons, until the Platform sets the rating again. A step that changes the list has the Platform set every rating again, or renames the stored values in its own migration.

**When a subject has no row:** a participant is at `new` with no reasons (E10.1, RAT-4). A bot or a listing with no row stands at its participant's level (RAT-5, RAT-11). Nothing is written at sign-up, at a bot's create or at a listing's create. The rule is written in the comment of `Rating`, where T51 finds it.

**The lists tied to the model**, changed in the same commit as the migration:

| List | Change |
|------|--------|
| `DatabaseTableGrants` | `Ratings` in `MayChange` (`:48`); `DealFeedbacks` in `ReadAndAddOnly` (`:116`) |
| `DatabaseCheck` | `CreatedColumns` (`:50`): both tables, `CreatedAt`. `ChangedColumns` (`:152`): `Ratings`, `UpdatedAt`. `HardDeleteTables`: no change, nothing is deleted |
| `SqliteDateTimeOffsetRewrite.Columns` (`:28`) | `DealFeedbacks.CreatedAt`, `Ratings.CreatedAt`, `Ratings.UpdatedAt` |
| Migration pins | 28 becomes 29, and the last name changes, in `DatabaseMigrationBaselineTests`, `MoveMarkMigrationTests`, `DefaultStrategyMigrationTests`, `DoorwayMigrationTests`, `PlatformMigrationTests`, `StrategyMigrationTests`, `StrategyStartMigrationTests`, `EventsMigrationTests`, `ListingSearchSchemaTests`, `ListingSearchWordStatisticsTests`, `NegotiationDealMigrationTests` and `DatabaseCheckPostgresTests`, wherever each names them |

**New code files:** `src/Dealoware.Domain/Ratings/Rating.cs`, `RatingLevels.cs` and `DealFeedback.cs`; `src/Dealoware.Infrastructure/Persistence/RatingEntityConfiguration.cs`; a repository for each table beside the others (`IRatingRepository` and `IDealFeedbackRepository` with their classes); `src/Dealoware.Api/Endpoints/StandingEndpoints.cs` and `DealFeedbackEndpoints.cs`. Power 4 goes into `PlatformEndpoints.cs`.

### 2.3 Power 4: setting a rating

Three signed routes, built as T20's, mapped only with a Platform identity:

| Route | Subject |
|-------|---------|
| `PUT /platform/participants/{sub}/rating` | A Platform-made participant, not deleted. A suspended one can be rated |
| `PUT /platform/bots/{botId}/rating` | A bot of such a participant, not cancelled |
| `PUT /platform/listings/{id}/rating` | A listing of such a participant, in any status, not removed |

Body, the same for all three, every member required:

```json
{"score": 720, "level": "known", "reasons": ["Most of your deals went through."]}
```

`score` is a whole number from 0 to 1000. `level` is a name from the list. `reasons` holds 1 to 5 texts, each 1 to 200 characters after trimming, with no control characters and no contact details (`OfferTerms.HasContactDetails`, as T63 checks the platform's default strategies). That check refuses an email address, a link and a run of ten or more digits, so a date with its time in digits is refused too. The reasons are stored trimmed.

Answer, 200: the subject (`participant`, `botId` or `listingId`), `score` and `level` as sent, and `repeat`: true when the stored rating already was exactly this one. A repeat changes no rating row, so the Platform can safely send a lost call again.

**The order of a set**, after `BeginAsync` with the three write classes of 2.7:

1. Find the subject and its participant. None: 404.
2. Hold the participant's row: a new repository method like `ClaimForNewListingAsync`, but by its ID and without the "active" condition. No row held: 404. Every set on a participant, its bots and its listings takes this one row first, so they run one after the other and cannot deadlock. The first insert of a rating is covered by the same hold.
3. For a bot or a listing, read it again under the hold. Cancelled bot: 409. A listing that is removed, or whose owner is no longer the held participant (the operator moved it in between): 404. The Platform sends again, and the new owner is then found and held.
4. For a bot: a level above its participant's is refused (409) and changes nothing. The participant's level is its row's, or `new` with none (E10.4).
5. Write the rating: insert, change, or nothing on a repeat.
6. For a participant: every rating of its bots, cancelled ones included, that is above the level now set is lowered to it, in the same transaction. Their scores and reasons stay. So its bots fall with it. When a participant's level goes up or stays, its bots stay as they are until the Platform sets them (but for a name no longer on the list, 2.2).
7. The `PlatformUses` row, with the new power name `rating-set`, the participant, and the bot or the listing.

So at no committed moment is a stored bot level above its participant's. When two sets race, the last to commit is the one kept; the Platform sends one at a time for a subject.

**One case has no common row:** two first sets of one listing whose owner is moved between them can hold two different participants, and the second insert then meets the primary key of `Ratings`. That refusal is a `Race` of `RunAsync`, as the create races of T20: the set is run once more in a second transaction, where the first one's row is found and changed. SQLite refuses a primary key with a code of its own, so `RunAsync` matches a race with T22's `DoorwayMoveRunner.IsKeyClash`, which takes both codes. No path answers 500.

**No history of ratings is kept in the engine:** the record of changes with their reasons is the Platform's (HLS P10.4). The engine's record of uses says when a rating was set and for whom, never the score, the level or the reasons.

### 2.4 A participant's own standing

`GET /profile/standing` answers the caller's own standing:

```json
{"level": "new", "reasons": []}
```

- With a rating it answers the stored level and reasons, in order.
- It never answers the score (RAT-6, RAT-9), nor the time of the last change: a change soon after a deal could hint at what the other party answered.
- It is about the caller's own account only. No route takes another participant, and no other answer of the engine (listing, search, negotiation, offer, deal, event, profile) carries a level, a score or a reason.
- Ratings of the caller's bots and listings are stored and not answered here (point C).
- A participant's own key, a `full` bot's key and a pass may read it, as the rest of the profile. An assistant key is refused (403).

### 2.5 Feedback after a deal

**`POST /negotiations/{id}/feedback`**, both members required:

```json
{"wentThrough": true, "thumb": "up"}
```

`thumb` is `up` or `down` and is about the other party.

| Case | Answer |
|------|--------|
| First time, on an agreed negotiation | 201 `{"given": true, "wentThrough": true, "thumb": "up", "givenAt": "…"}` |
| The same answer again | 200 with the stored one. Nothing is written and no event is made. So the call is safe to repeat and takes no `Idempotency-Key` |
| A different answer later | 409. The first answer stays |
| Not agreed (Open, Paused, Closed, Expired) | 409 |
| Not a party, a removed negotiation, or no such negotiation | 404 with no body |

The two routes' endpoint names are `GiveDealFeedback` (the `POST`) and `GetDealFeedback` (the `GET`); neither makes a negotiation.

**`GET /negotiations/{id}/feedback`** answers the caller's own side only: `{"given": false}`, or the body above. It never says whether the other side has given feedback. A party can read it in any status.

**Rules**

- The checks run in this order: sign-in (401), the caller's own negotiation (404), the body (400), then in the transaction the state (409) and the side's row (200 or 409). So a stranger learns nothing from a wrong body.
- An agreed negotiation takes feedback for as long as it exists, with no time limit, and also when its listing was completed, reopened or removed later (T13's hand-off). Deals agreed before T49 take it too.
- Feedback changes nothing else: not the negotiation (its status, version and times stay), not the listing, and no rating. So the other party cannot notice it from any read. Neither call applies an expiry: an Open negotiation past its end is refused as any other that is not agreed, and stays as it is.
- One transaction: hold the negotiation row (`HoldAnyStatusAsync`), check that it is agreed, read the side's row, insert it, record the event, commit. Two calls at once for one side run in turn: the second reads the first's row and answers 200 or 409. If the row's key or the event's dedupe key is ever refused all the same, nothing of the call is kept and it answers from the stored row; it never answers 500.

### 2.6 The event `deal-feedback`

The 22nd type, recorded in the feedback's own transaction.

- **Actor:** the giver. **Told to:** the giver's proved callback addresses and the Platform, for the giver as recipient. It joins `IsToItsActorOnly`, so the other party is not told that feedback was given, let alone what it said.
- **Members** beside the common ones: `by` (always `you`), `negotiationId`, `listingId`, `wentThrough` (true or false) and `thumb` (`up` or `down`). The Platform finds both parties by `negotiationId` in the `deal` message it already has.
- The two answers are read from `DealFeedbacks` when the event is expanded, by the negotiation **and the giver's own side**: `a` when the event's `ActorSub` is the negotiation's `PartyAParticipantId`, `b` when it is its `PartyBParticipantId`; otherwise no row is read and no message is sent. Never by the negotiation alone: the table holds both sides' answers. The row never changes, so every message says the same. `EngineEvents` gets no column. If the row is missing, the message goes without the two members and a warning names the event's ID only.
- **Dedupe key:** `deal-feedback:{negotiationId:N}:{side}`. **Format version:** stays 1, as a new type is an addition.
- As with every event, a participant suspended or deleted before the event is expanded gets no message, and the Platform gets none for it (T17). The stored feedback stays.

### 2.7 Privacy

Four new field classes in the one rulebook. Everything not in the table is denied, for every caller type and every action:

| Class | Platform | User (own) | The operator |
|-------|----------|------------|--------------|
| `RatingScore` | write | none | none |
| `RatingLevel` | write | read | none |
| `RatingReasons` | write | read | none |
| `DealFeedback` | none | read, write | none |

- The other party, a stranger, an own assistant and an unsigned caller are denied all four. The Platform still reads no field of anyone; it learns the feedback from the event, as it learns every event.
- The operator gets nothing here. T51 gives the operator what its review queue needs (HLS A7).
- **Reasons are shown to the person they are about.** The engine refuses contact details in them (2.3) and otherwise stores them as sent. The contract's README states the rule for the sender: a reason never names another person, a listing or a deal, and never lets the reader work out one single answer. T50 keeps it.
- **Logs:** no log line, warning or error text holds a score, a level, a reason or a feedback answer. T49 adds no log line except the warning of 2.6.
- **The code is public and the scoring method is not (RAT-9):** the engine holds the finished score and the list of levels, and nothing about how a score is made.

### 2.8 Errors

| Status | When | Body |
|--------|------|------|
| 400 | Any wrong member | The validation shape, one entry per member: `score must be a whole number from 0 to 1000.`, `level must be one of: low, new, known, trusted.`, `reasons must be 1 to 5 texts of 1 to 200 characters each.`, `reasons cannot contain contact details.`, `wentThrough must be true or false.`, `thumb must be one of: up, down.` |
| 401 | A bad or repeated signature on power 4; no sign-in on the two user calls | As built |
| 403 | An assistant key on a user call; a class the Platform may not write | As built |
| 404 | An unknown, deleted or not Platform-made subject; a removed listing, or one moved to another owner during the set; a non-party | No body |
| 409 | A cancelled bot | `The bot is cancelled.` (as built) |
| 409 | A bot's level above its participant's | `A bot's level cannot be higher than its participant's.` |
| 409 | Feedback before an accept | `Feedback can be given only after an accept.` |
| 409 | A second, different feedback | `Feedback was already given.` |

A value of the wrong JSON type is 400 as built: in a power's body with `body`: `A JSON object.` (T20), on the feedback call with the framework's bare 400. A number in quotes is of the wrong type; a `score` that is a number but not a whole one gets the score's sentence. The speed limits count the new calls with no new rule: `POST` and `PUT` as changes, `GET` as reads (T18).

## 3. Surfaces

### 3.1 Console

No new page and no new button. `GET /admin/api/platform-uses` gains the member `listingId` and shows the new power name `rating-set`.

### 3.2 README

- A new section, "Ratings and Feedback After a Deal (T49)", after the Platform's: the levels and the words shown for them (Low, New, Known, Trusted), who sees what, `GET /profile/standing`, the two feedback calls with examples, and the wording offered to an app that asks for feedback: **"Did the deal go through?"** (Yes / No) and **"How was the other person to deal with?"** (thumbs up / thumbs down).
- Three rows in the Platform's routes table, `deal-feedback` in the list of event types with its members, and power 4 in the sentence on what the Platform may do.

### 3.3 Postman

A new folder, `20-Standing-and-Feedback`, with its own two participants, listing, negotiation, offer and accept. It checks: the standing of a new participant (`new`, no reasons); feedback before the accept (409); the giver's own read before and after; wrong members (400); the first feedback (201); the same again (200); a different one (409); the other party's own read (`given` false); a stranger (404) on both calls; and that feedback leaves the other party's standing as it was. Power 4 needs a signed call and is not in Postman, as the other powers are not.

### 3.4 The contract, `contracts/platform/v1`

| File | What |
|------|------|
| `requests/19-set-participant-rating.json`, `20-set-bot-rating.json`, `21-set-listing-rating.json` | The three sets |
| `requests/22-pass-standing.json`, `23-pass-feedback.json` | A pass reads the user's standing and gives the user's feedback |
| `messages/22-deal-feedback.json` | The new event |
| `README.md` | A "Ratings and feedback (T49)" item under "How each is checked", with the rule on reasons (2.3, 2.7), the rule that lowers bots (2.3, step 6), and one line for the receiver: ignore a `deal-feedback` whose `by` is not `you`, or that lacks `wentThrough` or `thumb` (section 4, the known limit) |

The files are written by the folder's own writer (`DEALOWARE_CONTRACT_WRITE=1`) and never by hand. The numbers move if another step's examples merge first. This is the engine's side of X13 for power 4. The Platform's side is T50's, in its own repository.

## 4. Release and rollback

- **Release.** Migration 29 runs in the migrate step before the new version starts. The previous version runs on the new schema: it names none of the new tables, and its own rows leave `ArtifactId` null.
- **What a release changes at once:** the standing and feedback calls work for every participant. Power 4 answers 404 until the engine is set up with a Platform identity. Until then everyone stands at `new`, which is correct.
- **Rollback.** Additions stay in place; no down step is run. The previous version's migrate step refuses a database that holds a table in neither of its lists, and T49 adds two, so a rollback skips that step, as T63's task document says (2.18). The previous version answers 404 on the new calls and reads no rating.
- **One known limit:** the previous version does not know that `deal-feedback` is told to one person. If it expands such an event, after a rollback or while both versions run side by side during a release, it sends it to both parties, without the answers: the other party would learn that feedback was given, not what it said. The Platform gets that event without the answers too, and it is not sent again, so those answers are lost to it; the contract's README tells the receiver what to ignore (3.4). The operator's rule is T63's (its 5.4, item 11), both ways. **Before a rollback past T49:** stop writes, wait until no `EngineEvents` row of type `deal-feedback` has `ExpandedAt` null, then roll back and skip the migrate step. **For the release:** run it only while no outside user exists, or after the previous version's tasks have stopped. The operator note says both (section 6, part 3).
- **If the Platform's secret leaks,** its holder can set ratings of Platform-made subjects and, with a pass or a `full` bot (T20, 4.6), read those people's level and reasons and give their feedback once in their name. Power 4's own answers tell it something too: `repeat` true confirms a rating sent exactly, and the 409 on a bot shows that its participant's level is lower than the one sent. Replacing the key stops the ratings and the passes. The engine has no call that removes a rating, so the Platform sets again every subject that the `rating-set` rows of that key name, also those it never rated, and the rated bots of those participants. Replacing the key does not stop a bot's key that was made or replaced with the leaked one, since a bot's key works without the Platform's signature: the Platform replaces those keys or cancels those bots. Nor does it remove a callback address added with such a pass or bot: it keeps getting the person's events, `deal-feedback` with its answers among them, until it is removed. Forged feedback cannot be changed in the engine: the `pass-issue`, `bot-create` and `bot-key-replace` rows of `PlatformUses` made with the leaked key ID, with their participant and time, show which feedback may have to be left out (handed to T50, section 7).
- **Nobody's search order or limits change** with any rating until T51.

## 5. Tests

New classes are in `tests/Dealoware.Api.Tests`. "PG" marks a test on a real PostgreSQL; each such class is added to the filter in `.github/workflows/ci.yml:156`. `PlatformRatingTests`, `StandingTests` and `DealFeedbackTests` are in the filter too, so power 4, the standing and the feedback run on both databases.

| Id | Item | What it proves | Class |
|----|------|----------------|-------|
| T49-01 | E10.1 | The levels are the list of question 1, in order; a name outside the list, a score of -1 or 1001, 0 or 6 reasons, a reason of 201 characters, with a control character, or with an example.com address, a link or a 10-digit phone number are refused; a stored name not on the list ranks as 2.2 says for a participant, a bot and the standing | `RatingTests` |
| T49-02 | E6.1, E10.1 | Each of the three routes: a first set and a change are stored exactly and recorded `done`; the same again answers `repeat`, and leaves the rating's version and times as they were | `PlatformRatingTests` |
| T49-03 | E6.1 | Every 400 of 2.8 for power 4, each naming its member, the contact details in a reason (an example.com address, a link, a 10-digit phone number) among them; nothing is stored | `PlatformRatingTests` |
| T49-04 | E6.1 | 404 for an unknown, deleted or not Platform-made participant, an unknown bot, a bot or listing of such a participant, and a removed listing; the use row is `not-found` | `PlatformRatingTests` |
| T49-05 | E6.1 | A cancelled bot is 409; a suspended participant can be rated | `PlatformRatingTests` |
| T49-06 | E6.1 | 401 unsigned, with a wrong signature, with an `Authorization` header and for a used nonce, with nothing stored; 404 for all three with no Platform identity; an API key, a token, a pass and an admin session cannot set a rating | `PlatformRatingTests` |
| T49-07 | E6.1 | One use row per set, with the participant, the bot or the listing, and no score, level or reason in it; the admin read shows `rating-set` and `listingId` | `PlatformRatingTests`, `AdminPlatformUsesTests` |
| T49-08 | E10.4 | A bot above its participant is 409 and unchanged; equal and lower are taken; with no participant rating only `new` and lower are | `PlatformRatingTests` |
| T49-09 | E10.4 | Lowering a participant lowers only its bots that stand above the new level, in one transaction, and touches neither their scores and reasons nor another participant's bots; raising it moves no bot; a bot's stored name not on the list is lowered by the next set of its participant, and a participant's lets no set of its bots pass | `PlatformRatingTests` |
| T49-10 | E10.4 | PG: a bot's set races its participant's lowering, 50 rounds, both orders: the bot never ends above; no deadlock, no 500 | `RatingPostgresTests` |
| T49-11 | E10.1 | PG: two first sets of one subject at once: one row, both answered 200. A listing's owner moved between the first read and the hold: 404 with nothing stored, and the next call holds the new owner. A set that meets another's first row of its subject (the primary key): run once more, 200, one row; by force on SQLite too | `RatingPostgresTests`, `PlatformRatingTests` |
| T49-12 | E10.1 | Sign-up, a bot's create and a listing's create write no rating row | `StandingTests` |
| T49-13 | E10.3 | With no rating: `new` and no reasons. With one: the level and the reasons in order; never the score or a time | `StandingTests` |
| T49-14 | E10.3 | A participant's key, a `full` bot's key and a pass read it; an assistant key is 403; no sign-in is 401 | `StandingTests` |
| T49-15 | E10.3 | With marked ratings set on two people, a bot and a listing, no answer to the other party or a stranger (listing, search, negotiation, offers, history, accept, deal, profile, events) holds any mark; nor does any answer of the doorway's tools to either side's assistant, any of the rated person's own listing, negotiation and profile answers (only `GET /profile/standing` holds the level and reasons), or any admin read of the participant, the listing, the negotiation or the platform uses | `StandingTests` |
| T49-20 | E10.2 | Each side gives once: 201, its own read answers it, and the other side's read says `given` false before and after | `DealFeedbackTests` |
| T49-21 | E10.2 | The same again is 200, with one row and one event; a different one is 409 and the first stays. An insert the key refuses is answered from the stored row, 200 or 409, on both databases | `DealFeedbackTests` |
| T49-22 | E10.2 | 409 on an Open, Paused, Closed and Expired negotiation; an Open one past its end is 409 and is not expired by the call; every 400 of 2.8 | `DealFeedbackTests` |
| T49-23 | E10.2 | 404 with no body for a stranger and a removed negotiation, on both calls; an assistant key is 403; a pass and a `full` bot may give it. The pinned route list of `T12_17` gains `GET /negotiations/{id:guid}/feedback GetDealFeedback` and `POST /negotiations/{id:guid}/feedback GiveDealFeedback`; neither makes a negotiation | `DealFeedbackTests`, `NegotiationStartPrivacyTests` |
| T49-24 | E10.2 | A completed, a reopened and a removed listing: its agreed negotiation still takes feedback | `DealFeedbackTests` |
| T49-25 | E10.2 | Giving feedback moves neither the negotiation's nor the listing's version or times; the other party's negotiation, history and listing reads are byte for byte the same before and after, and so is what the other party's assistant reads of the negotiation at the doorway | `DealFeedbackTests` |
| T49-26 | E10.2 | PG: two calls at once for one side, the same and different: one row, one event, 201 with 200 or 409; both sides at once: two rows. A call that meets another transaction's uncommitted row of its side: 200 or 409 when that one commits, 201 when it rolls back | `DealFeedbackPostgresTests` |
| T49-27 | E10.2 | `deal-feedback` goes to the giver's callback and to the Platform for the giver, never to the other party; its members are exactly 2.6's; an actor who is not a party reaches no one. Both sides give opposite answers (true and up, false and down) before one delivery pass: each giver's callback message, and each of the Platform's two messages, carries that giver's own answers and nothing of the other's. With no row of the giver's the message goes without the two members, never with the other side's, and one warning names the event's ID only; a giver suspended before the pass is told nothing | `DealFeedbackTests`, `EventPrivacyTests`, `EventEndToEndTests` |
| T49-30 | GA C2 | The four classes over all caller types and actions: only the table of 2.7 is allowed; the Platform still reads nothing | `RatingFieldPolicyTests`, `FieldPolicyPlatformTests` (its lists, and the Platform's routes asking the rulebook) and the one pinned list of every registered class, in `ListingSearchPrivacyTests` |
| T49-31 | 2.7 | No log line of a full run holds a marked score, reason or answer | `DealFeedbackTests`, `PlatformRatingTests` |
| T49-32 | 2.2 | Migration 29 only adds, on both databases; the previous version's insert into `PlatformUses` still works; the checks refuse a wrong kind, score, side and thumb | `RatingMigrationTests` (PG and SQLite), `ReleaseMigrationRulesTests` |
| T49-33 | 2.2 | Grants, database check, SQLite list and every migration pin match the model; the API's login cannot change or delete a feedback row (PG) | The existing list classes, `RatingMigrationTests`, `DatabaseRolesPostgresTests` (PG) |
| T49-34 | X13 | Every `/platform` route and every event type has its example; the six new files are taken byte for byte and pass through the real pipeline | `PlatformContractTests` |
| T49-35 | 3.3 | The Postman folder keeps the collection's hygiene rules | `PostmanCollectionHygieneTests` |

**Run locally:** the classes named above, `NegotiationStartPrivacyTests` among them. The full run is CI's. No existing check is weakened, skipped or removed; a pinned list only grows by what T49 adds.

## 6. Order of building

One branch, `claude/t49-ratings-engine`, and one pull request. The three parts are only the order of work on it.

1. **The schema, power 4 and the standing** (2.2, 2.3, 2.4, 2.7 for the three rating classes, 3.1, contract requests 19 to 22). Tests T49-01 to T49-15 and T49-30 to T49-34 for these. The migration has both tables from the start, so the step has one migration.
2. **Feedback and its event** (2.5, 2.6, the class `DealFeedback`, contract request 23 and message 22). Tests T49-20 to T49-27, and T49-30, T49-31 and T49-34 for these. Run locally with them: `NegotiationStartPrivacyTests` (the pinned routes).
3. **The outside and the closing** (3.2, 3.3, the contract's README, the CI filter checked against every PG class (each part adds its own), T49-35), the privacy sweep over both halves (T49-15, T49-25, T49-31 run together), **an operator note** in `docs/ops/`, and the verification record in `docs/verification/`, with CI's own figures. The note says: before a rollback past T49, stop writes and wait until no `EngineEvents` row of type `deal-feedback` has `ExpandedAt` null, then roll back and skip the migrate step; the same exposure while two versions run side by side in the release, and its rule (section 4); and, if the Platform's key is replaced after a leak, that the Platform replaces the bots' keys made with the leaked one, removes the callback addresses added with it, and sets again every subject rated with it. The record names the engine commit that holds the new contract examples, for the Platform's pin.

**Merging beside other steps.** Other steps are being built at the same time. The second to merge makes its migration ID again and moves the pins, the contract's file numbers and the Postman folder's number. `EventMessages.Build`, `EngineEvent.Types` and the field-class lists may conflict; both additions are kept.

**Done when:** the Platform can set a rating on each of the three subjects and only within the cap; a person reads their own standing and nobody else's; both parties of an agreed negotiation can give feedback once, with the event sent as 2.6 says; the contract holds the examples, and the verification record names the engine commit to pin for them; the operator note is in place; the pull request's CI is green; question 1 is settled (section 8); and it is merged.

## 7. Settled points

Each is settled from the plan or the code. None is a question.

| # | Point | From |
|---|-------|------|
| A | Three routes, one per subject, each a full replacement of the rating | E6.1, T20's form |
| B | The score is a whole number from 0 to 1000 | E10.1 names no scale. It is never shown to a user, and the Platform can fit any method into it |
| C | A person reads the level of their own account. The ratings of their bots and listings are stored and not shown in T49 | E10.3, RAT-6, the PRD's meaning of "standing" |
| D | No history of ratings in the engine | P10.4 |
| E | A bot above its participant is refused, not quietly lowered, so the sender learns of its mistake | E10.4, T20's refusals |
| F | When a participant falls, its bots fall with it at once | E10.4: "never" higher |
| G | A subject with no row reads as 2.2 says | E10.1, RAT-4, RAT-5, RAT-11 |
| H | A suspended participant can be rated, a cancelled bot cannot | A suspension can end; a cancelled bot is final (T20) |
| I | A rating carries at least one reason | RAT-6: the person sees the main reasons |
| J | Both feedback answers are required together | E10.2: one answer, given once |
| K | "Once" means it cannot be changed later. The same answer again is not an error | E10.2; safe repeats as T16 |
| L | There is no time limit on feedback | No plan item sets one |
| M | The thumb is about the other party | RAT-3, P10.2 |
| N | The other party is not even told that feedback was given | E10.2, read strictly |
| O | An assistant can neither give feedback nor read a standing, and the doorway gets no new tool. A `full` bot acts as its owner | E6.1, E6.3, HLS S6 |
| P | The feedback questions are worded as in 3.2, for the app that asks them | HLS section 6 leaves the wording to the step |
| Q | Feedback never changes a rating in the engine | RAT-9: the method is the Platform's |
| R | One switch is not needed: nothing in T49 has a consequence for anyone | The consequences and their switch are T51's |
| S | From the 13 December build: the two tables' idea and the event's name are kept. Its history table, its unsigned Platform call, its event to both parties without the answers, and its missing bot lowering are not | Checked against `main` and the plan |

**Handed on**

| To | What |
|----|------|
| T50 | Power 4 with its rules (2.3); the reasons' rule (2.7); feedback arrives as `deal-feedback` and is paired with its `deal` by `negotiationId`; after a leaked key, the feedback given with passes or bots' keys made with it is left out, the callback addresses that may have been added with them are checked with their people and removed, and every subject rated with it is set again (section 4); the feedback questions and the standing page use 3.2's words |
| T51 | The rule for a subject with no row (2.2); the names and number of levels are looked at again with beta data (GA O7); the operator's read of ratings |
| T52 | `Ratings` is found by the participant's, its bots' and its listings' IDs. `DealFeedbacks` has no link to a person of its own, only the negotiation and the side. The grant on `DealFeedbacks` changes if T52 deletes from it. The answers are also in `EventDeliveries.Body` of every `deal-feedback` delivery, with the giver's sub in the body and in `RecipientSub`, and `EngineEvents.ActorSub` names the giver of each such event. Export and deletion cover these rows as well as `DealFeedbacks` |

## 8. The question for the owner, settled

**Settled by the owner's answer of 26 December 2026: (a), the four levels Low, New, Known and Trusted.** The question as it was asked:

**1. Which levels do people see, and is there one below New?** In the beta each person sees their own level in words. Today's plan says that new people start at New and work their way up. It does not say what a person with a bad record is called.

- **(a) Four levels: Low, New, Known, Trusted (recommended).** A person with a bad record drops to Low and sees why. Low is clearly different from someone who has just joined.
- **(b) Three levels: New, Known, Trusted.** A person with a bad record goes back to New and looks like a newcomer. This is gentler, but it hides the problem from the person and from later rules.
- **(c) Four levels with other names,** which the owner gives.

**Why it is asked:** people will read these words about themselves, and the GA (open point O7) leaves the names to the owner. **What another answer changes:** only the list in `RatingLevels`, its test T49-01, the 400 text, the README's words and the level names in contract requests 19 to 21. No table and no route changes. The names can change again before the public launch, from what the beta shows.
