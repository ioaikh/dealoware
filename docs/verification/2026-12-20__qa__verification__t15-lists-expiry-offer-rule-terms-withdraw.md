# T15: withdraw, the one-open-offer rule, the end-time task, lists in pages, checks on terms

| Field | Value |
|-------|-------|
| Scope | General Plan step T15, HLS E3.3, E3.8, E3.9, E3.10, E3.12; keeps E3.11, T13 and T14 |
| Task document | `docs/specs/2026-12-20__spec__spec__t15-lists-expiry-offer-rule-terms-withdraw.md` (one short document for the step, by the owner's decision of 20 Dec 2026) |
| Branch | `claude/t15-lists-offers` from `main` at `c423a11`, pull request #125 |
| Source | Ported by hand from the 13 Dec build (`2e21a4f`), which mixed T14 to T24; only T15's parts were taken, onto main's reviewed T14 |
| Reviews | The task document: one independent reviewer, **accept after fixes**, re-check **accept**. The code: one independent reviewer, **merge after fixes** (one should-fix, five nits); fixes in the commit that adds this record. CI's first run found five failing tests, section "CI" |

## The owner's answers (20 Dec 2026)

| Question | Answer |
|----------|--------|
| Q1 release the slot in the operator's single-offer cancel | Yes, built, with a test |
| Q2 use T11's `PageCursor` for the lists | Yes |
| Q3 accept the simple contact rules for now | Yes, for now; T61 widens the check |
| Q4 lists change from an array to `{items, nextCursor}`, no old form kept | Yes |
| Q5 foreign keys on the slot table | No |
| Q6 the missing tests of the document's section 4 | No, only the tests that come with a fix |
| The document review's two defects: a slot left held by the previous release or after a rollback; the end-time task stopping at a faulty negotiation | Fix both: the stale slot is released before a new hold (place and counter); each negotiation is handled on its own, as T13's pause-limit task |

## The document review

Eleven findings. The two blockers became the owner's extra fixes above. The rest were corrected in the document (`46e6172`, and the commit that adds this record): the connector reads that still expire on read, the full reach of the phone rule, the order of T15's and T61's refusals once T61 lands, withdraw while Paused (T13's decision, noted), status numbers, the missing (party, `CreatedAt`, `Id`) index, the cursor (resolved by Q2), the route metadata, the interval wording, the counter's pre-check, the repair's third case (a missing offer row). The re-check accepted the document.

## The code review (at `46e6172`)

Checked clean, with evidence: every path that takes an offer out of Open releases its slot or is covered by the repair; the repair never releases the slot of an Open, not-deleted offer and runs after the negotiation claim; the unique filtered index is valid on SQLite and PostgreSQL; lock order listing, negotiation, offer(s), slots, with no new cycle; the unique violation maps to the documented 400, never a 500; the end-time pass mirrors T13's (pages by ID, one transaction per negotiation, conditions checked again, a fault does not stop the pass; a second instance's write matches nothing); keyset pages exact on both databases; only the caller's own rows, no contact; migration and snapshot match the model; the previous release can run on the new schema; nothing of T16, T17, T20 or T61 ported; T14 untouched.

| # | Finding | Done |
|---|---------|------|
| 1 | Should-fix: the browser test harness left the end-time task on; the seeded `lapsed` negotiation (Open, end time in the past) could be expired mid-test, failing a required check at random | `e2e/signed-out/harness.sh` sets `DEALOWARE_EXPIRY_DISABLED=true` beside the pause-limit switch |
| 2 | Nit: `?status=Closed,Expired` parsed as Closed OR Expired = Paused (a repeated `status=` arrives joined by a comma) | A comma is refused with the existing 400; three test lines |
| 3 | Nit: the Postman collection said withdraw is not mapped | Its description names `POST /offers/{id}/withdraw` |
| 4 | Nit: `GetByParticipantAsync` on both repositories is no longer called | Left; removing interface members is outside this step |
| 5 | Nit: the end-time service's summary is skipped when a page read fails after a fault | Left; the first fault is logged, the next pass runs a minute later |
| 6 | Nit: a cursor from one list is accepted by the other | Left; it only sets the starting place, and the caller's own rows are still the filter |

## CI

The first run (head `46e6172`) failed Build & Test on five tests in `AdminListPageTests`, `AdminReadApiNamesTests` and `AdminRouteDenialTests`: a `NullReferenceException` where the seed calls `Offer.Create`. Their terms were built from a test prefix holding a raw GUID; about one GUID in twelve holds a run of ten digits, which the phone rule refuses, so `Offer.Create` returned no offer. The rule is as the owner accepted it (Q3); the tests now build those prefixes with `TestIds.Letters()`, a unique id of letters only, in the five files that seed offers from them. The false refusal of a long hexadecimal ID is added to the document's known limits.

Local run of the affected classes after the fixes: 382 passed; the four `PostmanCollectionHygieneTests.RunNewmanScript_*` cases fail on Windows only (`/bin/chmod`), as on main.

## Known limits

See the task document, section 5. In short: expire-on-read remains on the single read, the party writes and the inbound connector's reads; the contact rules refuse some honest terms (dates with times, long numbers, sizes and ZIP runs, long hex IDs) and miss bare domains; races, two instances of the end-time task and PostgreSQL behaviour of T15 are not tested (Q6: no); the interval, page limits and terms limit are constants; no foreign keys on the slot table (Q5: no).
