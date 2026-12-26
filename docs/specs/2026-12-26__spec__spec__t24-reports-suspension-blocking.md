# T24 — Task document: reports, suspension with a reason, the reports queue, blocking

| Field | Value |
|-------|-------|
| Step | T24 of the General Plan, version 19 (Stage 2, engine) |
| Implements | High Level Specification, version 20, items **E8.1** (reports), **E6.7** (suspension), **E6.8** (blocking), **A3** (the reports queue), **A4** (suspend and reinstate with a reason), and T24's event of **E7.1**; it keeps E3.1, E4.1, E6.1, E6.6, S6 and S7 |
| Requirements | Product requirements, version 20: ADM-2, ADM-4, ADM-5, G4, RAT-8 |
| Depends on | T17 (closed). Written at `701bcf8`, after T22 and T63 |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T22, T53, T62 and T63 |
| Status | Written 26 December 2026. Building starts on the recommended answer of section 9; nothing is merged before the owner has answered |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only |

**The owner** is the owner of the product. **The operator** is the person signed in to the admin console. **Suspended** means `IsActive` is false on a participant that is not deleted. A **sub** is the participant's public ID (`participant:{guid}`), the one negotiation answers already show.

## 1. Scope

| Item | What is built here | Section |
|------|--------------------|---------|
| E6.7, A4, ADM-2 | A suspension has a reason, shown to the suspended person. It stops them on every caller path, takes their listings out of search, and is lifted with a reason | 3.1 to 3.5 |
| The owner's answer of 21 December 2026 (T14's known limit 3) | While a party is suspended, contact reads and any later signed deal show no email for them. It comes back when the suspension is lifted | 3.4 |
| E7.1 | The event `participant-suspended` | 3.6 |
| E8.1, ADM-4 | A signed-in person reports a listing or a participant with a reason. The reported person is never told who reported | 3.7 |
| A3, ADM-2, ADM-4 | The operator's queue: dismiss, remove the listing with a reason its owner sees, or suspend the participant; each audited | 3.8, 4 |
| E6.8, ADM-5 | A participant blocks another, who can then not start a negotiation with them | 3.9 |

Hand-offs to T24 taken in here:

| From | What | Section |
|------|------|---------|
| T10 architecture (listing removal), T10 specification (limit 0) | Two ways to remove a listing stay as built; the queue's removal works as the owner's own removal. A listing limit is not a stop; suspension is | 3.8 |
| T11 architecture, "who is shown" | "Owner not suspended" is added in the one place of that rule, with the indexes still in use | 3.3 |
| T12 architecture and specification, T12 closing record, limits 1 and 2 | Suspended and removed owners' listings leave search; the stand-in of row 10 becomes the rule; blocking joins row 10 with the same words as a paused listing; the race of an owner suspended in the instant after the start reads it ends | 3.3, 3.5, 3.9 |
| T13 architecture | A suspended owner's Reserved listing: the pause limit goes on freeing the paused buyers. No change | 3.5 |
| T17 specification, 410, 474, 485 | What a suspended participant receives; the event; the operator's listing removal from a report | 3.6, 3.8 |
| T18 specification, 126 | Suspension stops a caller within the same bound as deactivation | 3.2 |
| T20 specification, 586; T21, 187; T22, 365; T62, 195 | A pass for a suspended participant is refused; strategies and copies stay as they are; the doorway is reached through the shared code; the start's refusals run before any copy is made | 3.2, 3.5 |

Not in this step, because other General Plan rows hold it: asking for a second look and its wording (ADM-10, T55); the data file and account deletion (T61, T52), for which 3.7 says what they must keep.

## 2. What exists on main (`701bcf8`, checked)

