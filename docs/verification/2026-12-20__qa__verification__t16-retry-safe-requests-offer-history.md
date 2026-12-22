# T16: retry-safe requests on the seven deal actions, and the offer history that cannot be changed

| Field | Value |
|-------|-------|
| Scope | General Plan step T16, HLS E3.4 (narrowed by the owner to the seven deal actions) and E3.7; keeps T13, T14 and T15 |
| Task document | `docs/specs/2026-12-20__spec__spec__t16-retry-safe-requests-offer-history.md` (one short document for the step, by the owner's decision of 20 Dec 2026) |
| Branch | `claude/t16-retry-history` from `main` at `96b956b`, merged with `aeec599`; pull request #127 |
| Source | Rebuilt from the 13 Dec reference (`2e21a4f`), whose keyed accept and withdraw failed outright and which missed history on several paths |
| Reviews | The task document: one independent reviewer, **accept after fixes** (one blocker, seven should-fix, four nits), all met in the document as built. The code: one independent reviewer, **merge after fixes** (one should-fix, four nits) at `9277c8c`; fixes in `32297fe`, `c466561` and `c7ba683`; re-check below |

## The owner's answers (20 Dec 2026)

| Question | Answer |
|----------|--------|
| Which actions take a request key | The seven deal actions: start, place, counter, accept, decline, withdraw, close; the receipt in the action's own transaction. Listing, profile, strategy, key and auth changes left without a key: a recorded deviation from E3.4's "every action" |
| History on every path that ends or removes an offer | Yes, including the operator's removal and close or expiry, and expiry on read |
| How the history is protected | A trigger, as the admin audit log; one narrow release-check rule for it |
| Receipts | An ordinary table, rows kept for now |
| Same key, different request | Refused (409) |
| Refusals | Not stored; a repeat is judged again |
| Terms of an offer the operator removed | Withheld from parties' history reads; the operator sees them |
| Contact email in receipts | Never stored; a repeated accept fills it in fresh under T14's rule |

## The document review

The blocker: in the 13 Dec code a keyed accept or withdraw committed its change and then answered 409, because a second save of the receipt met the tracked offer's concurrency token; no test sent a key to either. The answer to the first question (the receipt in the action's own transaction) removes the second save, and the build writes the receipt claim first, so a twin repeat waits on the receipt's unique index and replays the first answer. The should-fix findings (the list of actions without a key, access checked before a replay, which logins the protection holds, the open `pg_dump` item closed, the operator's delete cascades, both background tasks saving before commit) and the nits (route name and values instead of the raw path, no matching of cancelled offers by time, the admin read rules on the operator's history read, the replayed answer's content type) are each met in the document as built.

## The code review (at `9277c8c`)

Checked clean, with evidence: the receipt claim is the first statement of each of the seven actions' transactions, so a crash cannot split the change from its receipt; twins on PostgreSQL wait on `IX_RequestReceipts_Caller_Key` and replay; the 13 Dec blocker is cured (answers built on copies, tracked rows untouched) and tested on both databases; the fingerprint is route name, sorted route values with ids in one form, and SHA-256 of the bound request; access is checked before a replay; no receipt holds an email; every path that adds, ends or removes an offer writes its entries in the same transaction; the release-check exception removes only an exact trigger statement on a table new in the release whose function only raises; the grants; the party and operator history reads; migration and snapshot; T13, T14 and T15 behaviour; the CI filter only adds the new classes. 866 tests passed in the reviewer's run on SQLite.

| # | Finding | Done |
|---|---------|------|
| 1 | Should-fix: two overlapping reads that expire the same negotiation both saved, because expiry on read moved no version; each offer got two `cancelled` entries in a table nothing may change | Expiry on read now moves the version and time of change of the negotiation and of each offer it cancels, as the end-time task does, and saves them with the entries in one save: the second reader's save matches nothing and rolls back with its entries. On the read-only paths (`GET /negotiations/{id}`, the inbound connector's reads) the losing reader reads again and answers 200 Expired, as both readers did before; on the write paths a lost write stays 409. Tests on SQLite and PostgreSQL. A side effect, recorded as a behaviour change: a plain read whose expiry another writer got ahead of (an accept, the operator, a listing removal) now answers 200 with the new state, where main answered 409; three race tests that pinned the 409 (`T13_17`, `ARemovalInsideAnExpiringRead`, `EngineNegotiationRead_WhoseExpiryAnAdminWriteGotInAheadOf`) now pin the 200 and still assert that the winning write stands and nothing is overwritten. One retry only: a re-read that loses a second race answers 409 |
| 2 | Nit: the stored accept answer kept the other party's display name | Left out of the receipt as the email is, and filled in again on a repeat under the field policy; a deleted counterparty gives no name |
| 3 | Nit: the fingerprint keeps a number's form (`500` and `500.00` differ) | Recorded in the document: a retry must resend the same JSON |
| 4 | Nit: no admin delete-listing case | Added; the delete of a listing is refused while it has a negotiation, so its offers' `removed` entries come from deleting that negotiation first |
| 5 | Nit: operator entries take the admin clock | Recorded in the document |

## CI

The first run, at `9277c8c`, passed all nine checks. Its PostgreSQL job ran the new classes for the first time and passed: both twin-race tests, the trigger refusing update, delete and truncate for the API login and the owner login, and every request-key and history test.

## Known limits

See the task document, section 5: the actions left without a key; receipts kept with no time limit and holding offer terms; the fingerprint's number form; the previous release writing offers with no history or receipts during a deploy overlap or after a rollback; `DatabaseRoles` does not check the trigger by name; the Postman collection is not updated (closed after T17: `13-Request-Keys-and-History`).
