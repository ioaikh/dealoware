# T18 — Task document: speed limits on every endpoint, faster token checks

| Field | Value |
|-------|-------|
| Step | T18 of the General Plan, version 13 (Stage 1) |
| Implements | High Level Specification, version 14, items **E6.5** and **E6.6**, and nothing else; with them the daily limit on starting negotiations (NEG-9, PRD decision 82, named in E6.5) and the two T11 limits accepted until T18 (T11 specification, section 5.10, items 7 and 8) |
| General Plan row | General Plan, version 13, row T18 |
| Depends on | T12, on `main`. Written on `main` at `3f053f1` (T14, T15 and T16 merged). T17 (pull request #128) is not merged yet; section 2.10 says how T18 covers its routes |
| Form | One short document in place of the architecture step, the specification and the plan, as for T14 to T16 |
| Source | The T18 part of the 13 December build (commit `2e21a4f`, migration `20261213171329_T18SpeedLimits`), checked against E6.5 and E6.6 and corrected where it falls short (section 5.1) |
| Status | Written from the 13 Dec code. Not built. The questions at the end wait for the owner's answers; section 2 gives the recommended answer where a question decides it |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 14. **The 13 Dec code** is commit `2e21a4f`. **Key** is a participant's API key (`dlw_...`). **Token** is a signed token from `POST /auth/token`. **Credential** is either. **Address** is the caller's network address as the engine sees it (2.2). **Copy** is one running engine process; production runs more than one against one database. **Counter** is a row of the new table `SpeedWindows`. **The cache** is the store of checked credentials of E6.6 (2.8).

The 13 Dec commit holds T14 to T24, T47, T49, T53 and T61 together. T18 takes only its own part: `SpeedLimitMiddleware`, `SpeedLimited`, `ISpeedGate` (`TakeCallAsync`, `TakeStartAsync`), `SpeedLimit`, `SpeedWindow`, `SpeedGate`, `SpeedWindowEntityConfiguration`, the migration, `CallerCheck`, the cache lines in `AuthHelper` and `AuthEndpoints`, the start's call in `NegotiationEndpoints`, and `SpeedLimitTests`. Left out as other steps' code: `TakeDoorwayAsync` and `DoorwayToolExecutor` (T22), `SuspensionMiddleware` and `AccountSuspendedException` (T24), `AssistantKeyGate`, the assistant-scope refusals and the open sign-up check (T20), the user pass (`UserPass`, `ValidatePass`) and the cache reads in `AssistantEndpoints` and `KnowledgeEndpoints` (later steps), the field check in the start (T61).

## 1. Scope

| Item | In short | Section |
|------|----------|---------|
| E6.5 | A speed limit on every endpoint, per key and per address. A refused caller is told when to retry. Limits that must agree across copies are counted in the database. The daily limit on negotiation starts is built here | 2.1 to 2.7, 2.9, 2.12 |
| E6.6 | Token checks that do not query the database on every request. A cancelled key or a suspended participant stops working within one minute | 2.8 |
| T11 limit 2 | No per-caller speed limit on search | 2.3, 2.11 |
| T11 limit 1 | Two or three of the largest listings on one search page can make every search for their words answer 422 | 2.11, question 4 |
| T17's routes | The callback routes and event churn under the per-caller limits, once T17 is merged | 2.10 |

## 2. What is built

### 2.1 Where limits are checked, and what `main` has today

`main` limits two routes only, with ASP.NET Core's in-process rate limiter (`AddRateLimiter`, `AuthRateLimitOptions`, `AuthRateLimiting`): `POST /auth/register` (10 a minute per address) and `POST /auth/token` (30 a minute per address), fixed windows, refused with 429, `Retry-After` and the body `{"error":"rate_limited","message":"Too many requests. Retry after the number of seconds in the Retry-After header.","retryAfterSeconds":N}`. The start-up line `[RateLimiting] AuthRegister: ..., AuthToken: ...` names them. Each copy counts on its own, so with two copies a caller gets twice the limit. Every other route has no limit. The admin sign-in has its own database-counted lockout (`AdminLockoutStore`), which T18 does not change.

T18 builds:

- **One counting step for every request** (`SpeedLimitMiddleware`), after `UseForwardedHeaders`, the admin host gate and routing, and before the endpoint runs. It reads the caller once (2.8), takes the counters that apply (2.3) in one database statement (2.4), and either lets the request on or answers 429 (2.6). The caller it read is kept on the request, so the endpoint's own sign-in check (`AuthHelper.GetAuthenticatedSub`) reuses it and does not check again.
- **The two auth limits move into the same database counters**, with the same numbers and the same configuration keys (`RateLimiting:AuthRegister:*`, `RateLimiting:AuthToken:*`), so they hold across copies (NFR-8). The in-process limiter and its policies are removed. The start-up line names every limit.
- **The daily start limit** inside the start's transaction (2.5).

### 2.2 Who is counted

**The address.** The address is `HttpContext.Connection.RemoteIpAddress` after `UseForwardedHeaders`, as `main` already sets it up (`ForwardedHeadersTrust`): only `X-Forwarded-For`, `ForwardLimit` 1, and only from a peer inside the configured private networks. The load balancer appends the address it saw as the last entry of `X-Forwarded-For`; with `ForwardLimit` 1 the engine takes that last entry only. So:

- An entry a caller writes into `X-Forwarded-For` itself sits to the left and is never read.
- A request that does not come from a trusted network keeps its own peer address; its `X-Forwarded-For` is ignored.
- This holds while only the load balancer can reach the engine, as the hosting already requires. If a content network or a second proxy is ever put in front, `ForwardLimit` and the trusted networks must change in the same release, or every caller is counted as the proxy's few addresses. T18 writes this beside `ForwardedHeadersTrust`.

Before counting, an IPv4 address written as IPv6 (`::ffff:a.b.c.d`) is taken as IPv4, and an IPv6 address is cut to its first 64 bits, since one subscriber usually holds a whole /64 and could otherwise use a new address for each request. The counter holds only the keyed HMAC of that text (`IIpHasher`, the admin lockout's), never the address. No address: the text `unknown` (tests only; behind the load balancer there is always one).

**The key.** A request is counted against a key only when its credential was checked and is valid (2.8):

- a key: that key's ID;
- a token: the ID of the key it was issued from. T18 adds that ID to every new token as the claim `dlw_key`. A token issued before T18's release has no such claim; until it expires (60 minutes at most, the token lifetime) it is counted under its participant.

A request with no credential, or with one that is not valid, is counted against its address only. It never makes a counter or a cache entry of its own (the 13 Dec code made a counter for the hash of any text in the `Authorization` header: section 5.1, S1).

### 2.3 The limits

| Limit | Counted per | Applies to | Window | Default (question 1) | Setting |
|-------|-------------|------------|--------|----------------------|---------|
| Calls | Key | Every counted request with a valid credential | 1 minute | 600 | `speed-key-per-minute` |
| Changing calls | Key | `POST`, `PUT`, `PATCH`, `DELETE` with a valid credential | 1 minute | 120 | `speed-key-changes-per-minute` |
| Searches | Key | `GET /search/artifacts` | 1 minute | 30 | `speed-key-searches-per-minute` |
| Calls | Address | Every counted request, signed in or not | 1 minute | 3,000 | `speed-address-per-minute` |
| Sign-up | Address | `POST /auth/register` | 1 minute | 10 (as today) | `RateLimiting:AuthRegister:PermitLimit` (configuration) |
| Tokens | Address | `POST /auth/token` | 1 minute | 30 (as today) | `RateLimiting:AuthToken:PermitLimit` (configuration) |
| Negotiation starts | Participant | `POST /negotiations` that would store a start | Any 24 hours | 100 | `negotiation-starts-per-day` |
| Callback adds | Participant | `POST /callbacks` (T17) | 1 hour | 10 | `callback-adds-per-hour` |

A request passes only if every limit that applies to it passes. The settings are engine settings rows, as the listing limit is (2.12). A missing row, or a value that is not a whole number from 1 to 1,000,000, uses the default, and one Warning line names the setting.

### 2.4 Counting in the database

- **One statement per request.** All the counters a request takes are taken in one `INSERT ... ON CONFLICT (Kind, Subject) DO UPDATE ... RETURNING` statement: a new row starts at 1; an existing row in the current window goes up by 1; a row from an older window starts again at 1 in the current one. The statement returns each counter's count, and the request is refused if any count is over its limit. PostgreSQL takes and updates each row under its row lock, so parallel requests on any number of copies get distinct counts, and exactly the limit's number pass in a window. SQLite (tests) has the same statement and one writer at a time. The rows of one statement are always written in the same order (kind, then subject), so two statements cannot wait on each other.
- **The statement runs on its own**, outside any transaction of the request, so a counter's row lock is held for that statement only.
- **Windows are fixed and aligned to the clock**: the minute (or hour) as the database's clock (`now()` on PostgreSQL) gives it, so every copy agrees on where a window starts whatever its own clock says. A caller can send up to twice a limit across the boundary of two windows; that is accepted (as T17 accepts it for its challenge limits).
- **Refused requests are counted too.** The count may pass the limit within a window; it starts again at the next window. This keeps the statement one unconditional write with no retry loop (the 13 Dec code read, then updated conditionally, and after eight lost races refused the caller for a full minute: section 5.1, S4).
- **Cost per request.** One write statement of one to four small rows. The settings are read once a minute per copy, not per request (the 13 Dec code read two settings rows on every request). With the cache (2.8), a signed-in request makes one database statement before its endpoint runs, against two lookups on `main` today.
- **If the statement fails** (the database is unreachable or the statement times out after 2 seconds), the request is refused with 503, `Retry-After: 5`, `{"error":"Try again shortly."}`, and one Warning line. The engine fails closed (NFR-8); an engine that cannot reach its database could not answer the request anyway.
- **Table growth and clean-up.** One row per subject and kind: one per address seen in the last two hours, and at most three per key and one per participant. A background task, on every copy, every 10 minutes, deletes counters whose window started more than two hours ago, at most 5,000 rows per statement until none is left. The delete's own condition names the old window, so a row that a request has just moved into the current window is not deleted; a request that finds its row deleted inserts a new one at 1. No raw address or key is ever stored, and an address leaves the table within about two hours (GA section 9's data table: "expire on their own within days").

### 2.5 The daily start limit (NEG-9)

- **Counted from the negotiations themselves**, not from a counter: the starts of the caller in the last 24 hours are the negotiations whose initiating party (`PartyAParticipantId`) is the caller and whose `CreatedAt` is within the last 24 hours, soft-deleted ones included. This is exact for "any 24 hours" (the 13 Dec code used one fixed window of 24 hours from the first start, so up to twice the limit could start in a short time: section 5.1, S7). A new index on (`PartyAParticipantId`, `CreatedAt`) keeps it one index read.
- **Where.** Inside the start's transaction, after T16's receipt claim (which must stay the first statement) and before the listing's claim: the caller's participant row is held (as T17's callback add holds it), then the starts are counted. Two starts by one caller at once therefore count one after the other, and the limit cannot be passed under parallel requests. The order (receipt, participant, listing) is the same as every other path that holds a participant and its listings; the build checks that no path holds them the other way round.
- **Only a start that is stored counts.** A refused start stores no negotiation, so it counts nothing; a start that fails after the check rolls back with its row.
- **Over the limit:** 429 with `Retry-After` set to the seconds until the oldest of the counted starts is 24 hours old, and `{"error":"start_limit","message":"You have reached the number of negotiations you may start in 24 hours. Retry after the number of seconds in the Retry-After header.","retryAfterSeconds":N}`. Nothing is stored.

### 2.6 The refusal

- **Status and header.** 429, `Retry-After` in whole seconds, at least 1: for a per-minute or per-hour limit, the seconds to the end of the window; for the start limit, as 2.5.
- **Body.** The shape `main` already uses for its auth limits: `{"error":"rate_limited","message":"Too many requests. Retry after the number of seconds in the Retry-After header.","retryAfterSeconds":N}`, with `application/json`. The body does not say which limit was reached or its number (question 2). The start limit has its own `error` value (2.5), since waiting a minute does not help.
- **No counts on other answers.** No `RateLimit-*` headers on answers that pass (question 2).
- **Logs.** One Information line the first time a subject passes a limit in a window (the statement's count is then the limit plus one), with the limit's name, the masked address (`AuthRateLimiting.MaskIp`), the route name and the seconds to wait. Never the key, the token or the full address. Later refusals in the same window write nothing, so a flood does not flood the logs.

### 2.7 What is not counted

| Route | Counted? | Why |
|-------|----------|-----|
| `GET /health`, `GET /health/ready` | No | The load balancer and the container check call them; a 429 or a database write there could take a healthy copy out of service |
| Static files served before the counting step (the signed-out admin files) | No | Served before routing; no database work |
| The admin host (`/admin/...`) | Per address only (question 3) | The operator signs in with a session, not a key. The sign-in keeps its own lockout. The admin session check is not cached (2.8) |
| Everything else, `GET /events/keys` (T17) and any route without sign-in included | Yes, as 2.3 | "Every endpoint" (E6.5) |

**Body sizes.** With the limits, every route gets a bound on the size of its body, since `main` keeps Kestrel's default of about 30 MB everywhere. Listing create and edit keep a bound that still takes the largest listing the validator accepts (T11-55 must still pass); every other route takes at most 1 MB. Over it: 413, nothing read further.

### 2.8 Faster token checks (E6.6)

Code: `CallerCheck`, now a service each copy holds once (not a static class, so tests do not share it), `AuthHelper`.

- **What is kept.** After a credential is checked in full, the result is kept in memory for **50 seconds**, under the SHA-256 of the credential: the participant's sub and ID, the key's ID, and, for a token, its `jti` and expiry. A token's entry never outlives the token: it lasts until the earlier of 50 seconds and the token's expiry, and an expired token is refused even if an entry is found.
- **The full check** for a token: signature, lifetime, its `jti` not revoked, the key in `dlw_key` not revoked, the participant active and not deleted. For a key: the key found and not revoked, the participant active and not deleted. So a token from a cancelled key stops working with the key (on `main` today it works until it expires, up to 60 minutes: section 5.1, S11).
- **The bound.** A key cancelled, a token revoked or a participant deactivated at any moment is refused by every copy within 50 seconds plus the time of the check that filled the entry: within one minute (E6.6). On the copy that made the change it is refused at once: revoke and rotate drop the key's entries; revoke by `jti` drops that token's entry (the cache is also indexed by `jti`); the operator's deactivation or deletion of a participant drops that participant's entries (the cache is also indexed by participant).
- **Only valid results are kept.** A credential that fails the check is not kept, so random credentials cannot fill memory; their cost is bounded by the address limit. The cache holds at most 100,000 entries (`SizeLimit`), each of size 1; past that the oldest go first.
- **Routes that always check in full.** A route that makes or changes a credential, or makes the engine send to an address, never uses a kept result: `POST /auth/revoke`, `POST /auth/rotate-key` (`POST /auth/token` already checks the key in full), and with T17 `POST /callbacks`, `POST /callbacks/{id}/challenge` and `POST /callbacks/{id}/prove`. Otherwise a key cancelled on one copy could, within the minute, use another copy to make itself a new key or a callback address that outlives it (section 5.1, S10). These routes are few and rare; the full check is two lookups, as today.
- **The admin console is not cached.** Its session check keeps reading the database on every request, so a sign-out, a lock or a password change acts at once. E6.6 is about participants' credentials.
- **Suspension.** `main` has deactivation (`IsActive` false) by the operator; T24 adds suspension. Both are part of the participant check, so both stop within the same bound.

### 2.9 Request keys (T16) and the limits

- **A replay is a request.** It passes the counting step like any other and counts against the key, the address and, for the seven deal actions, the changing calls. A replay costs the engine a read, so it is not free.
- **A replay is not a start.** T16 answers a repeated start from its receipt, before the start's own checks; no negotiation is stored, so the daily start limit does not count it (2.5), and a caller at its daily limit still gets the stored answer of a start it made.
- **A 429 is never stored as a receipt.** The counting step refuses before the endpoint runs; the start limit's 429 is a refusal, and T16 stores no refusal. A repeat after the wait is judged again.

### 2.10 T17's routes, once both are merged

T17 (pull request #128) adds `POST /callbacks`, `POST /callbacks/{id}/challenge`, `POST /callbacks/{id}/prove`, `GET /callbacks`, `DELETE /callbacks/{id}`, `GET /events/keys` (no sign-in) and `GET /admin/api/events/undelivered`. T17 keeps its own limits on outbound calls: 5 challenges an hour per address, 10 an hour per participant, at most 4 challenge calls at once per copy (503), and 5 tries per code. T18 adds, whichever of the two is merged second:

- Every T17 route passes the counting step: per address; with a credential also per key, and the four changing routes as changing calls. `GET /events/keys` is counted per address; the admin route as 2.7.
- **Add churn.** Each add looks a name up. Adding and removing addresses in a loop is bounded by the per-participant limit of 10 adds an hour (2.3), counted in `SpeedWindows`, beside T17's cap of 5 addresses at once.
- **Event churn.** Events come only from changes. One key's changes are bounded by 120 changing calls a minute, and the negotiations one participant opens towards others by the daily start limit. A participant who places and withdraws offers in a loop still makes the other party's receiver get up to about two events a second; T17 delivers one send at a time, so such a party can slow others' deliveries. That is a limit of T17's delivery order, named in 5.3.
- **The fresh-check routes** of 2.8 include add, challenge and prove.
- **One body for 429.** T17's challenge refusal answers 429 with `{"error":"<sentence>"}`. T18 gives it the body of 2.6 (keeping `Retry-After`), so a caller reads one shape for every 429. T17's 503 stays as it is.
- T17's own counter table (`CallbackChallengeWindows`) stays; T18 does not move it.

### 2.11 T11's two limits

- **Limit 2 (no per-caller speed limit on search)** is closed by the search limit per key (2.3), on top of the calls per key and per address. A key cannot get round it by asking for new tokens, since a token counts against its key (2.2). What stays true: one caller whose every search takes the full 2 seconds can still hold one of a copy's search places (T11's `Search:Places`, 1 per copy in production) for a large part of a minute. That is named in 5.3.
- **Limit 1 (the 422 on a page of the largest listings)** is not a speed limit, and the 13 Dec code does nothing for it. Question 4 asks how T18 closes it. The recommended answer: **a size budget per search page.** Before a page is loaded, one indexed count reads how many stored parts (entities, properties, values, time periods) each of its listings has. The page keeps listings, in order, while their parts fit a fixed budget, always at least one; the cursor continues from the last listing kept, so the next page starts where this one stopped. The 2-second limit then covers the find, and the load of a page within the budget. The budget is set in the build from a measurement on PostgreSQL with T11-55's largest listing, so that a page of the largest listings loads well within the limit. A page can hold fewer listings than `limit` asked for; the answer's shape does not change.

### 2.12 Settings and the operator

- The six engine settings rows of 2.3 get admin routes as the listing limit and the pause limit have, under `/admin/api/settings/engine/`: `GET` and `PATCH` for `speed-key-per-minute`, `speed-key-changes-per-minute`, `speed-key-searches-per-minute`, `speed-address-per-minute`, `negotiation-starts-per-day` and `callback-adds-per-hour`, each a whole number from 1 to 1,000,000, each change audited as the others are. No console page.
- A change applies on every copy within a minute (the settings are read once a minute).
- The two auth limits stay in configuration, as today.

### 2.13 The database change

Migration `20261213171329_T18SpeedLimits` (the 13 Dec ID, in `main`'s style), additions only:

| Table | Columns | Keys and indexes |
|-------|---------|------------------|
| `SpeedWindows` (new) | `Kind` text ≤ 16; `Subject` text ≤ 64 (an address HMAC, a key ID, or a participant ID); `WindowStartedAt` required; `Count` int | Primary key (`Kind`, `Subject`); `IX_SpeedWindows_WindowStartedAt` for the clean-up |
| `Negotiations` | none | `IX_Negotiations_PartyAParticipantId_CreatedAt` (new) |

The lists that follow the schema gain the new table: `DatabaseTableGrants` (`SpeedWindows` on the may-change list, beside the admin lockout's tables), `DatabaseCheck.CreatedColumns`, `SqliteDateTimeOffsetRewrite`. The 13 Dec table's `Id` column is dropped: the pair (`Kind`, `Subject`) is the key the statement of 2.4 needs. No raw SQL in the migration.

## 3. Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| Count a key after its credential is checked, by the key's ID | A caller cannot reset its count with new tokens or fill the table with random text | The hash of whatever the `Authorization` header holds, before any check (the 13 Dec code) |
| A token carries the ID of its key | One key, one count; a cancelled key stops its tokens | Counting tokens by their own text |
| One `INSERT ... ON CONFLICT ... RETURNING` for every counter of a request | One round trip; exact under parallel requests on any number of copies; no retry loop | A read, then a conditional update, up to eight tries (the 13 Dec code) |
| Windows aligned to the database's clock | Every copy agrees on the window | Windows starting at each subject's first call (the 13 Dec code) |
| Fixed windows for the per-minute limits | One row, one statement; twice a limit across a boundary is accepted | A sliding window, which needs more rows or a second count |
| The start limit counted from the negotiations of the last 24 hours | Exact for any 24 hours; nothing extra to keep | One fixed 24-hour window (the 13 Dec code) |
| The address after `UseForwardedHeaders` with `ForwardLimit` 1; IPv6 by /64; stored as HMAC | The load balancer's own entry, not the caller's; no new address per request; no raw address kept | The left-most `X-Forwarded-For` entry, which the caller writes |
| A 50-second cache of valid results only, sized, per copy | Within E6.6's minute with room; random credentials cost no memory | One minute, unbounded, failures kept too (the 13 Dec code) |
| Credential and callback routes always check in full | A key cancelled elsewhere cannot make a key or an address that outlives it | Caching every route (the 13 Dec code) |
| Fail closed with 503 when the counter cannot be written | NFR-8 | Letting requests through uncounted |
| Health not counted | A refused health check takes a healthy copy away | Counting it (the 13 Dec code) |
| One 429 body, `main`'s auth body | Callers already parse it | A new body |
| A size budget per search page (question 4, recommended) | Closes T11's limit 1 with no change to the answer's shape and no change to what may be listed | A smaller largest listing; leaving the limit open |

**Release and rollback.** The migration adds one table and one index. The previous release maps neither; its API runs on the new schema as before, and its migrate step refuses a database holding a table in neither of its lists, as with T13's to T16's tables, so a rollback skips that step. During a deploy overlap or after a rollback, the previous release counts only its two auth limits, per copy, and caches nothing; its tokens carry no `dlw_key` and are counted under their participant until they expire (2.2). Counters left by T18 are ignored by it and deleted by T18's clean-up after a roll-forward. Nothing needs filling in later.

## 4. Tests

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T18-01 | Over the calls per key: 429, `Retry-After` from 1 to 60, the body of 2.6; the next window passes | `SpeedLimitTests` |
| T18-02 | Changing calls and searches per key, each with its own limit; a `GET` is not a changing call | the same |
| T18-03 | The address limit across two participants' keys from one address; requests with no credential or a wrong one counted per address only | the same |
| T18-04 | A token counts against its key: ten new tokens from one key do not raise its allowance; an old token without `dlw_key` counts under its participant | the same |
| T18-05 | A wrong credential makes no counter and no cache entry | the same |
| T18-06 | The address: a caller's own `X-Forwarded-For` entries are ignored; from an untrusted peer the header is ignored; IPv6 by /64; `::ffff:` IPv4 as IPv4; only the HMAC in the table | `SpeedAddressTests` |
| T18-07 | PostgreSQL: 3 engine hosts on one database, 60 parallel requests against a limit of 25: exactly 25 pass; register and token limits hold across hosts | `SpeedLimitPostgresTests` |
| T18-08 | The window follows the database's clock; `Retry-After` is the seconds to its end | the same |
| T18-09 | The counter cannot be written: 503, `Retry-After: 5`, one Warning line; `/health` still answers | `SpeedLimitTests` |
| T18-10 | `/health` and `/health/ready` never counted or refused; the admin host per address only | the same |
| T18-11 | Clean-up deletes counters older than two hours, in batches; a counter just moved into the current window survives a delete that runs at once | `SpeedCleanupTests` (both databases) |
| T18-12 | One log line per subject and window, with no key, token or full address | `SpeedLimitTests` |
| T18-13 | The start limit: at the limit, 429 `start_limit` with `Retry-After` to the oldest start's 24 hours; a start 24 hours and one second after the oldest passes; a refused start is not counted; soft-deleted negotiations are | `StartLimitTests` |
| T18-14 | A T16 replay of a start at the daily limit gets its stored 201; a replay counts as a call | the same |
| T18-15 | PostgreSQL: 10 parallel starts by one caller one below the limit: exactly one stored | `StartLimitPostgresTests` |
| T18-16 | E6.6: a second call with the same key or token makes no lookup of keys, participants or revoked tokens | `CallerCheckTests` (with the command counter) |
| T18-17 | A key cancelled, a token revoked by `jti`, a participant deactivated by the operator: refused at once on the copy that changed it, and by another copy within 50 seconds (the cache's clock moved in the test) | the same, and `CallerCheckPostgresTests` with two hosts |
| T18-18 | A token from a cancelled key is refused within the bound; an expired token is refused even with an entry | `CallerCheckTests` |
| T18-19 | Rotate and revoke with a key cancelled on another host: 401 at once, no new key made | `CallerCheckPostgresTests` |
| T18-20 | The cache holds at most its size; failures are not kept | `CallerCheckTests` |
| T18-21 | The settings: admin read and change, audited, out-of-range refused; a missing or bad row uses the default with one Warning line; a change applies within a minute | `AdminSpeedSettingsTests` |
| T18-22 | Body sizes: 413 over 1 MB on a non-listing route; T11-55's largest listing still created and edited | `BodySizeTests`, T11-55 |
| T18-23 | T11 limit 1, as question 4 is answered (recommended: three of the largest listings on one page: 200 within the time limit, a shorter page, the cursor continues with none lost or repeated) | `ListingSearchPageBudgetTests` (PostgreSQL for the time) |
| T18-24 | With T17 merged: callback adds per participant; the fresh check on add, challenge and prove; T17's 429 in the shared body | `CallbackSpeedTests` |
| T18-25 | The migration is last in every pinned list; no pending model change; the release check passes; the routes pinned | the migration-pin tests, `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests`, `AdminRouteTable` |

Tests run with high limits by default (as `appsettings.Development.json` already does for the auth limits), and each limit test sets its own. CI's PostgreSQL job adds the `...PostgresTests` classes above to its filter.

## 5. Review findings and the owner's decisions

### 5.1 The 13 Dec code checked against E6.5 and E6.6

| No. | Clause | What the 13 Dec code does | Falls short because | How section 2 meets it |
|-----|--------|---------------------------|---------------------|------------------------|
| S1 | E6.5, per key | Counts the SHA-256 of whatever text follows `Bearer` or `ApiKey`, before any check | Each new token is a new "key", so a caller resets its count by asking for tokens; random text makes a new row per request | 2.2 |
| S2 | E6.5, per address | 100,000 a minute per address | About 1,700 a second from one address: a flood guard, not a limit | 2.3, question 1 |
| S3 | E6.5, counted in the database across copies | The two auth limits stay in the in-process limiter | With two copies, twice the limit (NFR-8) | 2.1 |
| S4 | E6.5, counted in the database | Read, then conditional update, up to 8 tries; after 8 lost races, refused with `Retry-After` 60 | A busy caller under the limit can be refused for a minute; up to six statements per request with the two settings reads | 2.4 |
| S5 | E6.5, every endpoint | Counts `/health` and `/health/ready` | A 429 or a database fault on the health check takes a healthy copy out | 2.7 |
| S6 | E6.5 (data table: expire within days) | No clean-up | The table grows with every address and every random credential, forever | 2.4 |
| S7 | NEG-9 ("100 in any 24 hours", as the plan's note says) | One fixed 24-hour window from the first start | Up to 200 starts in a short time across the window's end | 2.5 |
| S8 | E6.5, the operator sets the sizes | Settings rows with no admin route | The numbers can only be changed in the database by hand | 2.12 |
| S9 | E6.6, memory | A static, unbounded cache that keeps failed checks too | Random credentials fill memory; tests share one cache | 2.8 |
| S10 | E6.6, a cancelled key stops | Rotate and revoke use the cache | A key cancelled on one copy can, within the minute, rotate on another copy into a new key that never stops | 2.8 |
| S11 | E6.6, a cancelled key stops within one minute | Tokens carry no key; a cancelled key's tokens keep working (as on `main`) | Up to 60 minutes, not one | 2.2, 2.8 |
| S12 | E6.6 | A cached token is used before its lifetime is checked; revoke by `jti` drops nothing | An expired token works up to a minute more; a revoked one too, even on the copy that revoked it | 2.8 |
| S13 | T11 limit 1 | Nothing | The 422 on large pages stays | 2.11, question 4 |
| S14 | T11 limit 2 | The per-key limit, bypassable as S1 | A caller still has no effective search limit | 2.3, 2.11 |
| S15 | Tests | Three tests, SQLite only | No parallel requests, no second copy, no window edge, no cache bound | Section 4 |

What the 13 Dec code has right and T18 keeps: the counters in one database table shared by every copy; the address stored as the keyed HMAC; 429 with `Retry-After` and `main`'s body; the start limit counted only when the start will be stored, inside its transaction; the cache's one-minute idea, and revoke and rotate dropping their entry on their copy.

### 5.2 The owner's decisions

None yet. The questions below are open; section 2 is written to the recommended answers.

### 5.3 Deviations from the 13 Dec code, and limits as planned

- Every row of 5.1 is a deviation from the 13 Dec code.
- Twice a per-minute limit can pass across the boundary of two windows.
- A shared address (an office, a mobile carrier) shares the address limit: 3,000 a minute recommended.
- A caller whose searches each take the full 2 seconds can still hold one of a copy's search places for much of a minute within the search limit (2.11).
- A participant can make the other party's receiver get up to about two events a second; T17 sends one at a time, so this can slow other deliveries (2.10).
- A flood from many addresses still reaches the engine and the database (one write per request); an edge limit in front of the engine is question 5.
- Old tokens without `dlw_key`, for at most 60 minutes after the release, are counted per participant and do not stop with their key.
- The Platform (T20) will call from few addresses for many users; T20 must give its caller its own limits and take it out of the address limit.

## 6. What T18 does not include

| Left out | Step |
|----------|------|
| The Platform as a caller, bots and their keys, key scopes; the Platform's own limits | T20 |
| The doorway's daily action limit (`TakeDoorwayAsync` in the 13 Dec code) | T22 |
| Suspension with a reason | T24 |
| Search without sign-in, and its limits per visitor | T39 |
| An edge limit at the load balancer (question 5) | Not planned here |
| A console page for the speed settings | Not planned here |
| Faster delivery or fair order between receivers | A later step after T17 |

## Questions for the owner

**Question 1. What numbers should the limits start at?** Every number can be changed later by the operator without a release.

- (a) Per key: 600 calls a minute, of which at most 120 change something and at most 30 are searches. Per address: 3,000 calls a minute. Sign-up 10 and tokens 30 a minute per address, as today. 100 negotiation starts in any 24 hours per participant. 10 callback adds an hour per participant.
- (b) The 13 Dec numbers only: 600 a minute per key, 100,000 a minute per address, 100 starts a day; no separate limits for changes, searches or callback adds.
- (c) Tighter: 300 a minute per key, 60 changes, 20 searches, 1,000 per address; the rest as (a).

Recommended: (a). One busy bot fits well inside it, while a single caller can no longer flood search, flood the other party with events, or hide behind one address.

**Question 2. What do callers see about the limits?**

- (a) The README publishes the per-key, change, search and start numbers; a refused call gets 429 with `Retry-After`; nothing on calls that pass.
- (b) As (a), and every answer also carries `RateLimit-Limit`, `RateLimit-Remaining` and `RateLimit-Reset` headers.
- (c) Nothing published; only 429 with `Retry-After`.

Recommended: (a). Bot builders can plan to the numbers and retry correctly; extra headers on every call cost a little on every call and can come later.

**Question 3. Which routes are left out of the limits?**

- (a) Only the health checks. The admin console is counted per address with the address limit, never per key, and keeps its sign-in lockout.
- (b) The health checks and the whole admin console.
- (c) Nothing left out, the health checks included.

Recommended: (a). A refused health check would take a working copy out of service, while the admin console, open on the internet, still gets a flood guard that one operator never reaches.

**Question 4. How should T18 close T11's limit 1, where two or three of the largest listings on one search page make every search for their words fail with 422?**

- (a) A size budget per page: a page stops early when its listings reach a fixed size, always holding at least one, and the next page continues from there. What may be listed does not change.
- (b) A smaller largest listing: create and edit refuse a listing above a new, lower size. Existing larger listings stay until edited.
- (c) Leave the limit open and move it to the growth step that reaches 10 million listings.

Recommended: (a). It removes the 422 without changing what anyone may list or the shape of the answer; a page can just hold fewer results.

**Question 5. Should an edge limit at the AWS load balancer (an AWS WAF rate rule) come with T18?** It stops floods before they reach the engine and its database. It is an infrastructure change with its own release and a monthly cost: a few dollars a month plus a fee per million requests.

- (a) Not in T18. Decide it before the invite beta, with the admin edge limit already planned as a follow-up.
- (b) Yes, as its own infrastructure release after T18, with its cost shown for your OK before deploy.

Recommended: (a). T18's limits meet E6.5 in the engine at no cost, and there is no traffic yet that needs an edge limit; the follow-up already has a date before the beta.