| Subject | Where | What it does |
|---------|-------|--------------|
| The flag | `src/Dealoware.Domain/Participants/Participant.cs:63`, `:142`, `:150` | `IsActive`, `Deactivate`, `Activate`. The console already calls it Active or Suspended. No reason is kept |
| Sign-in | `src/Dealoware.Api/Auth/CallerCheck.cs:274` (key), `:296` (token), `:352` (pass); `src/Dealoware.Api/Endpoints/AuthEndpoints.cs:403` (`POST /auth/token`) | An inactive participant is no caller: 401, no body. A good check is kept 50 seconds (`:92`); `DropParticipant` (`:235`) ends it at once on the copy that made the change |
| Order of steps | `src/Dealoware.Api/Program.cs:473` to `:483` | Body size, speed limit (checks the caller), scope gate, write conflict, admin session |
| Start | `src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:305`, `:516` | The caller is claimed (401 when inactive); an inactive or removed owner is row 10: 409 with the paused listing's words (`:65`) |
| Search | `src/Dealoware.Infrastructure/Persistence/ListingSearchStore.cs:61`, `:65`, `:143`, `:742`; `ArtifactRepository.cs:307` | One rule, "who is shown", as SQL and as an expression; it does not look at the owner's state |
| Contact | `src/Dealoware.Api/Endpoints/ContactRelease.cs` (`ForGrantor`) | The single release rule for contact reads, the accept's answer, its replay and the signed deal; it does not look at `IsActive` |
| Moves | `src/Dealoware.Api/Moves/DealMoves.cs`; `Endpoints/WaitingAcceptEndpoints.cs` | The six moves, shared by the API and the assistant doorway; waiting accepts are decided behind sign-in |
| Listing removal | `src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:578`, `:628` | The owner's removal: claim, Open and Paused negotiations ended, their open offers cancelled, the listing removed, events. `GET` of a removed listing: 404, no body |
| Events | `src/Dealoware.Domain/Events/EngineEvent.cs`; `src/Dealoware.Api/Events/EventDeliveryPass.cs:347`, `:808` | 21 types. A suspended recipient gets no delivery, at the making and again at the sending |
| Pass | `src/Dealoware.Api/Platform/PlatformEndpoints.cs:362` | 409 `{"error":"The participant is not active."}` |
| Console | `src/Dealoware.Api/Admin/AdminEditEndpoints.cs` (`PatchParticipant`), `AdminEditPage.cs:348`, `AdminDeleteEndpoints.cs`, `AdminPlatformDefaultsEndpoints.cs` and its page, `AdminAuditPages.cs:197`, `AdminReturnPath.cs` | `isActive` is edited with `If-Match`, a claim and an audit row. A delete has two steps: an intent, then a one-use confirm token bound to the session and to the rows it will change. Default strategies is the newest page of its own |

The build of 13 December 2026 (`2e21a4f`) was read as a reference only. This design starts from `main`.

## 3. Design

### 3.1 The suspension and its reason

- `IsActive` stays the flag. Two new columns on `Participants`, both null: `SuspensionReason` (up to 500 characters) and `SuspendedAt`. They are set by the suspension and cleared by the reinstatement. The reason for a reinstatement is kept in the audit log only.
- The domain method `Deactivate()` becomes `Suspend(reason, now)`, and `Activate()` becomes `Reinstate()`. There is one application service, `ParticipantSuspension`, used by the edit route (4.1) and by the queue (3.8). In one transaction it claims the participant row, sets the columns, makes the wait of 3.5, stages the event of 3.6 and adds the audit row; after the commit it calls `CallerCheck.DropParticipant`.
- A reason is trimmed text of 1 to 500 characters without U+0000. Line breaks are kept.
- A participant deactivated before T24 is suspended with no reason: the answers of 3.2 then leave `reason` out.

### 3.2 What the suspended person gets, on every caller path

Today's status codes stay. What is new is a body on a 401 whose only cause is the suspension:

```json
{ "error": "This account is suspended.", "reason": "The reason the operator wrote." }
```

