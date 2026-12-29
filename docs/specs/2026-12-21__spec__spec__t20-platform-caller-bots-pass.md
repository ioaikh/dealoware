# T20 — Task document: the Platform as a caller, bots and scoped keys, the user pass, the verified email

| Field | Value |
|-------|-------|
| Step | T20 of the General Plan, version 15 (Stage 2, engine) |
| Implements | High Level Specification, version 16, items **E6.1** (the Platform's powers 1 to 3; power 4 is T49's), **E6.2**, **E6.3**, **E4.1**, the verified-email refusal of **E3.1**, and **S6**. With them, two limits earlier steps left to T20: T14's known limits 1 (any key reads contact) and 2 (the contact email is not verified), and T18's limits that wait for T20 (question 6, items 5 and 9). Nothing else |
| General Plan row | General Plan, version 15, row T20. The row needs nothing from the owner; the questions in 5.6 come from deviations and choices this document finds |
| Depends on | The General Plan row names T19. On `main` (`ea4deba`; since then `a7f206b`, which changes only the Postman collection and two records): T14 to T17. T18 (speed limits, the caller check and its cache, `IssuedTokens`, the revoke rule) is pull request #130 on branch `claude/t18-speed-limits` (`7bbff1f`) and merges before T20 is built; this document is written on top of it (2.10). T19 (the Stage 1 exit run) is not closed; its run uses the open sign-up, so T20's release must not close it before that run (question 5) |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T19 |
| Source | The plan items above; `main` and T18's branch as they are now; the T20 part of the 13 December build (commit `2e21a4f`, migration `20261213175511_T20PlatformCaller`), used as reference only and checked against `main` (section 5.1) |
| Status | Written 21 December 2026. Independent review 21 December 2026: accept after fixes, the fixes made (5.2). Re-check the same day: accept after fixes, the fixes made (5.2). The owner answered all eight questions on 21 December 2026 (5.3). Built 22 December 2026 on branch `claude/t20-platform-caller`, in one pull request (D7); what the build found is in 5.4 (D6 to D9). Written against the plan versions of 21 December (HLS 14, GA 14, PRD 15, General Plan 13); the owner accepted HLS version 16, GA version 16, PRD version 17 and General Plan version 15 on 22 December 2026, which carry the updates D1 to D5 ask (5.3), and this document now cites them. Independent reviews of the build 22 December 2026, the fixes made in the same pull request. Built before T19 closed, by the owner's order (D9): the pull request is not merged until T19 closes, after release B ships |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only. |

Short names: **HLS** is the High Level Specification, version 16; **GA** the General architecture, version 16; **PRD** the Product requirements, version 17; **General Plan** is version 15 (all accepted 22 December 2026). **The 13 Dec draft** is the T20 part of commit `2e21a4f`. **T18** is T18 as built on its branch. **The Platform** is the private service that will hold accounts and the website (built from T25 on). **Platform identity** is the secret the engine is set up with to recognise the Platform (2.3). **Signed call** is a request that carries a valid Platform signature (2.3). **Pass** is the short-lived credential the Platform obtains to act for one participant (2.6). **Bot** is a named record under a participant with a permanent ID (2.5). **Scope** is `full` or `assistant`. **Participant key** is a key with no bot, as `/auth/register` and `/auth/rotate-key` make them on `main`. **Mark** is the verified mark on a participant's contact email (2.7). **The rule** is E3.1's refusal of a party with no verified email, with E4.1's "an unverified email is never shared" (2.7). **Sub** is a participant's public ID (`participant:{uuid}`). **Copy** is one running engine process. **The caller check** is T18's `CallerCheck`.

## 1. Scope

