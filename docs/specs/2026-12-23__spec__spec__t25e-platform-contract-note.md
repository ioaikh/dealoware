# T25e — Note: the Platform contract and its guard (the engine's side)

| Field | Value |
|-------|-------|
| Step | T25e, one of the two engine pieces of T25 |
| Implements | The engine's side of the T25 task document (private), sections 2.7 (the size limit), 2.8 (the contract tests and the test-only keys) and 2.16 (the engine work in T25); its tests T25-22, T25-23 and the engine's part of T25-24 |
| Depends on | T17 (events, the signed deal and their delivery) and T20 (the Platform's signed calls, bots and passes), both on `main` |
| Where it is kept | In the public engine repository. The T25 task document is private and is cited here by section number only; this note describes only the engine's public API |

## 1. What it adds

1. **A contract folder**, [`contracts/platform/v1/`](../../contracts/platform/v1/README.md). Fixed examples of every kind of signed call the Platform makes (T20's routes, and calls with a pass, a request key, no body and an encoded query) and of one event message of each of T17's 17 types, the `deal` message among them. They are made with published test-only keys, kept beside them. `contract.json` holds `maxMessageBytes`.
2. **`PlatformContractTests`**, which checks the engine against the folder: the verifier takes every call and refuses each one with a part changed; each call's header comes out byte for byte; each call, sent through the engine's real pipeline with its fixed IDs mapped to things made for real, gets its `expectedStatus` and has what its body and query say taken, each query parameter shown read by its name (sent with a value that must change the answer, it changes it); every `/platform` route has an example; the message writer gives every body byte for byte; each message's `by`, `reason` and members are those of a message the engine sends for an event made by real moves; every signature verifies with the published key; the deal example is what a real accept writes; the largest deal message fits under `maxMessageBytes` with a margin. CI runs it on SQLite (the main job) and on PostgreSQL (the PostgreSQL job's list).
3. **A start-up refusal.** Outside Development the engine does not start with the published Platform secret in `DEALOWARE_PLATFORM_KEYS` (under any key ID) or as `DEALOWARE_JWT_SIGNING_KEY`, or with the published event key as `DEALOWARE_EVENT_SIGNING_KEY` or among `DEALOWARE_EVENT_RETIRED_KEYS`. It exits with 1 and one line naming the setting, as the other start-up checks do. Development takes them, so a local engine can be run against the examples.

## 2. Choices made in the engine

- **Only fingerprints in the code.** The engine keeps the SHA-256 of the HMAC key the published Platform secret makes and the public point of the published event key, not the keys themselves (`PublishedTestKeys`). A test checks that they match the folder's keys.
- **Secrets compared as HMAC keys.** HMAC-SHA256 pads a key shorter than 64 bytes with zero bytes, so a secret with zero bytes added to its end signs exactly as the secret does. The published-key check, and the settings' checks that two entries do not share a secret and that no secret is the token signing key, all compare that padded key.
- **The examples run against the real engine.** Besides the byte-for-byte checks, each signed call is replayed through the engine's pipeline: the example's fixed subs, IDs, Platform references, session and pass are replaced by those of participants, a bot, a listing, a negotiation, an offer and a pass made for real in the test (the reverse of what the deal example does), and the call is signed with the test host's own key. Its status is the file's `expectedStatus`. The search example asks for `café` and the example listing is named `Cafe racer`: the engine's search folds the accent away, and SQLite, the local database, compares the stored text as it is, so only that pairing finds the listing on both databases.
- **Each message is one the engine sends.** A test makes every event type through real moves and checks that each example's `by`, `reason` and members are those of the message the delivery builds for the example's recipient. The listing-changed cancel is the owner's move (`by` `other-party` to the buyer), and the removal example is the owner's (`by` `you`): the operator's removal writes no event.
- **The examples are the engine's own output.** A writer test, skipped unless `DEALOWARE_CONTRACT_WRITE=1`, writes the folder from fixed IDs, times and nonces; the deal example comes from a real accept with its IDs and times replaced by the example's. The checks never write: they compare.
- **Amounts both databases print alike.** A listing's values keep four decimals and an offer's two; PostgreSQL prints the stored scale and SQLite may not. The examples use amounts whose last decimal is not zero, so the deal reads the same on both.
- **LF on every checkout.** `.gitattributes` keeps `contracts/**` LF, as the bytes are compared.

## 3. `maxMessageBytes`

The T25 task document (private), section 2.7, asks for a constant at least twice the largest deal message the engine can make, at most 16 MiB, and a factor of 1.5 when twice is over 16 MiB. Measured by the test, with a listing at every text cap filled with the character that grows most in the message (`<`), the longest contact emails and offer terms:

| Case | Largest deal message |
|------|----------------------|
| A listing as a participant can make it (the create body at the 1 MiB request limit) | 7,344,454 bytes |
| The same after the operator's edits, which can take each of the 50 entities' name and description to 4,096 characters | 10,219,677 bytes |

Twice the first is under 16 MiB; twice the second is not, and 1.5 times it (15,329,516) is. So `maxMessageBytes` is 16 MiB (16,777,216), and the tests hold the first case to half of it and the second to two thirds. A change that makes a larger deal message fails them.

## 4. Tests

| ID | Where |
|----|-------|
| T25-22 | `PlatformContractTests`: the folder's contents, the maximum, each call (accepted, header byte for byte, each of nine changes refused; replayed through the engine with its status, its body and each query parameter taken), every `/platform` route with an example, each message (byte for byte, its signature, one byte changed, a message the engine sends for real moves), the key set, the deal example, the two largest-message cases |
| T25-23 | `PlatformContractTests` (the fingerprints; the refusals in the settings readers, the published secret with zero bytes added among them, and as the token signing key; the keys taken in Development; secrets compared as HMAC keys) and `PlatformStartupTests` (the real process in Production exits with 1 for the published Platform key, and for the published event key as the current key or a retired one) |
| T25-24, the engine's part | `PlatformContractTests.T25_24_CI_RunsThisClass_OnSqliteAndOnPostgreSql` reads the CI file. Breaking one example by hand to see the build fail is the review's |
