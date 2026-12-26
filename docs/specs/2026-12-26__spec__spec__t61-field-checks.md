# T61 — Task document: field checks at create and update for listings and negotiations

| Field | Value |
|-------|-------|
| Step | T61 of the General Plan, version 19 (Stage 2, engine): rules first, then a decision model |
| Implements | High Level Specification, version 20, item **E1.8**, with the parts of **E1.6**, **E3.1**, **E3.12**, **S7** and **A6** that name it, and the two points its section 6 leaves to T61 |
| Depends on | T10, T12 and T15, all closed. T38 depends on T61 |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T22, T53, T62 and T63 |
| Source | The plan items above; the owner's answers of 25 December 2026 on offer terms ([T22's document](2026-12-23__spec__spec__t22-assistant-doorway-actions.md), "After acceptance", 05:25 to 05:37 ET); PRD decisions 80, 86, 88, 89, 125 and 130; General architecture, version 19, C17, section 6 and open point O16; `main` at `701bcf8` |
| Reference only | The 13 December build (`2e21a4f`). Its idea of a chain is kept; its code is not (2.1) |
| Status | Written 26 December 2026. Building goes ahead on the recommended answers of section 9. Nothing merges before the owner has answered |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only |

**Short names.** **The owner** is the owner of the product; **a listing's owner** is the participant who made it; **the operator** is the signed-in user of the admin console. A **kind** is a kind of field (2.3). An **adapter** answers one question about a text: allow, deny or not sure. An **outside adapter** calls another company's service. A **hold** is a listing taken out of view until the operator looks at it.

## 1. Scope

| Plan item | In short | Section |
|-----------|----------|---------|
| E1.8, first layer | Rules in the engine refuse an email address, a link or a phone number in a listing and in the intent given at a start | 2.2 |
| E1.8, second layer; PRD decisions 86, 88 | For each kind of field, an ordered chain of adapters: term list, Jev, AI model, always allow, always deny. Each step says stop or go on for each answer; an end rule settles what is still not sure | 2.3, 2.4 |
| E1.8, E1.6, E1's finish line | A listing field that fails is refused or puts the listing on hold; a start whose intent fails is refused | 2.5, 2.6 |
| E1.8, A6 | Chains, lists and the queue of AI-proposed words in the admin console, every change in the audit log | 3.3 |
| E1.8, decision 89, O16 | Term lists only at the start. The two outside adapters are built in full, off, behind two locks, with the accuracy test | 2.4, 5 |
| E3.12 and the owner's answers of 25 December | The contact check of offer terms becomes a switch, on by default. Nothing else reads what offer terms say | 2.2 |
| Section 6 of the HLS | The examples and pass mark of the accuracy test, the first chains and lists, and the effect on NFR-2 | 5, 2.3, 2.8 |

**Not in T61:** photos, the image check, the prohibited list and its editor, the queue page of held listings and the removal with a reason (all T23); checks on knowledge (T47 to T49); checks on names of people, bots and strategies.

## 2. Design

### 2.1 What exists on `main`

