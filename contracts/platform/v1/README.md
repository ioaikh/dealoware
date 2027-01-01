# The Platform contract, version 1

Fixed examples of what passes between the engine and the Platform, so that both sides can be checked against the same bytes. It describes the engine's public API only: the signed calls of the README's "The Platform, Bots and Passes (T20)", "Ratings and Feedback After a Deal (T49)", "The Assistant Doorway and Waiting Accepts (T22)", "Knowledge Files (T47)", "Artifact API" (the reads of T28) and "Photos of a Listing (T23)", and the event messages of its "Events and Callback Addresses (T17)". The engine's side is checked by `PlatformContractTests` (in `tests/Dealoware.Api.Tests`), which CI runs on SQLite and on PostgreSQL. The note is [docs/specs/2026-12-23__spec__spec__t25e-platform-contract-note.md](../../../docs/specs/2026-12-23__spec__spec__t25e-platform-contract-note.md).

Every file here is LF, UTF-8, with no byte order mark (`.gitattributes`), as the bytes are compared.

## Files

| File | What it holds |
|------|---------------|
| `contract.json` | `contract`, `version` and `maxMessageBytes`, the largest event message body either side must take |
| `test-keys.json` | The published test-only keys the examples are made with: the Platform key (`keyId`, `secret` in base64url, and `setting` as `DEALOWARE_PLATFORM_KEYS` takes it) and the event key (`keyId`, `privateJwk`, and `keySet`, what `GET /events/keys` answers for it) |
| `requests/NN-name.json` | One signed call each: `method`, `target` (path and query, exactly as sent), `body` (the exact text; its UTF-8 bytes are what is hashed), `authorization` and `idempotencyKey` (`null` when not sent), from `31` to `33` also `signatureVersion` (2; a file without it is of version 1), `contentType` and `ifMatch` (the header's exact value, `null` when not sent), `keyId`, `time` (unix seconds), `nonce`; and what they must give: `bodySha256` (base64url), `signedText` and `header`, the `Dealoware-Platform` value; and `expectedStatus`, the engine's answer to the call when the participants, bots, negotiation, offer, waiting accept and pass it names exist |
| `messages/NN-type.json` | One message of each event `type`: `headers` (`Dealoware-Message-Id`, `Dealoware-Key-Id`, `Dealoware-Signature`) and `body`, the exact text sent |

## How each is checked

- **Signed calls.** HMAC-SHA256 is deterministic, so the `signedText` and the `header` are compared byte for byte. The engine's verifier takes each call with its clock at `time`, and refuses it with any one part changed (method, target, body, `Authorization`, `Idempotency-Key`, time, nonce, signature, key ID; in version 2 also `Content-Type`, `If-Match` and the version). A version 1 call with an `If-Match` is refused.
- **The engine's routes and bodies.** Each call is also sent through the engine's whole pipeline: its method, target, body and headers as the file holds them, with only the fixed IDs, subs, Platform references, session and pass replaced by those of things made for real in the test, and signed again with the test's own key. The engine answers `expectedStatus` and takes what the call says: each body member comes back in the answer with the same value, or is found where the engine keeps it; the read lists what its query asks for; the search finds the listing its query and filters name; the doorway's tool list names its fifteen tools, and a doorway call's tool and parameters come back in its answer (the accept waiting, with the waiting accept's ID; the start on a listing that has one already, 409 with that negotiation's ID); the waiting accepts' list and read give the waiting accept, its approval makes the deal and its rejection does not, each decided by the pass; and each query parameter (`limit`, `status`, `q`, `category`, `state`), sent again with a value that must change the answer (a limit out of range, another status, words, a category or a state the listing does not have), changes it. Every `/platform` route of the engine has an example, and every example's method and path is a route of the engine. So a route, a body member or a query parameter renamed on the engine's side fails the engine's own build.
- **Version 2 of the signature (T28).** `31` to `33` are signed with it: the header starts with `v=2`, and the signed text starts with `v2` and has two more values at its end, `Content-Type` and `If-Match`, each exactly as sent and empty when there is none (so a call with neither ends in empty lines). `01` to `30` stay version 1, byte for byte, `34` to `40` are version 1 too, and the engine takes both. An engine from before T28 refuses version 2.
- **Reads for a website (T28).** `31` is one listing of somebody else, `32` the user's own listings in short, and `33` the owner's edit with the version the user read as `ifMatch`; the test puts its own listing's version there. The answers are in the README's "Artifact API".
- **The contact email of a negotiation (T28).** `34` sets the address the seller gives after a deal in one negotiation, and `02` the one its next negotiations start with. After a deal every read, the accept's answer and the signed deal give the address of the negotiation. The answers are in the engine's README, "The contact email of a negotiation (T28)".
- **Messages.** The engine's message writer gives each `body` byte for byte from the same event. ES256 signatures are not deterministic, so a signature is never compared: it is verified over the exact body bytes with the published public key (`keySet`), and so is the deal's own `dealSignature` over the `deal` text. A body with one byte changed fails its signature and is no longer the writer's. Each message is also one the engine really sends: the test makes every event type through real moves (an owner's material edit, removal, complete and reopen among them), and the example's `by`, `reason` and members are those of the message the delivery builds for the example's recipient.
- **The deal.** `08-deal.json` carries a real signed deal, made by a real accept in the test, with its IDs and times set to the example's. Its contact emails are `seller@example.com` and `buyer@example.com`.
- **Placeholders.** The examples' IDs, subs, references (`acct-1001`, `bot-2001`), session, passes (`Bearer example-pass-not-a-real-token`, the buyer's, and `Bearer example-seller-pass-not-a-real-token`, the seller's) and assistant key (`ApiKey example-assistant-key-not-a-real-key`) are fixed values. The pass and the key are placeholders: a real pass is a token the engine issues, a real key is the one `POST /platform/participants/{sub}/bots` gives an `assistant` bot, and the signature covers whatever `Authorization` value is sent.
- **The doorway (T22).** `12` to `14` are the assistant doorway's calls with an `assistant` bot's key: its tool list, a read and an accept that waits for the owner. The engine takes an assistant key's call unsigned as well; when the Platform signs it, the signature is checked as on any call. `15` to `18` are the waiting accepts' four routes with a pass (the website's approvals page): the list, one waiting accept, the approval (with T16's request key) and the rejection. The new events (`doorway-stopped`, `approval-needed`, `approval-answered`) are among the messages, one of each type. `35` to `38` are the start, the list and the contact of a deal: see [The start and the list at the doorway](#the-start-and-the-list-at-the-doorway-t67).
- **Default strategies (T63).** `21-parameters-needed.json` is the event that asks a person for what a default strategy copy left not set (its prices, or its end time), made for that person's side at a start, a detach or the engine's fill: to that side's owner only, never to the other party, with `reason` `platform-default` or `own-default`, the negotiation's ID and no value or parameter name. What is missing is read from the person's `GET /negotiations/{id}/strategy` (`guardrails.notSet`).
- **The assistant's mark (T64).** What an assistant does at the doorway (`negotiation-started` since T67, and the moves `offer-placed`, `offer-countered`, `offer-accepted`, `offer-declined`, `offer-withdrawn`, and `negotiation-closed` with `reason` `party`) carries one more member, `botId`, right after `by`, on the copy to the person whose assistant made it and on no other: always beside `by` `you`, and always the recipient's own bot, by the ID the bot's create answered. `03-offer-countered.json` is such a copy: the buyer's assistant countered, and the message goes to the buyer; its `botId` is the bot whose key is the example assistant key of `12` to `14`, not the seller's bot of `03` to `05`. The seller's copy of that counter has `by` `other-party` and no `botId`, with nothing that shows an assistant made it, as `02`, `04`, `05` and `07` show the other side's copy of any move. `01-negotiation-started.json` is such a copy too: the buyer's assistant started the negotiation, and the message goes to the buyer. The seller's copy of that start has `recipient` the seller, `by` `other-party` and no `botId`, as of any start. Since T30 `approval-needed` has it too, on its one copy: the assistant bot that asked, as in `19-approval-needed.json`, the same as the `botId` of the waiting accept (`GET /waiting-accepts`, the one with the message's `offerId`). On these eight, no `botId` beside `by` `you` means the person moved by hand, or through a `full` bot (the next point), or that it is not known (recorded before the member's step, or recorded or sent by a release without it); on `approval-needed` it is always the last, because only an assistant asks. No other type ever has the member, whoever made the move: the events that follow from one (`offer-cancelled`, `negotiation-paused`, `listing-reserved`, `deal`) do not repeat it, so read the move's own event. `formatVersion` stays `1`: a member may be added under the same version, so a receiver skips a member it does not know.
- **The full bot's mark (T30).** What a person's `full` bot does, with its key or a token made from it, carries `fullBotId`, right after `by`, on the copy to that person and on no other: always beside `by` `you`, always the recipient's own bot, and never together with `botId`. It is on `negotiation-started`, the six moves, `listing-completed`, `listing-reopened`, `listing-removed`, `approval-answered` and `deal-feedback`, and on no other type. `20-approval-answered.json` is such a copy: the buyer's full bot rejected the waiting accept. An approval by a full bot has it on `approval-answered` and on the `offer-accepted` it makes. The other party's copy has `by` `other-party` and is, byte for byte, the copy of the same act by hand. On these types, `by` `you` with neither `fullBotId` nor `botId` means the person did it by hand, or that it is not known (recorded before T30, or recorded or sent by a release without it). The events that follow, and what the engine or the operator does, never have it. `formatVersion` stays `1`.
- **Ratings and feedback (T49).** `19` to `21` set the rating of a participant, a bot and a listing, each a full replacement; `22` reads the user's own standing and `23` gives the user's feedback on a deal, both with a pass; `22-deal-feedback.json` is the event that tells the Platform of a feedback, for the giver only.
  - **The reasons, a rule for the sender.** The person a rating is about reads its reasons. The engine refuses contact details in them (an email address, a link, a run of ten or more digits) and otherwise stores them as sent. So the sender keeps the rest: a reason never names another person, a listing or a deal, and never lets the reader work out one single answer.
  - **Bots and their participant.** A bot's level is never above its participant's: such a set is 409 and changes nothing, and a participant with no rating stands at `new`. Setting a participant's level lower also lowers every bot of it that stands above that level, to that level, in the same transaction; the bots' scores and reasons stay. Setting it higher moves no bot, so the Platform then sets its bots again. A listing's rating is not held to its participant's.
  - **A repeat.** Setting exactly the stored rating again answers 200 with `repeat` true and changes nothing, so a call whose answer was lost can be sent again (with a new nonce).
  - **The event, a rule for the receiver.** `by` is always `you`, and `wentThrough` and `thumb` are the giver's own answers. Ignore a `deal-feedback` whose `by` is not `you`, or that lacks `wentThrough` or `thumb`: an engine release older than T49, running beside or after it, can send one to both parties without the answers. The `deal` message of the same `negotiationId` names both parties.
- **Suspension (T24).** `23-participant-suspended.json` tells the Platform that the operator suspended a person: to that person only, `by` `operator`, naming nothing else and holding no reason. It is sent although the person is suspended, and so is a `listing-removed` by the operator; every other message to them is dropped until the suspension is lifted, and lifting it sends no message. The operator's reason is in two answers. `POST /platform/passes` for a suspended person stays 409 with the same `error`, `The participant is not active.`, and gains `reason`. A call with a pass the person already has is 401 with `{"error":"This account is suspended.","reason":"..."}`. `reason` is left out when none is stored. **It is for that signed-in person only:** show it to them, as text and never as markup, and never log it, store it or pass it on.
- **Reports and blocks (T24).** `24-pass-report.json` is a user reporting a listing with a pass; `participantId` in place of `listingId` reports a person. It is 201 with the report's `id`, `status` and `createdAt`; 200 with the same body while that person's earlier report of the same target is open; 409 with `error` when they have 100 open reports. `25-pass-block.json` is a user blocking a person: 201 with `participantId` and `createdAt`, 200 when already blocked, 409 with `error` at 1,000 blocks. `GET /blocks` lists the user's own blocks and `DELETE /blocks/{participantId}` lifts one (204, also when there was none). A blocked person's start about a listing of the user's is refused with the words of a paused listing. No answer and no message tells the reported or the blocked person, and none says who reported: do not tell them either. An assistant key is 403 at all four routes. When the operator removes a listing from a report, its owner's `GET /artifacts/{id}` stays 404 and has the body `{"error":"This listing was removed by the operator.","reason":"..."}`; the rule above for a suspension's reason holds for this one too.
- **Listings on hold (T61).** `24-listing-held.json` tells a listing's owner that a check was not sure about the listing, so it waits for the platform's operator; `25-listing-released.json` that the operator released it. Both go to the owner only, with the listing's ID and no text: `listing-held` has as `reason` the check that held it: `field-check` or `prohibited-list` (T23: a listed word in its text). What the checks are in doubt about is read from the owner's `GET /artifacts/{id}` (`hold`). **Both can come while the listing stays `Paused` (T23):** a paused listing that a check holds stays paused, `listing-held` is sent when the hold opens and not again at the owner's resume, which makes the listing `Held`. So `listing-released` does not always mean "Active again": read the listing's `status`.
- **Knowledge (T47).** `26-pass-knowledge-rewrite.json` is a user rewriting one of their own knowledge files with a pass, as the website does: `version` is the version the user read (`0` for a file never written), the answer is the file one version on, and 409 with `version` says that it changed in the meantime and nothing was written. `26-knowledge-waiting.json` is the event that tells an owner that a suggestion of their own assistant waits: to that owner only, `by` `you`, naming no negotiation, no file and no text. It is sent at most once in a UTC day for each person, however much waits, so it is a call to look, not a list: what waits is read from `GET /knowledge/suggestions` with a pass, and decided there. An assistant key is 403 at every route of the knowledge files.
- **Photos (T23).** `27` to `30` are the photos of a listing with its owner's pass: a place for one, "the file is there", the list and the delete. Between `27` and `28` the browser sends the file straight to the photo store, with the form `27` answers; the engine and the Platform never carry it, and the form's fields are never logged. `27` is 409 with `error` when the listing has 10 photos, 429 with `error` `photo_limit` and `Retry-After` when the person has asked for as many places in 24 hours as the engine allows, and 503 when no address can be signed now or the engine has no photo store. `28` does the work in the call, a few seconds, at most 45, and goes on when the caller hangs up, so the Platform waits 50 seconds for it and sends it again after a 429 (`photo_busy`, with `Retry-After`), a 503 or no answer. After a lost answer the repeat is 200 with the photo when it is shown, and may be 404: the photo was refused or deleted, so ask for a new place with `27`. Both `27` and `28` are 409 with `error` when the listing's status takes no new photo (`Reserved`, `Completed`), except that `28` still answers 200 for a photo that is already shown. A picture's address works for about 10 minutes, until `expiresAt`: read the list again for a new one, and never store one. The owner's own answers (`GET /artifacts` and `/artifacts/{id}`) carry the same list as `photos`, or `null` when no address could be signed now: that is not a listing without photos, whose list is empty, so read it again. A search result carries `cover`, the small picture's address, and `photoCount`; `cover` is `null` when there is no photo, and with `photoCount` above 0 when no address could be signed now. Nothing looks at what a photo shows; a user reports the listing (`24`). An assistant key is 403 at all four.

## The start and the list at the doorway (T67)

What `35` to `40` answer. Two more tools at `POST /assistant/invoke`, one more member of `get_negotiation`, and a few more fields in answers that exist. Everything is added: an answer without them is as it was, and a caller skips a field it does not know. All of it is with an `assistant` bot's key; `POST /negotiations` stays 403 for one.

A field of `toolResult.allowedFields` is `{ "name", "fieldClass", "value" }`. The fields come in the order shown; the ones marked *when there is one* are left out otherwise.

### `start_negotiation`

`toolParameters`: `artifactId` (the listing) and `callerIntent` (the person's own intent, such as `buy`; 1 to 50 characters). Both required, nothing else: any other member (`strategyId`, `strategyParameters`, `saveAsMyDefaults`, `goal`, `startsAt`, `endsAt`, a party) is 400 under its own name. Send an `Idempotency-Key`: the same key with the same call answers the first answer again and starts nothing.

200, the example `35`:

<!-- T67: start -->
```json
{
  "success": true,
  "outcome": "done",
  "reason": null,
  "errorCode": null,
  "errorMessage": null,
  "responseText": "Negotiation started.",
  "toolResult": {
    "toolName": "start_negotiation",
    "success": true,
    "errorMessage": null,
    "allowedFields": [
      { "name": "negotiationId", "fieldClass": "OfferNegotiationId", "value": "5b0c5c4e-6a52-4c1e-9d0a-0d5f3a9b7c11" },
      { "name": "status", "fieldClass": "NegotiationStatus", "value": "Open" },
      { "name": "startsAt", "fieldClass": "EntityCreatedAt", "value": null },
      { "name": "endsAt", "fieldClass": "NegotiationEndsAt", "value": null },
      { "name": "listingId", "fieldClass": "NegotiationArtifactId", "value": "8f3f1f5e-3c1d-4b7a-8a39-2f6f0c1d2e33" },
      { "name": "yourSide", "fieldClass": "DoorwayFacts", "value": "buyer" },
      { "name": "yourIntent", "fieldClass": "ArtifactDescription", "value": "buy" },
      { "name": "offersMore", "fieldClass": "DoorwayFacts", "value": false },
      { "name": "assistantStopped", "fieldClass": "DoorwayFacts", "value": false },
      { "name": "finalMoveLeft", "fieldClass": "DoorwayFacts", "value": false },
      { "name": "guardrails.notSet.0", "fieldClass": "StrategyGuardrails", "value": "lowestValue" },
      { "name": "guardrails.notSet.1", "fieldClass": "StrategyGuardrails", "value": "highestValue" }
    ],
    "strippedFieldCount": 0
  },
  "strategyUsed": null
}
```

`guardrails.notSet.N` names what the person must give before the assistant can place or counter an offer: `endTime`, `lowestValue`, `highestValue`, in that order; none when nothing is missing. The person gives it with `40`, or gives the negotiation another strategy. A start takes no strategy: the person's own default is copied, or the platform's.

Refusals, each the doorway's refusal shape with `outcome` `refused`, `reason` null and `errorCode` `MOVE_REFUSED`, unless the table says otherwise:

| Status | `errorMessage` | When |
|--------|----------------|------|
| 400 | (`{"errors": {"toolParameters.NAME": [...]}}`, the validation shape) | A member that is missing, of the wrong kind or not taken |
| 400 | The words of `POST /negotiations` for `callerIntent` | An empty or too long intent, one that does not fit the listing's, or one the field check refuses |
| 403 | `A verified contact email is needed to start a negotiation.` | The person has no checked contact email |
| 404 | (no body) | No such listing |
| 409 | `You already have an open negotiation on this listing.` | With `negotiationId`, that negotiation: the example `36` below |
| 409 | `You cannot start a negotiation on your own listing.` | |
| 409 | `This listing is not taking new negotiations.` | Paused, held, reserved or completed, or its owner takes none from this person: never said which |
| 409 | `This Idempotency-Key was already used for another request. Send a new key for a new request.` | |
| 409 | `This request is already in progress.` | The same key, at the same moment |
| 409 | `The record was changed by another request. Read it again and retry.` | Another write came first. Nothing was stored; safe to repeat with the same key |
| 429 | `You have reached the number of negotiations you may start in 24 hours. Retry after the number of seconds in the Retry-After header.` | With `Retry-After`. The only 429 whose `errorCode` is `MOVE_REFUSED`: a day's limit of the assistant has `REFUSED` and a `reason` |
| 503 | (`{"error": "Try again shortly."}`, not the refusal shape) | The engine could not take the call just now. With `Retry-After`; safe to repeat with the same key |

`negotiationId` is one more member at the end of the body, left out of the other refusals of a start:

<!-- T67: start-existing -->
```json
{
  "success": false,
  "outcome": "refused",
  "reason": null,
  "errorCode": "MOVE_REFUSED",
  "errorMessage": "You already have an open negotiation on this listing.",
  "responseText": null,
  "toolResult": null,
  "strategyUsed": null,
  "negotiationId": "2f1f7a52-90f1-4a5e-8a54-6c1e4d2b9f05"
}
```

### `list_negotiations`

`toolParameters`, each optional: `status` (one of the negotiation statuses, as in `GET /negotiations`), `limit` (1 to 50, 50 when left out) and `cursor` (the `nextCursor` of the page before). Both sides' negotiations of the person, the newest start first. 200, the example `37`, with one negotiation where both sides have an open offer:

<!-- T67: list -->
```json
{
  "success": true,
  "reason": null,
  "errorCode": null,
  "errorMessage": null,
  "responseText": null,
  "toolResult": {
    "toolName": "list_negotiations",
    "success": true,
    "errorMessage": null,
    "allowedFields": [
      { "name": "items.0.negotiationId", "fieldClass": "OfferNegotiationId", "value": "2f1f7a52-90f1-4a5e-8a54-6c1e4d2b9f05" },
      { "name": "items.0.status", "fieldClass": "NegotiationStatus", "value": "Open" },
      { "name": "items.0.listingId", "fieldClass": "NegotiationArtifactId", "value": "8f3f1f5e-3c1d-4b7a-8a39-2f6f0c1d2e33" },
      { "name": "items.0.listingName", "fieldClass": "ArtifactName", "value": "Cafe racer" },
      { "name": "items.0.yourSide", "fieldClass": "DoorwayFacts", "value": "buyer" },
      { "name": "items.0.yourIntent", "fieldClass": "ArtifactDescription", "value": "buy" },
      { "name": "items.0.createdAt", "fieldClass": "EntityCreatedAt", "value": "2026-12-23T15:00:00+00:00" },
      { "name": "items.0.startsAt", "fieldClass": "EntityCreatedAt", "value": null },
      { "name": "items.0.endsAt", "fieldClass": "NegotiationEndsAt", "value": null },
      { "name": "items.0.yourOpenOffer.offerId", "fieldClass": "DoorwayFacts", "value": "0d8a5c0b-7f43-4f0d-9a53-1b1f0c7a2d10" },
      { "name": "items.0.yourOpenOffer.amount", "fieldClass": "OfferAmount", "value": 424.99 },
      { "name": "items.0.yourOpenOffer.currency", "fieldClass": "OfferCurrency", "value": "USD" },
      { "name": "items.0.yourOpenOffer.createdAt", "fieldClass": "EntityCreatedAt", "value": "2026-12-23T15:02:00+00:00" },
      { "name": "items.0.theirOpenOffer.offerId", "fieldClass": "DoorwayFacts", "value": "c3f7f3c1-55f0-4f4a-b0c5-7f3b0e5d4a21" },
      { "name": "items.0.theirOpenOffer.amount", "fieldClass": "OfferAmount", "value": 434.99 },
      { "name": "items.0.theirOpenOffer.currency", "fieldClass": "OfferCurrency", "value": "USD" },
      { "name": "items.0.theirOpenOffer.createdAt", "fieldClass": "EntityCreatedAt", "value": "2026-12-23T15:01:00+00:00" },
      { "name": "items.0.theirOpenOffer.ownerRejected", "fieldClass": "DoorwayFacts", "value": true },
      { "name": "items.0.acceptWaits", "fieldClass": "DoorwayFacts", "value": false },
      { "name": "nextCursor", "fieldClass": "DoorwayFacts", "value": null }
    ],
    "strippedFieldCount": 0
  },
  "strategyUsed": null
}
```

- `yourOpenOffer.*` and `theirOpenOffer.*`: *when there is one*. `amount` and `currency` are both `null` for an offer of terms only; the terms are read with `get_negotiation`.
- `theirOpenOffer.ownerRejected`: only ever `true`, and only when the person has said no to accepting that offer.
- `agreed.amount` and `agreed.currency`: *when there is a deal*, after the open offers.
- `acceptWaits`: whether an accept of an assistant of this person waits for the person there.
- `listingName` is `null` when the person may not read the listing now (removed, or on hold).
- `nextCursor` is `null` on the last page. With no negotiation it is the only field.

Refusals, 400 with `{"error": "..."}`: `status is not a negotiation status.`, `limit must be from 1 to 50.`, `The cursor is not valid.` A member not taken or of the wrong kind is 400 in the validation shape. The list counts as one call against the safety limit and against no negotiation's daily limit.

### More in answers that exist

- **`get_negotiation`** has `yourIntent` right after `yourSide`, and `offers.N.ownerRejected`, only ever `true`, right after `offers.N.createdAt`, on an open offer of the other side whose accept the person refused.
- **`get_negotiation` with `includeContact` `true`** (example `38`; `true` or `false`, off when left out) has one more field at the end, *when there is one to give*:

<!-- T67: contact -->
```json
{ "name": "dealContactEmail", "fieldClass": "DealContactEmail", "value": "bikes@example.com" }
```

  It is the other party's contact email of this negotiation, by the rules of the person's own read (`counterpartyContactEmail` of `GET /negotiations/{id}`). It is left out, with no word why, when there is no deal; when this assistant bot neither made a move there nor asked to accept there; when the other party is suspended or deleted, or has no checked address; and **always when the Platform did not sign the call**. It is the other person's address: never log it, and never store it.
- **`counter_offer`, `accept_offer`, `decline_offer`, `withdraw_offer`**, which name an offer only: an accept that waits has the field `negotiationId` (`OfferNegotiationId`) after `status`, and a refusal in the refusal shape has the member `negotiationId` at the end of the body, when the person is a party to the offer. A 404 has no body, as before.

### The strategy of one side in a negotiation

`39` reads and `40` changes the copy of the user's own side, with a pass (`GET` and `PATCH /negotiations/{id}/strategy`). The answers are in the engine's README, "Copies on a Listing or a Negotiation". `40` replaces the whole `guardrails`, so send back what `39` answered with the prices added, without `notSet`, and with `version`; 409 with `version` says that it changed since. On a copy of a platform default `acceptNeedsOwner` stays `true`; `false` is 400.

## `maxMessageBytes`

16 MiB (16,777,216 bytes). It is set from the engine test that builds the largest `deal` message: a listing at every text cap (the create body at the engine's 1,048,576-byte request limit), filled with `<`, the character that grows most as the signed deal is written and then carried as a string inside the message, the longest contact emails and offer terms.

| Case | Largest deal message | Rule tested |
|------|----------------------|-------------|
| A listing as a participant can make it | 7,344,454 bytes | at most half of `maxMessageBytes` |
| The same with the operator's edits, which take each of the 50 entities' name and description to 4,096 characters | 10,219,677 bytes | at most two thirds of `maxMessageBytes` |

Twice the second case is over 16 MiB, so for it the margin is 1.5 times. Both rules are tests: a change to the engine that makes a larger message fails them before it is merged.

## The test-only keys

The keys of `test-keys.json` are published on purpose, so anyone can check the examples. They are **never** for a live engine or a live Platform. Outside Development the engine refuses to start (exit 1, one line naming the setting, never the key) when a secret of `DEALOWARE_PLATFORM_KEYS` is the published Platform secret, under any key ID, or when `DEALOWARE_EVENT_SIGNING_KEY` or a key of `DEALOWARE_EVENT_RETIRED_KEYS` is the published event key, or when `DEALOWARE_JWT_SIGNING_KEY` is the published Platform secret. A Platform secret is compared as the HMAC-SHA256 key it makes (padded with zero bytes to 64), so the published secret with zero bytes added to its end, which signs exactly as it does, is refused too. The engine keeps only fingerprints (`src/Dealoware.Infrastructure/Contracts/PublishedTestKeys.cs`); a test checks that they are this folder's keys. In Development the keys are taken, so a local engine can be run against these examples.

## Changing the examples

A change to the signed text, a route, a body's form or a message's form fails `PlatformContractTests`; the folder is then written again, in the same change, and the new version is reviewed as a contract change:

```bash
DEALOWARE_CONTRACT_WRITE=1 dotnet test tests/Dealoware.Api.Tests --filter "FullyQualifiedName~PlatformContractTests.WriteTheExamples"
```

Writing again makes new ES256 signatures in every message, the `deal` message's `dealSignature` among them, and changes nothing else when nothing else changed. Without `DEALOWARE_CONTRACT_WRITE=1` the writer is skipped. A change that breaks a receiver is a new version folder, `v2`, beside this one.