| Plan item | In short | Section |
|-----------|----------|---------|
| E6.1, power 1 | The Platform creates a participant, sets the mark on its contact email, and creates or cancels its bots and their keys | 2.3, 2.5, 2.7, 3.2 |
| E6.1, power 2 | The Platform obtains a pass lasting minutes to act for one user, only while that user is signed in | 2.6, 3.2 |
| E6.1, power 3 | The Platform receives all events | 2.8 (T17's delivery, unchanged) |
| E6.1, "nothing else; every use is logged; the assistant uses none" | The Platform is a caller type of its own in the privacy rules, with no field reads; each use is recorded | 2.2, 2.9, 4.1 |
| E6.2 | A setting for open sign-up, on by default; an engine set up with a Platform identity refuses to start while it is on | 2.4 |
| E6.3 and S6 | Bots with a name, a scope and a key; several per participant; one cancelled without the others; a permanent ID and a replaceable key; a full key acts as its owner, an assistant key works only at the assistant doorway; the key-for-token exchange stays | 2.5 |
| E4.1 | The mark, set only by the Platform; an unverified email is never shared | 2.7 |
| E3.1 (the verified-email part) | A start is refused when either party has no verified email | 2.7 |
| T14, known limits 1 and 2 | Any key reads contact; the email is not verified | 2.5 (assistant keys refused there), 2.7 |
| T17, section 7 | The mark on the deal's emails | 2.7 |
| T18, question 6, items 5 and 9 | Open sign-up lets one address make 10 participants a minute; the Platform's own limits. T20 builds the means; item 5 closes on the live service only when open sign-up is switched off there (T25 under question 5 (a)) | 2.4, 2.10 |

Power 4 (setting a score) is T49's (General Plan row T20). Bot Passport itself, accounts and the website are the Platform's (T26, T30, T34).

## 2. Architecture

### 2.1 What exists on `main` and on T18's branch

- **Callers.** A participant is made by `POST /auth/register` (open to anyone, 10 a minute per address) with one key (`dlw_{prefix}_{random}`, stored as a SHA-256 hash). A key is exchanged for a token (`POST /auth/token`, HS256, audience `dealoware-api`). `POST /auth/rotate-key` makes a new participant key; called with a key it also revokes that key; called with a token it revokes nothing. Every key acts as its participant, everywhere. There are no bots, no scopes and no Platform caller.
- **The privacy rules** (`FieldPolicy`) have the caller types `User`, `OwnAgent`, `Counterparty`, `Stranger`, `Unauthenticated` and `CoreOwner`. The assistant doorway (`/assistant/invoke`, `/assistant/capabilities`) acts for the caller's own participant through the agent gateway.
- **Contact.** `Participants.ContactEmail` is set by `PATCH /profile`. T14 releases it to the other party after an accept (`ContactRelease`); T17 puts it in the signed deal (`SignedDeal`). Nothing marks it verified.
- **T18** adds the counting step (`SpeedLimitMiddleware`, after `BodySizeMiddleware`), the caller check with its 50-second cache of valid results (`CallerCheck`, `CheckedCaller`), the `dlw_key` claim on tokens, `IssuedTokens`, and the rule that `POST /auth/revoke` revokes only the caller's own token.
- **T17** delivers each event to the Platform's address when the deployment setting `DEALOWARE_EVENTS_PLATFORM_URL` is set (off until T25), and records every delivery.

### 2.2 The callers after T20, and how each is proven

| Caller | Proves it with | Acts as | Section |
|--------|----------------|---------|---------|
| A participant key (open sign-up) | Its key, or a token from it | Its participant, everywhere, as today | 2.5 |
| A bot with a `full` key | Its key, or a token from it | Its owner participant, everywhere except key management and `/platform` | 2.5 |
| A bot with an `assistant` key | Its key, or a token from it | Its owner participant, at the assistant doorway only | 2.5 |
| The Platform, acting for one user | A pass, on a signed call | That participant, everywhere except key management and the doorway | 2.6 |
| The Platform itself | A signed call with no participant credential | No participant. Only the routes of its powers under `/platform` | 2.3 |
| The operator | The admin console's session, unchanged | `CoreOwner` | — |

The privacy rules gain one caller type, `Platform` (GA C2: one rulebook). It reads no field. It writes only the fields its powers set: a new participant, the contact email with its mark, and a bot's name, scope and key. A pass and a bot key are not new caller types: both are the participant (`User`), or at the doorway `OwnAgent`, so every existing rule still applies to what they see.

### 2.3 The Platform's identity

- **A signed call** (question 4, recommended). The Platform holds a secret; the engine is set up with the same secret. Each call from the Platform carries one header, `Dealoware-Platform: kid=<key ID>,t=<Unix seconds>,n=<nonce>,sig=<base64url HMAC-SHA256>`, where the nonce is 22 to 64 base64url characters, fresh random for each call (at least 128 bits), and the signature is over the text `v1`, the time, the nonce, the method (upper case, as sent), the raw request target (path and query exactly as sent, `IHttpRequestFeature.RawTarget`; an absolute-form target is refused), the base64url SHA-256 of the body, the value of the `Authorization` header (empty when there is none), and the value of T16's `Idempotency-Key` header (empty when there is none), joined by line feeds. The secret never travels. The Platform signs each attempt anew, with a new time and nonce; it never sends a header twice, so its own retries are new calls (4.2). A call is signed when the header appears once with each of its four parts once, the request has at most one `Authorization` header and at most one `Idempotency-Key` header, its key ID is one the engine knows, its time is within 60 seconds of the engine's clock, and the signature matches in fixed time (`CryptographicOperations.FixedTimeEquals`). The load balancer passes the target and the `Authorization` header unchanged; T25's contract tests prove it on the hosted path.
- **No replay of a power.** A signed call to a power route (3.2) records its key ID and nonce in its `PlatformUses` row (2.9), under a unique index. The engine first looks the nonce up and refuses a used one before any work; the row itself is added once, with its final outcome, in the same transaction as the power's change, with that transaction's final save (the table is append-only, so it is never updated). Its place among the transaction's statements does not matter: the change and the row commit together or not at all, so a change never stands without its row, and a failed row insert undoes the change. A second call with the same key ID and nonce is refused (401, reason class `replay`) and changes nothing, whenever it comes: two at once both pass the look-up; whichever inserts the row second waits on the first's uncommitted index entry and, when the first commits, fails, and its whole transaction rolls back (if the first rolls back instead, the second goes on). Where a power's transaction rolls back on another unique index (the two create races of 2.5 and 2.7), the row is written in the second transaction that forms the answer, under the same nonce rule. So a captured `POST /platform/bots/{botId}/key` or `POST /platform/passes` gives its replayer no key and no pass, and a captured contact set cannot put back an older email. Other signed calls, those a pass makes for a user and the Platform's calls with no credential, are not recorded (a database write on every website request); one of them can be repeated only within the 60 seconds, as the same request, with the same request key (5.5).
- **One secret per deployment.** The signature does not name the engine it is for, so each engine deployment (the live service, T25's test copy, a developer's engine) is given its own secrets and key IDs, never another's. A call signed for the test copy then fails on the live service.
- **Two secrets at once**, so the secret can be replaced without downtime (HLS P1.2): the setting `DEALOWARE_PLATFORM_KEYS` holds one or two entries `kid:secret`. To replace: add the new one, restart, move the Platform to it, remove the old one, restart.
- **Checked at start.** Each secret at least 32 bytes after base64url decoding, each key ID 1 to 32 characters of `a-z`, `0-9` and `-`, at most two, no repeat; each secret distinct from the other, and none equal to the token signing key (as text or as bytes). Anything else: the engine does not start (exit 1, as for a weak token signing key).
- **Set up with a Platform identity** means `DEALOWARE_PLATFORM_KEYS` holds at least one entry. Without one, every `/platform` route answers 404 and a `Dealoware-Platform` header is ignored on every route (not checked, not refused, not logged), so an engine run by someone else shows no Platform surface and behaves exactly as today.
- **What a signature does.** It authenticates the Platform's power routes (3.2); it is required for a pass (2.6); and it moves the request's speed count from the address to the Platform (2.10). It never adds a power to a participant credential: a signed call with a bot key is still that bot, and a power route refuses any call that carries `Authorization`.
- **Which participants the powers reach.** Power 1's contact set and bot routes and power 2 act only on participants the Platform made (`PlatformRef` set); any other participant, such as one made by open sign-up, answers 404 as an unknown one (ACC-6: no participant exists without an account). A leaked secret then reaches no participant made outside the Platform.
- **Where the secret lives** on the hosted service: Secrets Manager, given to the engine as an environment variable, the way the token signing key is. Since each deployment has its own, that is one secret for the live service and a second for T25's test copy, about $0.40 a month each; both are set up at T25 with the owner's OK. Nothing is set on the live service before T25 (question 5).

### 2.4 Open sign-up and its start-up check (E6.2)

- **A deployment setting**, `DEALOWARE_OPEN_SIGNUP`, `on` or `off`; missing means `on` (an engine run by someone else). Any other value: no start. It is not an operator setting in the console, so it cannot change while the engine runs, and the start-up check sees the value that holds for the process's whole life.
- **The start-up check.** With a Platform identity set and open sign-up `on`, the engine writes one line saying why and exits with code 1 (GA section 11: open sign-up left on by mistake). One start-up line states the result: `[Platform] identity: set (keys: a, b); open sign-up: off; verified-email rule: on`.
- **Off.** `POST /auth/register` answers 403 (3.4) and makes nothing. T18 still counts the call against the address first (10 a minute), so a closed sign-up costs no more than an open one. A participant then exists only through the Platform (power 1). Open sign-up `off` with no Platform identity is allowed (an operator freezing sign-ups); the start-up line then warns that no participant can be made.
- **On** (no Platform identity): register works as today.

### 2.5 Bots and scoped keys (E6.3, S6)

- **A bot** is a row of the new table `Bots`: a permanent ID, the owner participant, a name (1 to 100 characters), a scope (`full` or `assistant`, fixed for the bot's life), the Platform's own reference for it, the time made, the time cancelled. Only the Platform makes, re-keys and cancels bots (power 1; PRD decision 70: bots are managed on the website only). A participant holds at most 50 bots that are not cancelled (question 8).
- **Create.** In one transaction: the owner's participant row is held first, with the hold a new listing takes (`ClaimForNewListingAsync`: active and not deleted), then its bots not cancelled are counted, then the bot and its key are added. Two creates for one participant therefore run one after the other, so the cap is exact; a create and the operator's delete of the participant also run one after the other (the delete then leaves the bot's key refused by the caller check, as every key of a deleted participant). Two creates with the same `platformRef` at once: the unique index refuses the second, whose transaction rolls back; it reads the first's bot and answers 409 with its ID.
- **A bot's key** is an ordinary key row with two new columns: `BotId`, and `Scope`, copied from the bot when the key is made. A bot has at most one key that is not revoked, held by the bot's row (below) and also by the database: `IX_ApiKeyCredentials_BotId` is unique where `BotId` is set and `RevokedAt` is null (both databases support such an index). The key is shown once, in the answer that makes it, and is stored only as its hash, as today.
- **Replace.** The bot's row is held first (an update that moves its `Version` while it is not cancelled, with no earlier read to match, so a second replace waits and then works on what the first committed; matching nothing means cancelled, 409), then its live key is revoked and a new one made, in one transaction. Two replaces at once run one after the other, so exactly one live key remains. A bot whose participant is deleted is not re-keyed (404, read after the hold), since its key would be refused everywhere; it can still be cancelled. The bot's ID, name and scope do not change (ACC-13).
- **Cancel.** The bot's row is held (the same update, which also sets `CancelledAt`), and its key revoked, in one transaction. Other bots of the participant are untouched. A cancelled bot cannot be re-keyed or revived. Cancelling again answers as the first time.
- **Within one minute everywhere** (P3.2, E6.6). On the copy that made the change, the revoked key's entries are dropped from the caller check's cache at once after the commit (`CallerCheck.DropKey`); on other copies they lapse within T18's 50 seconds. A token from the revoked key stops with it (T18: tokens carry `dlw_key`, and the full check reads the key).
- **The scope rule, deny by default.** After the caller check, a small gate (`CallerScopeGate`) reads the checked caller from the request (no second check) and the endpoint's metadata. A caller with scope `assistant` passes only on endpoints marked `AllowAssistantScope`: `POST /assistant/invoke` and `GET /assistant/capabilities`. Every other endpoint, present or future, refuses it with 403 (3.4): public reads such as search too (the caller may drop the key), the three `/connectors/...` routes, `POST /auth/revoke` (an assistant bot's key is cancelled through the Platform) and `/callbacks`. Two kinds of route never see a participant credential and are outside the gate: the admin host's paths (T18's counting step does not read a credential there; the admin session guards them) and the routes T18 exempts from counting (`/health`). The gate also passes a request with no endpoint (404). This closes T14's known limit 1: an assistant key no longer reads contact on the negotiation and offer reads.
- **Tokens keep working as built** (E6.3). `POST /auth/token` takes the key in its body, so the gate does not stand in its way; a token from an assistant key has the same scope, because the full check reads the key named by `dlw_key` and takes its scope from that row. Tokens issued before T20 come only from participant keys, so they are `full`.
- **Key management by a bot.** `POST /auth/rotate-key` with a bot's key or token answers 403: a bot's key is replaced through the Platform. On the 13 Dec draft and on `main` it would make a participant key with no bot, which outlives the bot's cancellation (5.1, F6). `POST /auth/revoke` stays as T18 builds it: a `full` bot may revoke its own key or tokens, and, acting as its owner, any other key of the same participant (`AuthEndpoints.Revoke` checks only the participant), which leaves that bot without a live key until the Platform replaces it; an `assistant` bot is refused by the gate.
- **A participant key** (`BotId` null) acts as today. The Platform's participants get none (2.12), so every key of a participant the Platform made is a bot's key. The participant keys made by open sign-up before a Platform identity is set keep working, and `POST /auth/rotate-key` still renews them, until the operator removes those participants (5.5, item 7); the rule (2.7) already stops them starting or accepting.

### 2.6 The user pass (power 2)

- **Issued** by `POST /platform/passes` on a signed call, naming the participant (one the Platform made, 2.3) and the Platform's session for the signed-in user (an opaque reference of 16 to 200 characters that the Platform makes per sign-in from at least 128 random bits, so its unsalted hash below cannot be guessed back). The engine cannot see the Platform's sessions; the Platform's word that the user is signed in is what the engine has. It records the request (2.9) and binds the pass to the session (below), so the Platform can end every pass of a session when the user signs out.
- **What it is.** A token signed with the engine's token signing key, with its own audience `dealoware-pass`, so the token check of `main` (audience `dealoware-api`) refuses it everywhere a pass is not expected, and a token is never accepted as a pass. Claims: `sub`, `jti`, `iat`, `exp`, and `dlw_session`, the SHA-256 of the session reference (the engine never keeps the reference itself).
- **Lifetime: 5 minutes**, with 30 seconds of clock skew at most (HLS section 6 leaves the length to the task; the GA says minutes). The Platform asks for a new one as needed; a pass is never refreshed.
- **Bound to the Platform.** A request with a pass is accepted only on a signed call, and the signature covers the `Authorization` header, so a pass copied out of a log or a browser is useless without the Platform's secret. The caller check keeps a pass's result like a token's, but whether the request in hand is signed is decided on every request before the kept result is used: a kept pass on an unsigned request is 401.
- **Ended early.** `POST /platform/sessions/end` (signed) revokes every pass issued for that session that has not expired, by adding its `jti` to the existing `RevokedTokens` table; the copy that ends it drops them from the cache at once after the commit, other copies within 50 seconds. `RevokedTokens` is keyed by `jti`, so a `jti` is added only where it is not there yet (an insert that skips an existing key), and two ends of one session at once, or an end racing a pass's own revoke, both answer 204 with each pass revoked once. A pass can also be revoked by presenting it to `POST /auth/revoke` (T18's rule for the presented token).
- **On the routes that always check in full** (T18: `POST /auth/revoke`, `POST /auth/rotate-key`, and T17's add, challenge and prove of `/callbacks`), a pass is checked in full as a pass (signature, lifetime, `jti` not revoked, participant active and not deleted, the request signed). T18's refusal there of a token with no `dlw_key` is for tokens of audience `dealoware-api`; a pass never carries `dlw_key` and is not refused for it.
- **Recorded at issue** in the new table `PlatformPasses` (`jti`, participant, session hash, expiry), so a session's passes can be found; T18's clean-up deletes rows an hour after they expire.
- **What a pass may do.** Everything its participant may do through the API (`User`), with these exceptions, each 403: `POST /auth/rotate-key` (a pass never makes a key the Platform could keep), `POST /auth/revoke` with a key in the body, and the assistant doorway (`/assistant/...`), so the assistant cannot be run on a pass (E6.1, AST-18). Refused for a participant that is deleted or not active, at issue and, through the caller check, within 50 seconds after.

### 2.7 The verified mark and the rule (E4.1, E3.1)

- **The mark** is `Participants.ContactEmailVerifiedAt`, the time the Platform set it. Only the Platform writes it, and always together with the email it verified: `PUT /platform/participants/{sub}/contact`. A participant made by the Platform (`POST /platform/participants`) is made with its verified email and its mark in one step, after the Platform's own check (HLS P2.1). Two creates with the same `platformRef` at once: the unique index refuses the second, whose transaction rolls back; in a second transaction it reads the first's participant and answers 200 as a repeat. A repeat answers only the participant's sub and creation time, never its stored name or email (the Platform reads no field), and a repeat whose participant is deleted answers 409 (3.4).
- **When the rule applies** (question 1, recommended (a)): whenever a Platform identity is set. Without one (an engine run by someone else, and the live service until T25), no Platform can set a mark, so the engine works as today and every answer that releases an email says it is not verified.
- **Under the rule:**
  - **Start** (E3.1). Inside the start's transaction, right after T18's hold on the caller's participant row and before the daily start limit: a caller with no mark gets 403 (3.4). A listing owner with no mark is refused at T12's row 10, with the owner's not-active check and in the same answer: the 409 of a listing that takes no negotiations (row 8's body, byte for byte), before the own-listing, intent and live checks, so the caller learns nothing about the owner before an accept.
  - **Accept** (question 2, recommended (a), PRD CON-5): refused the same way when either party has no mark, after the accept's existing checks of the offer and the negotiation, so only an accept that would otherwise pass learns it; nothing changes.
  - **Release** (E4.1). T14's re-reads, the accept's answer and T17's signed deal give an email only when its owner has the mark; otherwise none.
  - **Changing the email** (question 3, recommended (a)). `PATCH /profile` refuses `contactEmail` with 403; the person changes it on the website, the Platform verifies the new one and sets it with its mark. Until then the old, verified email stays in use (HLS P2.4: a changed email is verified before it is used). A mark is therefore never removed, so no race can share an email between a check and a read.
- **What callers see in every case.** `GET /profile` gains `contactEmailVerified` (and `contactEmailVerifiedAt`). Answers that carry `counterpartyContactEmail` after an accept gain `counterpartyContactEmailVerified`. Each party in the signed deal gains `contactEmailVerified`. Nothing about the mark is shown to the other side before an accept.
- **Participants made before the rule** (open sign-up, no mark), such as the test participants on the live service, cannot start or accept once the rule applies, and their emails are not shared. Their listings stay in search but take no start; the operator can remove them (5.5). The Platform cannot take them over: its powers reach only the participants it made (2.3).

