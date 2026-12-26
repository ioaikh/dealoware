# The Platform contract, version 1

Fixed examples of what passes between the engine and the Platform, so that both sides can be checked against the same bytes. It describes the engine's public API only: the signed calls of the README's "The Platform, Bots and Passes (T20)", "Ratings and Feedback After a Deal (T49)" and "The Assistant Doorway and Waiting Accepts (T22)", and the event messages of its "Events and Callback Addresses (T17)". The engine's side is checked by `PlatformContractTests` (in `tests/Dealoware.Api.Tests`), which CI runs on SQLite and on PostgreSQL. The note is [docs/specs/2026-12-23__spec__spec__t25e-platform-contract-note.md](../../../docs/specs/2026-12-23__spec__spec__t25e-platform-contract-note.md).

Every file here is LF, UTF-8, with no byte order mark (`.gitattributes`), as the bytes are compared.

## Files

| File | What it holds |
|------|---------------|
| `contract.json` | `contract`, `version` and `maxMessageBytes`, the largest event message body either side must take |
| `test-keys.json` | The published test-only keys the examples are made with: the Platform key (`keyId`, `secret` in base64url, and `setting` as `DEALOWARE_PLATFORM_KEYS` takes it) and the event key (`keyId`, `privateJwk`, and `keySet`, what `GET /events/keys` answers for it) |
| `requests/NN-name.json` | One signed call each: `method`, `target` (path and query, exactly as sent), `body` (the exact text; its UTF-8 bytes are what is hashed), `authorization` and `idempotencyKey` (`null` when not sent), `keyId`, `time` (unix seconds), `nonce`; and what they must give: `bodySha256` (base64url), `signedText` and `header`, the `Dealoware-Platform` value; and `expectedStatus`, the engine's answer to the call when the participants, bots, negotiation, offer, waiting accept and pass it names exist |
| `messages/NN-type.json` | One message of each event `type`: `headers` (`Dealoware-Message-Id`, `Dealoware-Key-Id`, `Dealoware-Signature`) and `body`, the exact text sent |

## How each is checked

- **Signed calls.** HMAC-SHA256 is deterministic, so the `signedText` and the `header` are compared byte for byte. The engine's verifier takes each call with its clock at `time`, and refuses it with any one part changed (method, target, body, `Authorization`, `Idempotency-Key`, time, nonce, signature, key ID).
- **The engine's routes and bodies.** Each call is also sent through the engine's whole pipeline: its method, target, body and headers as the file holds them, with only the fixed IDs, subs, Platform references, session and pass replaced by those of things made for real in the test, and signed again with the test's own key. The engine answers `expectedStatus` and takes what the call says: each body member comes back in the answer with the same value, or is found where the engine keeps it; the read lists what its query asks for; the search finds the listing its query and filters name; the doorway's tool list names its eleven tools, and a doorway call's tool and parameters come back in its answer (the accept waiting, with the waiting accept's ID); the waiting accepts' list and read give the waiting accept, its approval makes the deal and its rejection does not, each decided by the pass; and each query parameter (`limit`, `status`, `q`, `category`, `state`), sent again with a value that must change the answer (a limit out of range, another status, words, a category or a state the listing does not have), changes it. Every `/platform` route of the engine has an example, and every example's method and path is a route of the engine. So a route, a body member or a query parameter renamed on the engine's side fails the engine's own build.
- **Messages.** The engine's message writer gives each `body` byte for byte from the same event. ES256 signatures are not deterministic, so a signature is never compared: it is verified over the exact body bytes with the published public key (`keySet`), and so is the deal's own `dealSignature` over the `deal` text. A body with one byte changed fails its signature and is no longer the writer's. Each message is also one the engine really sends: the test makes every event type through real moves (an owner's material edit, removal, complete and reopen among them), and the example's `by`, `reason` and members are those of the message the delivery builds for the example's recipient.
- **The deal.** `08-deal.json` carries a real signed deal, made by a real accept in the test, with its IDs and times set to the example's. Its contact emails are `seller@example.com` and `buyer@example.com`.
- **Placeholders.** The examples' IDs, subs, references (`acct-1001`, `bot-2001`), session, pass (`Bearer example-pass-not-a-real-token`) and assistant key (`ApiKey example-assistant-key-not-a-real-key`) are fixed values. The pass and the key are placeholders: a real pass is a token the engine issues, a real key is the one `POST /platform/participants/{sub}/bots` gives an `assistant` bot, and the signature covers whatever `Authorization` value is sent.
- **The doorway (T22).** `12` to `14` are the assistant doorway's calls with an `assistant` bot's key: its tool list, a read and an accept that waits for the owner. The engine takes an assistant key's call unsigned as well; when the Platform signs it, the signature is checked as on any call. `15` to `18` are the waiting accepts' four routes with a pass (the website's approvals page): the list, one waiting accept, the approval (with T16's request key) and the rejection. The new events (`doorway-stopped`, `approval-needed`, `approval-answered`) are among the messages, one of each type.
- **Default strategies (T63).** `21-parameters-needed.json` is the event that asks a person for what a default strategy copy left not set (its prices, or its end time), made for that person's side at a start, a detach or the engine's fill: to that side's owner only, never to the other party, with `reason` `platform-default` or `own-default`, the negotiation's ID and no value or parameter name. What is missing is read from the person's `GET /negotiations/{id}/strategy` (`guardrails.notSet`).
- **Ratings and feedback (T49).** `19` to `21` set the rating of a participant, a bot and a listing, each a full replacement; `22` reads the user's own standing and `23` gives the user's feedback on a deal, both with a pass; `22-deal-feedback.json` is the event that tells the Platform of a feedback, for the giver only.
  - **The reasons, a rule for the sender.** The person a rating is about reads its reasons. The engine refuses contact details in them (an email address, a link, a run of ten or more digits) and otherwise stores them as sent. So the sender keeps the rest: a reason never names another person, a listing or a deal, and never lets the reader work out one single answer.
  - **Bots and their participant.** A bot's level is never above its participant's: such a set is 409 and changes nothing, and a participant with no rating stands at `new`. Setting a participant's level lower also lowers every bot of it that stands above that level, to that level, in the same transaction; the bots' scores and reasons stay. Setting it higher moves no bot, so the Platform then sets its bots again. A listing's rating is not held to its participant's.
  - **A repeat.** Setting exactly the stored rating again answers 200 with `repeat` true and changes nothing, so a call whose answer was lost can be sent again (with a new nonce).
  - **The event, a rule for the receiver.** `by` is always `you`, and `wentThrough` and `thumb` are the giver's own answers. Ignore a `deal-feedback` whose `by` is not `you`, or that lacks `wentThrough` or `thumb`: an engine release older than T49, running beside or after it, can send one to both parties without the answers. The `deal` message of the same `negotiationId` names both parties.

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
