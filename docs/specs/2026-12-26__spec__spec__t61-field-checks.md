# T61 — Task document: field checks at create and update for listings and negotiations

> **Changed by T23 (the owner's decision of 28 December 2026):** contact details in what a user writes are allowed. The refusal of them and its two switches, `listing-contact-check` and `offer-terms-contact-check`, are gone; where this document describes them, it is history.

| Field | Value |
|-------|-------|
| Step | T61 of the General Plan, version 19 (Stage 2, engine): rules first, then a decision model |
| Implements | High Level Specification, version 20, item **E1.8**, with the parts of **E1.6**, **E3.1**, **E3.12**, **S7** and **A6** that name it, and the two points its section 6 leaves to T61 |
| Depends on | T10, T12 and T15, all closed. T38 depends on T61 |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T22, T53, T62 and T63 |
| Source | The plan items above; the owner's answers of 25 December 2026 on offer terms ([T22's document](2026-12-23__spec__spec__t22-assistant-doorway-actions.md), "After acceptance", 05:25 to 05:37 ET); PRD decisions 80, 86, 88, 89, 125 and 130; General architecture, version 19, C17, section 6 and open point O16; `main` at `701bcf8` |
| Reference only | The 13 December build (`2e21a4f`). Its idea of a chain is kept; its code is not (2.1) |
| Status | Written 26 December 2026; the findings of its two independent reviews applied the same day. The owner's answers of 26 December 2026 settle the three questions of section 9, each as recommended: a contact detail in a listing is refused, with a switch that starts on; no refused words on the first day; no accept while a listing is on hold. The deviations of section 8 are accepted |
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

**Not in T61:** photos, the image check, the prohibited list and its editor, the queue page of held listings and the removal with a reason (all T23); checks on names of people, bots and strategies.

**Checks on knowledge are T47's.** T47 leaves a seam, `IPublicKnowledgeCheck`. Whichever of T47 and T61 merges second connects the field check to it: the public body goes through the `description` chain, a deny or a hold is a refusal, and the check runs before the transaction. The runner takes a kind and a text and needs no listing. One test covers it, written only if T61 merges second.

## 2. Design

### 2.1 What exists on `main`