### 2.8 Power 3: all events

T17 already delivers one signed message per recipient for every event to the Platform's address (`DEALOWARE_EVENTS_PLATFORM_URL`, off until T25), records every delivery and every attempt, and lists give-ups for the operator. That is power 3, and its record is T17's delivery tables. T20 adds no route: the 13 Dec draft's pull list of events (`GET /platform/events`) is not built (5.1, F12). The Platform's address and the Platform identity are set together at T25.

### 2.9 The record of every use

- **A table, `PlatformUses`**, one row for each signed call to a power route, written in the same transaction as the change it records: the time, the power (`participant-create`, `contact-set`, `bot-create`, `bot-key-replace`, `bot-cancel`, `pass-issue`, `session-end`), the outcome (`done`, `repeat`, `refused`, `not-found`), the participant, bot or pass it concerned, the Platform key ID, the call's nonce (unique with the key ID, so no power call runs twice, 2.3) and the request ID. The row is added once, with its outcome, with the transaction's final save; a refused (409) or not-found (404) call writes it too, with no change beside it, so its nonce is spent as well; a call answered 400 or 401, or whose transaction fails, writes none. It never holds an email, a key, a pass, a signature or a session reference.
- **Append-only**, by a trigger on PostgreSQL, as the audit log and T16's offer history are.
- **An unsigned or wrongly signed call writes no row** (it would let anyone make the engine write), only a Warning log line, at most one a minute in all (so a flood from many addresses cannot grow the copy's memory), with the masked address of that failure, its reason class and the number of failures since the last line. A replayed power call (2.3) is refused before any change and writes no row either.
- **Requests made with a pass** are the user's own actions: the engine records them where it records actions (offer history, events, request receipts), not here.
- **The operator reads it** (question 7, recommended (a)) through `GET /admin/api/platform-uses`, behind the admin session, as T17's list of undelivered events: no console page in T20.

### 2.10 Where T20 touches T18

| T18 part | What T20 does |
|----------|---------------|
| The caller check (`CallerCheck`, `CheckedCaller`) | `CheckedCaller` gains `Kind` (key, token, pass), `BotId` and `Scope`. A key's full check reads `BotId` and `Scope` from the key row it already reads (no extra lookup). A token's scope comes from the key named by `dlw_key`. A pass is checked as a token of audience `dealoware-pass`: signature, lifetime, `jti` not revoked, participant active and not deleted, and the request signed by the Platform. Results are kept 50 seconds as T18 keeps them; the Platform signature is checked on every request, never cached, and a kept result of kind pass is used only on a request whose signature was just checked. A token with no `dlw_key` (issued before T18's release, from a participant key) has scope `full` |
| The cache's drops | Replace and cancel drop the revoked key (`DropKey`); ending a session drops each pass (`DropToken`) |
| Fresh-check routes | Unchanged list; `POST /auth/rotate-key` stays one, and now refuses bot credentials and passes. T18's refusal on these routes of a token with no `dlw_key` (added by T18's builder after `7bbff1f`) stays for tokens; a pass is checked there in full as a pass and is not refused for lacking `dlw_key` (2.6). Bot keys and tokens from them always carry a key, so the refusal never touches them |
| Per key and per participant | A bot's key counts as a key (600 a minute) and against its participant. A pass counts its `jti` as the key. All bots of a participant and its passes share the participant's 120 changes and 30 searches a minute (5.5) |
| Per address | A signed call is not counted against its address. The Platform's traffic, all of it from a few addresses, would otherwise share one address's 3,000 a minute. It is counted instead against one subject, `platform`, with the new engine setting `speed-platform-per-minute` (default 30,000), shown and changed on the engine settings page as T18's five are, with the same per-setting minimum T18 gives `speed-address-per-minute` (T18's builder is adding minimums after `7bbff1f`), so the Platform's count, which carries the whole website, can never be set lower than one address's can. The signature is checked before the address count, with no database work; the body is read and hashed only when the header's form, key ID and time already pass, so a forged header with an unknown key ID or an old time costs no body hash; a call with a `Dealoware-Platform` header that is not valid is then counted against its address as an unsigned call is (the copy's memory first), and answered 429 when that count is over, otherwise 401. The header is read where T18 reads a credential: not on the admin host's paths and not on the routes exempt from counting (`/health`), where it is ignored. Every signed call takes the one `platform` counter row, so all the Platform's traffic writes one row (5.5) |
| The open sign-up's 10 a minute | Kept on `POST /auth/register`; with sign-up off, the call is counted, then refused with 403 (2.4). T18's question 6 item 5 closes where open sign-up is off |
| The daily start limit | Unchanged; it counts starts by any credential of the participant, a pass or a bot |
| `IssuedTokens` and the revoke rule | Tokens from a bot key are recorded with that key's ID, as any token. Passes are recorded in `PlatformPasses`, not `IssuedTokens`; a pass is revoked by presenting it or by ending its session. A bot's `POST /auth/revoke` with another `jti` of its participant follows T18 (204; revoked only if issued to the participant), so one full bot can revoke another bot's tokens of the same owner: a full key acts as its owner |
| T18's clean-up task | Also deletes `PlatformPasses` rows an hour after they expire |
| T18's question 6 item 9 (the Platform's own limits) | Met by `speed-platform-per-minute` |

### 2.11 Release and rollback

- **T20's release changes nothing a caller does today** on the live service: no Platform identity is set until T25 (question 5), so open sign-up stays on, the rule does not apply, no bot exists, and `/platform` answers 404. What callers see: the new members `contactEmailVerified`, `counterpartyContactEmailVerified` and the deal's `contactEmailVerified` (all `false` until T25), and 403 for an assistant key outside the doorway (none exist).
- **Migration 23** only adds (3.7). The previous release maps none of it and runs on the new schema; its migrate step refuses a database holding tables it does not know, so a rollback skips that step, as for T13 to T18.
- **A rollback after bots exist is not safe**: a release before T20 does not read `Scope`, so an assistant key would act as a full key there. Before T25 no bot exists, so a rollback is safe. From T25 on, a rollback past T20 must be refused (5.5, a T25 prerequisite).

### 2.12 Design choices

| Choice | Reason | Rejected |
|--------|--------|----------|
| Signed calls with a shared secret, two accepted at once (question 4) | The secret never travels; a captured power call cannot be used again (its nonce is recorded), any other captured call is useless after 60 seconds; replaced with no downtime | The secret sent on each call (the 13 Dec draft); mutual TLS, which needs a load balancer change; a nonce recorded for every signed call (a database write on every website request) |
| A pass bound to signed calls | A leaked pass gives nothing without the Platform's secret | A bearer pass usable by anyone who holds it (the 13 Dec draft) |
| The pass as a token of its own audience | Checked by the caller check and its cache like a token; the existing token path refuses it by default | An opaque string looked up in the database on each request (the 13 Dec draft) |
| A pass issued on the Platform's word, bound to a session it can end | The engine cannot see the Platform's sessions; ending a session ends its passes within a minute | Asking the Platform for the user's own engine key (the 13 Dec draft), which would make the Platform hold a full key per user, against the GA |
| No key for a participant the Platform makes | On the hosted service every key is a bot's, so every key has a bot and a scope | A participant key returned to the Platform (the 13 Dec draft) |
| The Platform's reference on participants and bots, unique | A retried create returns the same participant (one per account, ACC-6); a retried bot create cannot make a second bot | No reference: a retry makes a duplicate |
| Scope on the bot, copied onto its key | One row read per key check; a bot's scope never changes | Scope only on the bot (one more read) |
| Deny by default for the assistant scope, by endpoint metadata | A new route is closed to assistant keys unless marked | A path prefix (the 13 Dec draft) |
| Open sign-up as a deployment setting | Cannot change while the engine runs, so the start-up check is exact | A database setting read at start and on every request (the 13 Dec draft) |
| The rule tied to the Platform identity (question 1) | It applies exactly where a mark can be set | Tied to open sign-up being off (the 13 Dec draft, not raised as a deviation); always on |
| The contact email changed only by the Platform under the rule (question 3) | The mark is never removed; the old verified email serves until the new one is verified | `PATCH /profile` clearing the mark |
| A record table, append-only, signed calls only | Every use logged (E6.1) without letting unsigned callers make writes | A row for every refused call (the 13 Dec draft) |

## 3. Specification

### 3.1 Configuration

| Setting | Values | Default | At start |
|---------|--------|---------|----------|
| `DEALOWARE_PLATFORM_KEYS` | Empty, or one or two entries `kid:secret` separated by `;`; secret in base64url, at least 32 bytes | Empty (no Platform identity) | Malformed, two entries with one secret, or a secret equal to the token signing key (as text or as bytes): exit 1 |
| `DEALOWARE_OPEN_SIGNUP` | `on`, `off` | `on` | Other value: exit 1. `on` with a Platform identity: exit 1 |
| `speed-platform-per-minute` (engine setting row) | T18's minimum for `speed-address-per-minute` to 1,000,000 | 30,000 | As T18's settings |

Constants (not settings): pass lifetime 5 minutes; pass clock skew 30 seconds; signature window 60 seconds; 50 bots per participant (question 8). Each deployment has its own Platform secrets and key IDs (2.3).

### 3.2 The Platform's routes

Every `/platform` route needs a signed call with no `Authorization` header, and a nonce not used before (2.3). With no Platform identity set, each answers 404 with no body. Each writes one `PlatformUses` row with its outcome (2.9), except where it answers 400 or 401. A participant in a path or body is one the Platform made (2.3); any other is 404. The admin read in the last row is not a Platform route: it takes the admin session, not a signature.

| Route | Power | Body | Answer |
|-------|-------|------|--------|
| `POST /platform/participants` | 1 | `{"platformRef","contactEmail","displayName"?}` | 201 with the participant; 200 with only its sub and creation time if the `platformRef` exists (its other members ignored); 409 if that participant is deleted |
| `PUT /platform/participants/{sub}/contact` | 1 | `{"contactEmail"}` | 200 |
| `POST /platform/participants/{sub}/bots` | 1 | `{"platformRef","name","scope"}` | 201 with the key, shown once |
| `POST /platform/bots/{botId}/key` | 1 | none | 200 with the new key, shown once |
| `POST /platform/bots/{botId}/cancel` | 1 | none | 200; the same on a repeat |
| `POST /platform/passes` | 2 | `{"participant","session"}` | 201 |
| `POST /platform/sessions/end` | 2 | `{"session"}` | 204, also when it had no pass |
| `GET /admin/api/platform-uses` | — | Query `participant`? | 200, newest 200 rows (admin session, `CoreOwner`; question 7) |

Field rules: `platformRef` 1 to 64 characters of `A-Z a-z 0-9 . _ : -`; `contactEmail` at most 256 characters, one `@`, no spaces or control characters (the Platform has verified it; the engine checks its form only); `displayName` as `PATCH /profile` allows; `name` 1 to 100 characters after trimming, no control characters; `scope` `full` or `assistant`; `session` 16 to 200 printable characters. A wrong body is 400 in the validation shape `main` uses (`ValidationProblem`).

### 3.3 Shapes

