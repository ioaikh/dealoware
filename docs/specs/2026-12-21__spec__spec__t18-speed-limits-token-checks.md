# T18 — Task document: speed limits on every endpoint, faster token checks

| Field | Value |
|-------|-------|
| Step | T18 of the General Plan, version 13 (Stage 1) |
| Implements | High Level Specification, version 14, items **E6.5** and **E6.6**; with them the daily limit on starting negotiations (NEG-9, PRD decision 82, named in E6.5), the two T11 limits accepted until T18 (T11 specification, section 5.10, items 7 and 8), and one fix of a defect on `main` in the token checks it rebuilds (revoking a token, 2.8). Nothing else |
| General Plan row | General Plan, version 13, row T18 |
| Depends on | T12, on `main`. Written on `main` at `3f053f1` (T14, T15 and T16 merged). T17 (pull request #128) is not merged yet; section 2.10 says how T18 covers its routes |
| Form | One short document in place of the architecture step, the specification and the plan, as for T14 to T16 |
| Source | The T18 part of the 13 December build (commit `2e21a4f`, migration `20261213171329_T18SpeedLimits`), checked against E6.5 and E6.6 and corrected where it falls short (section 5.1) |
| Status | Written from the 13 Dec code, then revised after an independent review (section 5.2). The owner answered the questions on 21 December 2026 (section 5.3); being built on branch `claude/t18-speed-limits` |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 14. **The 13 Dec code** is commit `2e21a4f`. **Key** is a participant's API key (`dlw_...`). **Token** is a signed token from `POST /auth/token`. **Credential** is either. **Address** is the caller's network address as the engine sees it (2.2). **Copy** is one running engine process; production runs more than one against one database. **Counter** is a row of the new table `SpeedWindows`. **The cache** is the store of checked credentials of E6.6 (2.8).

The 13 Dec commit holds T14 to T24, T47, T49, T53 and T61 together. T18 takes only its own part: `SpeedLimitMiddleware`, `SpeedLimited`, `ISpeedGate` (`TakeCallAsync`, `TakeStartAsync`), `SpeedLimit`, `SpeedWindow`, `SpeedGate`, `SpeedWindowEntityConfiguration`, the migration, `CallerCheck`, the cache lines in `AuthHelper` and `AuthEndpoints`, the start's call in `NegotiationEndpoints`, and `SpeedLimitTests`. Left out as other steps' code: `TakeDoorwayAsync` and `DoorwayToolExecutor` (T22), `SuspensionMiddleware` and `AccountSuspendedException` (T24), `AssistantKeyGate`, the assistant-scope refusals and the open sign-up check (T20), the user pass (`UserPass`, `ValidatePass`) and the cache reads in `AssistantEndpoints` and `KnowledgeEndpoints` (later steps), the field check in the start (T61).

## 1. Scope

| Item | In short | Section |
|------|----------|---------|
| E6.5 | A speed limit on every endpoint, per key and per address. A refused caller is told when to retry. Limits that must agree across copies are counted in the database. The daily limit on negotiation starts is built here | 2.1 to 2.7, 2.9, 2.12 |
| E6.6 | Token checks that do not query the database on every request. A cancelled key or a suspended participant stops working within one minute | 2.8 |
| A defect on `main` | `POST /auth/revoke` with a token ID revokes any token, not only the caller's | 2.8, question 7 |
| T11 limit 2 | No per-caller speed limit on search | 2.3, 2.11 |
| T11 limit 1 | Two or three of the largest listings on one search page can make every search for their words answer 422 | 2.11, question 4 |
| T17's routes | The callback routes and event churn under the per-caller limits, once T17 is merged | 2.10 |

## 2. What is built

### 2.1 Where limits are checked, and what `main` has today

`main` limits two routes only, with ASP.NET Core's in-process rate limiter (`AddRateLimiter`, `AuthRateLimitOptions`, `AuthRateLimiting`): `POST /auth/register` (10 a minute per address) and `POST /auth/token` (30 a minute per address), fixed windows, refused with 429, `Retry-After` and the body `{"error":"rate_limited","message":"Too many requests. Retry after the number of seconds in the Retry-After header.","retryAfterSeconds":N}`. The start-up line `[RateLimiting] AuthRegister: ..., AuthToken: ...` names them. Each copy counts on its own, so with two copies a caller gets twice the limit. Every other route has no limit. A request with no credential costs no database work today, and a token with a bad signature is refused before any lookup (`JwtService.ValidateTokenAsync`). The admin sign-in has its own database-counted lockout (`AdminLockoutStore`), which T18 does not change.

T18 builds:

- **One counting step for every request** (`SpeedLimitMiddleware`), after `UseForwardedHeaders`, the admin host gate and routing, and before the endpoint runs. In order: the copy's own memory is asked whether the address is already over its limit (2.4), with no database work; the caller's credential is read once (2.8); then every counter that applies (2.3) is taken in one database statement, unless the copy's memory already refuses it. The caller it read is kept on the request, so the endpoint's own sign-in check (`AuthHelper.GetAuthenticatedSub`) reuses it and does not check again.
- **The two auth limits move into the same database counters**, with the same numbers and the same configuration keys (`RateLimiting:AuthRegister:*`, `RateLimiting:AuthToken:*`), so they hold across copies (NFR-8). The in-process limiter and its policies are removed. The start-up line names every limit.
- **The daily start limit** inside the start's transaction (2.5).

### 2.2 Who is counted

**The address.** The address is `HttpContext.Connection.RemoteIpAddress` after `UseForwardedHeaders`, as `main` already sets it up (`ForwardedHeadersTrust`): only `X-Forwarded-For`, `ForwardLimit` 1, and only from a peer inside the configured private networks. The load balancer appends the address it saw as the last entry of `X-Forwarded-For`; with `ForwardLimit` 1 the engine takes that last entry only. So:

- An entry a caller writes into `X-Forwarded-For` itself sits to the left and is never read.
- A request that does not come from a trusted network keeps its own peer address; its `X-Forwarded-For` is ignored.
- This holds while only the load balancer can reach the engine, as the hosting already requires. If a content network or a second proxy is ever put in front, `ForwardLimit` and the trusted networks must change in the same release, or every caller is counted as the proxy's few addresses. T18 writes this beside `ForwardedHeadersTrust`.

Before counting, an IPv4 address written as IPv6 (`::ffff:a.b.c.d`) is taken as IPv4, and an IPv6 address is cut to its first 64 bits, since one subscriber usually holds a whole /64 and could otherwise use a new address for each request. The counter holds only the keyed HMAC of that text (`IIpHasher`, the admin lockout's), never the address. No address: the text `unknown` (tests only; behind the load balancer there is always one).

**The key and the participant.** A request is counted against a key and a participant only when its credential was checked and is valid (2.8):

- a key: that key's ID, and its participant;
- a token: the ID of the key it was issued from, and its participant. T18 adds that key ID to every new token as the claim `dlw_key`. A token issued before T18's release has no such claim; until it expires it is counted under its participant only. The token lifetime is `Jwt:TokenLifetimeMinutes` (60 by default), and validation allows one minute of clock skew, so such a token lives at most 61 minutes after the release with the default.

A participant can hold several keys: on `main`, `POST /auth/rotate-key` called with a token revokes nothing and makes a new key (`AuthEndpoints.RotateKey`; the key used is empty for a token), and HLS ACC-10 allows several keys by design. So the limits that matter for cost, changes and searches, are counted per participant, not per key (2.3).

A request with no credential, or with one that is not valid, is counted against its address only. It never makes a counter or a cache entry of its own (the 13 Dec code made a counter for the hash of any text in the `Authorization` header: section 5.1, S1).

### 2.3 The limits

| Limit | Counted per | Applies to | Window | Default (question 1) | Setting |
|-------|-------------|------------|--------|----------------------|---------|
| Calls | Key | Every counted request with a valid credential | 1 minute | 600 | `speed-key-per-minute` |
| Changing calls | Participant | `POST`, `PUT`, `PATCH`, `DELETE` with a valid credential | 1 minute | 120 | `speed-participant-changes-per-minute` |
| Searches | Participant | `GET /search/artifacts` | 1 minute | 30 | `speed-participant-searches-per-minute` |
| Calls | Address | Every counted request, signed in or not | 1 minute | 3,000 | `speed-address-per-minute` |
| Sign-up | Address | `POST /auth/register` | `RateLimiting:AuthRegister:WindowSeconds` (60) | 10 (as today) | `RateLimiting:AuthRegister:PermitLimit` (configuration) |
| Tokens | Address | `POST /auth/token` | `RateLimiting:AuthToken:WindowSeconds` (60) | 30 (as today) | `RateLimiting:AuthToken:PermitLimit` (configuration) |
| Negotiation starts | Participant | `POST /negotiations` that would store a start | Any 24 hours | 100 | `negotiation-starts-per-day` |

A request passes only if every limit that applies to it passes. The five engine settings are rows of the engine settings table, as the listing limit is (2.12). A missing row uses the default with no log line; a row whose value is not a whole number from the setting's minimum to 1,000,000 uses the default, and one Warning line a minute names the setting. The minimums (review fix S2, section 5.6): 60 calls per key, 300 per address, 10 changing calls and 5 searches per participant, 1 start a day; a change below its minimum is refused with 400.

"Any 24 hours" is this document's choice for NEG-9's daily limit: a rolling day, not the calendar day, because a calendar day lets twice the limit start within minutes around midnight. Question 1 puts it to the owner with the numbers.

### 2.4 Counting in the database

- **One statement per request that reaches the database.** All the counters a request takes are taken in one `INSERT ... ON CONFLICT (Kind, Subject) DO UPDATE ... RETURNING` statement: a new row starts at 1; an existing row in the current window goes up by 1; a row from an older window starts again at 1 in the current one. Each write also sets `ChangedAt` to the database's time. The statement returns each counter's count and window, and the request is refused if any count is over its limit. PostgreSQL takes and updates each row under its row lock, so parallel requests on any number of copies get distinct counts. SQLite (tests) has the same statement and one writer at a time. The rows of one statement are always written in the same order (kind, then subject), so two statements cannot wait on each other.
- **Each copy remembers, so a flood stops at the copy** (review B1). Each copy keeps, in memory, for each subject and limit in the current window: its own count of requests sent on to the database, and, once the database has returned a count over the limit, the fact that the subject is over until that window's end. A request whose subject is already over, or whose own copy's count has already reached the limit, is refused at once, with the remembered window's end as its `Retry-After`, and makes no database statement. The database's count is never lower than one copy's own, so this never refuses a request the database would pass, except across a window's edge, where the copy's clock and the database's can differ by their skew (well under a second). So each subject makes at most its limit plus one counter writes per copy and window, however many requests it sends; a flood from one address costs the database at most about 3,000 writes a minute per copy. The address is asked first, before the credential is read, so a flooding address that is over its limit makes no credential lookup either. The memory holds at most 100,000 subjects per copy and drops a window's entries when it ends; past that, a new subject is counted by the database only.
- **The statement is light, on its own connections.** It runs outside any transaction of the request, on a data source of its own: the same database, with `Options=-c synchronous_commit=off` (it does not wait for its write to reach the disk), `Maximum Pool Size=8` and `Timeout=3` (seconds to open a connection; 1 until T67, see below). A semaphore of 8 places, with a 1-second wait, stands before the pool: at most 8 counter statements at once per copy, so the counter can never take a connection the endpoints need, and a request that cannot get a place within 1 second is answered 503 (below). *Changed by T67 (1 January 2027):* the pool's one limit of 1 second covered both the wait for a free connection and the opening of a new one, so an opening slower than a second was answered 503 with the database healthy (shown in tests with openings slowed down). The counter opened connections all day, not only after a quiet time: for more calls at once than there were idle connections, and because the pool closed idle ones about every five minutes, even one in steady use. Why an opening took so long on the live service is not proven; a short stall (a lost packet, a small copy out of processor time) is the likely reason. Opening now has 3 seconds of its own, and only a request that holds a place waits that long; and the pool keeps one connection once it is open (`Minimum Pool Size=1`), within the same 8. A database crash can lose the last fraction of a second of counts; that is accepted.
- **Connections in all.** The database server's connection limit, at its current size, is below 100. Each copy's main pool plus its 8 counter connections, times the copies, plus the migrate step and the restore check, must stay under it. T18 sets the main pool's `Maximum Pool Size` explicitly so that this sum holds for the planned number of copies, and the release note states the sum. *(Changed 22 Dec 2026, the owner, option (a): the counter's pool is 8, the main pool 12, and the engine runs one copy; they were 16 and 20; section 5.4.)*
- **Windows are fixed and aligned to the database's clock**: a window of W seconds starts at each whole multiple of W seconds since 1970 on the database's clock (`now()` on PostgreSQL). For one minute or one hour that is the clock's minute or hour; the auth limits' `WindowSeconds` follows the same rule whatever its value. Every copy agrees on where a window starts. A caller can send up to twice a limit across the boundary of two windows; that is accepted (as T17 accepts it for its challenge limits) and listed in question 6.
- **Refused requests that reach the database are counted too.** The count may pass the limit within a window; it starts again at the next window. This keeps the statement one unconditional write with no retry loop (the 13 Dec code read, then updated conditionally, and after eight lost races refused the caller for a full minute: section 5.1, S4). With the copy's memory, at most one refused request per subject and copy reaches the database in a window.
- **Cost per request.** At most one write statement of one to four small rows; none for a subject already over its limit on that copy. The settings are read once a minute per copy, not per request (the 13 Dec code read two settings rows on every request). With the cache (2.8), a signed-in request makes one database statement before its endpoint runs, against two lookups on `main` today. A request with no credential now costs one counter write where it cost none; that write is bounded per address as above.
- **If the statement fails** (the database is unreachable, the statement takes more than 2 seconds, no counter slot is free within 1 second, or its connection does not open within 3 seconds), the request is refused with 503, `Retry-After: 5`, `{"error":"Try again shortly."}`, and one Warning line a minute (T67: with the types of the fault and of the one inside it, the database's error code, and whether the statement was sent; never a message, a host or a subject). The engine fails closed (NFR-8). That is safer now than in the first version of this document: one subject can no longer queue more than its limit of writes on one row, the counter cannot take the connections the endpoints need, and a refusal from a copy's memory needs no database at all. What stays: a flood from very many addresses at once, each under its own limit, can fill a copy's 8 counter connections, and while it lasts every caller of that copy gets 503, though the database is healthy. Letting requests through uncounted instead would pass the whole flood to the endpoints, which use the same database. That case is what an edge limit is for (question 5), and question 6 lists it.
- **Table growth and clean-up.** One row per subject and kind: one per address seen in the last two hours, one per key and two per participant. A background task, on every copy, every 10 minutes, deletes counters whose window started more than two hours ago, and the issued-token records of 2.8 that expired more than an hour ago, with EF Core's `ExecuteDeleteAsync` over a `Take(5000)` of the old rows, repeated until none is left (so `DatabaseCheckCommandTests`' scan for deletes finds it, as for the other hard-deleted tables). The delete's own condition names the old window, so a row that a request has just moved into the current window is not deleted; a request that finds its row deleted inserts a new one at 1. No raw address or key is ever stored, and an address leaves the table within about two hours, well inside the general architecture's retention for addresses counted for speed limits (a few days).

### 2.5 The daily start limit (NEG-9)

- **Counted from the negotiations themselves**, not from a counter: the starts of the caller in the last 24 hours are the negotiations whose initiating party (`PartyAParticipantId`) is the caller and whose `CreatedAt` is within the last 24 hours, soft-deleted ones included. The check uses the engine's clock, the same clock that writes `CreatedAt`. This is exact for any 24 hours (the 13 Dec code used one fixed window of 24 hours from the first start, so up to twice the limit could start in a short time: section 5.1, S7). A new index on (`PartyAParticipantId`, `CreatedAt`) keeps it one index read.
- **Where.** Inside the start's transaction, after T16's receipt claim (which must stay the first statement) and before the listing's claim: the caller's participant row is held (the same participant hold that T13's new listings take, `ClaimForNewListingAsync`, and that T17's callback add takes), then the starts are counted. Two starts by one caller at once therefore count one after the other, and the limit cannot be passed under parallel requests. The order (receipt, participant, listing) is the order of listing create (participant, then the new listing); the build checks the operator's delete of a participant keeps the same order, and a test holds it against both (T18-17).
- **Only a start that is stored counts.** A refused start stores no negotiation, so it counts nothing; a start that fails after the check rolls back with its row.
- **Over the limit:** 429 with `Retry-After` set to the seconds until enough starts have aged out: with C starts counted and a limit of L, until the (C − L + 1)-th oldest of them is 24 hours old. Usually C equals L and that is the oldest; when the operator has lowered the limit below C, it is a later one. Since the count comes before the listing's claim, a caller at the limit gets this 429 before the listing's own 409 checks (a listing that does not exist is still 404 first, as that check comes before the transaction). The body: `{"error":"start_limit","message":"You have reached the number of negotiations you may start in 24 hours. Retry after the number of seconds in the Retry-After header.","retryAfterSeconds":N}`. Nothing is stored.

### 2.6 The refusal

- **Status and header.** 429, `Retry-After` in whole seconds, at least 1: for a per-window limit, the seconds to the end of the window; for the start limit, as 2.5.
- **Body.** The shape `main` already uses for its auth limits: `{"error":"rate_limited","message":"Too many requests. Retry after the number of seconds in the Retry-After header.","retryAfterSeconds":N}`, with `application/json`. The body does not say which limit was reached or its number (question 2). The start limit has its own `error` value (2.5), since waiting a minute does not help.
- **No counts on other answers.** No `RateLimit-*` headers on answers that pass (question 2).
- **Logs.** One Information line the first time a subject passes a limit in a window (the statement's count is then the limit plus one), with the limit's name, the masked address (`AuthRateLimiting.MaskIp`), the route name and the seconds to wait. Never the key, the token or the full address. Later refusals in the same window, from the database or from a copy's memory, write nothing, so a flood does not flood the logs.

### 2.7 What is not counted

| Route | Counted? | Why |
|-------|----------|-----|
| `GET /health` | No | The load balancer's health check calls it. It does no database work; a 429 or a counter fault there would take a healthy copy out of service |
| `GET /health/ready` | Per address | It runs `SELECT 1` on the database for anyone who calls it, so it is counted like any route without sign-in |
| Static files from `wwwroot`, on the API host and the signed-out admin files | No | Served by the static-file step before routing and before the counting step, with no database work |
| The admin host (`/admin/...`) | Per address only (question 3) | The operator signs in with a session, not a key. The sign-in keeps its own lockout. The admin session check is not cached (2.8) |
| Everything else, `GET /events/keys` (T17) and any route without sign-in included | Yes, as 2.3 | "Every endpoint" (E6.5) |

**Body sizes.** With the limits, every route gets a bound on the size of its body, since `main` keeps Kestrel's default of 30,000,000 bytes everywhere. Listing create and edit: 1,048,576 bytes with the recommended answer to question 4 (a); with (b) or (c), they keep Kestrel's 30,000,000 bytes, which T11-55's largest listing needs. Every other route: 1,048,576 bytes. Over the bound: 413, `{"error":"The request body is too large."}`, and nothing more is read.

### 2.8 Faster token checks (E6.6)

Code: `CallerCheck`, now a service each copy holds once (not a static class, so tests do not share it), `AuthHelper`.

- **What is kept.** After a credential is checked in full, the result is kept in memory under the SHA-256 of the credential: the participant's sub and ID, the key's ID, and, for a token, its `jti` and expiry.
- **How long** (review S9). An entry expires 50 seconds after the moment its check **began**, before any lookup, so a change committed at any time after the check read the database is seen within 50 seconds: one minute is a hard bound, with room for clocks. A token's entry also ends at the token's own expiry, without the validation's one minute of skew, and an expired token is refused even if an entry is found.
- **The full check** for a token: signature, lifetime, its `jti` not revoked, the key in `dlw_key` not revoked, the participant active and not deleted. For a key: the key found and not revoked, the participant active and not deleted. So a token from a cancelled key stops working with the key (on `main` today it works until it expires, up to 61 minutes: section 5.1, S11).
- **The bound.** A key cancelled, a token revoked or a participant deactivated at any moment is refused by every copy within 50 seconds: within one minute (E6.6). On the copy that made the change it is refused at once: revoke and rotate drop the key's entries; revoke by `jti` drops that token's entry (the cache is also indexed by `jti`); the operator's deactivation or deletion of a participant drops that participant's entries (the cache is also indexed by participant).
- **Only valid results are kept.** A credential that fails the check is not kept, so random credentials cannot fill memory; their cost is bounded by the address limit. The cache holds at most 100,000 entries (`MemoryCache` `SizeLimit`, each entry of size 1). When it is full, a new result is not kept (`MemoryCache` refuses it), and that credential is checked in full on its next request too, until older entries expire.
- **Routes that always check in full.** A route that makes or changes a credential, or makes the engine send to an address, never uses a kept result: `POST /auth/revoke`, `POST /auth/rotate-key` (`POST /auth/token` already checks the key in full), and with T17 `POST /callbacks`, `POST /callbacks/{id}/challenge` and `POST /callbacks/{id}/prove`. Otherwise a key cancelled on one copy could, within the minute, use another copy to make itself a new key or a callback address that outlives it (section 5.1, S10). These routes are few and rare; the full check is two lookups, as today.
- **Revoking a token: only the caller's own** (a defect on `main`, fixed here). On `main`, `POST /auth/revoke` with `TokenJti` revokes any `jti` for any signed-in caller: it never checks whose token it is, and the revocation row records the caller's sub, not the token's owner. T18 records each token at issue in a new table, `IssuedTokens` (`jti`, participant, key, expiry), written by `POST /auth/token`. A `jti` is revoked only if it was issued to the caller, or if it is the `jti` of the token the caller is presenting. Tokens issued before the release, or by the previous release during a deploy overlap or after a rollback, have no record, so they can be revoked only while presented; they expire within 61 minutes. A token issued before the release also names no key; this route alone of those that check in full accepts it, still checking its signature, expiry, the revoked list and its participant, and it may revoke only its own `jti`: any other `jti` is answered 204 and changes nothing, and a key is refused with 401 (section 5.6). The answer, as recommended in question 7 (b): 204 for every `jti`, as on `main`, whether it was revoked or not, so the answer tells nothing about other people's tokens and callers see no change; the caller's own token that is already revoked also gets 204, and nothing changes. A revoked token's entry is dropped from the cache on that copy. Low severity: a `jti` is random and only its holder sees it. Question 7 (a) would answer 404 for a `jti` that is not the caller's.
- **The admin console is not cached.** Its session check keeps reading the database on every request, so a sign-out, a lock or a password change acts at once. E6.6 is about participants' credentials.
- **Suspension.** `main` has deactivation (`IsActive` false) by the operator; T24 adds suspension. Both are part of the participant check, so both stop within the same bound.

### 2.9 Request keys (T16) and the limits

- **A replay is a request.** It passes the counting step like any other and counts against the key, the participant and the address, and, for the seven deal actions, as a changing call. A replay costs the engine a read, so it is not free.
- **A replay is not a start.** T16 answers a repeated start from its receipt, before the start's own checks; no negotiation is stored, so the daily start limit does not count it (2.5), and a caller at its daily limit still gets the stored answer of a start it made.
- **A 429 is never stored as a receipt.** The counting step refuses before the endpoint runs; the start limit's 429 is a refusal, and T16 stores no refusal. A repeat after the wait is judged again.

### 2.10 T17's routes, once both are merged

T17 (pull request #128) adds `POST /callbacks`, `POST /callbacks/{id}/challenge`, `POST /callbacks/{id}/prove`, `GET /callbacks`, `DELETE /callbacks/{id}`, `GET /events/keys` (no sign-in) and `GET /admin/api/events/undelivered`. T17 keeps its own limits: at most 5 addresses at once and 10 adds an hour per participant, removed ones counted, checked on the participant's own address rows before any name lookup; 5 challenges an hour per address and 10 per participant; at most 4 challenge calls at once per copy (503); 5 tries per code. T18 adds, whichever of the two is merged second:

- Every T17 route passes the counting step: per address; with a credential also per key and participant, and the four changing routes as changing calls. `GET /events/keys` is counted per address; the admin route as 2.7.
- **Add churn** is T17's own limit of 10 adds an hour. T18 adds no second counter or setting for it (review S1).
- **Event churn.** Events come only from changes. One participant's changes are bounded by 120 changing calls a minute, and the negotiations one participant opens towards others by the daily start limit. A participant who places and withdraws offers in a loop can still make the other party's receiver get up to about two events a second; T17 delivers one send at a time, so such a party can slow others' deliveries (question 6).
- **The fresh-check routes** of 2.8 include add, challenge and prove.
- **One body for 429.** T17's add and challenge refusals answer 429 with `{"error":"<sentence>"}`. T18 gives both the body of 2.6, keeping their `Retry-After`, so a caller reads one shape for every 429. T17's 503 stays as it is.
- T17's own counter table (`CallbackChallengeWindows`) stays; T18 does not move it.

### 2.11 Limits of earlier steps that wait for T18

- **T11 limit 2 (no per-caller speed limit on search)** is met per participant: 30 searches a minute, which no number of keys or tokens raises (2.2, 2.3). It is not fully closed: until T20 closes open sign-up, one person can register up to 10 participants a minute from one address, each with its own allowance; only the address limit (3,000 a minute) bounds them together. A caller whose every search takes the full 2 seconds can also still hold one of a copy's search places (T11's `Search:Places`, 1 per copy in production) for much of a minute. Both are in question 6.
- **T11's search refusal at its time limit** (422, also when no search place frees in time) carries no `Retry-After`, as T11 built it on purpose: retrying the same search does not help. It is not a speed limit, so E6.5's retry rule does not apply to it; T18 leaves it as it is (question 6).
- **T11 limit 1 (the 422 on a page of the largest listings).** When T11 closed, the owner accepted this limit until T18, on the understanding that T18 sets size limits on every endpoint and so closes it; T11 also left a bound on the size of a search answer to T18 (T11 specification, section 10.1). The 13 Dec code does nothing for it. Measured in T11: one listing at today's largest allowed size (about 26 MB of text, most of it in facts and free-text locations) takes 1.1 to 2.1 seconds to load on its own. So no rule about pages alone removes the 422: a page that holds even one such listing can pass the 2-second limit. Question 4 asks how to close it. The recommended answer, (a):
  - **A cap on a listing's size.** Create and edit take a body of at most 1,048,576 bytes (2.7).
  - **Two sizes kept per listing.** `Artifacts.StoredBytes`, the bytes of all its text fields (entities, properties, facts, values, locations, periods), and `Artifacts.StoredParts`, the number of its stored rows (entities, properties, facts, values, locations, periods). Both are written at create and edit, with `Artifacts.StoredSizeVersion`, the listing version they were computed for. Bytes alone are not enough (review of 3688141): facts and locations are rows of their own, so a listing at the validator's limits with short texts holds about 2,600 rows in about 100 KB, and 4 MB could hold some 40 of them, about 100,000 rows (as the largest-read tests show, `ListingLargestReadTests`).
  - **Filled and corrected by the refill.** A listing is stale for its sizes when `StoredSizeVersion` is null or not its `Version`. T11's refill pass (`SearchTextRefill`) reads rows that match its own stale condition (`ListingSearchRules.StaleCondition`) or the sizes' one, and writes the sizes with its conditional write. The sizes' condition gets a stale-rows index of its own beside T11's index 7, made the same way (a partial index, raw `CREATE INDEX` on PostgreSQL only), so each round's read stays an index read; T11's index 7 is not changed. So it fills every existing listing after the release, and corrects any listing the previous release edits during a deploy overlap or after a rollback, which writes no sizes but moves the version.
  - **A budget per search page.** Before a page is loaded, statement 2's listings are taken in order while their `StoredBytes` add up to at most 4,194,304 bytes and their `StoredParts` to at most a parts budget, always at least one. The parts budget is set in the build from a measurement on PostgreSQL of the many-row case (pages of listings at the validator's limits with short texts), so that such a page loads well within the 2-second limit; the byte budget likewise from four 1 MB listings, lowered if needed. A listing whose sizes are stale counts as the whole of both budgets, so it is loaded alone on its page.
  - **The cursor.** This changes T11 section 8.2: the page holds fewer than `limit` listings when a budget stops it, and `nextCursor` is the place of the last listing kept, not the last that statement 2 returned (rules 2 and 7), so the next page starts right after it and nothing is skipped.
  - Every search answer is then at most about 4 MB and the parts budget. A listing already over the cap when the release goes out stays until edited. Alone on its page it can still take up to about 2.1 seconds to load, and so still make a search answer 422, until it is edited down; the release counts how many there are.
- **T12 limit 1, accepted at T12's close:** the start's answer gives the caller the listing owner's opaque ID, so someone who starts and closes negotiations on many listings can learn which listings share an owner. It was accepted as bounded by T18's limits. T18 bounds it by the daily start limit (100 in any 24 hours) and the changing-call limit.

### 2.12 Settings and the operator

- The five engine settings of 2.3 get admin routes as the listing limit and the pause limit have, under `/admin/api/settings/engine/`: `GET` and `PATCH` for `speed-key-per-minute`, `speed-address-per-minute`, `speed-participant-changes-per-minute`, `speed-participant-searches-per-minute` and `negotiation-starts-per-day`, each a whole number from its minimum to 1,000,000 (60, 300, 10, 5 and 1, in that order; a value below it is refused with 400, as one above 1,000,000 is), each change audited as the others are.
- They are shown and changed on the operator's engine settings page (S-E1, `AdminEngineSettingsPage`), as the listing limit and the pause limit are (recommended in question 1). No row is seeded; the page shows the default while there is none.
- A change applies on every copy within a minute (the settings are read once a minute).
- The two auth limits stay in configuration, as today.

### 2.13 The database change

Migration `20261213171329_T18SpeedLimits` (the 13 Dec ID, in `main`'s style), additions only:

| Table | Columns | Keys and indexes |
|-------|---------|------------------|
| `SpeedWindows` (new) | `Kind` text ≤ 16; `Subject` text ≤ 64 (an address HMAC, a key ID or a participant ID); `WindowStartedAt` required; `Count` int; `ChangedAt` required (set on every write) | Primary key (`Kind`, `Subject`); `IX_SpeedWindows_WindowStartedAt` for the clean-up |
| `IssuedTokens` (new) | `Jti` text ≤ 64; `ParticipantId` Guid; `KeyId` Guid; `ExpiresAt` required; `CreatedAt` required | Primary key `Jti`; `IX_IssuedTokens_ExpiresAt` |
| `Negotiations` | none | `IX_Negotiations_PartyAParticipantId_CreatedAt` (new) |
| `Artifacts` | `StoredBytes` bigint null, `StoredParts` int null, `StoredSizeVersion` (the version type) null (question 4 (a) only) | `IX_Artifacts_Size_Stale` (new): the sizes' stale rows, partial, raw SQL on PostgreSQL only, as T11's index 7 |

The lists that follow the schema gain the new tables (review S3):

- `DatabaseTableGrants`: both on the may-change list, beside the admin lockout's tables.
- `DatabaseCheck.HardDeleteTables`: both, since the clean-up deletes their rows.
- `DatabaseCheck.CreatedColumns`: `SpeedWindows` none (as `AdminResetIpCounters`, its rows have no creation time), `IssuedTokens` `CreatedAt`.
- `DatabaseCheck.ChangedColumns`: `SpeedWindows` `ChangedAt`. A counter whose `Count` moved after the restore test's cutoff therefore also moved `ChangedAt`, and is left out of the known records on the live side, so the restore test's compare of known records does not see it as a difference. `IssuedTokens` rows are written once.
- `Artifacts.StoredBytes`, `StoredParts` and `StoredSizeVersion` are written by the refill pass without moving `UpdatedAt`, as the search columns are, so they join `UnhashedColumns` for `Artifacts` beside them.
- `SqliteDateTimeOffsetRewrite`: the new time columns.

The 13 Dec table's `Id` column is dropped: the pair (`Kind`, `Subject`) is the key the statement of 2.4 needs. The only raw SQL is the `CREATE INDEX` of `IX_Artifacts_Size_Stale` on PostgreSQL, as T11's migration made its index 7; the release check refuses only raw `DELETE` and `TRUNCATE`. A release needs a passing restore test; `DatabaseCheckCommandTests` holds the lists against the source.

## 3. Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| Count a key after its credential is checked, by the key's ID | A caller cannot reset its count with new tokens or fill the table with random text | The hash of whatever the `Authorization` header holds, before any check (the 13 Dec code) |
| Changes and searches counted per participant | A participant can hold any number of keys (rotate with a token, ACC-10) | Per key only |
| A token carries the ID of its key | One key, one count; a cancelled key stops its tokens | Counting tokens by their own text |
| One `INSERT ... ON CONFLICT ... RETURNING` for every counter of a request, `synchronous_commit` off, at most 8 at once per copy | One round trip; exact under parallel requests on any number of copies; no retry loop; cannot take the endpoints' connections | A read, then a conditional update, up to eight tries (the 13 Dec code) |
| Each copy remembers its counts and which subjects are over until the window ends | A flood from one address costs at most its limit in writes per copy and window, and nothing once it is over | A database write for every request, refused ones included (this document's first version) |
| Windows aligned to the database's clock | Every copy agrees on the window | Windows starting at each subject's first call (the 13 Dec code) |
| Fixed windows for the per-window limits | One row, one statement; twice a limit across a boundary is accepted (question 6) | A sliding window, which needs more rows or a second count |
| The start limit counted from the negotiations of the last 24 hours | Exact for any 24 hours; nothing extra to keep | One fixed 24-hour window (the 13 Dec code); the calendar day |
| The address after `UseForwardedHeaders` with `ForwardLimit` 1; IPv6 by /64; stored as HMAC | The load balancer's own entry, not the caller's; no new address per request; no raw address kept | The left-most `X-Forwarded-For` entry, which the caller writes |
| A 50-second cache of valid results only, timed from the start of the check, sized, per copy | A hard bound within E6.6's minute; random credentials cost no memory | One minute from the end of the check, unbounded, failures kept too (the 13 Dec code) |
| Credential and callback routes always check in full | A key cancelled elsewhere cannot make a key or an address that outlives it | Caching every route (the 13 Dec code) |
| Tokens recorded at issue; only the caller's own is revoked; 204 for every `jti` (question 7, recommended) | Fixes the defect on `main` with no change callers see, and the answer tells nothing about other people's tokens | Revoking only the presented token, which would stop a bot from revoking a token it holds but is not presenting; 404 for a `jti` not the caller's (question 7 (a)) |
| Fail closed with 503 when the counter cannot be written | NFR-8; safe once a flood stops at the copy (2.4) | Letting requests through uncounted |
| `/health` not counted; `/health/ready` counted | The load balancer's check must not be refused; the ready check reads the database for anyone | Counting both (the 13 Dec code); exempting both (this document's first version) |
| One 429 body, `main`'s auth body, T17's included | Callers already parse it | A new body |
| A listing size cap and a page budget in bytes and in parts (question 4, recommended) | The only option that removes the 422 for every listing made or edited after the release and bounds every search answer; bytes alone let a page hold some 100,000 short rows | A page budget alone, which leaves a single largest listing over the limit; leaving the limit open |
| The counter on a data source of its own (`synchronous_commit` off, 8 connections, 1-second wait) | Connections apart from the endpoints'; no wait for the disk. T67: a semaphore before the pool, because the pool has one limit for the wait and for opening a connection | A semaphore beside the main pool; `SET LOCAL` in a transaction |
| The speed settings on the engine settings page | The operator changes them without a hand-made API call | Admin routes only |

**Release and rollback.** The migration adds two tables and one index and, with question 4 (a), three nullable columns and their stale-rows index. The previous release maps none of them; its API runs on the new schema as before, and its migrate step refuses a database holding a table in neither of its lists, as with T13's to T17's tables, so a rollback skips that step. During a deploy overlap or after a rollback, the previous release counts only its two auth limits, per copy, caches nothing, takes listings up to Kestrel's 30,000,000 bytes and writes no sizes, though its edits move the version (so the refill pass, which finds the sizes stale, corrects them after the roll-forward), and revokes any `jti` as before; its tokens carry no `dlw_key` and are counted under their participant until they expire (2.2). Counters and token records left by T18 are ignored by it and deleted by T18's clean-up after a roll-forward. Nothing needs filling in by hand.

## 4. Tests

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T18-01 | Over the calls per key: 429, `Retry-After` from 1 to 60, the body of 2.6; the next window passes | `SpeedLimitTests` |
| T18-02 | Changing calls and searches per participant: two keys of one participant (one made by rotate with a token) share them; a `GET` is not a changing call | the same |
| T18-03 | The address limit across two participants' keys from one address; requests with no credential or a wrong one counted per address only | the same |
| T18-04 | A token counts against its key: ten new tokens from one key do not raise its allowance; an old token without `dlw_key` counts under its participant | the same |
| T18-05 | A wrong credential makes no counter and no cache entry | the same |
| T18-06 | The address: a caller's own `X-Forwarded-For` entries are ignored; from an untrusted peer the header is ignored; IPv6 by /64; `::ffff:` IPv4 as IPv4; only the HMAC in the table | `SpeedAddressTests` |
| T18-07 | PostgreSQL: 3 engine hosts on one database, 60 parallel requests against a limit of 25: exactly 25 pass. The test waits until it is early in a database-clock minute (at most 40 seconds into it) before sending, so the burst cannot cross a window's edge. Register and token limits hold across hosts | `SpeedLimitPostgresTests` |
| T18-08 | The window follows the database's clock; `Retry-After` is the seconds to its end; a `WindowSeconds` other than 60 aligns to its own multiples | the same |
| T18-09 | A flood from one address (2,000 requests at once against a limit of 50, one host): at most 51 counter writes in the window (the statements counted); later requests refused from memory with no database statement and the right `Retry-After`; an address over its limit makes no credential lookup | `SpeedFloodTests` (both databases) |
| T18-10 | The counter statement: its data source has `synchronous_commit` off (read back on its connection), at most 8 connections (16 before 22 Dec 2026, section 5.4) and 3 seconds to open one, and one kept open (T67; `SpeedCounterOpenTests`); the statement writes the rows in one order and returns the counts; a 9th statement at once waits, and is refused with 503 after 1 second | `SpeedCounterSqlTests` |
| T18-11 | The counter cannot be written, or no slot is free within 1 second: 503, `Retry-After: 5`, one Warning line; `/health` still answers | `SpeedLimitTests` |
| T18-12 | `/health` never counted or refused; `/health/ready` counted per address; static files not counted; the admin host per address only | the same |
| T18-13 | Clean-up deletes counters older than two hours and expired token records, in batches of `Take(5000)` with `ExecuteDeleteAsync`; a counter just moved into the current window survives a delete that runs at once | `SpeedCleanupTests` (both databases) |
| T18-14 | One log line per subject and window, with no key, token or full address | `SpeedLimitTests` |
| T18-15 | The start limit: at the limit, 429 `start_limit` with `Retry-After` to the oldest start's 24 hours, also on a listing that would otherwise answer 409, and 404 still first for a listing that does not exist; a start 24 hours and one second after the oldest passes; a refused start is not counted; soft-deleted negotiations are. With the operator's limit lowered from 5 to 3 while 5 starts are counted, `Retry-After` runs to the third oldest start's 24 hours | `StartLimitTests` |
| T18-16 | A T16 replay of a start at the daily limit gets its stored 201; a replay counts as a call | the same |
| T18-17 | PostgreSQL: 10 parallel starts by one caller one below the limit: exactly one stored. A start running against the same participant's listing create, and against the operator's delete of that participant, in both orders: no deadlock, each ends with its own answer | `StartLimitPostgresTests` |
| T18-18 | E6.6: a second call with the same key or token makes no lookup of keys, participants or revoked tokens | `CallerCheckTests` (with the command counter) |
| T18-19 | A key cancelled, a token revoked by `jti`, a participant deactivated by the operator: refused at once on the copy that changed it, and by another copy within 50 seconds of the check that filled its entry (the cache's clock moved in the test) | the same, and `CallerCheckPostgresTests` with two hosts |
| T18-20 | A token from a cancelled key is refused within the bound; an expired token is refused even with an entry | `CallerCheckTests` |
| T18-21 | Rotate and revoke with a key cancelled on another host: 401 at once, no new key made | `CallerCheckPostgresTests` |
| T18-22 | The cache holds at most its size and keeps no new entry when full; failures are not kept | `CallerCheckTests` |
| T18-23 | Revoke by `jti` (question 7 (b)): the caller's own recorded token, 204 and revoked; the presented token's own `jti` (a token naming its key, with no record), 204 and revoked; a token issued before T18, naming no key, revokes itself (204, then refused), also once its key is cancelled; with another of the caller's own `jti`s it gets 204 and nothing is revoked, and with a key 401 (section 5.6); another participant's `jti` and an unknown one, both 204 with nothing revoked (the other participant's token still works); the caller's own token already revoked, 204 and nothing changes; the revoked token's entry dropped on that copy. With (a), the two foreign cases are 404 with no body | `TokenRevokeTests` |
| T18-24 | The settings: admin read and change, audited, out-of-range refused; shown and changed on the engine settings page; a missing row uses the default; a bad row uses it with one Warning line; a change applies within a minute | `AdminSpeedSettingsTests` |
| T18-25 | Body sizes: 413 with its body over 1,048,576 bytes on every route, listing create and edit included with question 4 (a) | `BodySizeTests` |
| T18-26 | T11 limit 1, as question 4 is answered (recommended: four listings of 1 MB, and separately a page of listings at the validator's limits with short texts, each with a page of 100 asked: the page holds what fits both budgets, within the time limit; the cursor continues with none lost or repeated; the sizes written at create and edit; a listing with stale sizes alone on its page; the refill fills the sizes of existing listings and corrects a listing whose version moved without its sizes, as the previous release's edit does). T11-55 changes with the cap | `ListingSearchPageBudgetTests` (PostgreSQL for the time) |
| T18-27 | With T17 merged: the fresh check on add, challenge and prove; T17's add and challenge 429 in the shared body | `CallbackSpeedTests` |
| T18-28 | The migration is last in every pinned list; no pending model change; the release check passes; the database check's lists hold the new tables; the routes pinned | the migration-pin tests, `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests`, `DatabaseCheckCommandTests`, `AdminRouteTable` |

**The auth limit tests.** `AuthRateLimitTests` keep their host (`RateLimitedWebApplicationFactory`) and their `RateLimiting:*:PermitLimit` and `WindowSeconds` settings, which the database counters read as the in-process limiter did. As built, their assertions needed no change: the `Retry-After` checks already accepted any wait from 1 to the window's length. What the build first missed (review, 21 December): the windows now start on the clock's whole multiples of their length, so a sequence that crossed one started again at 0 and could fail. Each sequence now first waits until its window has at least 15 seconds left (`AwayFromWindowEdgeAsync`, as the T18 classes do).

Tests run with high limits by default (as `appsettings.Development.json` already does for the auth limits), and each limit test sets its own. On SQLite every counter write joins the single writer, so every request of every test now makes one more write: the race tests that stop a request at a given statement may wait on it. The build runs the whole suite on SQLite before and after T18 and reports any test whose time or result changes; none may be loosened to pass. CI's PostgreSQL job runs an explicit list of classes (`.github/workflows/ci.yml`, the `--filter` of its PostgreSQL step); T18 adds by name, as `ci.yml` lists them: `SpeedLimitTests`, `SpeedLimitPostgresTests`, `SpeedFloodTests`, `SpeedCounterSqlTests`, `SpeedCleanupTests`, `SpeedAddressTests`, `StartLimitTests`, `StartLimitPostgresTests`, `CallerCheckTests`, `CallerCheckPostgresTests`, `TokenRevokeTests`, `AdminSpeedSettingsTests`, `BodySizeTests`, `ListingSearchPageBudgetTests` and `CallbackSpeedTests`. `DatabaseCheckCommandTests` is already in it. The job's test server takes 300 connections (section 5.6).

## 5. Review findings and the owner's decisions

### 5.1 The 13 Dec code checked against E6.5 and E6.6

| No. | Clause | What the 13 Dec code does | Falls short because | How section 2 meets it |
|-----|--------|---------------------------|---------------------|------------------------|
| S1 | E6.5, per key | Counts the SHA-256 of whatever text follows `Bearer` or `ApiKey`, before any check | Each new token is a new "key", so a caller resets its count by asking for tokens; random text makes a new row per request | 2.2 |
| S2 | E6.5, per address | 100,000 a minute per address | About 1,700 a second from one address: a flood guard, not a limit | 2.3, question 1 |
| S3 | E6.5, counted in the database across copies | The two auth limits stay in the in-process limiter | With two copies, twice the limit (NFR-8) | 2.1 |
| S4 | E6.5, counted in the database | Read, then conditional update, up to 8 tries; after 8 lost races, refused with `Retry-After` 60 | A busy caller under the limit can be refused for a minute; up to six statements per request with the two settings reads | 2.4 |
| S5 | E6.5, every endpoint | Counts `/health` | A 429 or a database fault on the load balancer's check takes a healthy copy out | 2.7 |
| S6 | Retention of counted addresses (general architecture, section 9) | No clean-up | The table grows with every address and every random credential, forever | 2.4 |
| S7 | NEG-9, daily | One fixed 24-hour window from the first start, though the plan's note calls it a rolling day | Up to 200 starts in a short time across the window's end | 2.5 |
| S8 | Operability | Settings rows with no admin route and no page | The numbers can only be changed in the database by hand | 2.12 |
| S9 | E6.6, memory | A static, unbounded cache that keeps failed checks too | Random credentials fill memory; tests share one cache | 2.8 |
| S10 | E6.6, a cancelled key stops | Rotate and revoke use the cache | A key cancelled on one copy can, within the minute, rotate on another copy into a new key that never stops | 2.8 |
| S11 | E6.6, a cancelled key stops within one minute | Tokens carry no key; a cancelled key's tokens keep working (as on `main`) | Up to 61 minutes, not one | 2.2, 2.8 |
| S12 | E6.6 | A cached token is used before its lifetime is checked; revoke by `jti` drops nothing | An expired token works up to a minute more; a revoked one too, even on the copy that revoked it | 2.8 |
| S13 | T11 limit 1 | Nothing | The 422 on large pages stays | 2.11, question 4 |
| S14 | T11 limit 2 | The per-key limit, bypassable as S1 | A caller still has no effective search limit | 2.3, 2.11 |
| S15 | Tests | Three tests, SQLite only | No parallel requests, no second copy, no window edge, no cache bound | Section 4 |

What the 13 Dec code has right and T18 keeps: the counters in one database table shared by every copy; the address stored as the keyed HMAC; 429 with `Retry-After` and `main`'s body; the start limit counted only when the start will be stored, inside its transaction; the cache's one-minute idea, and revoke and rotate dropping their entry on their copy.

### 5.2 The review of this document's first version

The independent review of the first version (commit `49c087f`) said: accept after fixes.

| Finding | What it said | How it is met |
|---------|--------------|---------------|
| B1 (blocking) | One unconditional locked write per request, refused ones included, on one row per address: a flood from one address queues on that row, uses up the connection pool, every other counter reaches its 2-second limit, and failing closed makes it 503 for everyone; worse than today, where unsigned requests and bad tokens cost no database work | Each copy remembers its counts and which subjects are over until the window ends, and refuses from memory; at most the limit plus one writes per subject, copy and window; the address is asked before the credential is read; `synchronous_commit` off; at most 16 counter statements at once per copy; failing closed kept, with why it is now safe (2.4); T18-09, T18-10 |
| S1 | T17 already limits callback adds per participant per hour | T18's separate add counter, setting and route are dropped; T17's add 429 gets the shared body (2.10) |
| S2 | Rotate with a token makes a new key without revoking one, so a participant can hold any number of keys, each with its own per-key limits; T11 limit 2 is not closed by a per-key limit | Changes and searches are counted per participant (2.2, 2.3); T11 limit 2 is said to be met per participant, not closed, with what stays in question 6 (2.11) |
| S3 | The new table must be in the database check's hard-delete list, and its changing count must not break the restore test's compare of known records | `HardDeleteTables`; a `ChangedAt` column in `ChangedColumns` (2.13) |
| S4 | Question 4 was not honest: one largest listing alone takes 1.1 to 2.1 s, so a budget that keeps one listing does not remove the 422; the budget left out facts and locations, most of the size; it changes T11's cursor rule; say what the owner accepted and which option bounds an answer's size | 2.11 and question 4 restated: a byte size written at create and edit, a listing cap, the T11 section 8.2 change, what was accepted at T11's close, and which option bounds the answer |
| S5 | Ask the owner to accept the limits that stay | Question 6 |
| S6 | Put the settings on the engine settings page, or say a change needs a hand-made API call; do not cite E6.5 for the operator setting the sizes | The page (2.12, question 1); 5.1 S8 no longer cites E6.5 |
| S7 | `/health/ready` runs `SELECT 1` for anyone; the load balancer checks `/health` only | `/health/ready` counted per address (2.7) |
| S8 | Name every class for CI's explicit PostgreSQL list; guard T18-07 against a window's edge; a lock-order test; a `Retry-After` test with the limit lowered; say how the auth limit tests are ported | Section 4: the list by name, T18-07's wait, T18-17, T18-15, "The auth limit tests" |
| S9 | The cache entry's expiry must be timed from before the lookup, so one minute is a hard bound | 2.8 |
| R1 (with the coordinator) | On `main`, `POST /auth/revoke` with a token ID revokes any token for any signed-in caller | Tokens recorded at issue; only the caller's own is revoked; the entry dropped from the cache (2.8); T18-23; the answer is question 7 (see the re-check below) |
| Nits | Window alignment for other `WindowSeconds`; the token lifetime and skew; the start limit's `Retry-After` when the limit is lowered, and its clock; "any 24 hours" is a choice; static files on the API host; the listing body bound as a number and the 413 body; `MemoryCache` refuses new entries when full; seeded rows or warnings; T12's accepted limit; T11's 422 without a retry hint; two private phrases quoted | 2.4, 2.2, 2.5, 2.3 and question 1, 2.7, 2.7, 2.8, 2.3 and 2.12, 2.11, 2.11 and question 6; the two phrases are now said in this document's own words |

The re-check of the second version (commit `3688141`) said: accept after fixes.

| Finding | What it said | How it is met |
|---------|--------------|---------------|
| S4 | The page budget must bound rows as well as bytes: facts and locations are rows, so a listing at the validator's limits with short texts holds about 2,600 rows in about 100 KB, and 4 MB could hold some 40 of them; count a listing with no sizes as the whole budget; in question 4 (a), an existing listing over 1 MB alone on its page can still take about 2.1 s until edited | `StoredParts` beside `StoredBytes` and a parts budget, sized from a measurement of the many-row case; stale sizes count as the whole of both budgets; question 4 (a) says what stays until such a listing is edited (2.11); T18-26 |
| Refill | The sizes need their own staleness mark in the refill's stale condition and its index, so existing rows are filled and the previous release's edits during an overlap or rollback are corrected | `StoredSizeVersion`, read by the refill beside `ListingSearchRules.StaleCondition`, with a stale-rows index of its own (2.11, 2.13); T18-26 |
| 503 | A flood from many addresses can fill the 16 counter connections and give every caller 503 while it lasts, the database healthy; the claim that a 503 for everyone means the database is in trouble is wrong | Dropped; 2.4 says what stays; question 5 and question 6 item 8 say it |
| Revoke | The revoke change is visible to callers (`main` answers 204 for any `jti`); put it to the owner; say what the caller's own already-revoked token gets and test it; the scope line said "nothing else" | Question 7, with (b) recommended and written into 2.8; the caller's own revoked token gets 204 (T18-23); the scope line names the fix |
| Clean-up | It must use `ExecuteDeleteAsync`, so `DatabaseCheckCommandTests`' scan finds the deletes | `ExecuteDeleteAsync` over `Take(5000)` (2.4); T18-13 |
| Nits | A data source of its own for the counter as the pool and the wait in one; the copies' pools against the server's connection limit; at the daily limit a start gets 429 before the 409 listing checks; the extra writes on SQLite's single writer in tests; question 6's recommendation overstated | 2.4 (data source, connections in all); 2.5 and T18-15; section 4; question 6 reworded |

### 5.3 The owner's decisions

The owner answered the seven questions on 21 December 2026. Section 2 is written to these answers.

| Question | Answer |
|----------|--------|
| 1. The numbers | (a), the balanced set: per key 600 calls a minute; per participant, across all its keys, 120 changing calls and 30 searches a minute; per address 3,000 calls a minute; sign-up 10 and tokens 30 a minute per address, as today; 100 negotiation starts per participant in any rolling 24 hours. Each changeable by the operator on the engine settings page |
| 2. What callers see | (a): the README publishes the numbers; a refused call gets 429 with `Retry-After`; nothing on calls that pass |
| 3. What is left out | (a): only `/health`. The admin console is counted per address only, and keeps its sign-in lockout |
| 4. T11 limit 1 | (a): a 1 MB cap on a listing at create and edit, and a search page budget of about 4 MB or a number of stored parts. The parts number is set from a measurement of the many-row case on PostgreSQL; the byte budget is lowered if the measurement says so; the measurement is recorded (section 5.5) |
| 5. An edge limit | (a): no WAF rate rule in T18 |
| 6. The limits that stay | (a): all ten of question 6 accepted, as listed there |
| 7. Revoking a token that is not the caller's | (b): `POST /auth/revoke` with a token ID answers 204 for every token ID, as today, but revokes only the caller's own (issued to them, as `IssuedTokens` records, or the token they present) |

### 5.4 Deviations from the 13 Dec code, and limits as planned

- Every row of 5.1 is a deviation from the 13 Dec code, as are: changes and searches per participant; each copy's memory of counts; the token records and the revoke fix; the listing cap and the page budget (question 4 (a)); the settings on the page.
- The limits that stay are listed in question 6.

Deviations of the build from this document, each the safest reading found against the code (recorded at the build, 21 December 2026):

- **Settings with no row.** As 2.12, no row is seeded. `GET` of a speed setting with no row answers the default at version 0; the first `PATCH` (with version 0) inserts the row, and a second one racing it gets 409, as a stale version does. A configuration section, `SpeedLimits:Defaults:<key>`, may name another default for a setting with no row (a value outside 1 to 1,000,000 is ignored). It is read only outside strict mode: in strict mode (every environment but Development, so production) the section is ignored and the defaults of 2.3 apply (review nit 4, section 5.6). The shipped settings leave it empty and the development settings raise every default, as they already do for the two auth limits, so tests run with high limits and each limit test sets its own.
- **The counter's own reads.** The counter statement and the once-a-minute read of the five settings run as plain SQL on the counter's own data source (2.4), built from the main connection string, not through the EF Core context, so they never take a connection of the main pool.
- **The main pool.** 2.4 asks for the main pool's `Maximum Pool Size` to be set explicitly. The build sets it to 12 in strict mode (every environment but Development), on both the `DB_*` path and a connection string with `Host=`, unless the string names its own size; Development and tests keep Npgsql's default of 100, since CI's parallel PostgreSQL tests open more. Each copy then holds at most 12 + 8 = 20 connections, two copies at once (a deploy overlap) at most 40, plus the migrate step and the restore check. *(Changed 22 Dec 2026, the owner, option (a), "one copy and smaller pools": the main pool from 20 to 12 and the counter's pool from 16 to 8; with 20 + 16 the sum was 84, more than a db.t3.micro is estimated to offer.)* **Release gate:** production has one engine service, which also serves the admin console. It runs one copy at steady state because the infra pins the service's autoscaling to `maxTaskCount` 1 (the infra pin, checked in the infra repo's CI; the owner, 22 December 2026, option (a)), and two during a deploy, which is blue-green with `maximumPercent` 200; every service that connects was counted. Should the pin allow more copies, the copies in the sum must follow it. The database server's limit follows its memory, less 3 connections kept for its superuser; before the release, `SHOW max_connections` on it must exceed 40 plus the migrate step and the restore check with a margin, and the release note states the sum. *(Added 22 Dec 2026, the owner's decision: the engine enforces this gate itself.)* The `migrate` step, on PostgreSQL unless `ASPNETCORE_ENVIRONMENT` or `DOTNET_ENVIRONMENT` says Development (the login check's rule; close to, not exactly, the engine's own `IsDevelopment()`, in which `ASPNETCORE_ENVIRONMENT` wins, so the two differ only when the variables disagree), reads `max_connections`, `superuser_reserved_connections` and `reserved_connections` (0 where the server has none) before any migration or role step writes anything, and requires usable = `max_connections` − `superuser_reserved_connections` − `reserved_connections` ≥ 2 copies × (main pool 12 + speed counter 8) + migrate 1 + restore check 1 + margin 10 = 52, each number from the constant that sets it (`DatabaseConnectionGate`). It prints one line in the migrate task's log, `migrate: connections: usable U (...), needed 52 (2 copies x (main pool 12 + speed counter 8) + migrate 1 + restore check 1 + margin 10): ok`; with too few it prints the same numbers with `failed (TOO FEW: ...)` and exits 1 with nothing changed, so the release stops at its migrate step and the running copy keeps serving; a setting it cannot read fails it the same way. A larger database class or smaller pools is then the owner's decision. Production's live `max_connections` is not known (estimated about 79 to 87 on db.t3.micro); the check passes while it is at least 55 plus `reserved_connections`, and the first production migrate line shows the real values. Once the gated image is live, a rollback re-runs the previous image's migrate step with its check, so a database that shrank in between could fail the rollback. Record: `docs/verification/2026-12-22__qa__verification__t18-connection-gate.md`.
- **Clock skew.** The full token check keeps `main`'s one minute of skew. A kept entry never outlives the token's own expiry, so in that last minute every request with the token is checked in full and no kept result serves it (2.8).
- **Parts.** Facts and locations are items of a stored JSON list, not rows; each is counted as a part, as 2.11 and review S4 count them.
- **The sizes on a page.** The stored sizes are read in a separate statement only when the find returned more than one listing (one listing is always kept). A listing that is gone between the find and that read weighs nothing.
- **The refill's round.** The pass reads the rows stale for the texts and the rows stale for the sizes as two reads in ID order, each through its own partial index, merged and cut to the round's 500; the same rows as one read with `OR`, for which PostgreSQL walked the whole primary key. T11-54's plan test now inserts rows that carry their sizes' mark, as every row written after T18 does, and checks that both indexes serve the round.
- **An amount's text** counts without trailing zeros (`10`, `10.0` and `10.00` are all two bytes), so the size written at an edit and the size the refill computes from the stored row agree on both databases.
- **Body sizes.** A body sent in chunks, with no `Content-Length`, is cut at the same 1,048,576 bytes; when the endpoint's own reading of the body fails because of the cut (the binding wraps the error), the answer is still 413 with the body of 2.7, not 400.
- **T11-55.** Its largest listing no longer fits the 1 MB cap. The test now makes the largest listing that fits under the cap with each text at its own cap, checks create and edit, and checks that one byte over the cap is 413 on both.
- **The migrate step's first run** (review N6). Every listing's sizes are stale after the migration, so the migrate step's refill pass rewrites every listing once, one transaction each, with no fault handler of its own (a fault ends the step with 1, as for the texts). The release note must state the number of listings, the largest listing's size and the expected time of the step. The pass's line now also counts the listings whose sizes are still stale (`SizesStale`, review N7); the new-database rehearsal (`scripts/new-database-rehearsal.sh`) now expects `Search text refilled: Listings=0, StaleLeft=0, StaleNew=0, SizesStale=0` on the empty database.
- **Test hosts outside Development.** Every request now writes a counter, so a test host started as Production or Staging on SQLite gets the schema made for it (it had none and answered only routes with no database work); the PostgreSQL test hosts that count delete the counter rows left by earlier tests when the first of them starts.

### 5.5 The measurement for question 4

`T18_26_OnPostgres_APageAtEitherBudget_LoadsWithinHalfTheSearchLimit_TheMeasurement` creates twelve listings at the validator's limits with short texts (the many-row case: 50 entities, 2,500 properties, 5,000 facts, 20 values, 50 locations and 50 periods, 7,670 parts, about 36 KB of text each) and four listings of about 1 MB, then times the search page's load (`LoadSearchPageAsync`, the median of three) of the first k of them. The test fails if a page at either budget takes over 1 second, half the search's 2-second limit.

| Page | Local PostgreSQL 16 | CI (PostgreSQL job) |
|------|---------------------|---------------------|
| 1 many-row listing (7,670 parts) | 23 ms | 9 ms |
| 2 (15,340 parts) | 38 ms | 14 ms |
| 4 (30,680 parts) | 94 ms | 39 ms |
| 6 (46,020 parts) | 221 ms | 50 ms |
| 8 (61,360 parts) | 202 ms | 68 ms |
| 12 (92,040 parts) | 301 ms | 114 ms |
| 1 listing of 1 MB | 18 ms | 9 ms |
| 2 of 1 MB | 27 ms | 15 ms |
| 4 of 1 MB | 57 ms | 18 ms |

The CI column is from CI run 50901615315; the final run of the build, 50905566314, measured 13, 24, 44, 62, 62 and 83 ms for the many-row pages and 10, 12 and 19 ms for the pages of 1 MB listings. The load grows about linearly with the parts: some 25 ms per 7,670 parts on a local machine, some 10 ms in CI. The numbers chosen: **40,000 parts** (five many-row listings, about 0.15 s locally, under 0.05 s in CI) and **4 MiB** (four listings at the cap, about 0.06 s locally, 0.02 s in CI). Both leave a margin of more than five times for a slower production database and its network before a page nears 1 second, and keep a page of the old largest listings' kind (some 26 MB each, 1.1 to 2.1 seconds) impossible for any listing made or edited after the release. The byte budget did not need lowering.

### 5.6 Review fixes

Three reviews of the build (security; specification and tests; correctness and concurrency), 21 December 2026. Each fix has its test; none loosens a test.

- **CI's PostgreSQL job, the burst test** (`TD_ADM_031_SC6_B2_ParallelBadTokenBurst_AtMostTwenty`, run 50908093136: 18 of 40 answers 303 where 20 were due). Evidence: the test server's log in the job's "Stop containers" step holds ten `FATAL: sorry, too many clients already` at 21:56:46.9, the burst's moment; the engine's log has two admin-host requests failing at that moment on opening a connection to the test database (`InvalidOperationException` from a `PostgresException`), answered 500. So the two missing answers were 500s, from the test server's connection limit (PostgreSQL's default of 100), not from the counter: no counter warning at that time, and the test took 0.3 seconds, under the counter's 1-second wait. T18 raised the test process's connections: each test host now holds a counter pool of up to 16 (8 since 22 Dec 2026, 5.4) beside its main pool (Npgsql's default of 100 outside strict mode), and many hosts are alive at once. Reproduced locally with the server's limit at 40: the same 500s and the same server line. The fix: CI's test server takes 300 connections. In production each copy's pools are bounded (20 + 16 then, 12 + 8 since 22 Dec 2026; the release gate in 5.4), so a burst waits for a pooled connection instead of opening more. `TD_ADM_031_RealVerifier_AcceptsEnrolledTotp`, which failed in a reviewer's second local run of the class, inserts a fixed email and fails with a duplicate key on any second run against the same database; it sends no request through T18's step, and is not a T18 effect.
- **S1.** A token that names no key (issued before T18) is refused (401) on the routes that always check in full: rotate, and the callback add, challenge and prove. A cancelled key's old token could otherwise make itself a new key or a callback address. On revoke it is accepted, as question 7 has it, but may revoke only itself (re-check fix below).
- **S2.** Each speed setting has a minimum: 60 calls per key, 300 per address, 10 changing calls and 5 searches per participant, 1 start; a lower value is refused with 400 and a stored row below it is read as the default, with the Warning line. The defaults are unchanged.
- **N2 (security).** Every call of a token that names no key counts under its participant with the per-key number (a counter of the key kind whose subject is `participant:` and the participant's ID), as 2.2 says; before, only its changing calls and searches were counted.
- **N3 (security).** `POST /auth/token` carries its key in the body; once the key is checked, the call counts against the key's per-key limit.
- **N4 (security).** The settings-read warning names the fault's type only.
- **N5 (security), a known limit.** The address is counted by its /64 for IPv6; a subscriber with a /48 has 65,536 of them. Question 6's second limit covers shared addresses; an edge limit (question 5) is what would close it.
- **Memory.** When it is full, the copy's memory drops ended windows, then entries that are not over, and keeps the subjects known to be over (N1). An entry whose window has ended by the database's clock refuses nothing (N3). A counter statement that fails lowers the copy's own counts again, so the memory never refuses a request the database would pass (nit 1).
- **The counter.** A deadlock with the clean-up's delete (they lock old rows in different orders) is retried once before the 503 (N1). The `Retry-After` is never longer than one window (N2). The clean-up's age is two hours or twice the longest configured window, whichever is longer (N4).
- **Configured defaults.** `SpeedLimits:Defaults` is read only outside strict mode, so in production a limit changes only through the audited settings page (nit 4).
- **Tests added.** A race of two first changes of a setting (one 200, one 409; N8); the operator's deactivation on one copy honoured by the other within the bound (nit 5); the copy's memory and the wait's bounds (`SpeedMemoryTests`); the auth limit tests away from the window's edge (C1).
- **The suite before and after** (section 4; review C2). The whole suite on SQLite, Release, on one machine: `main` at ea4deba (T17 merged, a copy without its git folder) and this branch after the review fixes. `main`: 4,067 passed, 8 failed, 202 skipped (4,277 in all). The branch at f51b506: 4,171 passed, 6 failed, 212 skipped (4,389 in all); the later commits only add the tests named in this section, and CI runs the whole suite on each; the 6 are the known Windows-only failures (four Newman script tests, `SecSc6`, `SecR2`), failing on `main` too. Results changed: none for a test on both sides, except `main`'s two other failures (`Spec13_8_TheOutputFolder_IsRefusedInsideAGitWorkTree` and `TD_ADM_150_Repository_HasNoEmailAddressOutsideTheAllowlist`), which need a git folder the copy of `main` lacked; both pass on the branch. Three tests renamed by T18 (T11-55, T11-57, T17-28) appear on one side only; 112 tests are new. Total time: 645 seconds on `main`, 571 on the branch. Slowest changes: the new T18 classes (`CallerCheckTests` 13 s, `AdminSpeedSettingsTests` 10 s, `SpeedLimitPostgresTests` 10 s on SQLite, `ListingSearchPageBudgetTests` 7 s); among existing tests, five are about 3 to 10 seconds slower, each one that reads the repository's own files (`ReleaseMigrationRulesTests.TheMigrationsSinceTheLastRelease_OnlyAdd` 10 s, a static-file mount scan 7 s, the word-list proof 6 s, a migration scan 3 s, a settings scan 3 s), which took well under a second on the copy with no git folder; they are not on the request path, so the counter write does not explain them, and the comparison cannot separate the two copies' file trees from T18. No existing class is slower for T18's counter write; the slowest existing classes ran faster on the branch (for example `AdminPasswordResetTests` 62 s to 39 s, machine noise).
- **Re-check fixes** (a second security and correctness check, 21 December 2026).
  - *Revoke with a token that names no key.* After S1 such a token got 401 on `POST /auth/revoke`, against question 7 and leaving a leaked old token unable to revoke itself. The route alone of those that check in full now accepts it, checked in full otherwise; it may revoke only the `jti` it presents (204), any other `jti` gets 204 with nothing revoked, and a key 401. Rotate and the three callback routes still refuse it. T18-23 (`T18_23_ATokenNamingNoKey_MayRevokeOnlyItself_204`).
  - *The count given back.* The copy's memory gives a request's count back only when no counter connection was obtained (the pool's 1-second wait ran out, or the database could not be reached), so the statement was never sent. A statement that was sent and then failed or timed out may have counted, and giving its count back let one subject keep the counter's connections full during an outage. The fault says which (`StatementSent`); T18-10's two tests check it: the statement one over the pool (now the 9th) at once was not sent, the one queued on a locked row was.
  - *The memory's window end* is never more than one window away, as `Retry-After` is (N2): a statement's `now()` from before a lock wait no longer makes a refusal from memory say 61 (`SpeedMemoryTests.ARecordedWindowEnd_IsNeverMoreThanOneWindowAway`).
  - *Tested where cheap, noted where not.* The `Retry-After` clamp (N2) is tested by `SpeedMemoryTests.TheWait_IsFromOneSecondToOneWindow`. The deadlock retry (N1) has no test: a deadlock between the counter statement and the clean-up's delete cannot be brought about on demand; it is one retry of the same statement on `PostgresErrorCodes.DeadlockDetected` (40P01), after which a second fault is the 503 as before.
  - *A known small limit:* `POST /auth/token` counts against its key (N3) in the database only, not in the copy's memory, and writes no log line the first time a key passes its limit. It is bounded by the per-address token limit (30 a minute), which is counted in memory and logged.
- **Recorded, unchanged.** A start whose participant hold matches no row (the participant deleted between the sign-in check and the hold) answers 401. The operator's edit of a listing's name or description leaves its sizes stale for the refill pass, which writes them within 5 minutes; until then the listing is alone on its search page. A 413 for a declared `Content-Length` over the cap is answered before the counting step, so it is not counted.

## 6. What T18 does not include

| Left out | Step |
|----------|------|
| The Platform as a caller, bots and their keys, key scopes, closing open sign-up; the Platform's own limits | T20 |
| The doorway's daily action limit (`TakeDoorwayAsync` in the 13 Dec code) | T22 |
| Suspension with a reason | T24 |
| Search without sign-in, and its limits per visitor | T39 |
| An edge limit at the load balancer (question 5) | Not planned here |
| Faster delivery or fair order between receivers | A later step after T17 |

## Questions for the owner

**Question 1. What numbers should the limits start at?** Every number can be changed later by the operator on the engine settings page, without a release.

- (a) Per key: 600 calls a minute. Per participant, across all its keys: at most 120 calls a minute that change something and 30 searches. Per address: 3,000 calls a minute. Sign-up 10 and tokens 30 a minute per address, as today. 100 negotiation starts per participant in any 24 hours (a rolling day, not the calendar day).
- (b) The 13 Dec numbers only: 600 a minute per key, 100,000 a minute per address, 100 starts a day; no separate limits for changes or searches.
- (c) Tighter: 300 a minute per key, 60 changes and 20 searches per participant, 1,000 per address; the rest as (a).

Recommended: (a). One busy bot fits well inside it, while a single caller can no longer flood search, flood the other party with events, or hide behind one address.

**Question 2. What do callers see about the limits?**

- (a) The README publishes the per-key, change, search and start numbers; a refused call gets 429 with `Retry-After`; nothing on calls that pass.
- (b) As (a), and every answer also carries `RateLimit-Limit`, `RateLimit-Remaining` and `RateLimit-Reset` headers.
- (c) Nothing published; only 429 with `Retry-After`.

Recommended: (a). Bot builders can plan to the numbers and retry correctly; extra headers on every call cost a little on every call and can come later.

**Question 3. Which routes are left out of the limits?**

- (a) Only the load balancer's health check (`/health`). The admin console is counted per address with the address limit, never per key, and keeps its sign-in lockout.
- (b) The health check and the whole admin console.
- (c) Nothing left out, the health check included.

Recommended: (a). A refused health check would take a working copy out of service, while the admin console, open on the internet, still gets a flood guard that one operator never reaches.

**Question 4. How should T18 close T11's limit 1?** When T11 closed, you accepted that two or three of the largest listings on one search page can make every search for their words fail with 422, until T18 sets size limits. A listing at today's largest allowed size (about 26 MB of text) takes 1.1 to 2.1 seconds to load on its own, so no rule about pages alone can fix a page that holds even one of them.

- (a) A size cap and a page budget: create and edit refuse a listing over 1 MB; a search page stops early once its listings reach about 4 MB, or a fixed number of stored parts (so many short listings cannot slow a page either), and the next page continues from there. Every search answer is then at most about 4 MB. A listing already over 1 MB when T18 goes out stays until its owner edits it; it is shown alone on its page, and until then it can still take up to about 2 seconds to load and so still make a search for its words fail with 422.
- (b) A page budget only: listings keep today's largest size; a search page stops early at about 4 MB but always holds at least one listing, and loading that one no longer counts against the 2-second limit. The 422 goes away, but one answer can still be about 26 MB and take more than 4 seconds.
- (c) Leave the limit open and move it to the growth step that reaches 10 million listings.

Recommended: (a). It is the only option that removes the 422 for every listing made or edited from then on and bounds the size of every search answer, and 1 MB of text is far more than a real listing needs.

**Question 5. Should an edge limit at the AWS load balancer (an AWS WAF rate rule) come with T18?** It stops floods from many addresses before they reach the engine and its database. Without it, such a flood can use up a copy's 16 (8 since 22 Dec 2026, 5.4) connections for counting, and every caller of that copy then gets "try again shortly" (503) while the flood lasts, though the database is healthy. It is an infrastructure change with its own release and a monthly cost: a few dollars a month plus a fee per million requests.

- (a) Not in T18. Decide it before the invite beta, with the admin edge limit already planned as a follow-up.
- (b) Yes, as its own infrastructure release after T18, with its cost shown for your OK before deploy.

Recommended: (a). T18's limits meet E6.5 in the engine at no cost, a flood from one address now stops at each copy, and there is no traffic yet that needs an edge limit; the follow-up already has a date before the beta.

**Question 6. Do you accept the limits that stay after T18?** Each is bounded, and each names the step that looks at it again.

1. Up to twice a per-minute limit can pass across the boundary of two minutes (accepted the same way for T17's challenges).
2. People who share one network address (an office, a mobile carrier) share its 3,000 calls a minute.
3. Tokens issued before T18's release do not stop when their key is cancelled, for at most 61 minutes after the release.
4. A participant who places and withdraws offers in a loop can send the other side's receiver about two events a second, which can slow other receivers' deliveries (a later step after T17).
5. Until T20 closes open sign-up, one person can register up to 10 participants a minute from one address, each with its own search and change allowance; only the address limit bounds them together (T20).
6. A caller whose every search takes the full 2 seconds can still hold one of a copy's search places for much of a minute (the growth steps' load tests).
7. A search refused at its time limit (422) carries no retry hint, as T11 built it: it is not a speed limit, and sending the same search again does not help.
8. A flood from very many addresses at once still reaches the engine, and while it lasts it can fill a copy's 16 (8 since 22 Dec 2026, 5.4) connections for counting, so every caller of that copy gets 503, though the database is healthy (question 5).
9. The Platform's own limits wait for T20.
10. A listing already over 1 MB when T18 goes out can still make a search for its words fail with 422 until its owner edits it (question 4 (a)).

- (a) Accept all ten as listed.
- (b) Accept some; name those T18 must fix first.

Recommended: (a). None exposes data; each is bounded, though some last until a later step (item 5 until T20 closes open sign-up), and each already has the step that revisits it.

**Question 7. What should a caller get when they revoke a token that is not theirs?** Today `POST /auth/revoke` with a token ID revokes any token at all, whoever it belongs to, and always answers 204. T18 makes it revoke only the caller's own tokens. Tokens from before T18's release, or from the old version during a deploy or a rollback, can then be revoked only by presenting that same token; they expire within 61 minutes. *(Added at the review: a token from before T18's release names no key; on this route it may revoke only itself, and any other token ID gets the same answer as one that is not the caller's; 2.8.)*

- (a) 404, no body, for a token ID that is not the caller's or is unknown; 204 for the caller's own, already revoked or not.
- (b) 204 for every token ID, as today, but only the caller's own is revoked.

Recommended: (b). Callers see no change, and the answer still tells nobody whether a token ID exists or whose it is.