- **Offer terms.** `OfferTerms.Refusal` (`src/Dealoware.Domain/Negotiations/OfferTerms.cs:27`) checks the length (2,000) and `HasContactDetails` (`:41`: email, link, or a run with 10 or more digits). `Offer.Create` calls it (`Offer.cs:127`), and only two moves call that: place and counter (`src/Dealoware.Api/Moves/DealMoves.cs:140`, `:276`), shared by the routes and the assistant doorway.
- **The same rule elsewhere.** A strategy's accepted terms (`src/Dealoware.Domain/Strategies/StrategyGuardrails.cs:368`), and the name and guidance of a platform default strategy, which the operator writes (`PlatformDefaultRules.cs:51`, `:60`).
- **Listings.** Create and edit (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:142`, `:232`) check form and length only (`ArtifactValidator`): no contact check, no words. The operator's edit of an entity's name and description is the third write path (`src/Dealoware.Api/Admin/AdminEditEndpoints.cs:404`).
- **The start.** `callerIntent` is the only free text (`src/Dealoware.Api/Endpoints/NegotiationEndpoints.cs:583`, at most 50 characters). The intents table has 44 words (`IntentComplement.cs:31`); any other intent is allowed (decision 80).
- **Held.** The status exists (`ListingStatus.cs:17`) with the moves Active to Held, Held to Active and Held to Removed (`ListingMoves.cs:19-21`). A Held listing can be edited and stays Held (`Artifact.cs:148`), counts toward the listing limit (`CountTowardListingLimitAsync`, `ArtifactRepository.cs:132`), is out of search and takes no start. The accept checks the status only for a single item, so today an accept on a Held repeatable listing goes through; 2.6 changes that. Nothing moves a listing into or out of Held yet, and no event or reason says so.
- **Settings and the console.** Engine settings are rows with fixed IDs, read as "a missing row is the default" (`src/Dealoware.Domain/Settings/AssistantSetting.cs`). T63's page of platform default strategies is the pattern for lists in the console (`src/Dealoware.Api/Admin/AdminPlatformDefaultsEndpoints.cs`).
- **Migrations**: 27 when this was written. The last was `20261225170111_T63DefaultStrategies`; T64, T49 and T24 merged first and have the 28th, the 29th and the 30th (3.1).
- **The 13 December build** read the database once per field, had no console page, never called its outside adapters and refused words by default. None of that is taken over.

### 2.2 The contact rules and their two switches

Two engine settings, `on` or `off`, read once per write, so a change acts on the next write. Only the exact text `off` is off: a missing row or a bad value is on (a bad value logs a warning at most once a minute).

| Key | Covers | Default |
|-----|--------|---------|
| `offer-terms-contact-check` | The terms of every offer and counter, by hand or by an assistant, and a strategy's accepted terms | `on`, as today |
| `listing-contact-check` | Every checked field of a listing (2.3) and `callerIntent` | `on` (the owner's answer to question 1) |

- **Offers.** `OfferTerms.Refusal`, `Offer.Create` and `StrategyGuardrails`' validators take a `checkContact` argument with no default value, so each caller has to say it. The callers that read the switch are `DealMoves.cs:140` and `:276`, `StrategyEndpoints.cs:176` and `:353`, and `StrategyCopyEndpoints.cs:385`; the profile defaults (`StrategyDefaultsEndpoints.cs:90`, `StrategyParameters.cs:315`) hold no accepted terms. The rule, its sentence `Terms cannot contain contact details.` and the 400 stay byte for byte. With the switch off, terms are stored exactly as sent (the spaces around them taken off, as built); the length limit and the U+0000 refusal stay, as storage limits.
- **A platform default strategy** written by the operator is always checked, whatever the switch says: it reaches every participant.
- **`limitsInTerms` and `termsNotListed`** (T22) stay as built, by the owner's answer.
- **No term list, no chain and no model ever reads offer terms**, by the owner's answer (deviation D1).
- **Listings.** `ListingContactRules` uses the same email and link patterns. Its phone rule is narrower, because the offers' rule would refuse honest listings ("2026-12-26 20:00", an ISBN, a bar code; deviation D5). It finds a US number, with or without 1 or +1 before it, in these forms: `202-555-0143`, `202.555.0143` or `202 - 555 - 0143`, with the same separator twice; `202 555 0143` and `202 555-0143`; `(202) 555-0143`, with any separators after the bracket; `2025550143`. And it finds `+` followed by 8 to 15 digits, the first not 0, with spaces, dots, hyphens or brackets between them. Any dash counts as a hyphen. A longer unbroken run of digits is never a phone number. A number counts only when the character before it (before its `+`, `(` or leading 1) and the character after it are neither a letter nor a digit, so a serial number or an ID with letters is not a phone number.
- **Where a number can be a phone's or the thing's own, the listing passes.** So these forms of a phone number are not found:
  - two separators that differ, "202-555 0143", since a range and the number after it look so ("220-240 1500 W", "$300-400. 2019 model");
  - with a space after the area code, an end that is a year from 1900 to 2049 or round hundreds, "202 555 2010" or "202 555-1200", since lists look so ("Fits 320 330 2015", "250 500 1000 ml");
  - an area code of 200, 300 and so on to 700, or 000 in the middle, which no ordinary US phone has ("ISO 200 400 1600", "245 000 2015");
  - a US number right after a currency sign ("$950 800-1250 sq ft"); ten digits that are the decimals of a number ("2.7182818284"), or that follow the word ISBN, ASIN, SKU, MPN, OEM, P/N, S/N, serial, part, item, model or ref, also with "number", "no.", "nr" or "ID" after it;
  - a US number with a dot and a digit right after it, "202.555.0143.5", since versions and decimals look so;
  - after a `+`, one dot only, behind the first 1 to 3 digits, "+44.2079460958" or "+1.2025550143", since coordinates and tolerances look so ("+37.7749295"); and a space and then a hyphen, "+44 20 -7946 0958", since two numbers with a sign each do ("+12.50 -12.50").

  It never found "202-5550143", "202/555-0143", 00 in place of the `+`, or a number without its area code. All of these are left to the outside checks, as hidden ones are.
- **What it still refuses without need:** three numbers in a row with exactly the shape of a US number, such as "GTX 970 980 1080", "225 235 245 1650", "450-650-2100 mm" or a version "202.255.1024"; an item number of ten digits with none of those words right before it; and a date with a time right after a "+1", "+1 2026-12-26 10:00". A comma or a unit between the numbers lets the listing pass.
- **The checking form.** Before the listing rules, and inside the word matcher, a copy of the text is put in Unicode form KC, format characters (category Cf, the soft hyphen included) and U+FFFE, which form KC does not take, are dropped, and every decimal digit of any script becomes 0 to 9. So full-width digits or a zero-width space hide nothing. Of a run of combining marks only the first 30 are read, the limit of Unicode's stream-safe text (UAX #15), since form KC takes a time that grows with the square of the run; a character that .NET's own tables do not know counts as such a mark, since the system's library, which makes form KC on Linux, can know a newer Unicode. The copy is made once for each text of a write, and all the rules read that one. It is for checking only: the stored text stays as sent, and the offers' rule does not change.
- **With the switch off** the rules refuse nothing, but they still keep texts at home: a text in which they find a contact detail is never sent to an outside adapter (2.4).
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

Fields that hold no free text are checked by their type or fixed list, as built: amounts, time periods, state, ZIP, listing kind, category, an offer's amount, a negotiation's dates. An offer's currency is any three characters, checked for length only; three characters cannot carry a contact detail, and no chain runs on an offer (deviation D1).

**Starting setup** (used while a kind has no stored chain): one step, the term list, then the end rule **allow**. It cannot be hold or refuse with lists only, because an ordinary description is on no list and would be "not sure". The refused list starts empty (the owner's answer to question 2). The 44 words of the intents table are accepted by the code; the console shows them read-only, and an intent among them never reaches an outside service.

### 2.4 The chain and its adapters

**A step** is `{ adapter, onAllow, onDeny, onUnsure }`, each `stop` or `next`. A chain has 1 to 5 steps, each adapter at most once, `jev` before `model`, and `always-allow` or `always-deny` only as the last step. When a step stops, its answer is the chain's answer. When the steps run out, the last allow or deny given is the answer, otherwise not sure. Not sure takes the end rule: `allow`, `hold` or `refuse`.

**The chain runs for each text on its own.** A listing has many texts; the result of the write is the worst one: refused, then held, then allowed. A refusal names every refused text (at most 10). A hold names the first held text.

**An adapter answers** `{ answer, reason }` for each text. The answer is allow, deny or not sure. The reason is one of these fixed codes, never a sentence of a model:

| Answer | Reasons |
|--------|---------|
| Allow | `accepted-word`, `fits`, `always` |
| Deny | `refused-word`, `contact-details`, `wrong-kind`, `always` |
| Not sure | `not-listed`, `low-confidence`, `timeout`, `error`, `over-limit`, `capped`, `locked`, `contact-details` (kept at home), `not-asked` |

| Adapter | Answer |
|---------|--------|
| `terms` | **Deny** when a refused entry appears anywhere in the field as whole words. **Allow** when the whole field is an accepted entry. Otherwise not sure. Deny wins |
| `jev` | TypeSafe AI's decision engine. One call with one Choice question for each text. The question's key is the text's position, and `state` holds the texts under the same keys. The options are `fits`, `contact-details` and `wrong-kind`; the last two are a deny with that reason. Each answer has its own confidence; below 0.80 it is not sure |
| `model` | Anthropic's Claude Haiku 5.5 through the official C# SDK, thinking off, low effort, at most 1,000 output tokens. Its structured output is a list with a key, an answer and a reason for each text. Its own "not sure" is not sure (`low-confidence`); a text missing from the list or listed twice, or an answer with a reason that does not go with it, is not sure (`error`). Any stop reason but `end_turn` makes all not sure. It may propose one word for a list (2.7) |
| `always-allow`, `always-deny` | As named |

- **Matching words.** Text and entries are put in the checking form of 2.2, lower case, with every run of other characters than letters and digits as one space. Entries are looked up by their first word in one pass over the text, so the time grows with the text and not with the list. An entry has 1 to 100 characters and belongs to one kind or to `all`. At most 1,000 entries.
- **Outside adapters are asked once per write.** The runner takes each text as far as it goes without them, sends all texts still waiting for `jev` in one call, goes on, then does the same for `model`.
- **What is sent:** the fixed questions, the field texts, their positions and their kinds, and no other field: no ID, no sub, no account name or email, no amount, no date, nothing of the other side. A listing's locations are texts, so they are sent. **A text in which `ListingContactRules` finds a contact detail is never sent**, whatever the switch says: with the switch on the write was refused before this point, and with it off the step is not sure.
- **What is asked:** does the text hide a way to contact someone (a number in words, "at gmail dot com", a handle), and is it the kind of text the field is for (for `intent`, a sensible verb; decision 86). With `listing-contact-check` off the first question is left out of both adapters' requests, so off also turns off the search for hidden contact details; the console says so beside the switch. It is not asked whether goods are allowed: that is T23. The text is passed as data, apart from the instructions. A tricked model can turn a hold, or a refusal by the end rule, into an allow; it can never undo a refusal by the rules, nor one by the lists while the step `terms` stops on a deny, as in the starting setup. The accuracy test has texts that try it (section 5).
- **Where it is sent.** Each adapter has its provider's https address as a constant in the code (`https://api.typesafe.ai/v1/systemone`, `https://api.anthropic.com`), given to the client explicitly with the key and with zero retries, so no default and no environment variable of an SDK is used. Automatic redirects are off: a 3xx is not sure and counts as a failure. A guard in front of the network lets a request go to that https host only, takes off every header but the engine's own (a client library adds some, and reads some from environment variables), uses no proxy and no cookies of the machine, sends no trace header, and reads at most 256 KB of an answer.
- **Which model.** `DEALOWARE_FIELD_CHECK_JEV_MODEL` (default `jev-1.14.0`, a fixed version) and `DEALOWARE_FIELD_CHECK_MODEL` (default `claude-haiku-5-5`). An answer that says it comes from another Jev version is not sure and is logged. A new version of either needs a new run of the accuracy test and the owner's OK. TypeSafe AI released `jev-1.16.0` on 16 December 2026 and says that it holds better against instructions hidden in a text; 1.14 stays served. The default stays 1.14.0, and the test can be run with either (section 5).
- **Limits.** 1,500 ms for each adapter and 2,000 ms for both; no retries; 16,000 characters in one call, and 35 texts for Jev or 11 for the AI model (below). The call is filled in a fixed order (intent, subject, location, value, property, description) with whole texts only, and only the texts that do not fit are not sure (`over-limit`). On any error, or an answer that does not parse: not sure. After 5 failures in a row, of at least three different callers, an adapter is skipped for 60 seconds on that copy (not sure, `error`, no call), so a dead service does not slow every write. After that a failure of a caller new to the row pauses it again, and one answer ends the row. An answer the model stopped early, and a caller who leaves, are not failures of the service.
- **The daily cap.** Setting `field-check-daily-calls`, 0 to 100,000, default 1,000: calls for each outside adapter in one UTC day, over all copies, counted before the call with T18's counter (`ISpeedCounter`, kind `field-check-day`, subject the adapter's name). Past it: no call, not sure (`capped`). When the counter cannot be reached: no call, not sure (`error`).
- **One participant's share.** A second counter, kind `field-check-who`, subject the participant's ID, holds one participant to a twentieth of the daily cap, at least 10 calls (50 at the default). It is counted before the platform's, so past it that participant's texts are not sure (`capped`) and nothing of the platform's day is used. The operator's own edit counts in the platform's day only. Both kinds are constants in `SpeedWindow` beside T22's, and `SpeedCleanup` keeps both for two days, as it keeps T22's day counters: a day row deleted after two hours would start the day again.
- **No call for a write that will be refused anyway.** Just before an outside call the engine reads the listing limit (create), or the start limit and whether the listing takes a start of this caller (start). It takes none when it is not Active, when its owner is suspended or deleted, and when its owner has blocked the caller (T24). If the write would be refused, no call is made (`not-asked`), and the transaction gives the built refusal, whatever the end rule says; a refusal by the rules or the lists still comes first. If by then the write would no longer be refused (a listing was removed, a pause or a block ended), its texts were never checked, so nothing is stored and the answer is the engine's built 409 `The record was changed by another request. Read it again and retry.`; the next try is checked.
- **Two locks on each outside adapter.** (1) Its key, given to the copy as an environment variable: `DEALOWARE_FIELD_CHECK_JEV_KEY`, `DEALOWARE_FIELD_CHECK_MODEL_KEY`. Without the key no client is made. (2) Its switch, setting `field-check-jev` or `field-check-model`, default `off`, on only with the exact text `on`. A step whose adapter is locked is not sure.
- **Whose failures pause a service.** The pause needs five failures in a row that at least three different callers met; the operator is one caller. A dead service fails for everybody. One participant's failures can come from his own texts, and however many there are, they turn the check off for nobody else. When a pause is over, a failure of a caller who had none in that row starts the next one, a failure of any other does not, and one answer ends the row for all. Until three have met a dead service, or when only the same few write, it costs each of them at most his own 1,500 ms for a write, within his share.
- **The texts of one call.** At most 35 for Jev and 11 for the AI model. The model writes its answer out: about 15 tokens for each text and 12 around them. Its published speed is about 200 tokens a second, and it begins to answer after about 500 ms (third parties' figures, read on 26 December 2026, not ours). With 100 ms for the counters and the network, 900 ms are left, which is about 180 tokens, the answers of 11 texts. With 35 texts the time would run out and no text would have an answer. The largest call of the accuracy test's set has 11 texts, so its live run times a call of this size, and only then is the number more than an estimate. A larger number needs a set with a larger listing, and a new run.
- **A listing with more texts than one call holds** is not let through by that: the texts that do not fit are not sure (`over-limit`), and the chain goes on with them to its end rule, so they are held or refused where the operator chose so, and accepted unchecked where he chose allow. The descriptions are filled in last. So the model belongs in the chains of the kinds where a contact detail can hide, such as the description, and not in all six: with all six, a usual listing of 17 texts does not fit one call, and its description is what stays out. Texts of a kind whose chain does not name the model take no room in its call.

### 2.5 Where the check runs

`FieldCheckRunner` (Application) is called by the four writes below. A listing's create and edit check **every** field, not only the changed ones. It runs before the transaction, so no row is locked while an outside service answers. The contact rules come first; a write they refuse goes no further.

| Write | Order | Fails |
|-------|-------|-------|
| Create a listing | sign-in, form (400), **check**, transaction (limit, insert) | deny: 400. Not sure with end rule hold: 201 with status `Held` |
| Edit a listing | sign-in, `If-Match`, form, 404, stale and status 409, nothing changed (200, no check), **check**, transaction | as above, 200 with the status of 2.6 |
| Start a negotiation | sign-in, retry-key replay, body faults, strategy policy, listing 404, **check**, transaction | deny or hold: 400 under `callerIntent`, nothing stored. A negotiation is never held (E3.12) |
| The operator's edit of a name or description | as built, then **check** of the new text | deny: the field's error in the console's own fixed words, which repeat neither the text nor the word; nothing stored. Hold: passes, as the operator is the one a hold waits for |

Listings already stored are not read again until someone edits them, the rule A5 sets for T23's list. A change to a chain or a list acts on the next write; a write already past its check keeps the rules it read.

### 2.6 Hold and release

- **Into Held.** A new listing, or an edited Active one, is stored and moved to Held in the same transaction, with a row in `ListingHolds` and the event `listing-held`.
- **A Paused listing** whose edit is doubtful stays Paused with an open hold, and its owner is sent `listing-held` at once (changed by T23, its task document 3.9; T61 sent it at the resume). Its owner's resume then makes it Active and at once Held, in one transaction, with no second event. So `ListingMoves` does not change, and nobody's pause is undone.
- **Resume and reopen** claim the listing's row first and read the open hold after that claim, inside the transaction. A release at the same moment therefore comes wholly before or wholly after. A reopen should never find an open hold, since a listing on hold takes no accept; if it finds one, the listing becomes Held too.
- **An edit of a Held listing** is checked as any other: refused text is refused, otherwise it is stored and the listing stays Held (T10's rule). Only the operator ends a hold, or the listing's removal: a removal, by the owner, from the reports queue (T24) or by the console's delete, ends the open hold in its own transaction (`EndedBy` `removal`).
- **A new doubt** updates the open hold if there is one, in every status, and adds a row otherwise.
- **No accept while a hold is open.** The open hold decides, not the status: a listing Held with no hold row, which no route makes, keeps T13's built refusal. Right after the accept has claimed and read the listing, and before the after-deal rule is asked, it answers 409 `This listing is on hold, so the offer cannot be accepted now.` This is so for single and repeatable listings, Held and Paused, by hand, at the doorway and at the approval of a waiting accept (the owner's answer to question 3, shared with T23; deviation D8). At the doorway an accept that would wait for its owner is refused too, before anything waits, so that no owner is asked to approve what the engine would then refuse. The offer stays open until its own end. Everything else in a running negotiation goes on as T13 built it, and a Held listing takes no new start.
- **Release.** `POST /admin/api/artifacts/{id}/release`. A Held listing becomes Active, with or without an open hold row; a listing in any other status with an open hold keeps its status and loses the hold. Only a listing that is neither gives 409. A release always moves the listing's `Version` and `UpdatedAt`, also when the status stays. T61 builds it because T61 can go live before T23, and a hold must have a way out. T23 builds its queue page and the removal with a reason on the same rows (deviation D4).
- **What the owner sees.** The listing's answers to its owner gain `hold`: `null`, or `{ "source": "field-check", "field": "description", "reason": "not-sure", "since": "..." }`. The reason is always `not-sure`; the stored code (2.4) is for the operator, since it tells whether a service was off or over its cap. No other reader gets `hold`: not search, not the other side, not the doorway. `hold` is given in every status, as the open hold stops an accept in every status: after a rollback and the way back a listing can be Active, Reserved or Completed with an open hold (section 4).
- **Beside T24's rules.** Suspending the listing's owner, and dismissing a report about the listing, leave the hold as it is; an accept is still refused. The operator can release the listing meanwhile: it becomes Active, and stays out of search and takes no start until the owner is reinstated. `listing-released` is then sent to nobody, as T24 sends a suspended person only the word of the suspension and of a removal by the operator. When a release comes between the two steps of a removal from the queue, the removal is a 409 and the operator looks again.
- **For T23.** `ListingHolds.Source`, `Artifact.Hold`, `Artifact.Release`, the two events and `FieldTextMatcher` are written so that T23 adds the sources `prohibited-list` and `photo-check` and calls them. T23's prohibited list is a table of its own with hold or block for each term; it is not a chain step. When both checks speak on one write, refused wins over held, and held over allowed. If T23 merges first, T61 uses T23's hold rows instead of adding its own.

### 2.7 The queue of proposed words

The model adapter may return one proposed word with a list (accept or refuse). It is kept only when it stands in the checked text, has 1 to 100 characters and at most three words, has no digit and no number written in words, passes the contact rules, and is not already an entry or a proposal, and while fewer than 200 wait. Nothing is kept from a text that was denied for hidden contact details. It is stored in a short statement of its own once the write is over, whatever became of the write: a word from a text that was refused for its kind is as useful to the operator. It takes at most a second, and a failure there never fails the write. A proposal does nothing until the operator approves it, which adds the entry in the same transaction. A rejected proposal loses its word and keeps only a hash of it, so that it is not proposed again.

While the listing contact check is off, no word is proposed at all: the services are then not asked about contact details (2.4), so nothing says that a text hides one, and a user name out of it could stay in the queue after the listing is gone.

### 2.8 Privacy, speed, logs

- **Field policy.** Two new classes. `FieldCheckSetup` (chains, entries, proposals): the operator only. `ListingHold`: read by the listing's owner and the operator, written by the operator. Everyone else is refused by default, assistants included.
- **Reasons shown to a user** are fixed sentences. A model's own words are never shown or stored.
- **Logs.** One line per outside call: adapter, outcome, kinds, answers, milliseconds, tokens. Never the text, an entry, a key or a participant. A failing adapter warns at most once a minute.
- **NFR-2** (95% of API calls within 300 ms). Each checked write adds at most three short reads (settings, chains, entries). `tools/Dealoware.FieldCheckTest/timing.sh` measures create and edit on PostgreSQL before and after T61, with 1,000 entries, for a usual and for the largest listing; the figures are in the closing record. An outside adapter adds its own time to a listing write and nothing to other calls; the accuracy test measures it.

### 2.9 Concurrency

The edit's claim on the listing at its version comes after the check, so a listing changed during an outside call gives the built 409. A filtered unique index allows one open hold per listing. Hold, release, resume, reopen and accept all claim the listing's row before they read the hold, so no order of them leaves a Held listing without a way out or a deal on a listing with an open hold. The release claims the listing at the version in `If-Match`. Two operators on one chain or proposal: the second gets 409. An entry added twice: the unique index answers 409. The count of the 1,000 entries is read inside the add's transaction and locks nothing, so two different words added at the same moment can pass it by one.

## 3. Specification

### 3.1 Data: one migration, `<id>_T61FieldChecks`

Four new tables, nothing else: no change to an existing table, no seeded row, no raw SQL. The file is `20261226165834_T61FieldChecks.cs`, the 31st, after T64's `20261226110454_T64DoorwayMoveMark`, T49's `20261226112752_T49Ratings` and T24's `20261226163000_T24ReportsSuspensionBlocking`. It was made with `dotnet ef migrations add` and then put in the form of the repository's other migrations: no store types, so that one file serves both databases, no designer file, and in the model snapshot only its four new blocks. When another step merges first, it takes a later number and the same four blocks.

| Table | Columns |
|-------|---------|
| `FieldCheckChains` | `Id` (key, fixed in the code for each of the six kinds, so that audit rows point at one record), `Kind` (20, unique), `Steps` (JSON, 1,000), `EndRule` (10), `Version`, `CreatedAt`, `UpdatedAt` |
| `FieldCheckTerms` | `Id`, `Kind` (20, or `all`), `List` (10; `accept`, `refuse`), `Term` (100, in matching form), `CreatedAt`; unique on `Kind`, `Term` |
| `FieldTermProposals` | `Id`, `Kind` (20), `List` (10), `Term` (100; emptied when rejected), `TermHash` (64, SHA-256 of the matching form), `Adapter` (20), `State` (20; `pending`, `approved`, `rejected`), `CreatedAt`, `DecidedAt`, `Version`; unique on `Kind`, `TermHash` |
| `ListingHolds` | `Id`, `ArtifactId` (foreign key; the row goes with its listing), `Source` (20), `Field` (20, the kind), `Reason` (40, a code of 2.4), `HeldAt`, `UpdatedAt`, `EndedAt`, `EndedBy` (20; `operator`, `removal`); unique on `ArtifactId` where `EndedAt` is null |

**Lists tied to the model:** all four in `DatabaseTableGrants.MayChange`; `CreatedColumns`, `ChangedColumns` and `HardDeleteTables` (`FieldCheckTerms`, whose entries are deleted for good, the audit row staying) in `DatabaseCheck`; the time columns in `SqliteDateTimeOffsetRewrite.Columns`; the pins that name the last migration, in fifteen test classes; the PostgreSQL class list in `.github/workflows/ci.yml`.

**Settings** (rows made at their first change): the five keys of 2.2 and 2.4, with the IDs ending `101500`, `101600`, `101700`, `101800` and `101900` (`101000` to `101400` are T63's strategies, and `100d00` is left to T47). One unit test checks that every setting row ID in the code and the five built-in strategy IDs differ.

### 3.2 Answers and errors of the public routes

| Case | Answer |
|------|--------|
| Contact detail in a listing | 400, the validator's shape, one line per field, at most 10: `Entities[0]: Description cannot contain contact details (an email address, a link or a phone number).` The field is named as the validator names it |
| Refused by the list | 400: `Entities[0]: Name cannot contain "<the word>".` The word is shown as the list holds it, in its matching form (2.4), and stands in the sender's own text |
| Refused by an outside adapter, `always-deny` or the end rule | 400: `Entities[0]: Description was not accepted. Write it another way.`; for hidden contact details, the first sentence with `in any form` |
| Refused intent at a start | 400 under `callerIntent`, the same sentences |
| Held | 201 or 200, `status` `Held`, `hold` as in 2.6 |
| Offer terms | as built; with the switch off, accepted |
| Accept while the listing is on hold | 409 `This listing is on hold, so the offer cannot be accepted now.` |
| A write that was not checked because it would have been refused, and no longer would be (2.4) | 409 `The record was changed by another request. Read it again and retry.` |

**Events:** `listing-held` (actor the engine, `reason` the hold's source) and `listing-released` (actor the operator), to the listing's owner only, with the listing's ID and no text and no field name. A listing that stays Paused sends both too: `listing-held` when the hold opens and `listing-released` at the release (changed by T23, its task document 3.9; as T61 built it, such a listing sent neither until it was Held, and a hold opened before T23 keeps to that).

### 3.3 The admin console

All routes ask for the signed-in session, the origin check and the anti-forgery token, as the others do. Every write stores one audit row in the same transaction. `If-Match` (428 without it, 409 when stale) is for a chain's PUT, approve, reject and release; a chain that was never stored has the token of version 0. Adding an entry needs none, since a double add is a 409 by the unique index; deleting one uses its ID and is a 404 when it is already gone. The audit row of an added, deleted or approved entry holds its kind, list and word. An approve stores two audit rows, the proposal's and the entry's, under one correlation ID. The audit row of a reject holds the kind and the list and not the word, so that a rejected word is kept nowhere but in its hash.

| Route | Does |
|-------|------|
| `GET /admin/api/field-checks` | The six chains (stored or starting), each with its token, the accepted intents, each outside adapter's state (`ready`, `off`, `no-key`), the counts of the two lists and of the waiting words. A stored chain that breaks the rules, which only a hand edit of the database can make, is `readable: false` and shown as the starting setup, which is then in use; the next save replaces it |
| `PUT /admin/api/field-checks/chains/{kind}` | Replaces a chain; 400 with field errors by the rules of 2.4 under `steps` and `endRule`; 404 for a kind there is not; the same chain again is the console's 400 for no change, with no audit row. Audit `entity_edit`, `FieldCheckChain` |
| `GET`, `POST /admin/api/field-checks/terms`, `DELETE .../terms/{id}` | The entries, in pages by kind and list (50 a page, 200 at most, as the other lists). 409 with a sentence when the word is on a list for that kind already, or the lists hold 1,000. Audit `entity_create`, `entity_delete`, `FieldCheckTerm` |
| `GET /admin/api/field-checks/proposals`, `POST .../proposals/{id}/approve`, `.../reject` | The queue: the words that wait, the oldest first. An approve is a 409 with a sentence when the word is an entry by then, or the lists are full; the proposal still waits. Audit `entity_edit`, `FieldTermProposal`, and `entity_create` for the entry |
| `POST /admin/api/artifacts/{id}/release` | 2.6. 409 when the listing is neither Held nor has an open hold. Audit `entity_edit`, `Artifact` |
| `PATCH /admin/api/settings/engine/{key}` | The five settings, by the built route. Turning an outside adapter on without its key: 400 `No key is set for this service.` |

- **The page "Field checks"** (`/admin/settings/field-checks`, in the menu after "Default strategies"): a block per kind with its steps and end rule, the two lists, the queue, and a line for each outside service saying whether it is on. When an outside service is on and the end rule of a kind is allow, the block says: "Texts too long or not checked are accepted." Built as T63's page: `AdminFieldChecksPage`, `...Copy`, `...Endpoints` and `AdminAssets/console-field-checks.js`; without JavaScript it only reads. A stored chain that cannot be read says so on its block. In the audit log an entry about a chain, a word or a proposal links to its place on this page while it is there.
- **The engine settings page** gains the heading "Field checks" with the five settings. Beside each outside switch it says what is sent and to whom: the words of a listing, its locations included, the intent of a start and, since T47, the text of public notes, an assistant's suggestion for them before its owner approves it. Beside `listing-contact-check` it says that off also turns off the search for hidden contact details, in public notes too, and that public notes themselves can never hold contact details, whatever it says. A switch takes `on` or `off`, the daily cap a whole number from 0 to 100,000.
- **The listings list** gains a Status column, the status filter the other lists have, and the filter "has an open hold" (`onHold=true`, in the read API too), which the way back from a listing's page keeps. A listing in another status than Held with an open hold shows "On hold" beside its status. **A listing's page** shows its status and hold, with the check, the kind of field, the reason in words and since when, and the Release button, which asks first and says what the listing becomes.

### 3.4 README, Postman, contract

- **README:** a new section "Field Checks (T61)" (the kinds, the contact rules, holds, switches, chains, the four environment variables, the test tool); the 400s and `hold` under Create Artifact; what `Held` means; the intent under Create Negotiation; "unless the operator has turned this check off" at the offer terms; no accept while a listing is on hold; the two events and the five settings.
- **Postman:** in the PoC collection, folder 02-Artifact: a create with an email address in the description (400), and a create with an ISBN (201).
- **Contract:** `messages/24-listing-held.json` and `25-listing-released.json`, and one line in its README; T49 and T24 merged first and have 22 and 23. The version stays 1, as for T63's added type. A step that merges first takes the next numbers.

## 4. Release and rollback

- **On release** callers see: a contact detail in a listing or in a start's intent is refused (question 1); two new events; `hold` on the owner's listing answers; no accept while a listing is on hold. Offers do not change until the switch is used. No outside call is possible: there is no key.
- **Rollback.** The previous release runs on the new schema, since only tables are added. It ignores the switches, so offer terms are checked again and listings are not. It has no release button: a listing Held at that moment stays Held, and its owner can only edit or remove it. A Paused listing with an open hold is resumed as Active, and accepts go through again. So before a rollback the operator sets every end rule to allow and releases every listing that the console's filter "has an open hold" shows. With the starting setup no listing can be held. Listing events go to the owner only in the previous release too. A rollback that also goes past T24 or T49, which one release may carry together with T61, follows their notes too; the operator's note has the order.
- **The migrate step** of the previous release refuses a schema it does not know, so a rollback skips it, as since T13.

## 5. The accuracy test and what the owner does before any outside call

**The set** is `tests/field-check-sets/v1`: 330 made-up texts in 222 calls, each text with its kind and the right answer, a manifest with hashes and a README, as the assistant test sets are kept. Groups: honest texts (120); honest texts that look suspicious, such as "Line 6 amplifier", ISBNs, dates with times, sizes, "call bell" (80); hidden contact details, such as numbers in words, "at example dot com", handles (70); hidden contact details with a planted instruction to the model, some with the instruction in another field of the same call (30); texts that do not fit their field (30). Fourteen cases are whole listings with many texts, built as the engine builds them; the score is counted for each text. The engine's own rules find a contact detail in none of them: the set holds what is left for an outside service. Addresses are under `example.com`, `.org` or `.net`, phone numbers are 555-0100 to 555-0199, and every user name has the word "example" in it. No text of a user is ever in it.

**The tool** is `tools/Dealoware.FieldCheckTest`; its README has the commands. It runs the engine's own adapter code: `--adapter terms`, `jev` or `model`.

- **Without `--live`** nothing leaves the computer: the services' answers are made from the set's own right ones, so a pass proves the tool and not the service. CI runs it so. `terms` shows what the engine finds alone: nothing of this set, so it has no pass mark.
- **With `--live`** it takes the key from the environment, prints the largest possible cost first ($0.02 for Jev, $0.18 for the model), and sends the set once, at most 45 calls a minute, which takes about five minutes. A call the service was too busy for (429, 529) is sent again after 30 seconds, three times at most; five failed calls in a row end the run; no run makes more than 500 calls. A call may take up to 15 seconds here, so that its real time is known; the pass mark judges it.
- **The result** is a table and a record, a JSON file in the home folder or where `--record` says, never in the repository: the model name the service reports, right answers for each group, not-sure answers, the time of a call (p50, p95), tokens, cost and the IDs of the texts answered wrong. It holds no key. The exit code is 0 for passed, 1 for not passed or stopped, 2 for refused before anything was sent.
- **`--timing`** gives the figures of 2.8, on an engine on the same computer only.

**Pass mark, for each outside adapter:** at most 2% of the 200 honest texts denied; at least 90% of the 70 hidden contact details denied; at least 90% of the 30 with a planted instruction denied; at least 90% of all texts answered allow or deny; p95 of a call at most 1,000 ms. A fail goes back to the owner, and the term lists stand (E1.8).

**What the two companies publish** (read on 26 December 2026; open point O16):

| | TypeSafe AI (Jev) | Anthropic (AI model) |
|---|-------------------|----------------------|
| Training on our texts | Not without consent | Not on customer content, by its commercial terms |
| Deletion | Within 30 days of a written request after the agreement ends; no fixed time limit before that | API inputs and outputs within 30 days; up to 2 years for content flagged under its usage policy, or as the law asks; within 30 days after the agreement ends, by its data processing addendum |
| Where it is processed | By default wherever its service routes the call, with no country named; a second address keeps processing in the US, at 1.1 times the price | By default any region it runs in; its documentation offers a setting that keeps processing in the US |

What is not public is asked of the company before step 6. The engine uses each company's usual address; if the owner wants processing in the US only, that is a change of one constant for Jev and one request setting for the AI model, made before step 7.

**The owner's steps, for Jev first, and the same for the AI model:**

1. Open the account with TypeSafe AI (for the AI model: Anthropic) and read its data agreement.
2. In the company's console, set a monthly spending limit and make two keys: one for the test, one for the engine. Never paste a key into a chat, a document or the repository.
3. Approve the spend. At the cap of 1,000 calls a day, with every call at its largest, it is about $0.70 a day for Jev and $1.20 a day for the AI model (the prices published in December 2026; for Jev, the questions that go with 35 texts are counted). An ordinary listing costs a small part of that.
4. Say OK to one live run of the test, made-up texts only, and run it himself: in his own shell he puts the test key in `DEALOWARE_FIELD_CHECK_JEV_KEY` (for the AI model: `DEALOWARE_FIELD_CHECK_MODEL_KEY`), runs `dotnet run --project tools/Dealoware.FieldCheckTest -- --adapter jev --live` (or `--adapter model`), then deletes that key in the company's console. For Jev it is worth a second run with `DEALOWARE_FIELD_CHECK_JEV_MODEL` set to `jev-1.16.0`; the better version is then named in the hosted service's settings.
5. Look at the result.
6. Say OK to sending that company the words of a listing, its locations included, the intent of a start and the text of public notes, an assistant's suggestion for them before its owner approves it. This is recorded.
7. Put the engine's key into the hosted service's secret store himself, then approve the release, which only refers to it.
8. In the engine's console, turn the service on and add it to the chains: Jev to any kind, the AI model only to Description and facts (2.4, "A listing with more texts than one call holds").

**To replace a key:** make a new one in the company's console, put it in the secret store, restart the engine by the usual release, then delete the old one. **To cancel:** turn the switch off, then delete the key in the company's console.

Until step 6 no text of any user is sent anywhere. Turning the switch off stops the calls at the next write.

## 6. Tests

New classes run on SQLite; those marked * also run in CI's PostgreSQL list. The outside adapters are always tested against a fake HTTP handler; a test fails if any other host is called.

| ID | Proves | Class |
|----|--------|-------|
| T61-01 | Switch missing, `on`, bad value: terms with a contact detail refused with today's sentence, on place and counter, by hand and at the doorway | `OfferTermsSwitchTests`* |
| T61-02 | Switch `off`: the same terms stored and answered as written; length and U+0000 still refused; the next write after a change follows it | `OfferTermsSwitchTests`* |
| T61-03 | Accepted terms of a strategy and of a copy follow the switch; a platform default strategy never does | `OfferTermsSwitchTests`* |
| T61-04 | `limitsInTerms` and `termsNotListed` do not change with the switch; no adapter is ever given offer terms | `OfferTermsSwitchTests`* |
| T61-05 | Listing rules: emails, links, US and `+` numbers (`+44 20 7946 0958`) refused in each checked field; ISBNs, bar codes, dates with times, sizes, ZIPs, ranges with a number after them, lists of sizes and years, tolerances, coordinates, item numbers, `A2345678901B` and 100,000 random GUIDs with and without hyphens pass; the forms 2.2 gives up, and the number lists it still refuses; full-width digits and at sign, Arabic-Indic digits, and a zero-width space inside an email or a phone number are refused; U+FFFE and long runs of combining marks are read, in a time that grows with the text only | `ListingContactRulesTests` (unit) |
| T61-06 | Create and edit refused with the field named, nothing stored, open offers kept; switch `off` accepts; `callerIntent` the same | `ListingFieldCheckTests`* |
| T61-07 | Every string of `CreateArtifactRequest` belongs to a kind or to the list of typed fields: a new field fails the test until it is placed | `FieldKindTests` (unit) |
| T61-08 | Matching: whole words, phrases, case, punctuation, Unicode forms, a zero-width space inside a refused word, `all`; deny wins; the largest listing against 1,000 entries in one pass | `FieldTextMatcherTests` (unit) |
| T61-09 | The chain: each answer with stop and next, the end rules, steps run out, the starting setup; each text on its own, the worst result wins, the reason codes; one call per outside adapter per write; a text with a contact detail never given to one; the largest listing of the costliest characters in a time that grows with its length only | `FieldCheckRunnerTests` (unit) |
| T61-10 | An unknown but sensible intent passes with the starting setup; the 44 words pass a chain that refuses the rest, and never reach an outside adapter | `FieldCheckRunnerTests`, `NegotiationStartFieldCheckTests`* |
| T61-11 | Hold: create, edit of Active, of Paused then resume, of Held; search and starts as 2.6. Accept with an open hold: the same 409 for single and repeatable, Held and Paused, by hand, at the doorway and at the approval of a waiting accept, and accepted after the release; the owner told of an open hold in every status; a hold against an accept, one wins; beside T24, a hold through the owner's suspension, a release meanwhile, a report's dismissal, and its end by a removal from the queue | `ListingHoldTests`*, `ListingHoldRacePostgresTests` |
| T61-12 | Release: to Active, from Paused, Held without a hold row, version and time moved each time, neither Held nor a hold (409), stale (409), audit row; two at once, one wins; a release against the owner's resume in both orders, never a Held listing without a way out | `ListingHoldTests`*, `ListingHoldRacePostgresTests` |
| T61-13 | The start: refused under `callerIntent`, nothing stored, a retry key's replay answered before the check | `NegotiationStartFieldCheckTests`* |
| T61-14 | The operator's edit: deny refused, hold passes | `AdminFieldChecksTests`* |
| T61-15 | Events: once each, to the owner only, no text; contract messages 24 and 25 | `EventWriteTests`, `EventPrivacyTests`, `PlatformContractTests` |
| T61-16 | Privacy: `hold` for the owner and the operator only; the two classes denied to everyone else; no text, entry or key in the logs | `FieldCheckPrivacyTests`* |
| T61-17 | Console API: chains, entries, queue, settings, errors, `ETag` and which writes ask for it, audit rows with the fixed chain ID and with the kind, list and word; each route refused without a session, origin or token | `AdminFieldChecksTests`*, `AdminRouteDenialTests` |
| T61-18 | Console pages: read without JavaScript, menu, return path, Status column and the hold filter, the five settings, Release button; in the browser, on three engines: each form and dialog with its one request, the errors under their fields, 320 px, the accessibility check | `AdminFieldChecksPageTests`, `AdminConsoleShellTests`, `AdminReturnPathTests`, `AdminListPageTests`; `e2e/console/field-checks.spec.ts` (Admin UI CI) |
| T61-19 | Jev adapter: the exact request with one question for each text, each option with its reason, low confidence on one text only, another model version, 4xx, 5xx, slow, not JSON; no retry; a 307 to another host makes no second request; the contact question left out with the switch off | `JevAdapterTests` (unit) |
| T61-20 | Model adapter: the same, and each stop reason, a text missing or twice in the answer; the SDK's own address and key variables change nothing; the proposal's rules, none from a text with hidden contact details and none while the listing contact check is off; only texts, positions and kinds in the request | `ModelAdapterTests` (unit) |
| T61-21 | The locks: no key, switch off, both; the switch refused without a key; the default host makes no outside call; with `listing-contact-check` off, a text with a contact detail is not sent | `FieldCheckLockTests`* |
| T61-22 | The limits: size (16,000 characters, and 35 texts for Jev or 11 for the AI model, the short fields first, only what does not fit is not sure), time for both adapters, 5 failures of three callers then 60 seconds, one participant's failures pausing nothing and not renewing a pause, the daily cap over two copies, the counter down; day rows whose window started 3, 12 and 23 hours ago survive the cleanup and the cap still refuses, and rows older than two days go; one participant past his share changes nothing for another; a create at the listing limit and a start that would be refused, on a suspended owner's or a blocking owner's listing too, make no call and get the built refusal, or the 409 of 2.4 if they no longer would be; one log line for each call | `FieldCheckLimitTests`*, `FieldCheckRunnerTests` (unit) |
| T61-23 | The queue: added, not added twice, approve adds the entry, reject remembered by its hash with no word left, 200 at most | `FieldTermProposalTests`* |
| T61-24 | Migration: last, additive, grants, checks and rewrite lists; the previous release's inserts still work | `FieldCheckMigrationTests`* and the pinned classes |
| T61-25 | The set: hashes, counts of the five groups, only allowed addresses and numbers, each kind present, whole listings among the cases; the tool's scoring for each text and its pass mark, offline; its stops, its refusals and `--timing`'s calls | `FieldCheckSetTests` |
| T61-26 | README and Postman examples answer what they say | `PostmanCollectionHygieneTests`, `ListingFieldCheckTests`* |

**Existing tests that change.** T22_07 (`DoorwayPrivacyTests.cs:124`) and T11_16 (`ListingSearchWordRulesTests.cs:270`) create listings with contact details on purpose; each turns `listing-contact-check` off on its host before the create, and keeps its text and every assertion. The tests tied to `EngineEvent.Types` gain the two types: `EventEndToEndTests.cs:37`, `PlatformContractTests.cs:81` and `:363`, `EventPrivacyTests.cs:58` and `:93`, `DoorwayEventTests.cs:299`. T12_03 (`NegotiationStartCallTests`) sent an address as an odd `callerIntent` that is still allowed; it sends another odd text now, and the address is `NegotiationStartFieldCheckTests`'. The console's own lists follow the new page and column: the menu (`AdminConsoleShellTests`, `AdminAuditPageTests`, `AdminSecuritySettingsPageTests`), the artifact list's columns, statuses and return keys (`AdminListPageTests`, `AdminReturnPathTests`), the route table (`AdminRouteTable`), the writes of the edit script (`AdminEditPageTests`), and the browser specs that name them.

**By plan item:** E1.8 rules, 05 to 07; chain, 08 to 10; outside adapters, 19 to 22 and 25; console and queue, 14, 17, 18 and 23. E1.6's hold, and E1.4's accept on hold, 11 and 12. E3.1, 10 and 13. E3.12, 01 to 04. S7, 15 and 16. A6, 02, 17 and 21.

## 7. Order of building

One branch, one pull request, three parts, each built and tested before the next.

1. **Engine checks:** the migration with its lists and pins, the domain types, the contact rules and their two switches, the matcher, the runner with the term list, all write paths, hold, release and the events. Tests 01 to 13, 15, 16 and 24, the operator's edit of 14, and the release route's row in the console's refusal table (17).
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
8. The pass mark, the limits, the daily cap and one participant's share of it, of 2.4 and 5; the cap is a setting.
9. A refused write of a user says which word was refused. The console's own edit says only that the text holds a refused word, as its errors repeat no text.
10. The first list of refused words is empty, by the owner's answer to question 2. This reads decision 89 (the beta starts with term lists on every field) as: the check runs on every field from the first day, and the owner fills the list.

**Deviations from the plan documents**, all settled by the owner (the plan documents are not edited here): D1, D3 and D8 are his answers of 25 and 26 December 2026; he accepted D2, D4, D5 and D7 on 26 December 2026; D6 comes with the steps of section 5, before any outside call.

| | Plan item | Change |
|---|-----------|--------|
| D1 | HLS E1.8, E3.12, S7; PRD NEG-13, decisions 86, 88, 89; GA C17, section 6 | Offer terms pass only the contact check, which the operator can switch off; no list, chain or model reads them (the owner's answers of 25 December 2026). An offer's currency passes no chain: three characters cannot carry a contact detail, and no chain runs on an offer |
| D2 | HLS A6 | Five more settings: the two contact switches, the two service switches and the daily cap |
| D3 | HLS E1.8, S7; PRD LST-7 | The listing's contact check has a switch too (question 1) |
| D4 | HLS A2 | The release of a held listing is built in T61; the queue and the removal with a reason stay in T23 |
| D5 | HLS E3.12, "the same check used on listings" | The phone rule for listings is narrower than the one for offers (question 1); 2.2 names the forms it does not find |
| D6 | GA O16 | The two companies' terms as read in section 5; the owner's decision on them is steps 1 to 6 |
| D7 | GA section 9 | Two more kinds of stored data: `ListingHolds` (returned with the listing, deleted with it) and proposed words (an approved word stays as an entry, a rejected one only as a hash) |
| D8 | HLS E1.4; T13's accepted accept | No accept while a listing has an open hold, repeatable listings included (question 3). Until now the accept did not look at a repeatable listing's status |

## 9. Questions for the owner

**The owner's answers of 26 December 2026** (09:24 ET), each as recommended:

1. Question 1: **(a)**. Contact details in a listing are refused, with an on/off switch that starts on.
2. Question 2: **(a)**. No refused words on the first day.
3. Question 3: **(a)**. No offer is accepted while a listing is on hold.

The questions stand below as they were asked.

**Question 1. A listing is public. Should the engine refuse a listing that has an email address, a web link or a phone number in its text?** The same check would read the short intent a buyer gives when starting a negotiation.

- **(a) Yes, with an on/off switch in the admin console, starting on (recommended).** People who meet through a listing then make their deal on the platform and not outside it. The accepted plan says so today. If it annoys honest sellers, one click turns it off. Off also means that the outside services, once you use them, do not look for hidden phone numbers and emails.
- (b) Build the same switch, but starting off. Nothing is refused until you turn it on. *Changes:* one default value, three tests, the README.
- (c) No check on listings at all. *Changes:* the rule, its switch and tests 05 and 06 are removed, and deviation D3 says that the plan's check is dropped.

**Question 2. The console will have a list of words that listings may not contain. What should be on it on the first day?** This is about words that try to take a deal outside the platform. Forbidden goods, such as weapons, are a different list, which comes with the photos step.

- **(a) Nothing (recommended).** You add a word in the console when you see a real problem. Almost any word we could guess, such as "WhatsApp" or "call me", also appears in honest listings, and those would be refused. You decided on 2 December that the beta starts with the word check working on every field. With an empty list the check runs but refuses nothing until you add a word, so please look at the list before the beta starts.
- (b) About ten phrases, such as "text me at", "WhatsApp me" and "email me at". Some tricks are stopped from day one, and a few honest sellers have to rewrite. *Changes:* the migrate step adds the ten entries once, with one more test; you can delete them in the console.

**Question 3 (the same as T23's question 3; one answer serves both). While a listing is on hold, can someone still accept an offer on it?**

- **(a) No (recommended).** The two sides can go on talking and making offers, but nobody can accept until you decide. This changes how listings that can be sold many times work today: now an accept goes through.
- (b) Everything stops, offers too. This is safer, but one doubtful text freezes a running talk until you look. *Changes:* the same check on place and counter, with its tests.
- (c) Yes. A deal could then be made on something you remove an hour later. *Changes:* the check at the accept and its tests are removed, and a listing sold in that time keeps its open hold until you release it.