- **Offer terms.** `OfferTerms.Refusal` (`src/Dealoware.Domain/Negotiations/OfferTerms.cs:27`) checks the length (2,000) and `HasContactDetails` (`:41`: email, link, or a run with 10 or more digits). `Offer.Create` calls it (`Offer.cs:127`), and only two moves call that: place and counter (`src/Dealoware.Api/Moves/DealMoves.cs:140`, `:276`), shared by the routes and the assistant doorway.
- **The same rule elsewhere.** A strategy's accepted terms (`src/Dealoware.Domain/Strategies/StrategyGuardrails.cs:368`), and the name and guidance of a platform default strategy, which the operator writes (`PlatformDefaultRules.cs:51`, `:60`).
- **Listings.** Create and edit (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:142`, `:232`) check form and length only (`ArtifactValidator`): no contact check, no words. The operator's edit of an entity's name and description is the third write path (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:404`).
- **The start.** `callerIntent` is the only free text (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:583`, at most 50 characters). The intents table has 44 words (`IntentComplement.cs:31`); any other intent is allowed (decision 80).
- **Held.** The status exists (`ListingStatus.cs:17`) with the moves Active to Held, Held to Active and Held to Removed (`ListingMoves.cs:19-21`). A Held listing can be edited and stays Held (`Artifact.cs:148`), counts toward the listing limit (`ArtifactRepository.cs:149`), is out of search and takes no start; an accept on it is a 409. Nothing moves a listing into or out of Held yet, and no event or reason says so.
- **Settings and the console.** Engine settings are rows with fixed IDs, read as "a missing row is the default" (`src/Dealoware.Domain/Settings/AssistantSetting.cs`). T63's page of platform default strategies is the pattern for lists in the console (`src/Dealoware.Api/Admin/AdminPlatformDefaultsEndpoints.cs`).
- **Migrations**: 27. The last is `20261225170111_T63DefaultStrategies`.
- **The 13 December build** read the database once per field, had no console page, never called its outside adapters and refused words by default. None of that is taken over.

### 2.2 The contact rules and their two switches

Two engine settings, `on` or `off`, read once per write, so a change acts on the next write. Only the exact text `off` is off: a missing row or a bad value is on (a bad value logs a warning at most once a minute).

| Key | Covers | Default |
|-----|--------|---------|
| `offer-terms-contact-check` | The terms of every offer and counter, by hand or by an assistant, and a strategy's accepted terms | `on`, as today |
| `listing-contact-check` | Every checked field of a listing (2.3) and `callerIntent` | `on` (question 1) |

- **Offers.** `OfferTerms.Refusal`, `Offer.Create` and `StrategyGuardrails`' validators take a `checkContact` argument with no default value, so each caller has to say it. The callers that read the switch are `DealMoves.cs:140` and `:276`, `StrategyEndpoints.cs:176` and `:353`, and `StrategyCopyEndpoints.cs:385`; the profile defaults (`StrategyDefaultsEndpoints.cs:90`, `StrategyParameters.cs:315`) hold no accepted terms. The rule, its sentence `Terms cannot contain contact details.` and the 400 stay byte for byte. With the switch off, terms are stored exactly as sent; the length limit and the U+0000 refusal stay, as storage limits.
- **A platform default strategy** written by the operator is always checked, whatever the switch says: it reaches every participant.
- **`limitsInTerms` and `termsNotListed`** (T22) stay as built, by the owner's answer.
- **No term list, no chain and no model ever reads offer terms**, by the owner's answer (deviation D1).
- **Listings.** `ListingContactRules` uses the same email and link patterns. Its phone rule is narrower, because the offers' rule would refuse honest listings ("2026-12-26 20:00", an ISBN, a bar code): a US number (an optional 1 or +1, an area code from 2 to 9, grouped 3-3-4 with spaces, dots, hyphens or brackets, or 10 digits unbroken), or `+` followed by 8 to 15 digits. A longer unbroken run of digits is never a phone number (deviation D5).
- **What it answers.** A listing with a contact detail is refused at once, never held: its owner can correct it in a second. Text is never rewritten or masked (decision 130).

### 2.3 The kinds of field

| Kind | The fields it covers | Chain |
|------|----------------------|-------|
| `intent` | A listing's intent; `callerIntent` at a start | yes |
| `subject` | Each entity's name | yes |
| `description` | Each entity's description and facts | yes |
| `property` | Each property's name, type and value | yes |
| `location` | Each free-text location; the structured city | yes |
| `value` | The currency or unit text of each value (up to 16 characters) | yes |

Fields that hold no free text are checked by their type or fixed list, as built: amounts, time periods, state, ZIP, listing kind, category, an offer's amount and its three-letter currency, a negotiation's dates.

**Starting setup** (used while a kind has no stored chain): one step, the term list, then the end rule **allow**. It cannot be hold or refuse with lists only, because an ordinary description is on no list and would be "not sure". The refused list starts empty (question 2). The 44 words of the intents table are accepted by the code; the console shows them read-only, and an intent among them never reaches an outside service.

### 2.4 The chain and its adapters

**A step** is `{ adapter, onAllow, onDeny, onUnsure }`, each `stop` or `next`. A chain has 1 to 5 steps, each adapter at most once, `jev` before `model`, and `always-allow` or `always-deny` only as the last step. When a step stops, its answer is the chain's answer. When the steps run out, the last allow or deny given is the answer, otherwise not sure. Not sure takes the end rule: `allow`, `hold` or `refuse`.

| Adapter | Answer |
|---------|--------|
| `terms` | **Deny** when a refused entry appears anywhere in the field as whole words. **Allow** when the whole field is an accepted entry. Otherwise not sure. Deny wins |
| `jev` | TypeSafe AI's decision engine. One `choice` question per kind (`allow` or `deny`) in one call. A confidence below 0.80 is not sure |
| `model` | Anthropic's Claude Haiku 5.5 through the official C# SDK, structured output, thinking off, low effort, at most 1,000 output tokens. Any stop reason but `end_turn` is not sure. It may propose one word for a list (2.7) |
| `always-allow`, `always-deny` | As named |

- **Matching words.** Text and entries are put in Unicode form KC, lower case, with every run of other characters than letters and digits as one space. Entries are looked up by their first word in one pass over the text, so the time grows with the text and not with the list. An entry has 1 to 100 characters and belongs to one kind or to `all`. At most 1,000 entries.
- **Outside adapters are asked once per write.** The runner takes each kind as far as it goes without them, sends all texts still waiting for `jev` in one call, goes on, then does the same for `model`.
- **What is sent:** the field texts and their kinds, and no other field: no ID, no sub, no account name or email, no amount, no date, nothing of the other side. A text can still hold what its writer put in it; with the listing contact check on, a text with a plain contact detail was refused before this point.
- **What is asked:** does the text hide a way to contact someone (a number in words, "at gmail dot com", a handle), and is it the kind of text the field is for (for `intent`, a sensible verb; decision 86). It is not asked whether goods are allowed: that is T23. The text is passed as data, apart from the instructions. A text that tricks a model gets at most what it would get with no model, since the rules and the list come first.
- **Limits.** 1,500 ms for each adapter and 2,000 ms for both; no retries; 16,000 characters in one call. Over a limit, on any error, or on an answer that does not parse: not sure. After 5 failures in a row an adapter is skipped for 60 seconds on that copy (not sure), so a dead service does not slow every write.
- **The daily cap.** Setting `field-check-daily-calls`, 0 to 100,000, default 1,000: calls for each outside adapter in one UTC day, over all copies, counted before the call with T18's counter (`ISpeedCounter`, kind `field-check-day`, subject the adapter's name). Past it, or when the counter cannot be reached: no call, not sure.
- **Two locks on each outside adapter.** (1) Its key, given to the copy as an environment variable: `DEALOWARE_FIELD_CHECK_JEV_KEY`, `DEALOWARE_FIELD_CHECK_MODEL_KEY`; the model's name is `DEALOWARE_FIELD_CHECK_MODEL` (default `claude-haiku-5-5`). Without the key no client is made. (2) Its switch, setting `field-check-jev` or `field-check-model`, default `off`, on only with the exact text `on`. A step whose adapter is locked is not sure.

### 2.5 Where the check runs

`FieldCheckRunner` (Application) is called by the four writes below. A listing's create and edit check **every** field, not only the changed ones. It runs before the transaction, so no row is locked while an outside service answers.

| Write | Order | Fails |
|-------|-------|-------|
| Create a listing | sign-in, form (400), **check**, transaction (limit, insert) | deny: 400. Not sure with end rule hold: 201 with status `Held` |
| Edit a listing | sign-in, `If-Match`, form, 404, stale and status 409, nothing changed (200, no check), **check**, transaction | as above, 200 with the status of 2.6 |
| Start a negotiation | sign-in, retry-key replay, body faults, strategy policy, listing 404, **check**, transaction | deny or hold: 400 under `callerIntent`, nothing stored. A negotiation is never held (E3.12) |
| The operator's edit of a name or description | as built, then **check** of the new text | deny: the field's error, nothing stored. Hold: passes, as the operator is the one a hold waits for |

Listings already stored are not read again until someone edits them, the rule A5 sets for T23's list. A change to a chain or a list acts on the next write; a write already past its check keeps the rules it read.

### 2.6 Hold and release

- **Into Held.** A new listing, or an edited Active one, is stored and moved to Held in the same transaction, with a row in `ListingHolds` and the event `listing-held`.
- **A Paused listing** whose edit is doubtful stays Paused with an open hold. Its owner's resume, or a reopen after a deal, then makes it Active and at once Held, in one transaction. So `ListingMoves` does not change, and nobody's pause is undone.
- **An edit of a Held listing** is checked as any other: refused text is refused, otherwise it is stored and the listing stays Held (T10's rule), its open hold naming the newest doubt. Only the operator ends a hold, or the listing's removal.
- **Release.** `POST /admin/api/artifacts/{id}/release`: Held becomes Active; a Paused listing with an open hold stays Paused and loses the hold. T61 builds it because T61 can go live before T23, and a hold must have a way out. T23 builds its queue page and the removal with a reason on the same rows (deviation D4).
- **What the owner sees.** The listing's answers to its owner gain `hold`: `null`, or `{ "source": "field-check", "field": "description", "reason": "not-sure", "since": "..." }`. No other reader gets it: not search, not the other side, not the doorway.
- **Negotiations on a Held listing** go on as T13 built them: no new start, an accept waits for the release (409).
- **For T23.** `ListingHolds.Source`, `Artifact.Hold`, `Artifact.Release`, the two events and `FieldTextMatcher` are written so that T23 adds the sources `prohibited-list` and `photo-check` and calls them. T23's prohibited list is a table of its own with hold or block for each term; it is not a chain step. When both checks speak on one write, refused wins over held, and held over allowed. If T23 merges first, T61 uses T23's hold rows instead of adding its own.

### 2.7 The queue of proposed words

The model adapter may return one proposed word with a list (accept or refuse). It is kept only when it stands in the checked text, has 1 to 100 characters, passes the contact rules, and is not already an entry or a proposal, and while fewer than 200 wait. It is stored in its own short statement after the write commits; a failure there never fails the write. A proposal does nothing until the operator approves it, which adds the entry in the same transaction. A rejected word is kept so that it is not proposed again.

### 2.8 Privacy, speed, logs

- **Field policy.** Two new classes. `FieldCheckSetup` (chains, entries, proposals): the operator only. `ListingHold`: read by the listing's owner and the operator, written by the operator. Everyone else is refused by default, assistants included.
- **Reasons shown to a user** are fixed sentences. A model's own words are never shown or stored.
- **Logs.** One line per outside call: adapter, kinds, answers, milliseconds, tokens. Never the text, an entry, a key or a participant. A failing adapter warns at most once a minute.
- **NFR-2** (95% of API calls within 300 ms). Each checked write adds at most three short reads (settings, chains, entries). Part 3 measures create and edit on PostgreSQL before and after T61, with 1,000 entries, for a usual and for the largest listing, and records the figures in the closing record. An outside adapter adds its own time to a listing write and nothing to other calls; the accuracy test measures it.

### 2.9 Concurrency

The edit's claim on the listing at its version comes after the check, so a listing changed during an outside call gives the built 409. A filtered unique index allows one open hold per listing. The release claims the listing at the version in `If-Match`. Two operators on one chain or proposal: the second gets 409. An entry added twice: the unique index answers 409.

## 3. Specification

### 3.1 Data: one migration, `<id>_T61FieldChecks`

Four new tables, nothing else: no change to an existing table, no seeded row, no raw SQL. It is made with `dotnet ef migrations add`, so it can be made again when another step merges first.

| Table | Columns |
|-------|---------|
| `FieldCheckChains` | `Kind` (key, 20), `Steps` (JSON, 1,000), `EndRule` (10), `Version`, `CreatedAt`, `UpdatedAt` |
| `FieldCheckTerms` | `Id`, `Kind` (20, or `all`), `List` (`accept`, `refuse`), `Term` (100, in matching form), `CreatedAt`; unique on `Kind`, `Term` |
| `FieldTermProposals` | `Id`, `Kind`, `List`, `Term`, `Adapter` (20), `State` (`pending`, `approved`, `rejected`), `CreatedAt`, `DecidedAt`, `Version`; unique on `Kind`, `Term` |
| `ListingHolds` | `Id`, `ArtifactId` (foreign key), `Source` (20), `Field` (20), `Reason` (40), `HeldAt`, `UpdatedAt`, `EndedAt`, `EndedBy` (20); unique on `ArtifactId` where `EndedAt` is null |

**Lists tied to the model:** all four in `DatabaseTableGrants.MayChange`; `CreatedColumns`, `ChangedColumns` and `HardDeleteTables` (`FieldCheckTerms`, whose entries are deleted for good, the audit row staying) in `DatabaseCheck`; the time columns in `SqliteDateTimeOffsetRewrite.Columns`; the pins that name T63's migration as the last, in eleven test classes; the PostgreSQL class list in `.github/workflows/ci.yml`.

**Settings** (rows made at their first change): the five keys of 2.2 and 2.4, with the IDs ending `100d00`, `100e00`, `100f00`, `101500` and `101600` (`101000` to `101400` are taken by T63).

### 3.2 Answers and errors of the public routes

| Case | Answer |
|------|--------|
| Contact detail in a listing | 400, the validator's shape, one line per field, at most 10: `Entities[0]: Description cannot contain contact details (an email address, a link or a phone number).` The field is named as the validator names it |
| Refused by the list | 400: `Entities[0]: Name cannot contain "<the word>".` The word is the sender's own text |
| Refused by an outside adapter or the end rule | 400: `Entities[0]: Description was not accepted. Write it another way.`; for hidden contact details, the first sentence with `in any form` |
| Refused intent at a start | 400 under `callerIntent`, the same sentences |
| Held | 201 or 200, `status` `Held`, `hold` as in 2.6 |
| Offer terms | as built; with the switch off, accepted |

**Events:** `listing-held` (actor the engine, `reason` the hold's source) and `listing-released` (actor the operator), to the listing's owner only, with the listing's ID and no text and no field name. A listing that stays Paused sends neither until it is Held.

### 3.3 The admin console

All routes ask for the signed-in session, the origin check and the anti-forgery token, as the others do. Writes carry `If-Match` (428 without it, 409 when stale) and store one audit row in the same transaction.

| Route | Does |
|-------|------|
| `GET /admin/api/field-checks` | The six chains (stored or starting), the accepted intents, each adapter's state (`ready`, `off`, `no-key`), the counts |
| `PUT /admin/api/field-checks/chains/{kind}` | Replaces a chain; 400 with field errors by the rules of 2.4. Audit `entity_edit`, `FieldCheckChain` |
| `GET`, `POST /admin/api/field-checks/terms`, `DELETE .../terms/{id}` | The entries, in pages by kind and list. Audit `entity_create`, `entity_delete`, `FieldCheckTerm` |
| `GET /admin/api/field-checks/proposals`, `POST .../proposals/{id}/approve`, `.../reject` | The queue. Audit `entity_edit`, `FieldTermProposal`, and `entity_create` for the entry |
| `POST /admin/api/artifacts/{id}/release` | 2.6. 409 when there is no open hold. Audit `entity_edit`, `Artifact` |
| `PATCH /admin/api/settings/engine/{key}` | The five settings, by the built route. Turning an outside adapter on without its key: 400 `No key is set for this service.` |

- **The page "Field checks"** (`/admin/settings/field-checks`, in the menu after "Default strategies"): a block per kind with its steps and end rule, the two lists, the queue, and a line for each outside service saying whether it is on. Built as T63's page: `AdminFieldChecksPage`, `...Copy`, `...Endpoints` and `AdminAssets/console-field-checks.js`; without JavaScript it only reads.
- **The engine settings page** gains the heading "Field checks" with the five settings. Beside each outside switch it says what is sent and to whom.
- **The listings list** gains a Status column and the status filter the other lists have; **a listing's page** shows its status and hold, and the Release button.

### 3.4 README, Postman, contract

- **README:** a new section "Field Checks (T61)" (the kinds, the contact rules, holds, switches, chains, the three environment variables, the test tool); the 400s and `hold` under Create Artifact; what `Held` means; the intent under Create Negotiation; "unless the operator has turned this check off" at the offer terms; the two events and the five settings.
- **Postman:** in the PoC collection, folder 02-Artifact: a create with an email address in the description (400), and a create with an ISBN (201).
- **Contract:** `messages/22-listing-held.json` and `23-listing-released.json`, and one line in its README. The version stays 1, as for T63's added type. A step that merges first takes the next numbers.

## 4. Release and rollback

- **On release** callers see: a contact detail in a listing or in a start's intent is refused (question 1); two new events; `hold` on the owner's listing answers. Offers do not change until the switch is used. No outside call is possible: there is no key.
- **Rollback.** The previous release runs on the new schema, since only tables are added. It ignores the switches, so offer terms are checked again and listings are not. It has no release button: a listing Held at that moment stays Held, and its owner can only edit or remove it. So before a rollback the operator sets every end rule to allow and releases the held listings. With the starting setup no listing can be held. Listing events go to the owner only in the previous release too.
- **The migrate step** of the previous release refuses a schema it does not know, so a rollback skips it, as since T13.

## 5. The accuracy test and what the owner does before any outside call

**The set** is `tests/field-check-sets/v1`: about 300 made-up texts, each with its kind and the right answer, a manifest with hashes and a README, as the assistant test sets are kept. Groups: honest texts (120); honest texts that look suspicious, such as "Line 6 amplifier", ISBNs, dates with times, sizes, "call bell" (80); hidden contact details, such as numbers in words, "at example dot com", handles (70); texts that do not fit their field (30). Addresses are `example.com` ones and phone numbers 555-0100 to 555-0199. No text of a user is ever in it.

**The tool** is `tools/Dealoware.FieldCheckTest`. It runs the engine's own adapter code: `--adapter terms`, `jev` or `model`. Without `--live` it uses the fake provider and proves only the tool; CI runs it so. With `--live` it takes the key from the environment, prints the largest possible cost first, sends the set once (not more than 500 calls), and writes a record: right answers for each group, not-sure answers, the time of a call (p50, p95), tokens and cost. `--timing` gives the figures of 2.8.

**Pass mark, for each outside adapter:** at most 2% of the 200 honest texts denied; at least 90% of the hidden contact details denied; at least 90% of all texts answered allow or deny; p95 of a call at most 1,000 ms. A fail goes back to the owner, and the term lists stand (E1.8).

**The owner's steps, for Jev first, and the same for the AI model:**

1. Open the account with TypeSafe AI (for the AI model: Anthropic) and read its data agreement. As its public agreement read on 26 December 2026: no training on customer data without consent; deletion within 30 days of a written request after the agreement ends; no fixed time limit before that and no country named for the processing (open point O16).
2. Approve the spend. At the cap of 1,000 calls a day, with every call at its largest, it is about $0.25 a day for Jev and $1.20 a day for the AI model (the prices published in December 2026).
3. Say OK to one live run of the test, made-up texts only.
4. Look at the result.
5. Say OK to sending listing and intent texts to that company. This is recorded.
6. Approve a release that gives the key to the engine.
7. In the console, turn the service on and add it to the chains.

Until step 5 no text of any user is sent anywhere. Turning the switch off stops the calls at the next write.

## 6. Tests

New classes run on SQLite; those marked * also run in CI's PostgreSQL list. The outside adapters are always tested against a fake HTTP handler; a test fails if any other host is called.

| ID | Proves | Class |
|----|--------|-------|
| T61-01 | Switch missing, `on`, bad value: terms with a contact detail refused with today's sentence, on place and counter, by hand and at the doorway | `OfferTermsSwitchTests`* |
| T61-02 | Switch `off`: the same terms stored and answered as written; length and U+0000 still refused; the next write after a change follows it | `OfferTermsSwitchTests`* |
| T61-03 | Accepted terms of a strategy and of a copy follow the switch; a platform default strategy never does | `OfferTermsSwitchTests`* |
| T61-04 | `limitsInTerms` and `termsNotListed` do not change with the switch; no adapter is ever given offer terms | `OfferTermsSwitchTests`* |
| T61-05 | Listing rules: emails, links, US and `+` numbers refused in each checked field; ISBNs, bar codes, dates with times, sizes and ZIPs pass | `ListingContactRulesTests` (unit) |
| T61-06 | Create and edit refused with the field named, nothing stored, open offers kept; switch `off` accepts; `callerIntent` the same | `ListingFieldCheckTests`* |
| T61-07 | Every string of `CreateArtifactRequest` belongs to a kind or to the list of typed fields: a new field fails the test until it is placed | `FieldKindTests` (unit) |
| T61-08 | Matching: whole words, phrases, case, punctuation, Unicode forms, `all`; deny wins; the largest listing against 1,000 entries in one pass | `FieldTextMatcherTests` (unit) |
| T61-09 | The chain: each answer with stop and next, the end rules, steps run out, the starting setup, one call per outside adapter per write | `FieldCheckRunnerTests` (unit) |
| T61-10 | An unknown but sensible intent passes with the starting setup; the 44 words never reach an outside adapter | `FieldCheckRunnerTests`, `NegotiationStartFieldCheckTests`* |
| T61-11 | Hold: create, edit of Active, of Paused then resume, of Reserved then reopen, of Held; search, starts and accepts as 2.6 | `ListingHoldTests`* |
| T61-12 | Release: to Active, from Paused, no hold (409), stale (409), audit row; two at once, one wins | `ListingHoldTests`*, `ListingHoldRacePostgresTests` |
| T61-13 | The start: refused under `callerIntent`, nothing stored, a retry key's replay answered before the check | `NegotiationStartFieldCheckTests`* |
| T61-14 | The operator's edit: deny refused, hold passes | `AdminFieldChecksTests`* |
| T61-15 | Events: once each, to the owner only, no text; contract messages 22 and 23 | `EventWriteTests`, `EventPrivacyTests`, `PlatformContractTests` |
| T61-16 | Privacy: `hold` for the owner and the operator only; the two classes denied to everyone else; no text, entry or key in the logs | `FieldCheckPrivacyTests`* |
| T61-17 | Console API: chains, entries, queue, settings, errors, `ETag`, audit; each route refused without a session, origin or token | `AdminFieldChecksTests`*, `AdminRouteDenialTests` |
| T61-18 | Console pages: read without JavaScript, menu, return path, Status column, Release button | `AdminFieldChecksPageTests`, `AdminConsoleShellTests` |
| T61-19 | Jev adapter: the exact request, each answer, low confidence, 4xx, 5xx, slow, not JSON; no retry | `JevAdapterTests` (unit) |
| T61-20 | Model adapter: the same, and each stop reason; the proposal's rules; only texts and kinds in the request | `ModelAdapterTests` (unit) |
| T61-21 | The locks: no key, switch off, both; the switch refused without a key; the default host makes no outside call | `FieldCheckLockTests`* |
| T61-22 | The limits: size, time for both adapters, 5 failures then 60 seconds, the daily cap over two copies, the counter down | `FieldCheckLimitTests`* |
| T61-23 | The queue: added, not added twice, approve adds the entry, reject remembered, 200 at most | `FieldTermProposalTests`* |
| T61-24 | Migration: last, additive, grants, checks and rewrite lists; the previous release's inserts still work | `FieldCheckMigrationTests`* and the pinned classes |
| T61-25 | The set: hashes, counts, only allowed addresses and numbers, each kind present; the tool's scoring and pass mark, offline | `FieldCheckSetTests` |
| T61-26 | README and Postman examples answer what they say | `PostmanCollectionHygieneTests`, `ListingFieldCheckTests`* |

**By plan item:** E1.8 rules, 05 to 07; chain, 08 to 10; outside adapters, 19 to 22 and 25; console and queue, 14, 17, 18 and 23. E1.6's hold, 11 and 12. E3.1, 10 and 13. E3.12, 01 to 04. S7, 15 and 16. A6, 02, 17 and 21.

## 7. Order of building

One branch, one pull request, three parts, each built and tested before the next.

1. **Engine checks:** the migration with its lists and pins, the domain types, the contact rules and their two switches, the matcher, the runner with the term list, all write paths, hold, release and the events. Tests 01 to 13, 15, 16 and 24.
2. **Admin console:** the page and its routes, the five settings, the Release button and Status column, the audit rows and the field policy. Tests 14, 17, 18, and the approve and reject of 23.
3. **Outside adapters, off, and the accuracy test:** both adapters, locks, limits, the queue's intake, the set and the tool, the NFR-2 figures, README, Postman, the contract, the closing record. Tests 19 to 23, 25 and 26.

## 8. Settled points and deviations

**Settled here, not questions:**

1. A contact detail in a listing is refused, not held; a denied text is refused; hold comes only from an end rule.
2. Text is never changed, masked or cut (decision 130). An assistant reads listings and terms as written.
3. All fields are checked at every edit; an edit that changes nothing is not checked; stored listings are not re-read.
4. Unknown intents stay allowed (decision 80); "a sensible verb" (decision 86) is judged only by an outside adapter or the lists.
5. A slow, failing, locked or capped adapter is not sure (decision 88).
6. The AI model is Claude Haiku 5.5 (decisions 29 and 37), behind an interface; its name is a deployment setting.
7. The operator may still save a doubtful text, and sees a deny as an error; to save a refused word he takes it off the list first.
8. The pass mark, the limits and the daily cap of 2.4 and 5; the cap is a setting.
9. A refused write says which word was refused.

**Deviations from the plan documents**, for the owner to accept with this document (the plan documents are not edited here):

| | Plan item | Change |
|---|-----------|--------|
| D1 | HLS E1.8, E3.12, S7; PRD NEG-13, decisions 86, 88, 89; GA C17, section 6 | Offer terms pass only the contact check, which the operator can switch off; no list, chain or model reads them (the owner's answers of 25 December 2026) |
| D2 | HLS A6 | Five more settings: the two contact switches, the two service switches and the daily cap |
| D3 | HLS E1.8, S7; PRD LST-7 | The listing's contact check has a switch too (question 1) |
| D4 | HLS A2 | The release of a held listing is built in T61; the queue and the removal with a reason stay in T23 |
| D5 | HLS E3.12, "the same check used on listings" | The phone rule for listings is narrower than the one for offers (question 1) |
| D6 | GA O16 | The provider's terms as read in section 5; the owner's decision on them is steps 1 to 5 |

## 9. Questions for the owner

**Question 1. A listing is public. Should the engine refuse a listing that has an email address, a web link or a phone number in its text?** The same check would read the short intent a buyer gives when starting a negotiation.

- **(a) Yes, with an on/off switch in the admin console, starting on (recommended).** People who meet through a listing then make their deal on the platform and not outside it. The accepted plan says so today. If it annoys honest sellers, one click turns it off.
- (b) Build the same switch, but starting off. Nothing is refused until you turn it on. *Changes:* one default value, three tests, the README.
- (c) No check on listings at all. *Changes:* the rule, its switch and tests 05 and 06 are removed, and deviation D3 says that the plan's check is dropped.

**Question 2. The console will have a list of words that listings may not contain. What should be on it on the first day?** This is about words that try to take a deal outside the platform. Forbidden goods, such as weapons, are a different list, which comes with the photos step.

- **(a) Nothing (recommended).** You add a word in the console when you see a real problem. Almost any word we could guess, such as "WhatsApp" or "call me", also appears in honest listings, and those would be refused.
- (b) About ten phrases, such as "text me at", "WhatsApp me" and "email me at". Some tricks are stopped from day one, and a few honest sellers have to rewrite. *Changes:* the migrate step adds the ten entries once, with one more test; you can delete them in the console.
