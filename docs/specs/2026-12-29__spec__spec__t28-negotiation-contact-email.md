# T28 — Task document: the contact email of each negotiation (the engine's part)

| Field | Value |
|-------|-------|
| Step | T28 of the General Plan (Stage 3), its engine part, second pull request |
| Implements | High Level Specification: **E4.1**, **E4.3**, **E4.4** (each side of a negotiation has its own contact email, fixed by the deal) and **E6.1**, power 1 (the Platform sets it). Constraints it keeps: **E7.3** and **S7** (nothing of a person before an accept), **S6** (an assistant never reads a contact email) |
| Depends on | T14, T16, T17, T20, T21, T22, T24, and T28a (`2026-12-29__spec__spec__t28a-website-reads-and-signature-v2.md`) |
| Status | Written and built on 29 December 2026 on `claude/t28-ce-a` |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only |

## 1. Scope

What a caller sees is in the README, "The contact email of a negotiation (T28)". This document has what the code holds to.

Not here: how an address is verified (the Platform's); the console, which shows that an address was set and for which negotiation, not the addresses; a fill of old rows.

## 2. What is stored

Migration 35 only adds: on `Negotiations`, an email and its verified time for each side, and on `PlatformUses` the negotiation a use named. All are nullable, with no default, index or constraint.

1. An email and its time are both set or both empty. `Negotiation.SetContact` and `INegotiationRepository.SetContactAsync` are the only writers, and take them as one value.
2. **An empty side means the participant's own contact email**, as before T28. That is every old row, every row of the previous release, and every row on an engine with no Platform identity.
3. Sides are written only while the verified-email rule applies, so a side's address is always a verified one.

## 3. Who writes a side

| When | What |
|------|------|
| The start | Both sides, from what is stored at that moment: the caller's after its row is held, the owner's under the listing's claim. The request may have loaded older copies of both, so they are read again |
| The Platform's route | One side, while the negotiation is open or paused and its end has not passed; and the participant's own contact email, "the address used last", which the next negotiations start with |
| The accept | A side that is empty, from what is stored then, right after the accept holds the negotiation |

The route holds the participant, then the negotiation: T21's order. The accept holds the listing, then the negotiation, and never waits for a participant's row, so the two cannot block each other for ever. A change does not move the negotiation's `Version`: an accept or a close of the other side that read the row before still succeeds, and shows nothing. An accept that waited for a change reads the sides after its hold, so it gives the new address.

The address a side already has is a repeat in any status and writes nothing, so a call sent again after a lost answer is right also when the deal was made in between. It is compared exactly, also upper and lower case. A suspended participant's repeat is 409 as its change is: its row is not held.

Every use leaves its row in `PlatformUses`, with the negotiation the path named, also when the answer was 404; never the address.

## 4. Who reads it

`ContactRelease` gives the grantor's side of the grant's negotiation, also when that negotiation is marked deleted. An empty side gives the participant's own; with no such negotiation there is no address, since the participant's own may be a newer one. The rules for a deleted, a suspended and an unmarked participant are asked of the participant, as before. So the negotiation and offer reads, the accept's answer, an approval's, the repeat of both and the signed deal agree. The deal's format does not change.

`myContactEmail` is on `GET /negotiations/{id}` only: the caller's side, else the participant's verified address. The field policy is asked for `ContactEmail`, Read, on oneself.

## 5. The database check

`Negotiations` is compared with its new columns, and a change moves `UpdatedAt`, so one made during a restore test is no difference. A copy restored to a moment before migration 35 has fewer columns, and every row of the two tables then differs: a restore test after this release needs a cutoff after it.

## 6. Tests

| Test | What | Where |
|------|------|-------|
| CE-01 | The migration, the previous release's rows and inserts, down and up | `NegotiationContactEmailMigrationTests` |
| CE-02 to CE-10, CE-12, CE-13 | The start, no Platform identity, the route in every status, the repeat, every read after a deal, old rows, what the other side sees, the own read, suspended and deleted; no log line holds an address | `NegotiationContactEmailTests` |
| CE-11 | A change and an accept wait for each other; 50 rounds at once without a deadlock | `NegotiationContactEmailPostgresTests` |
| CE-14 | The database check | `DatabaseCheckPostgresTests` |
| CE-15 | Example 34 of `contracts/platform/v1/`, byte for byte and through the real pipeline | `PlatformContractTests` |

CI runs them on SQLite and on PostgreSQL. T20-21 and T20-27 (`IdentitySealTests`, `VerifiedEmailRuleTests`) said that no email is in any answer before an accept; they now allow the reader's own, once, in `myContactEmail` of its own read, and nothing more.

## 7. Release and rollback

The migration runs before the new image. The previous image works on the new schema: its negotiations have empty sides, and a deal made in one that had a side reads the participant's own address again until the next release forward. Its migrate step refuses a migration it does not know, so a rollback skips that step.