- `CallerCheck` checks the whole credential first (the key's hash and state; the token's signature, life, revocation and its key; the pass's signature, life and `jti`) and only then `IsActive`. When `IsActive` is the only failing point, it returns no caller, as now, and puts the participant's reason in the request's items. A wrong, revoked or expired credential, or a deleted participant, gets today's empty 401, so nobody without a working credential learns of a suspension.
- A new small middleware, `SuspendedAnswerMiddleware`, right after the speed limit, writes the body when the answer is 401, nothing has been written, and the item is present. No endpoint changes. `POST /auth/token` sets the same item.
- An assistant key, or a token from one, gets `error` only: the reason is for the person, not for their assistant (S6).
- A write that finds the participant suspended inside its own transaction (the claims of a start, a new listing, a strategy, a callback) answers today's empty 401; the next call gives the reason.

| Path | While suspended |
|------|-----------------|
| Key, token, `POST /auth/token` | 401 with the reason |
| A pass in hand | 401 with the reason |
| `POST /platform/passes` | 409 as built, `error` unchanged, plus `reason` |
| The assistant doorway | 401 with `error` only. No tool runs, and no doorway counter moves |
| Waiting accepts | They stay waiting; nobody can approve or reject them. They end with their offer, as built. After the reinstatement the person can decide them |
| Callbacks | No address can be added, challenged or proved, as built. Deliveries: 3.6 |
| The Platform's other powers over them | As built: no new bot (409); the contact email can be set and a bot's key replaced, and that key still cannot sign in |
| Reports and blocks (3.7, 3.9) | 401. Blocks they made earlier stay |

It acts at once on the copy that made the change and within one minute on the others (E6.6); refused checks are never kept, so a reinstatement acts on the next call.

The Platform has to be able to show the reason when a pass is refused, or E6.7 fails for people who use the website. This is the one field the Platform reads, and only at that refusal (3.10).

### 3.3 Search

One more condition in the one place of "who is shown" (`ListingSearchStore.WhoIsShownSql` and `WhoIsShown`):

```sql
AND a."OwnerParticipantId" NOT IN
  (SELECT p."Sub" FROM "Participants" AS p WHERE NOT p."IsActive" OR p."DeletedAt" IS NOT NULL)
```

- It covers suspended and removed owners, which ends the residue T12 recorded. `Sub` is never null, so `NOT IN` is safe.
- PostgreSQL reads the inner list once per statement (a hashed subplan). It is served by a new partial index, `IX_Participants_NotShown`, on `Sub` with the same condition. The listing indexes keep their form and use; the plan tests prove it.
- The same rule reaches the pages, `get_listing` and `list_artifacts` at the doorway, and the default-strategy read (`GetShownIntentAsync`), because all go through these two members.
- Listings keep their status. After a reinstatement they are found again at once. A flag written on each listing was rejected: it would go stale after a rollback or a change of owner.
- The owner's own reads and the operator's lists do not change.

### 3.4 Contact and signed deals

`ContactRelease.ForGrantor` gets one rule: when the grantor is suspended, the release holds no email and `verified: false`, the form T20 uses for an email that is not verified. It reaches, with no other change, both contact reads, the accept's answer and its replay, and a deal signed while the party is suspended. A reinstatement brings the email back on the next read. A deal signed before the suspension is never rewritten, and one signed during it stays without the email; the contact read then gives it. A deleted grantor stays sealed, as now.

### 3.5 Negotiations, offers and the start's race

- Suspension changes no negotiation, offer, listing, strategy or copy (section 9 asks about this). The other party can still accept, counter, decline or close. An accept makes the deal, with no email for the suspended party. The engine's own tasks (expiry, warnings, the pause limit) go on.
- **The race of T12's limit 2.** A start claims the listing row before it reads the owner. The suspension's transaction first updates the participant row, then takes the owner's unremoved listings with `SELECT ... FOR UPDATE` in `Id` order (nothing to do on SQLite, which has one writer). A start that already holds its listing commits first and counts as made before the suspension; one that comes later waits, then reads the owner as suspended and gets row 10. The start itself takes no new lock.
- Lock order, unchanged for the built paths: request key, participant, strategy, listing, negotiations, offers; T24 adds reports at the end.
- A move by the suspended person whose check came just before the suspension may still commit, within the minute of E6.6.

### 3.6 The event, and what a suspended participant receives

- New type `participant-suspended`, written by the suspension. `by` is `operator`; it names the recipient and nothing else: no reason text (T17's rule that messages carry no user-written text). Order group `p:{participant}`.
- New nullable column `EngineEvents.ParticipantSub`. `EngineEvent.Record` accepts an event with no negotiation and no listing for this type only with the operator as actor and a participant given; the safety-limit rule stays as it is. `PartiesOfAsync` returns that participant alone.
- It goes to the suspended person only: to the Platform for them, and to their proved callback addresses. It is the only type that both checks of the delivery pass let through for a suspended recipient; the check before the send looks the type up by `EventId`. A deleted recipient still gets nothing.
- Everything else to a suspended participant stays dropped, not held (T17's review C3): holding would stop the other party's messages in the same group.
- No other party is told. A reinstatement sends no event (E7.1 lists none).

### 3.7 Reports

`POST /reports`, for a signed-in person or their pass (the scope gate refuses an assistant key: 403).

| Body | Rule |
|------|------|
| `listingId` or `participantId` | Exactly one. `listingId` is a GUID, `participantId` a sub |
| `reason` | 1 to 1,000 characters after trimming, no U+0000 |

| Answer | When |
|--------|------|
| 201 `{ "id", "status": "open", "createdAt" }` | Stored |
| 200, the same body | The same person already has an open report about the same target; nothing new is stored |
| 400 `errors` | A body fault; your own listing; yourself |
| 401 | Not signed in, or suspended |
| 404 | No such listing or participant, or it is removed |
| 409 `{"error":"You have 100 reports waiting to be looked at."}` | The person already has 100 open reports |

- The answer repeats neither the reason nor the target. There is no route to read reports outside the console. Nothing is sent to the reported person, and no answer to anyone else says that a report exists.
- For T61 and T52: a person's data file never says who reported them (GA, the data file's rule); a report stays as the operator's record, with IDs.
- Concurrency: the caller's participant row is claimed first, so two equal reports give one row; a unique index also holds it.

### 3.8 The queue: dismiss, remove the listing, suspend the participant

All under `/admin/api/reports`, behind the admin session, the origin check and anti-forgery as every console route.

| Route | What |
|-------|------|
| `GET /admin/api/reports?status=&offset=&limit=` | Default `open`, oldest first. Each item: ID, time, kind, target (ID, name, state now), the target's owner for a listing, the reason, who reported, how many open reports the target has |
| `GET /admin/api/reports/{id}` | The same for one report, with an `ETag` |
| `POST /admin/api/reports/{id}/dismiss` | `If-Match`. This report becomes `dismissed` |
| `POST /admin/api/reports/{id}/suspend` | `If-Match`, `{ "reason" }`. Suspends the reported participant, or the reported listing's owner, through `ParticipantSuspension` (3.1) |
| `POST /admin/api/reports/{id}/removal-intent` | `If-Match`. Listing reports only. Answers what will change (the number of negotiations ended and offers cancelled, the deals that stay) and a confirm token |
| `POST /admin/api/reports/{id}/remove` | `If-Match`, `X-Admin-Confirm-Token`, `{ "reason" }`. Removes the listing |

- **Removal** does what the owner's own removal does, with the operator as the actor: Open and Paused negotiations are ended, their open offers cancelled, an Agreed one and its deal left alone, the listing removed, the built events staged with `by: operator`. The steps move out of `RemoveArtifact` into one shared service that both call. The console's existing delete stays as built.
- **The confirm token** is the built one (five minutes, one use, bound to the session), with its type `report-removal`, the report's ID, and a hash over the listing, its live negotiations and open offers with their versions. Anything changed since the intent: 409.
- **The owner sees the reason** (ADM-2). New nullable column `Artifacts.RemovalReason` (500 characters). `GET /artifacts/{id}` by the owner of a listing removed this way stays 404 and gains a body `{"error":"This listing was removed by the operator.","reason":"..."}`. Everyone else, and the owner's assistant, gets today's answer. The event tells the owner's website to look.
- **What an action settles.** A suspension or a removal settles the report and every other open report about the same target, with the outcome `suspended` or `removed`. A dismissal settles only its own report.
- **Refusals:** 404 unknown report; 409 for a report already decided or changed since it was read, a target already removed or already suspended (the operator then dismisses), or a used, expired or stale token; 428 without `If-Match`; 400 with `fields` for the reason. The texts follow `AdminDeny`.
- **Audit:** each action writes, in its own transaction, an `entity_edit` row for every report settled (its status before and after) and a row for the participant or the listing with the reason, tied by one correlation ID. An audit row never holds the report's text or who reported.

### 3.9 Blocking

| Route | What |
|-------|------|
| `POST /blocks` `{ "participantId" }` | 201 `{ "participantId", "createdAt" }`; 200 when already blocked; 400 for yourself or a body fault; 404 unknown or removed; 409 at 1,000 live blocks |
| `GET /blocks` | The caller's own live blocks, newest first |
| `DELETE /blocks/{participantId}` | 204, also when there was none |

- In `CheckStartAsync`, beside row 10: when the listing's owner has blocked the caller, the answer is the paused listing's 409, byte for byte. The blocked person is not told, there or elsewhere.
- One direction, as E6.8 says: the person who blocked can still start with the one they blocked. Negotiations that exist go on. The blocker's listings stay in search.
- A start that commits in the same instant as the block counts as made just before it. An assistant key is refused at these routes (403).

### 3.10 Data, privacy and logs

One migration, additive only, after `20261225170111_T63DefaultStrategies`: `<timestamp>_T24ReportsSuspensionBlocking`.

| Table | Change |
|-------|--------|
| `Participants` | `SuspensionReason` varchar(500) null, `SuspendedAt` null, index `IX_Participants_NotShown` |
| `Artifacts` | `RemovalReason` varchar(500) null |
| `EngineEvents` | `ParticipantSub` null, the length of `ActorSub` |
| `Reports` (new) | `Id`, `ReporterSub`, `SubjectKind` (`listing`, `participant`), `SubjectId`, `Reason` varchar(1000), `Status` (`open`, `dismissed`, `removed`, `suspended`), `CreatedAt`, `DecidedAt` null, `Version`; unique index on reporter and target where open; indexes on (`Status`, `CreatedAt`, `Id`) and on the target |
| `ParticipantBlocks` (new) | `Id`, `OwnerSub`, `BlockedSub`, `CreatedAt`, `RemovedAt` null; unique index on the pair where not removed. A removed block is marked, never deleted |

If another step's migration merges first, this one is made again with a later number; nothing else depends on the number. Lists to update with it: the migration pins, `DatabaseTableGrants.MayChange` (both new tables), `DatabaseCheck` (`CreatedAt` of both as created columns; `DecidedAt` and `RemovedAt` as changed ones; `HardDeleteTables` stays as it is), and `SqliteDateTimeOffsetRewrite.Columns` (the five new time columns). Nothing goes into `BaselineSchema`.

New field classes, denied to everyone not named:

| Class | Who |
|-------|-----|
| `ParticipantSuspensionReason` | The operator reads, writes, lists. The person reads their own. The Platform reads it (only 3.2's refusal uses it) |
| `ListingRemovalReason` | The operator reads, writes, lists. The listing's owner reads their own |
| `ReportReason` | The operator reads and lists. The reporter writes |
| `ReportReporter` | The operator reads and lists |
| `BlockedParticipant` | The person reads, writes and lists their own. The operator reads |

None may be shared outward, and none is open to an assistant or to the other party. The reason and the report's text are data: encoded on every page, never put in an address, a title or a prompt.

Logs: one Information line per suspension, reinstatement, report made, report decided and block, with IDs and the outcome. Never a reason, a report's text, who reported, or an email.

## 4. The console

1. **Participant edit.** `PATCH /admin/api/participants/{id}` takes a new field `reason`. It is required when `isActive` changes, and refused when it does not: 400 with `fields.reason`. The page keeps its two choices, Active and Suspended, and adds a reason box, shown when the choice changes, with the note "The person will read this. Do not write names, emails or phone numbers." for a suspension and "Kept in the audit log." for a reinstatement. Saving opens the built confirm dialog, which says what will happen: signed out everywhere within a minute, listings out of search, negotiations stay open. The version check, the claim and the audit row are the built ones; the audit row holds the state and the reason.
2. **Participant record.** Shows the reason and the time while the participant is suspended.
3. **Reports page,** `/admin/reports`, in the menu after Offers. Made as the Default strategies page is: server-rendered, its own script `console-reports.js`, a live region, usable by keyboard, with a filter by status and paging. For each report three buttons: Dismiss, Remove listing (listing reports only) and Suspend participant. Each opens a dialog; the last two ask for a reason, and the removal shows the intent's numbers. Links go to the target's and the reporter's record pages.
4. **Audit pages.** `Report` joins `AdminAuditPages.EntityTypes`, linked to the Reports page; the new fields get names.
5. `AdminReturnPath`, `AdminReturnQuery` and the route table of the denial tests get the new page and routes.

## 5. README, Postman and the contract

- **README:** "Authentication" and "Speed Limits" (the 401 body, `:165`, `:689`, `:944`), "The Platform, Bots and Passes" (the 409's `reason`), "Artifact API" (search, the owner's 404 body), "Negotiation API" (row 10, blocks, contact while suspended), "Events" (the type, who gets it), and a new section "Reports, Suspension and Blocking (T24)".
- **Postman:** a new folder `20-Reports-and-Blocks` in the negotiations collection: report, repeat, own listing, block, a start refused, unblock, a start made. It runs in CI with the others. Suspension needs the console and is covered by the tests of section 7.
- **Contract:** `contracts/platform/v1`: one message example for `participant-suspended` and two request examples, a pass reporting and a pass blocking, each with the next free number at merge; the README's notes on the pass 409 and on the 401 body. All changes only add; the contract stays v1. The exit tool's event table gets the new type.
- **Operator note:** `docs/ops/2026-12-26__devops__ops__t24-reports-suspension-operator-note.md`: how to suspend, reinstate and work through the queue, what the person sees, the release and the rollback.

## 6. Release and rollback

- Ordinary release: the migrate step, then the new copies. No new setting, secret, alarm or hosting change.
- During the switch old and new copies run together. The old release ignores the new columns and tables. A suspension made on a new copy stops the person on the old ones too, within the minute: they read the same flag.
- **Rollback:** the previous release runs on the new schema, without the migrate step (as T63's document says). Suspended people stay suspended. What is lost until the release returns: the reason in answers, search leaving those listings out, the contact rule, blocks at the start, and the queue; the rows stay. An unsent `participant-suspended` is dropped by the old release, never sent to anyone else.
- A person suspended again by the old release during a rollback may carry an old reason or none. The operator note says to check the suspended list after the return.

## 7. Tests

Each engine test carries its number. "PG" also runs on PostgreSQL in CI; the class is added to the list in `.github/workflows/ci.yml`.

| Test | HLS | What it proves |
|------|-----|----------------|
| T24-01 | A4 | Suspending and reinstating need a reason; each limit of the reason; `reason` without a change is refused; the reason and time are set and cleared |
| T24-02 | A4 | One audit row per change with the state and the reason; the version check gives 409 and 428; two saves at once give one change (PG) |
| T24-03 | E6.7 | Key, token, `POST /auth/token` and a pass each get 401 with the exact body; a participant with no stored reason gets `error` alone |
| T24-04 | E6.7 | A wrong, revoked or expired credential of a suspended person, and a deleted participant, get the empty 401 |
| T24-05 | E6.7, S6 | The assistant key and its token get `error` with no reason at both doorway routes; no tool runs and no counter moves |
| T24-06 | E6.7 | Every signed-in route of the app, taken from its route list, answers 401 to a suspended caller and changes nothing |
| T24-07 | E6.6, E6.7 | Two copies: refused at once on the one that made the change, within the kept time on the other; a reinstatement acts on the next call (PG) |
| T24-08 | E6.1, E6.7 | Pass issue: 409, the built `error`, the reason; the Platform's other routes as built |
| T24-09 | E5.5, E6.7 | A waiting accept cannot be decided while suspended, ends with its offer, and can be decided after the reinstatement |
| T24-10 | E6.7 | A suspended and a removed owner's listings are not in search, its count or its pages, `get_listing`, `list_artifacts` or the default-strategy read; they return with their status after the reinstatement (PG) |
| T24-11 | E2.1, E6.7 | The search plans still use the listing indexes, with many listings and some suspended owners (PG) |
| T24-12 | E4.1, E4.3 | Both contact reads, the accept's answer and its replay show no email while suspended, and show it again after |
| T24-13 | E4.4 | A deal signed during a suspension holds no email for that party and its signature is valid; one signed before is unchanged |
| T24-14 | E6.7 | Negotiations and offers are unchanged by a suspension; the other party can still accept, counter, decline and close |
| T24-15 | E3.1, E6.7 | A start against a suspended owner is 409, byte for byte as a paused listing (T12-07 with a reason added) |
| T24-16 | E3.1, E6.7 | Start and suspension at once: a start that held the listing first is kept; one that came later gets 409; no deadlock in repeated runs with starts, edits and removals (PG) |
| T24-17 | E7.1 | `participant-suspended`: one per suspension, to the person only, on the Platform and on their callback, signed, with no reason text; none for a reinstatement |
| T24-18 | E7.1 | Every other event to a suspended participant is still dropped at both checks, and the other party's go out |
| T24-19 | E7.1 | The contract example equals what the engine sends; the type is in every list tied to the types |
| T24-20 | E8.1 | Each answer of 3.7: listing, participant, repeat, own, unknown, removed, bad bodies, the limit of 100 |
| T24-21 | E8.1 | Two equal reports at once give one row (PG) |
| T24-22 | E8.1 | Nothing outside the console says that a report exists or who made it: the reported person's reads, events, search and the logs |
| T24-23 | E8.1, E6.3 | An assistant key gets 403 at reports and blocks; a pass may use them |
| T24-24 | A3 | The queue: open first and oldest first, paging, the filter, the count per target, the reporter shown |
| T24-25 | A3 | Dismiss: only this report, audited; a second dismiss gets 409 |
| T24-26 | A3, A4 | Suspend from a participant's report and from a listing's report: the same effects as 4.1; every open report about the target settled; the rows share one correlation ID |
| T24-27 | A3 | Remove: intent, token, reason; negotiations ended, offers cancelled, an Agreed one left; events `by: operator`; the owner's 404 shows the reason, nobody else's does |
| T24-28 | A3 | The token: missing, used, expired, of another session, of another record, or stale after an offer: refused, nothing changed |
| T24-29 | A3 | Removal against an accept and against the owner's own removal at once: one outcome, no half state (PG) |
| T24-30 | E6.8 | Block, list, unblock; yourself, unknown, repeated, the limit; another person's blocks are not reachable |
| T24-31 | E6.8 | The blocked person's start is 409, byte for byte as a paused listing; the other direction, existing negotiations and search are unchanged; after the unblock, 201 |
| T24-32 | all | The field policy for the five classes and every caller type; no reason, report text, reporter or email in any log line |
| T24-33 | all | The migration on both databases, up from T63 with data kept, and T63's queries on the new schema; grants, the database check and the SQLite rewrite tied to the model (PG) |
| T24-34 | A3, A4 | The page tests: the edit page's reason and dialog, the record page, the Reports page in each state, text encoded, the audit pages; every new route refused without a session, without anti-forgery and from another origin |
| T24-35 | A3, A4 | In the browser (`e2e/console/reports.spec.ts`, `edit.spec.ts`): suspend and reinstate, dismiss, remove, a conflict shown, keyboard only, axe clean |
| T24-36 | E8.1, E6.8 | The Postman folder in CI |

Tests on `main` that set the flag through the console, or name the method, get a reason and keep every check they have: `AdminEditApiTests`, `AdminEditDomainTests`, `AdminEditPageTests`, `AdminOfferHistoryTests`, `CallerCheckTests`, `CallerCheckPostgresTests`, `AdminRouteDenialTests`, `NegotiationStartRefusalTests`, `edit.spec.ts`. Run locally: the classes touched and the pinned-list classes. CI is the full run.

## 8. Order of building and settled points

One branch, `claude/t24-reports-suspension`, and one pull request. Three parts, in this order, each with its tests:

| Part | Contents | Tests |
|------|----------|-------|
| 1. Schema and suspension | The migration with the entities, all lists, pins and field classes; `ParticipantSuspension`; the edit route's `reason` with the least page change that keeps the page working (the reason box); the 401 body; the pass 409; search; contact; the start's race; the event and its contract example | 01 to 19, 32 (its classes), 33 |
| 2. Reports, queue API, blocks | `POST /reports`; the queue's routes; the shared listing removal and the owner's 404 body; blocks and the start's check; the two request examples; the Postman folder | 20 to 31, 32 (the rest), 36 |
| 3. Console and documents | The edit dialog and the record page; the Reports page; the audit pages; browser tests; README; the operator note; the closing record in `docs/verification/` | 34, 35 |

Settled here from the plan and the code, so not asked:

1. Suspension uses the flag and the console words that exist; there is no second state beside "not active".
2. A suspended person gets no reads either: sign-in is refused, as built for a deactivated one. Only the reason is new.
3. The status codes stay 401 and 409 (T18, T20); the reason comes in the body.
4. The reason is not in the event. The website shows it from the refused pass or the 401.
5. The Platform reads the suspension's reason and nothing more. E6.7 needs it, and E6.1's powers do not grow.
6. The operator sees who reported (PRD G4); nobody else does (E8.1).
7. A blocked person gets the paused listing's words, and listings stay in search (T12's hand-off; E6.8 names only the start).
8. Blocking works in one direction (E6.8).
9. Deliveries to a suspended person are dropped, not held, except the one that tells them (T17's review C3).
10. A person may report any listing or participant whose ID they have, without having negotiated with them (E8.1 sets no such condition).
11. The limits of 100 open reports and 1,000 blocks per person protect the queue and the start from abuse. They are constants, not settings.
12. A removal from the queue ends negotiations as the owner's own removal does; the console's older delete, which refuses while any exist, stays as built (T10's record).
13. The second look at a suspension is T55's; no text here promises one.

## 9. Question for the owner

**When someone is suspended in the middle of negotiations, what does the other person see?**

| Option | What happens | What would change in the build |
|--------|--------------|--------------------------------|
| (a) Nothing special. **Recommended** | The negotiation stays open and the other person is not told. They can still accept, decline or close. If they accept, the deal is made but shows no email until the suspension is lifted | Nothing: this document |
| (b) A short note | As (a), but the negotiation says "The other side cannot act right now", with no reason | One more yes-or-no field in the negotiation reads, its field class, README and tests (parts 1 and 3) |
| (c) Close them | Every open negotiation of the suspended person ends at once, and the other side is told that it was closed by the operator. Lifting the suspension does not bring them back | The suspension also ends the negotiations and cancels the offers, with events, in one transaction; more locks and race tests (part 1). Deals already made stay |

Why (a): the owner's answer of 21 December 2026 already expects deals to be made while a party is suspended, a suspension can be a mistake that is lifted the same day, and telling the other side would show that the person was suspended.
