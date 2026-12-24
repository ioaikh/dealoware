# T25e — Note: the Platform contract and its guard (the engine's side)

| Field | Value |
|-------|-------|
| Step | T25e, one of the two engine pieces of T25 |
| Implements | The engine's side of the T25 task document (private), sections 2.7 (the size limit), 2.8 (the contract tests and the test-only keys) and 2.16 (the engine work in T25); its tests T25-22, T25-23 and the engine's part of T25-24 |
| Depends on | T17 (events, the signed deal and their delivery) and T20 (the Platform's signed calls, bots and passes), both on `main` |
| Where it is kept | In the public engine repository. The T25 task document is private and is cited here by section number only; this note describes only the engine's public API |

## 1. What it adds

1. **A contract folder**, [`contracts/platform/v1/`](../../contracts/platform/v1/README.md). Fixed examples of every kind of signed call the Platform makes (T20's routes, and calls with a pass, a request key, no body and an encoded query) and of one event message of each of T17's 17 types, the `deal` message among them. They are made with published test-only keys, kept beside them. `contract.json` holds `maxMessageBytes`.
2. **`PlatformContractTests`**, which checks the engine against the folder: the verifier takes every call and refuses each one with a part changed; each call's header comes out byte for byte; the message writer gives every body byte for byte; every signature verifies with the published key; the deal example is what a real accept writes; the largest deal message fits under `maxMessageBytes` with a margin. CI runs it on SQLite (the main job) and on PostgreSQL (the PostgreSQL job's list).
3. **A start-up refusal.** Outside Development the engine does not start with the published Platform secret in `DEALOWARE_PLATFORM_KEYS` (under any key ID), or with the published event key as `DEALOWARE_EVENT_SIGNING_KEY` or among `DEALOWARE_EVENT_RETIRED_KEYS`. It exits with 1 and one line naming the setting, as the other start-up checks do. Development takes both, so a local engine can be run against the examples.

## 2. Choices made in the engine

- **Only fingerprints in the code.** The engine keeps the SHA-256 of the published Platform secret and the public point of the published event key, not the keys themselves (`PublishedTestKeys`). A test checks that they match the folder's keys.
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
| T25-22 | `PlatformContractTests`: the folder's contents, the maximum, each call (accepted, header byte for byte, each of nine changes refused), each message (byte for byte, its signature, one byte changed), the key set, the deal example, the two largest-message cases |
| T25-23 | `PlatformContractTests` (the fingerprints; both refusals in the settings readers, and both keys taken in Development) and `PlatformStartupTests` (the real process in Production exits with 1 for the published Platform key, and for the published event key as the current key or a retired one) |
| T25-24, the engine's part | `PlatformContractTests.T25_24_CI_RunsThisClass_OnSqliteAndOnPostgreSql` reads the CI file. Breaking one example by hand to see the build fail is the review's |