```json
// POST /platform/participants → 201 (what the Platform sent, and what the engine made)
{ "participant": "participant:3f0c…", "displayName": "Seller", "contactEmail": "seller@example.com",
  "contactEmailVerified": true, "contactEmailVerifiedAt": "2027-01-05T14:00:00Z", "createdAt": "2027-01-05T14:00:00Z" }

// POST /platform/participants → 200 on a repeat (no stored field is read back)
{ "participant": "participant:3f0c…", "createdAt": "2027-01-05T14:00:00Z", "repeat": true }

// PUT /platform/participants/{sub}/contact → 200
{ "participant": "participant:3f0c…", "contactEmail": "seller.new@example.com",
  "contactEmailVerified": true, "contactEmailVerifiedAt": "2027-01-06T09:12:00Z" }

// POST /platform/participants/{sub}/bots → 201
{ "botId": "8d2e…", "participant": "participant:3f0c…", "name": "Price watcher", "scope": "full",
  "apiKey": "dlw_AbCdEfGh_…", "apiKeyPrefix": "AbCdEfGh", "createdAt": "2027-01-05T14:01:00Z" }

// POST /platform/bots/{botId}/key → 200
{ "botId": "8d2e…", "apiKey": "dlw_IjKlMnOp_…", "apiKeyPrefix": "IjKlMnOp", "replacedKeyPrefix": "AbCdEfGh" }

// POST /platform/bots/{botId}/cancel → 200
{ "botId": "8d2e…", "cancelledAt": "2027-01-07T10:00:00Z" }

// POST /platform/passes → 201
{ "pass": "eyJ…", "participant": "participant:3f0c…", "expiresAt": "2027-01-05T14:05:00Z" }
```

A pass is used as `Authorization: Bearer <pass>` together with the `Dealoware-Platform` header (2.3), whose signature covers that `Authorization` value.

`GET /admin/api/platform-uses` → 200 `{"items":[{"id","at","power","outcome","participant","botId","passJti","platformKeyId","requestId"}]}`.

### 3.4 Errors

| Where | Case | Answer |
|-------|------|--------|
| `/platform/...` | No Platform identity set | 404, no body |
| Any route but the admin host's paths and `/health`, with a Platform identity set | `Dealoware-Platform` header present but not valid (unknown key ID, time outside 60 seconds, wrong signature, malformed, a part or the header twice, two `Authorization` headers, two `Idempotency-Key` headers, an absolute-form target) | 401, no body, `WWW-Authenticate: Dealoware-Platform` (429 instead when the address's count is over, 2.10) |
| Any route, with no Platform identity | `Dealoware-Platform` header present | Ignored: the route answers as without it |
| `/platform/...` | Not a signed call; or a signed call that also carries `Authorization`; or a key ID and nonce already used by a power call | 401, no body |
| `POST /platform/participants` | The `platformRef`'s participant is deleted | 409 `{"error":"The participant with this platformRef is deleted."}` |
| `/platform/participants/{sub}/...`, `/platform/passes` | Participant unknown, deleted, or not made by the Platform | 404, no body |
| `/platform/participants/{sub}/bots`, `/platform/passes` | Participant not active | 409 `{"error":"The participant is not active."}` |
| `/platform/...` that write a field class | The rules refuse the Platform the write (3.6) | 403 `{"error":"The Platform may not write this field."}`, nothing written |
| `/platform/participants/{sub}/bots` | `platformRef` already used | 409 `{"error":"A bot with this platformRef exists.","botId":"…"}` (the bot may be another participant's: only the Platform, which made both, reads it) |
| `/platform/participants/{sub}/bots` | 50 bots not cancelled | 409 `{"error":"The participant has the most bots allowed."}` |
| `/platform/bots/{botId}/...` | Bot unknown | 404, no body |
| `/platform/bots/{botId}/key` | The bot's participant is deleted | 404, no body |
| `/platform/bots/{botId}/key` | Bot cancelled | 409 `{"error":"The bot is cancelled."}` |
| Any route but the doorway | Caller with scope `assistant` | 403 `{"error":"An assistant key works only at the assistant doorway."}` |
| `/auth/rotate-key` | Bot key or token | 403 `{"error":"A bot's key is replaced through the Platform."}` |
| `/auth/rotate-key`, `/auth/revoke` with `apiKey`, `/assistant/...` | Pass | 403 `{"error":"A pass cannot be used here."}` |
| Any route | Pass on a call that is not signed | 401, no body |
| `POST /auth/register` | Open sign-up off | 403 `{"error":"Sign-up is closed. Participants are created through the Platform."}` |
| `POST /negotiations` | Under the rule, the caller has no mark | 403 `{"error":"A verified contact email is needed to start a negotiation."}` |
| `POST /negotiations` | Under the rule, the owner has no mark | 409, T12's `ListingNotTakingNegotiations` body, unchanged |
| `POST /offers/{id}/accept` | Under the rule (question 2 (a)), the caller has no mark | 403 `{"error":"A verified contact email is needed to accept an offer."}` |
| `POST /offers/{id}/accept` | Under the rule (question 2 (a)), the offer's maker has no mark | 409 `{"error":"This offer cannot be accepted now."}` |
| `PATCH /profile` | Under the rule (question 3 (a)), `contactEmail` given | 403, `ProblemDetails` with title `The contact email is changed through the Platform.` |
| Any route | T18's limits | 429 and 503 as T18 |

A refused request changes nothing. The two accept refusals come before T16's receipt is stored (T16 stores no refusal).

### 3.5 Changes to existing routes and answers

- `GET /profile`: `contactEmailVerified` (bool) and `contactEmailVerifiedAt` (time or null), under the new field class of 3.6.
- `GET /negotiations/{id}`, `GET /offers/{id}`, the accept's answer: `counterpartyContactEmailVerified` (bool) beside `counterpartyContactEmail`, present when `includesContactEmail` is true. Under the rule, `counterpartyContactEmail` is null when the other party has no mark (only negotiations agreed before the rule can reach this).
- The signed deal (T17): each of `partyA` and `partyB` gains `contactEmailVerified`. The message format version stays 1: a member is added, none changed.
- `POST /auth/token`: unchanged for callers; a token from a bot key has that key's scope.
- `POST /auth/register`: 403 when open sign-up is off.
- The README gains a section on the Platform's routes and signature, scopes, passes, the rule and the new answers; the Postman collection gains the new members.

### 3.6 Data model and privacy rules

| Table | Columns | Keys and indexes |
|-------|---------|------------------|
| `Participants` | `ContactEmailVerifiedAt` null; `PlatformRef` text ≤ 64 null | `IX_Participants_PlatformRef` unique (both databases allow several nulls) |
| `ApiKeyCredentials` | `BotId` Guid null; `Scope` text ≤ 16 null (null: a participant key) | `IX_ApiKeyCredentials_BotId` unique where `BotId` is not null and `RevokedAt` is null (one live key per bot) |
| `Bots` (new) | `Id` Guid; `ParticipantId` Guid; `Name` text ≤ 100; `Scope` text ≤ 16; `PlatformRef` text ≤ 64; `CreatedAt`; `UpdatedAt` null; `CancelledAt` null; `Version` | Primary key `Id`; `IX_Bots_ParticipantId`; `IX_Bots_PlatformRef` unique |
| `PlatformPasses` (new) | `Jti` text ≤ 64; `ParticipantId` Guid; `SessionHash` text ≤ 64; `CreatedAt`; `ExpiresAt` | Primary key `Jti`; `IX_PlatformPasses_SessionHash`; `IX_PlatformPasses_ExpiresAt` |
| `PlatformUses` (new) | `Id` Guid; `At`; `Power` text ≤ 32; `Outcome` text ≤ 16; `ParticipantId` Guid null; `BotId` Guid null; `PassJti` text ≤ 64 null; `PlatformKeyId` text ≤ 32; `Nonce` text ≤ 64; `RequestId` text ≤ 64 null | Primary key `Id`; `IX_PlatformUses_At`; `IX_PlatformUses_ParticipantId`; `IX_PlatformUses_PlatformKeyId_Nonce` unique |

The privacy rules gain the caller type `Platform` (not remapped by ownership, as `CoreOwner`), and three field classes: `ContactEmailVerified` (`User` reads its own; `Counterparty` reads it with the email after an accept; `CoreOwner` reads; `Platform` writes; every other caller denied), `BotName` and `BotScope` (`Platform` writes; `CoreOwner` reads; every other caller denied). `Platform` is denied every read and every other write. Writing `ContactEmail` is allowed to `Platform`, and to `User` only while the rule does not apply (question 3).

The Platform's routes ask the rules before they write, as `Platform` with `Write`: the participant create and the contact set for `ContactEmail` and `ContactEmailVerified`, the bot create for `BotName` and `BotScope`. A refusal is 403 `{"error":"The Platform may not write this field."}` and writes nothing, not even the use's row; with the rules as above it never happens, so it guards a later change to them. The display name given at the participant create is the new record's first value, as register's is, not a write of an existing field, so it is not asked for. A replace or cancel of a bot writes no field class (a key and the time cancelled). Without the rule (an engine whose Platform identity was removed after it set marks), a change of the contact email through `PATCH /profile` clears the mark, so a mark always belongs to the email it was set with.

### 3.7 Migration 23

`20261213175511_T20PlatformCaller`, the 13 Dec ID, in `main`'s style (as T15 to T18 kept theirs); after T18's `20261213171329_T18SpeedLimits` (`main` has 21, T18 makes 22; T19 adds none), it is the 23rd. Additions only, the two unique indexes of 3.6 (one live key per bot, one use per nonce) among them. The one raw SQL is the append-only trigger on `PlatformUses`, on PostgreSQL only, made as T16 made the offer history's: the one form of trigger the release check (`ReleaseMigrationRules`) allows, on a table new in the same release. SQLite has no trigger, as for the audit log; there the engine simply never updates or deletes the rows. Replace and cancel also set `Bots.UpdatedAt`, so `ChangedColumns` sees them.

The lists that follow the schema:

- `DatabaseTableGrants`: `Bots` and `PlatformPasses` may change; `PlatformUses` read and add.
- `DatabaseCheck.HardDeleteTables`: `PlatformPasses` (cleaned up).
- `DatabaseCheck.CreatedColumns`: `Bots` `CreatedAt`, `PlatformPasses` `CreatedAt`, `PlatformUses` `At`. `ChangedColumns`: `Bots` `UpdatedAt`. A contact set moves `Participants.UpdatedAt` and `Version`, as an admin edit does.
- `SqliteDateTimeOffsetRewrite`: the new time columns.
- The migration pins: 23.

## 4. Security analysis

### 4.1 Who can act as whom

| Caller | Can | Cannot |
|--------|-----|--------|
| An unsigned request with no credential | What `main` allows without sign-in | Anything under `/platform`; use a pass |
| A participant key, or its token | Everything its participant may do | Act for another participant |
| A `full` bot key, or its token | Everything its owner may do through the API | Make or replace keys (`/auth/rotate-key`); anything under `/platform`; outlive its bot's cancellation |
| An `assistant` bot key, or its token | The assistant doorway, as its owner's `OwnAgent`; exchange the key for a token | Every other route (T14's contact reads included) |
| The Platform with a pass for participant P | Everything P may do through the API, as `User` P | Act for anyone but P; make keys; use the doorway; use the pass without signing |
| The Platform alone | Its routes: make participants, set marks, make, re-key and cancel bots, issue and end passes, each for participants it made | Read any field; act as a participant; reach a participant made by open sign-up; repeat a power call; set a score (T49) |
| The operator | The admin console, unchanged, plus the read of Platform uses | — |

A bot or a pass never appears to the other party: negotiations, offers and events name the participant's sub only, and the `by` of events is per recipient (T17).

### 4.2 How the Platform's identity is proven

An HMAC over the request (2.3). What it protects: the secret is never sent; the nonce, body, method, target, credential and request key are bound to the signature; a captured power call cannot be replayed at all, because its nonce is recorded with its first use (so a replayed key replace or pass issue returns nothing to the replayer, and a replayed contact set cannot put back an older email); any other captured signed call can be replayed only within 60 seconds and only as the same request, with the same request key (5.5). The Platform's own retries, each signed anew with a new nonce, are safe without reusing it: a retried participant create returns the same participant (`platformRef`), a retried bot create is refused with the bot's ID, a retried cancel answers as the first. A signature made for one deployment fails on every other, because each has its own secrets. The secret sits in Secrets Manager; two can be live, so it can be replaced at once if it leaks. Not protected: a party that has both the secret and the network position of the Platform. The Platform's clock must stay within 60 seconds of the engine's (both on AWS time sync).

### 4.3 The pass: lifetime and binding

Five minutes. Bound to: one participant (`sub`), the Platform (every use signed), and one Platform session (ended at sign-out). Separate audience, so no route that takes a token takes a pass by mistake. Revocable by session or by presenting it; effective at once on the copy that revokes, within 50 seconds on others (T18's bound). The engine cannot prove that the user is signed in: it relies on the Platform's word for that, records each issue with its session hash, and limits the damage of a wrong word to five minutes of one user.

### 4.4 Scoped keys

Scope is stored on the key row and read in the same lookup as the key, so a cached result carries it; it cannot change, because a bot's scope cannot. The gate is deny by default on endpoint metadata, and a test walks every endpoint the app maps (6, T20-13), so a route added later is closed to assistant keys until someone marks it. Replace and cancel hold the bot row, so no window leaves two live keys or a key on a cancelled bot.

### 4.5 No identity before accept (S7)

- An owner without a mark gets the start's existing 409, byte for byte the same as for a listing that takes no negotiations; the caller learns nothing about the owner.
- The accept refusal for the maker's missing mark (question 2 (a)) says only that the offer cannot be accepted now. It tells the accepting party one fact about the other side (its email is not verified), not who it is. Under question 3 (a) it can only happen on negotiations started before the rule applied.
- Answers to the Platform hold only what it sent or what it made; it reads no field of anyone.
- No new event; no event names a bot or a pass.
- Logs and `PlatformUses` hold no email, key, pass, secret, signature or session reference.

### 4.6 What a leaked Platform secret allows

Everything the powers allow, for every participant the Platform made: make a full bot or a pass for any of them and act as them (participants made by open sign-up are out of its reach, 2.3). That is the size of power 1 and power 2 as the plan defines them; the engine cannot narrow it without the Platform's design. What limits it: the secret never travels; two-secret replacement with no downtime; every use recorded with its key ID; the Platform's own count (`speed-platform-per-minute`); each participant's own limits. A suggestion for T25, not built here: give the Platform's assistant module no copy of the secret, so that the assistant holds no power and no pass in fact, not only by the Platform's design (GA: the assistant uses none of the powers).

### 4.7 Logs

The start-up line states the key IDs, never the secrets. The Platform header is never logged. A failed signature logs at most one Warning line a minute in all, with the masked address, the reason class (`unknown-key`, `time`, `signature`, `form`, `replay`) and the count since the last line. The nonce is not logged.

## 5. The 13 Dec draft, reviews, deviations, limits and questions

### 5.1 Where the 13 Dec draft falls short

| No. | What the draft does | On `main` and T18 now, or in the plan | In T20 |
|-----|---------------------|----------------------------------------|--------|
| F1 | The Platform sends its secret in clear as `Authorization: Platform <secret>`; one secret only, read from configuration on every request; no check of its strength | HLS P1.2: replaceable without downtime; the engine refuses a weak signing key at start | Signed calls, two secrets, checked at start (2.3) |
| F2 | Every refused Platform call writes a `PlatformActions` row; the routes exist (401) on every engine | Unsigned callers must not cause writes; T18 bounds work per address | Signed calls only are recorded; 404 with no identity (2.3, 2.9) |
| F3 | A pass is issued only if the Platform presents the user's own engine credential in `X-Dealoware-User` | GA: the Platform keeps no user key except the assistant key, and an assistant key is refused there | Issued on the Platform's word, bound to a session (2.6) |
| F4 | Create participant returns a full participant key; the email is set unverified, so a second call sets the mark; no check of the email's form; a retry makes a second participant | GA: keys are a bot's; ACC-6: one participant per account | No key; email and mark in one step; `platformRef` unique (2.7, 3.2) |
| F5 | A pass is a `dwp_` string looked up in the database on every request, usable by anyone who holds it, 10 minutes, no revoke | T18's caller check and cache; GA: a pass for minutes, only while signed in | A token of its own audience, bound to signed calls and a session, 5 minutes, revocable (2.6) |
| F6 | `POST /auth/rotate-key` with a full bot key revokes it and makes a participant key with no bot and no scope | S6: a key belongs to a bot; cancelling the bot must stop it | 403 for bot credentials and passes (2.5) |
| F7 | The assistant gate checks the path prefix `/assistant`, for keys only; token exchange refused for assistant keys; a second credential read in its own middleware | E6.3: the exchange stays as built; T18 reads the credential once | Deny by default on endpoint metadata, after T18's check; tokens keep the key's scope (2.5) |
| F8 | Replace and cancel drop nothing from the cache; no hold on the bot row, so two replaces at once leave two live keys | T18's cache and its drops; E6.6 | Bot row held; `DropKey` (2.5) |
| F9 | The rule applies only while open sign-up is off, read from the database on every start, read and accept; not raised as a deviation; the refusal "Both parties need a verified contact email." tells the caller about the owner before an accept | HLS E3.1 switches the rule on in T20 without that condition; S7 | Tied to the Platform identity, put to the owner (question 1); the owner's case uses T12's existing 409 (2.7) |
| F10 | Open sign-up is a database row or configuration, with no admin route; the start-up check reads the row once, so a later change of the row is not seen | E6.2: refuses to start while it is on | A deployment setting (2.4) |
| F11 | `PATCH /profile` still changes the email and clears the mark; an email changed mid-negotiation makes the deal carry none | HLS P2.4; E4.4: the deal carries the verified email | Only the Platform changes it under the rule (question 3); accept refused without a mark (question 2) |
| F12 | Power 3 is `GET /platform/events`, the newest 100 event rows with no cursor | T17 delivers every event to the Platform by push, recorded | No route; T17's delivery is power 3 (2.8) |
| F13 | `PUT /platform/standings` (power 4) is mixed in | Power 4 is T49's | Left out |
| F14 | Bots keyed by the owner's sub, no `Version`, no cap, no Platform reference; scope stored on bot and key without a rule tying them | Keys use `ParticipantId` | `ParticipantId`, `Version`, cap of 50, `platformRef`; the key's scope copied from the bot at issue (3.6) |
| F15 | No field class for the mark; the profile does not show it; answers do not say whether a shared email is verified | GA C2: the powers in the one rulebook | `ContactEmailVerified` and bot classes; the new members (3.5, 3.6) |
| F16 | `PlatformActions` has no trigger; its subject is free text | E6.1: every use logged; the audit log and the offer history are append-only by trigger | `PlatformUses`, append-only, typed columns (2.9) |
| F17 | Platform calls counted per address; with T18's 3,000 a minute, the whole website would share one address's allowance | T18's limits | Signed calls counted under `platform` (2.10) |
| F18 | Four SQLite tests and one contract test; none for parallel replace, a second copy, every route against an assistant key, the start-up exit, the pass's expiry or binding | — | Section 6 |
| F19 | Interleaved with T24's suspension (`AccountSuspendedException`), T47's knowledge classes and T22's doorway | One step at a time | Left out |

What the draft gets right and T20 keeps: the Platform as a caller type with no field reads; the start-up refusal with a Platform identity and open sign-up on; a bot with a permanent ID and a replaceable key; cancelling one bot leaves the others; the email and its mark set together; the rule at the start and at release; a record of each use; the fixed-time comparison.

### 5.2 The review of this document

An independent review on 21 December 2026 of commit `1d7b55d`, against the plan items, `main` (`ea4deba`, and `a7f206b`, Postman only) and T18's branch (`7bbff1f`). Verdict: **accept after fixes**; every fix below is made in this document. Line numbers in the evidence are those of `1d7b55d` for this document, and of T18's branch for code unless `main` is named.

Checked and found true: the routes of `main` (`/auth/*`, `/assistant/invoke` and `/assistant/capabilities`, `PATCH /profile`, `/connectors/*`); `POST /auth/rotate-key` with a token revokes nothing (`AuthEndpoints.cs:283-300`); T12's `ListingNotTakingNegotiations` text (`main` `NegotiationEndpoints.cs:45`) and its reuse for a not-active owner (`NegotiationEndpoints.cs:332`); `CheckedCaller` and `CallerCheck` as described, the 50-second keep, `DropKey`, `DropToken`, `dlw_key` (`CallerCheck.cs`); the fresh-check routes (`AuthEndpoints.cs:42,49`, `CallbackEndpoints.cs:46-49`); token audience `dealoware-api` validated (`JwtService.cs:41-42`); T17's `DEALOWARE_EVENTS_PLATFORM_URL` and the deal's format version 1 (`main` `SignedDeal.cs:22`); the six caller types (`main` `PrincipalType.cs`); 21 migrations on `main`, 22 with T18, none in T19; the release check's one allowed trigger form (`ReleaseMigrationRules.cs:64-77`); the schema lists named in 3.7 exist (`DatabaseCheck.cs`, `DatabaseTableGrants.cs`); every 13 Dec draft claim in 5.1 spot-checked in `2e21a4f` (`PlatformEndpoints.cs:20-22,221-227`, `UserPass.cs:13-15`, `NegotiationEndpoints.cs:288`); scope stops at powers 1 to 3 (power 4, T24, T30 left out).

| No. | Level | Section | Finding | Fix made |
|-----|-------|---------|---------|----------|
| R1 | BLOCKING | 2.3, 4.2, 5.5 item 4 | A captured signed power call could be replayed within the 60 seconds, and the document called that harmless. It is not: `POST /platform/bots/{botId}/key` has no body, so a replay makes a new working key and returns it to the replayer (and cancels the Platform's); a replayed `POST /platform/passes` returns a fresh pass; a replayed contact set puts back an older email with its mark, which is then shared. | A nonce in the header and the signed text; each power call records key ID and nonce in its `PlatformUses` row, in its own transaction, under a unique index; a reuse is 401 and changes nothing (a twin running at the same moment rolls back at that row) (2.3, 2.9, 3.2, 3.4, 3.6). Replays of the website's other calls stay possible for 60 seconds: a known limit with its mitigation (5.5 item 4). Tests T20-02a, T20-08a. Question 4 (a) reworded |
| R2 | SHOULD FIX | 3.2, 3.3, 2.2 | A repeated participant create answered "the same body", that is the stored display name and email, which the user may have changed: a read of fields by the Platform, which 2.2 and 3.6 deny and T20-26 tests. A repeat for a deleted participant was undefined. | The repeat answers the sub and creation time only; a deleted one 409 (2.7, 3.2, 3.3, 3.4, T20-05) |
| R3 | SHOULD FIX | 2.5, 2.7, T20-08 | Races not designed: two creates with one `platformRef` (the unique index's refusal aborts the transaction); the cap of 50 (two creates at 49 both count 49); bot create against the operator's delete. T20-08 expected "no live key on a deleted participant", which cannot hold: the operator's delete is soft and revokes no key (`main` `AdminDeleteEndpoints.cs:41`). | Bot create takes the participant hold a listing create takes (`ParticipantRepository.cs:42`), then counts; the unique-index loser re-reads (2.5, 2.7). T20-08 restated; T20-08a and `PlatformCreatePostgresTests` added to CI's list |
| R4 | SHOULD FIX | 2.3, 2.5, 2.6, 5.5 item 7 | The powers reached every participant, those made by open sign-up included, against ACC-6; 5.5 item 7 said the Platform (T26) could verify them, which no plan item provides. | Powers 1 (contact, bots) and 2 reach only participants the Platform made; others 404 (2.3, 3.2, 3.4, 4.1, 4.6, 5.5 item 7, T20-06) |
| R5 | SHOULD FIX | 2.5 | "On the hosted service every key is a bot's key" is not true: the open sign-up participants' keys remain, and `POST /auth/rotate-key` with a participant key still makes one (`AuthEndpoints.cs:299`). | Restated (2.5) |
| R6 | SHOULD FIX | 2.3 | The signature names no deployment, so a call signed for T25's test copy would pass on the live service if they shared a secret; the canonical form left open duplicate headers, duplicate parts and an absolute-form target. | One secret and key ID per deployment; duplicates and absolute form refused; `RawTarget`; the load balancer's pass-through proved in T25's contract tests (2.3, 3.1, 3.4, T20-01) |
| R7 | SHOULD FIX | 2.5, T20-13 | "Every endpoint refuses an assistant key" cannot pass as written: T18's counting step reads no credential on the admin host (`SpeedLimitMiddleware.cs:91`) or on exempt routes (`:59`), so the gate sees no caller there. 2.5 also said any bot may revoke its own key, but the gate refuses `/auth/revoke` to an assistant key; the connectors were not named. | The exclusions named and fixed in the test; `/auth/revoke`, `/callbacks`, `/connectors/*` named as refused (2.5, T20-13) |
| R8 | SHOULD FIX | 2.3, 3.4 | With no Platform identity, 3.4 made any request carrying a `Dealoware-Platform` header 401 (unknown key), against 2.3's "no Platform surface" and 2.11's "changes nothing". | The header is ignored with no identity (2.3, 3.4, T20-02) |
| R9 | SHOULD FIX | 5.6 | A missing decision: the cap of 50 bots is a size users will meet, and no plan item sets it (the "bot cap" of General Plan row T49 is a bot's level, HLS E10.4). | Question 8 added; 3.1, 5.4 |
| R10 | SHOULD FIX | 5.6 questions 1 and 2 | Question 1 did not say that (a) departs from E4.1's "never shared" on the live service until T25, nor that the General Plan's Stage 1 note supports it; question 2 did not say its case also arises under question 3 (b). | Both reworded |
| R11 | NIT | 2.6, 2.10 | The cache keys a result by the credential alone (`CallerCheck.cs:128`); the document did not say plainly that a kept pass is used only on a request whose signature was just checked. | Said (2.6, 2.10, T20-14) |
| R12 | NIT | 2.9, 4.7 | One Warning line a minute "per address" needs a map that a flood from many addresses grows. | One line a minute in all, with a count (2.9, 4.7, T20-02) |
| R13 | NIT | 2.5, 3.6 | One live key per bot held only by the code. | A filtered unique index (3.6, 3.7, T20-08) |
| R14 | NIT | 2.10, 5.5 | Every signed call writes the one `platform` counter row (`SpeedLimitMiddleware.cs:118`): the busiest row at 30,000 a minute, not measured. | Known limit 5 |
| R15 | NIT | 2.7 | Where the mark checks sit in the start and the accept was loose. | At row 10 with the owner's active check; after the accept's existing checks (2.7) |
| R16 | NIT | 1, header | T18's question 6 item 5 closes on the live service only at T25 under question 5 (a); `main` has moved to `a7f206b`. | Both said |
| R17 | NIT | 2.6 | The session reference is hashed without salt; its entropy was not set. | At least 128 random bits (2.6) |
| R18 | NIT | T20-24 | The new admin route must join T08's route table. | Named (T20-24) |
| R19 | NIT | 2.10 | A token with no `dlw_key` (`CallerCheck.cs:225`) needed its scope stated. | `full` (2.10) |

**Re-check, 21 December 2026**, of `ddf32ea` by a second independent reviewer, against the same sources (`main` `a7f206b`, T18's branch `7bbff1f`, the plan items). Verdict: **accept after fixes**; the fixes below are made in this document. R1 to R19 are confirmed as fixed and consistent with the sections, tests, migration, limits and questions. On R1: the nonce is in the signed text; the unique index on key ID and nonce sits in the append-only `PlatformUses`; the change and the row are one transaction, so neither can stand without the other, and of two calls with one nonce one runs and the other rolls back whole; every power route is covered, the admin read is not a Platform route, and the 60-second window still holds. "Last statement" was not something EF Core's save order promises, and nothing depends on it, so 2.3 and 2.9 now say "with the final save". On R3: bot create and contact set each hold only the participant row, after which they only insert; the start holds the request key, then the caller's participant, then the listing (`NegotiationEndpoints.cs:233-252`); the operator's delete holds its token, then the participant, then negotiations and offers (`AdminDeleteEndpoints.cs:552-590`); no order is reversed, so no deadlock. New findings:

| No. | Level | Section | Finding | Fix made |
|-----|-------|---------|---------|----------|
| C1 | SHOULD FIX | 2.3, 4.2, 5.5 item 4, T20-01 | T16's `Idempotency-Key` was not in the signed text, so whoever replays a captured website call within the 60 seconds could drop or change the key and have a deal action (an offer, a start) run a second time; 5.5 item 4 relied on that key. | The key's value in the signed text; two such headers refused; the replay gets T16's stored answer; limit 4 says the replayer reads the answer |
| C2 | SHOULD FIX | 2.6, 2.10, T20-14 | T18's builder is adding a refusal of tokens with no `dlw_key` on the routes that always check in full. A pass carries none, so as written it would be refused at `/auth/revoke` (its own revoke, 2.6) and at T17's callback routes. | A pass is checked there in full as a pass, not refused for lacking `dlw_key`; tested |
| C3 | SHOULD FIX | 2.6, T20-16 | `RevokedTokens` is keyed by `jti` (`ParticipantEntityConfiguration.cs`): two ends of one session at once, or an end racing a pass's own revoke, would fail one call on the key. | Insert only where absent; both 204; tested |
| C4 | NIT | 2.10, 3.1, T20-25 | `speed-platform-per-minute` from 1 would let one slip on the settings page cut the whole website to a trickle; T18 is adding per-setting minimums. | The minimum of `speed-address-per-minute` |
| C5 | NIT | 2.10, 3.4, T20-01, T20-02 | Where the header is read, and the answer for a bad header from an address over its count, were open. | Read where T18 reads a credential (not the admin host, not `/health`); 429 when over, else 401 |
| C6 | NIT | 2.3, 2.9, T20-22 | Where the row of a create-race loser is written, and that 409 and 404 spend the nonce, were not said. | Said |
| C7 | NIT | 2.5, 3.4, T20-07 | Replace's hold was "a conditional update" with nothing to match; a replace for a deleted participant made a key refused everywhere; `/auth/revoke` lets a full bot revoke a sibling bot's key (`AuthEndpoints.Revoke` checks only the participant). | The hold matches "not cancelled"; 404 for a deleted participant; the sibling revoke stated |
| C8 | NIT | 2.3, question 4 (a) | The cost named one secret; each deployment has its own. | Two secrets at T25, the live service's and the test copy's, about $0.40 a month each; (b) would need the same |

### 5.3 The owner's decisions

The owner answered on 21 December 2026, choosing the recommended option in each question of 5.6:

| Question | Answer |
|----------|--------|
| 1. When the verified-email rule applies | (a): whenever the engine has a Platform identity; without one it works as today and every shared email is labelled "not verified". On the live service from T25 (D1 accepted) |
| 2. An accept while a party has no mark | (a): refused, nothing changes; a signed deal always carries both verified emails (D2 accepted) |
| 3. Changing the contact email once the Platform exists | (a): only through the Platform, which sets the new email and its mark in one step; the engine's profile call stops changing the contact email where a Platform identity is set (D3 accepted) |
| 4. How the Platform proves who it is | (a): signed calls with a nonce, two live secrets; one secret for the live service and one for the test copy in Secrets Manager, about $0.80 a month in all, set up at T25 with the owner's OK |
| 5. When open sign-up is switched off on the live service | (a): at T25, in the release that gives the engine the Platform's identity |
| 6. Bots' own callback addresses | (a): not in T20; Bot Passport (T30) decides (D4 accepted) |
| 7. How the operator sees the Platform's uses | (a): an admin API read of the newest 200 uses, behind the admin sign-in; no console page in T20 (D5 accepted) |
| 8. Bots per person | (a): at most 50 not cancelled, fixed in the engine |

Before the pieces that D1 to D5 touch are built, the HLS items named in 5.4 are updated, and GA section 3 gets a Changed item for D3, as 5.4 says. Done: HLS version 16 (the items 5.4 names for D1 to D5) and GA version 16 (section 3, the Changed item for D3), with PRD version 17 and General Plan version 15, accepted by the owner on 22 December 2026, carry D1 to D5.

### 5.4 Deviations from the plan

Each depends on an answer in 5.6. Where the answer adds to or changes an HLS item, the HLS (and, for a change to built behaviour, a Changed item in GA section 3) is written first, as the HLS's rule 2 and the General Plan's rule 2 ask, before that piece is built.

| No. | Deviation | Plan item | Question |
|-----|-----------|-----------|----------|
| D1 | The rule applies only where a Platform identity is set; elsewhere unverified emails are shared, marked as not verified | E3.1, E4.1 ("never shared") | 1 |
| D2 | An accept is refused too when either party has no mark | E3.1 (start only); PRD CON-5 asks for it | 2 |
| D3 | Under the rule, `PATCH /profile` no longer changes the contact email (a change to built behaviour) | E4.1, P2.4 | 3 |
| D4 | Bots' own callback addresses, which T17's document placed in T20, are not built | T17 section 7; not in T20's HLS items | 6 |
| D5 | The operator reads Platform uses through an admin API route, not a console page | E6.1 ("every use is logged"); the console's A items are not T20's | 7 |

Found while building (22 December 2026). None changes built behaviour or an owner's answer:

| No. | Deviation | Why | Effect |
|-----|-----------|-----|--------|
| D6 | The release check (`ReleaseMigrationRules`, T10) refused any new unique index on a table an earlier release made. It now allows one whose every column this release adds, nullable and with no default (`IX_Participants_PlatformRef`, `IX_ApiKeyCredentials_BotId`); any other unique index on an old table is still refused, tested both ways in `ReleaseMigrationRulesTests`. A column leaves the allowed set when the release later gives it a default, default SQL or computed SQL or makes it not nullable (an `AlterColumn`), or when the release's raw SQL names it with `SET DEFAULT`; and an index with `NULLS NOT DISTINCT` (`Npgsql:NullsDistinct` false) is refused, since its NULLs collide | Rows of the previous release hold NULL in a new nullable column, and NULLs never collide in a unique index on either database, so the previous release keeps writing safely; the old rule had no case for this and would have refused 3.7 as written | A tool rule is widened by one tested case; no engine behaviour changes. For the owner to note |
| D7 | One pull request for the five pieces together, not one pull request per piece (section 7) | The migration is whole in T20a and every later piece's tests need it; the routes of powers 1 and 2 share one file and one transaction helper, so the pieces were built and checked together | The review covers the whole step at once |
| D8 | T20-25's "3,001st signed call in a minute from one address passes" is proved with the address limit set to 3 and five signed calls from one address, not 3,001 calls | The same proof (signed calls are counted against the Platform, not the address) at a size a test run can afford; three unsigned calls from the address then fill its count and the fourth is 429, so the limit is shown to be live | None |
| D9 | T20 was built before T19 closed, where the General Plan puts T19 first (section 7) | The owner's order of 22 December 2026 to start T20 while T19 waits for its live run | The pull request is not merged until T19 closes, after release B ships, so release B (its pinned engine commit) carries no T20 code and T19's run uses the open sign-up as built. T20's release is its own, later (question 5) |

Two more existing tests pin lists that T20 lengthens by design, and are updated as the migration pins are (T20-29), not loosened: T11's list of the rulebook's field classes (`ListingSearchPrivacyTests`, plus `ContactEmailVerified`, `BotName`, `BotScope`) and T13's count of records on the engine settings page (`NegotiationDealAdminTests`, 7 to 8 with `speed-platform-per-minute`).

Not deviations, recorded so the review can check them: open sign-up as a deployment setting (E6.2 says "a setting"); no key for a participant the Platform makes (GA C2 names bot keys only); a pass refused at the doorway and for key management (E6.1, AST-18); a `full` bot refused at `POST /auth/rotate-key` although "a full key can do what its owner can" (E6.3), because keys are managed on the website only (PRD decision 70) and the owner's own way to a new key is the Platform; the powers reaching only the participants the Platform made (ACC-6); power 3 as T17 built it. The cap of 50 bots is a size the plan does not set, put to the owner as question 8.

### 5.5 Known limits

1. **The engine cannot see the Platform's sessions.** "Only while the user is signed in" rests on the Platform's word; the engine records it and lets the Platform end a session's passes.
2. **A leaked Platform secret** acts for every participant (4.6), until replaced.
3. **The assistant module and the powers.** The engine cannot tell the Platform's modules apart; that its assistant uses no pass and no power is the Platform's design (T25, T32). The doorway refuses passes, which narrows it.
4. **Replays of the website's calls.** A power call cannot be replayed (2.3). A signed call made with a pass, or by the Platform with no credential, is not recorded, so whoever captures one whole (headers and body) can send it again, unchanged, within 60 seconds, and reads the answer: the same user action once more, or the same read (an email released after an accept among them). The request key is in the signed text (2.3), so it cannot be dropped or changed: a deal action the website sends with T16's request key (a T25 contract point) runs once, and its replay gets T16's stored answer. The Platform must never log the `Dealoware-Platform` and `Authorization` headers. `If-Match` (and `Content-Type`) are not in the signed text, so a replay within the 60 seconds may carry a changed `If-Match` and apply an edit over a newer version than the one the user saw; and every replay, refused or not, spends the shared `platform` count (5). Proposed for T25, not built in T20: sign `If-Match` and `Content-Type` too, and keep on each copy a bounded cache of (key ID, nonce) seen in the last 60 seconds, so a signed call with a pass is also taken once per copy. *Since T28 each copy of the engine refuses the second one ([T28a](2026-12-29__spec__spec__t28a-website-reads-and-signature-v2.md), 3.2).*
5. **Shared allowances.** All bots of a participant and the website's passes for it share T18's 120 changes and 30 searches a minute; a busy bot can slow its owner's website. The operator can raise them. All signed calls, the website's visitors' searches among them, share the one `platform` count, which is one counter row written by every signed call; at 30,000 a minute that row is the busiest in the database. It is not measured in T20; the first load test that runs the website against the engine must include it.
6. **Rollback.** Once bots exist (T25 on), a rollback to a release before T20 would let assistant keys act as full keys. T25 prerequisite: the release runbook refuses a rollback past T20 once any bot exists.
7. **Participants without a mark** (made through open sign-up, the live test participants among them) cannot start or accept once the rule applies; their listings stay in search and take no start, and their participant keys keep working for everything else. The Platform cannot verify or take them over (its powers reach only the participants it made); the operator removes them.
8. **No console page** for bots, marks or Platform uses (question 7); the participant's detail page does not show the mark.
9. **Retention.** `PlatformUses` rows are kept with no end date, like T16's receipts, until the deletion procedure (T52) settles retention.
10. **A bot's scope cannot change.** A different scope is a new bot, with a new ID.
11. **No bots without a Platform.** An engine run without a Platform identity has participant keys only, with no scope.
12. **Requests made with a pass** are recorded where the user's own actions are (offer history, events, receipts); reads made with a pass are not recorded.
13. **The body is hashed before the address count.** A header whose form, key ID and time pass has its body read and hashed (at most T18's 1 MiB) before a refused signature is counted against its address (2.10). Accepted: the time and key ID already bound the work to a known key's window.
14. **Signed calls skip the address's `/auth/token` limit.** A signed call is not counted against its address (2.10), so neither does it meet the 30 a minute per address on `POST /auth/token` (nor `POST /auth/register`'s 10, which answers 403 once a Platform identity is set); the Platform's exchanges count against `platform` and against the key sent. The README's limits table says so.
15. **CI's PostgreSQL list** selects the security tests (names with `SecR`) with the filter `FullyQualifiedName~SecR`, which also matches any test name holding "Secret". Harmless (those tests run on PostgreSQL as well); noted so the filter is not read as exact.
16. **A bot create's 409 may name another participant's bot.** `platformRef` is unique across all bots, so a repeat under another participant answers with the existing bot's ID. Only the Platform, which made both, can call the route.
17. **The doorway's stubs (T22).** `accept_offer` and `share_contact_email` at `POST /assistant/invoke` are stubs today. When T22 makes them real, they must apply the verified-email rule (2.7) and refuse a pass as the doorway does (2.6).

### 5.6 Questions for the owner

**Question 1. When should the verified-email rule apply?** The plan switches on in T20 the rule that both parties need a verified email to start a negotiation, and that an unverified email is never shared. Only the Platform can mark an email verified, and the Platform comes with T25. An engine with no Platform (the live service until T25, and anyone running the engine themselves) can therefore mark no one. The General Plan's Stage 1 note says that until the Platform can set the mark, emails are shared as today, without it.

- (a) The rule applies whenever the engine is set up with a Platform identity. Without one, the engine works as today and every shared email is labelled "not verified". On the live service it applies from T25; until then the live service keeps sharing emails nobody has checked, which departs from the plan's "never shared" for that time.
- (b) Always. An engine with no Platform can never start a negotiation, and the live service could start none between T20's release and T25.
- (c) Its own on/off setting, separate from the Platform identity.

Recommended: (a). The rule applies exactly where a mark can be set, the live service keeps working until the Platform exists, and the label tells anyone receiving an email that it was not checked.

**Question 2. Should an accept also be refused while either party has no verified email?** The product requirements say a user without a verified email cannot accept or be accepted; the specification puts the refusal only at the start. A party can reach an accept without a verified email only on a negotiation started before the rule applied (and, if you choose (b) in question 3, after changing their email mid-negotiation).

- (a) Yes: the accept is refused, nothing changes, and the deal always carries both verified emails.
- (b) No: the accept goes through, but the unverified email is not shared, and the signed deal carries none for that party.

Recommended: (a). It follows the product requirement, and a signed deal never lacks an email.

**Question 3. Once the Platform exists, how does a user change their contact email?** The specification says a changed email is verified again before it is used.

- (a) Only through the Platform: the person changes it on the website, the Platform checks it, then sets the new email and its verified mark in one step. Until then the old, verified email stays in use. The engine's own profile call stops changing the contact email where a Platform identity is set.
- (b) The engine's profile call still changes it and removes the mark. Until the Platform verifies it again, that user cannot start or accept (question 2), and their email is not shared.

Recommended: (a). The user is never left without a working email in the middle of a deal, and a mark, once set, is never removed, which keeps the rule simple and safe.

**Question 4. How should the Platform prove who it is on each call?** Whoever holds this secret can act for every user who joined through the website, by the powers the plan gives the Platform.

- (a) Signed calls: the Platform signs each call with the secret, which never travels. A copied call that uses one of the Platform's powers can never be used again; any other copied call can be sent again, unchanged, only within one minute, and is useless after that. Two secrets can be live at once, so it is replaced with no downtime. The secret is kept in AWS Secrets Manager: one secret for the live service and a second one for the test copy, which must never share the live one, at about $0.40 a month each, so about $0.80 a month in all. Both are set up at T25 with your OK; nothing is bought before then.
- (b) The secret sent on each call, as a password. Simpler, but anyone who sees one call, in a log for example, has the secret.
- (c) Certificates on both sides (mutual TLS). Strong, but needs a change to the load balancer and its own cost, and is harder to replace.

Recommended: (a). It costs the same as (b), which would need the same two secrets, is much safer, and needs no change to the hosting before T25.

**Question 5. When should open sign-up be switched off on the live service?** Today anyone can create a participant through the open sign-up call; the Stage 1 exit run (T19) uses it. Once the engine has a Platform identity it refuses to start with open sign-up on, so the two are switched together.

- (a) At T25, in the release that gives the engine the Platform's identity. T20's release changes nothing for today's callers, and T19's live run can use the open sign-up.
- (b) At T20's release. No participant can then be created on the live service until T25, and T19's live run must happen before T20's release.

Recommended: (a). Nothing on the live service needs closing before the Platform can create participants, and T19 is not held up.

**Question 6. Should bots have callback addresses of their own in the engine now?** T17's document listed "bots with their own callback addresses" under T20, but the specification gives T20 no such item: callback addresses belong to a participant, and a bot's callback address is part of Bot Passport (T30).

- (a) Not in T20. Addresses stay per participant; a full bot can add one for its owner as today. Bot Passport (T30) decides whether a bot needs its own.
- (b) In T20: an address can name a bot, and is removed when the bot is cancelled. It still receives all its participant's messages, so it changes only what is removed with the bot.

Recommended: (a). (b) adds a route and a column with little effect, and T30 is where a bot's address is designed.

**Question 7. How should you, as operator, see the Platform's uses?** The plan says every use of a power is logged. T20 records each one in the engine's database, append-only.

- (a) An admin API read of the newest 200 uses, behind your admin sign-in, as for the undelivered events of T17. No console page in T20.
- (b) A page in the admin console, beside the audit log.
- (c) Only the record in the database; no read.

Recommended: (a). You can check what the Platform did from the first day it runs, at little cost; a page can follow when the console's next step is planned.

**Question 8. How many bots may one person hold at once?** The plan says a participant can hold several bots but sets no number. Each bot has its own key, and every bot of a person shares that person's speed limits.

- (a) At most 50 bots that are not cancelled, fixed in the engine. The 51st is refused until one is cancelled; Bot Passport (T30) can show a lower number of its own.
- (b) A number you can change in the engine settings page, 50 to start.
- (c) No limit.

Recommended: (a). 50 is far above what a person needs at launch, it stops a runaway script from filling the database with keys, and it can become a setting later if anyone reaches it.

## 6. Tests

Each class runs on SQLite unless its name ends `PostgresTests`; the classes marked "both" run on SQLite and in CI's PostgreSQL job. CI's PostgreSQL job runs an explicit list (`.github/workflows/ci.yml`); T20 adds by name: `PlatformSignatureTests`, `BotKeyPostgresTests`, `PlatformCreatePostgresTests`, `UserPassPostgresTests`, `VerifiedEmailRulePostgresTests`, `PlatformUsesPostgresTests`, `PlatformMigrationTests` and `PlatformSpeedTests`.

| No. | Requirement | Proved by |
|-----|-------------|-----------|
| T20-01 | A signed call passes; each failure is 401 with nothing done: unknown key ID, time 61 seconds off either way, one byte of body, nonce, method, target, `Authorization` or `Idempotency-Key` changed, an `Idempotency-Key` added or dropped, malformed header, a part given twice, the header twice, two `Authorization` headers, two `Idempotency-Key` headers, an absolute-form target; an over-limit address with a bad header gets 429; both of two secrets work; a removed secret fails; a call signed with another deployment's secret fails | `PlatformSignatureTests` (both) |
| T20-02 | With no Platform identity every `/platform` route is 404, signed or not, and a `Dealoware-Platform` header on any other route is ignored (the answer is the same as without it); with one, an unsigned or wrongly signed call writes no row and logs at most one Warning line a minute in all, with no secret, signature or nonce in it, and a bad header on the admin host's paths and on `/health` is ignored | `PlatformSignatureTests` |
| T20-02a | Replay: each power route called twice with the same header (same key ID and nonce): the second is 401, changes nothing and writes no row, also after the first was refused (409) or found nothing (404); a replayed key replace returns no key and the key the first made still works; a replayed contact set does not put back the older email; a power call whose transaction failed can be sent again with its nonce | `PlatformSignatureTests` (both) |
| T20-03 | Start-up: a Platform identity with open sign-up `on` (set or missing) exits 1 with its line; a malformed `DEALOWARE_PLATFORM_KEYS` (short secret, bad key ID, three entries, repeat) exits 1; a bad `DEALOWARE_OPEN_SIGNUP` exits 1; the start-up line names the key IDs and never a secret | `PlatformStartupTests` (the process, as `EventStartupTests`) |
| T20-04 | Open sign-up off: register 403, nothing made, still counted per address (the 11th call in a minute is 429); on: 201 as today | `OpenSignUpTests` |
| T20-05 | Create participant: 201 with the mark set, a budget provisioned as register does, no key made; a repeat with the same `platformRef` is 200 with the same participant's sub and creation time only (no name, no email, even after the user changed the name) and nothing new; a repeat whose participant is deleted is 409; bad bodies 400 | `PlatformParticipantTests` |
| T20-06 | Contact set: email and mark in one step, `Version` and `UpdatedAt` moved; 404 for a deleted participant and for one made by open sign-up (as are bot create and pass issue for it); under the rule `PATCH /profile` with `contactEmail` is 403 and changes nothing, display name still changes | `PlatformParticipantTests` |
| T20-07 | Bots: create `full` and `assistant`, key shown once and only its hash stored; replace keeps ID, name and scope and stops the old key at once on that copy; cancel stops the key and leaves the participant's other bot working; repeat cancel answers the same; replace of a cancelled bot 409; replace of a bot whose participant is deleted 404, and its cancel 200; the 51st bot 409; a reused `platformRef` 409 with the bot's ID | `BotTests` |
| T20-08 | PostgreSQL: 10 replaces at once on one bot leave exactly one live key; a replace racing a cancel leaves none; the database refuses a second live key for one bot written directly; bot create racing the operator's delete of the participant, in both orders, ends with no deadlock, no bot made after the delete, and every key of the deleted participant refused by a full check | `BotKeyPostgresTests` |
| T20-08a | PostgreSQL: two participant creates with one `platformRef` at once make one participant, and both answers name it (201 and 200); two bot creates with one `platformRef` at once make one bot, the other 409 with its ID; with 49 bots, five creates at once make exactly one more, the others 409; two power calls with one nonce at once run once | `PlatformCreatePostgresTests` |
| T20-09 | PostgreSQL, two hosts: a key replaced or a bot cancelled on host A is refused by host B within 50 seconds of the check that filled its entry (cache clock moved); a token from that key too | `BotKeyPostgresTests` |
| T20-10 | `POST /auth/rotate-key` with a bot key or its token: 403, no key made; with a participant key: as today | `BotTests` |
| T20-11 | An assistant key and a token from it: 200 at the two doorway routes as `OwnAgent`; the token exchange works and the token has the key's scope | `AssistantScopeTests` |
| T20-12 | T14's reads: `GET /negotiations/{id}` and `GET /offers/{id}` after an accept refuse an assistant key with 403 and give no email; a `full` bot key reads them as its owner | `AssistantScopeTests` |
| T20-13 | Every endpoint the app maps, read from its endpoint data source, refuses an assistant key and its token with 403 unless marked `AllowAssistantScope`, except the admin host's paths and the routes exempt from counting, which are listed by name in the test and must stay those; the marked set is exactly the two doorway routes; `/auth/revoke`, `/callbacks` and the three `/connectors/...` routes are among the refused; the test fails if a new route is neither marked nor refused | `AssistantScopeTests` (as T08's route table test) |
| T20-14 | Pass: issued for an active participant; acts as that participant on a signed call; 401 unsigned; 401 when signed over another `Authorization` value; refused after 5 minutes 30 seconds (clock moved); 403 on rotate-key, revoke with a key, and the doorway; a pass is not accepted as a token on an unsigned call, also right after a signed use put it in the cache, and a token is not accepted as a pass; on the routes that always check in full, a signed pass adds, challenges and proves a callback address and revokes itself by presenting it, not refused for having no `dlw_key`, while a token with no `dlw_key` is still refused there as T18 builds it | `UserPassTests` |
| T20-15 | Pass: ending its session refuses it at once on that copy; an unrelated session's pass still works; revoke by presenting it works; issue for a deleted participant 404, for one not active 409; a pass for a participant deactivated later is refused within 50 seconds | `UserPassTests` |
| T20-16 | PostgreSQL, two hosts: a session ended on host A is refused on host B within 50 seconds; two ends of one session at once, and an end racing the pass's own revoke, all answer 204 with each pass revoked once; T18's clean-up deletes passes an hour after expiry | `UserPassPostgresTests` |
| T20-17 | The rule off (no Platform identity): starts, accepts and releases as today; every released email has its verified member false | `VerifiedEmailRuleTests` |
| T20-18 | The rule on: the caller without a mark 403 at the start; an owner without a mark the T12 409, byte for byte the same as for a listing that takes no negotiations; with both marks the start passes; nothing stored on a refusal | `VerifiedEmailRuleTests` |
| T20-19 | The rule on, question 2 (a): accept refused for either missing mark, before any receipt; with both marks the accept, T14's re-reads and the signed deal carry both emails with their verified members true | `VerifiedEmailRuleTests` |
| T20-20 | PostgreSQL: a contact set racing a start and an accept by that participant: no deadlock with T18's participant hold, each ends with its own answer | `VerifiedEmailRulePostgresTests` |
| T20-21 | S7: no answer before an accept, no event and no log line holds the other party's mark, a bot ID or a pass; the owner-unverified start is indistinguishable from row 8 | `VerifiedEmailRuleTests`, `IdentitySealTests` extended |
| T20-22 | Every power writes one `PlatformUses` row in its own transaction, with the right power, outcome, IDs, key ID and nonce, and none of an email, key, pass, signature or session; a refused (409) or not-found (404) call writes its row too; a power whose transaction fails leaves no row and no change (a failure forced at the row's insert undoes the power's change) | `PlatformUsesTests` |
| T20-23 | PostgreSQL: the trigger refuses `UPDATE` and `DELETE` on `PlatformUses` | `PlatformUsesPostgresTests` |
| T20-24 | `GET /admin/api/platform-uses`: the operator reads the newest 200; any other caller is refused as every admin route is (question 7 (a)); the route is in T08's route table | `AdminPlatformUsesTests`, `AdminRouteDenialTests` |
| T20-25 | Speed: a signed call is counted against `platform`, not the address; the 3,001st signed call in a minute from one address passes; `speed-platform-per-minute` refuses with T18's 429; a call with a bad Platform header is counted against its address; a pass counts its `jti` and its participant; the setting is read, changed and audited on the engine settings page as T18's, and a value below `speed-address-per-minute`'s minimum is refused | `PlatformSpeedTests` (both) |
| T20-26 | The privacy rules: `Platform` reads nothing and writes only its classes; `ContactEmailVerified` and the bot classes for every caller type; the registered list holds the new classes | `FieldPolicyPlatformTests` |
| T20-27 | Answers: the profile's `contactEmailVerified`; `counterpartyContactEmailVerified` present only with `includesContactEmail`; the deal's per-party member, format version 1 | `VerifiedEmailRuleTests`, `DealRecordTests` extended |
| T20-28 | The migration is 23rd and last in every pinned list; no pending model change; the release check passes; the database check's lists hold the new tables; the restore test's compare ignores a contact set made after its cutoff; grants as 3.7 | `PlatformMigrationTests` (both), `DatabasePendingModelChangesTests`, `ReleaseMigrationRulesTests`, `DatabaseCheckCommandTests`, `DatabaseMigrationBaselineTests`, `DatabaseCheckPostgresTests` (`T20_28_DbCheck_APlatformContactSetAfterTheCutoff_IsLeftOutOfTheLiveKnownRecords`) |
| T20-29 | Existing tests that change: the migration pins (21 → 23 with T18), the two lists T20 lengthens (5.4), `StageCAgentHardwallTests` and `StageCThinAssistantTests` with an assistant key; none loosened. The register refusal under `off` is covered by the new `OpenSignUpTests` (T20-04); the existing auth tests run with sign-up on and are unchanged | The existing classes |

## 7. Implementation plan

One pull request per piece, each with its tests and an independent review, merged in order on `main` after T18. The whole migration goes in T20a, so the schema lands once.

| Piece | What it builds | Tests | Size |
|-------|----------------|-------|------|
| T20a | Migration 23 and the schema lists; `DEALOWARE_PLATFORM_KEYS` and `DEALOWARE_OPEN_SIGNUP` with the start-up checks and line; the signature check (body buffered within T18's 1 MB cap, the nonce in the signed text) and the `/platform` 404 gate; the `Platform` caller type and the new field classes; `PlatformUses` and its trigger; register refused when off | T20-01 to T20-04, T20-23, T20-26, T20-28 | Medium |
| T20b | Power 1 for participants: create and contact set; the mark in `GET /profile`; the rule (start, accept, release, the deal's member, `PATCH /profile`), switched by the Platform identity | T20-02a (and in T20c and T20d for their routes), T20-05, T20-06, T20-17 to T20-22, T20-27 | Medium |
| T20c | Bots and scoped keys: create, replace, cancel with the bot hold and cache drops; `CheckedCaller`'s `Kind`, `BotId` and `Scope`; `CallerScopeGate` and `AllowAssistantScope`; rotate-key refusals | T20-07 to T20-13 (T20-08a among them) | Medium |
| T20d | Power 2: pass issue, session end, the pass in the caller check, its refusals, `PlatformPasses` and its clean-up; the Platform's speed count and `speed-platform-per-minute`; the admin read of Platform uses (question 7 (a)) | T20-14 to T20-16, T20-24, T20-25 | Medium |
| T20e | README, Postman, CI's PostgreSQL list; the closing record | T20-29, the whole suite on both databases | Small |

Order inside the step: the owner's answers; the HLS and GA written for any answer that changes them (5.4); T18 merged; T19 closed (the General Plan's order); then T20a to T20e. Each piece keeps the suite green on SQLite and in CI's PostgreSQL job. No release is part of T20's close: T20's release is its own, with the owner's OK and a passing restore test, and sets no Platform identity (question 5 (a)).

## 8. What T20 does not include

| Left out | Step |
|----------|------|
| Power 4, setting a score | T49 |
| The Platform service, its accounts, sign-up and email checks, Bot Passport and the website | T25, T26, T30, T28, T34 |
| The Platform identity and its secret on the live service; open sign-up off there | T25 (question 5) |
| The doorway's real actions, the guardrail check and the doorway's daily limit | T22 |
| Suspension with a reason, and blocking | T24 |
| Bots' own callback addresses | Question 6; T30 |
| Console pages for bots, marks and Platform uses | Question 7; a later console step |
| Retention of `PlatformUses` | T52 |
| Removing the participants made before the rule | The operator, when the rule applies (5.5, item 7) |
