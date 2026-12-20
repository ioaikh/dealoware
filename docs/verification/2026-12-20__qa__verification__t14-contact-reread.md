# T14: contact readable by both sides after accept

| Field | Value |
|-------|-------|
| Scope | General Plan step T14, HLS E4.3: either party can read the other's contact after accept, at any time; nothing before accept. E5.6 (no assistant receives a contact email) must still hold. |
| Task documents | None. The HLS item E4.3 and the plan row are the specification (recorded exception to plan rule 3, 13 Dec 2026). |
| Branch | `claude/t14-contact-reread` from `main` at `1fb0b0e`, pull request #124 |
| Built | 13 Dec 2026 (`5575dd5`); review fixes 20 Dec 2026 (`15df7e6` and the commit that adds this record) |
| Review | One independent, adversarial reviewer, two passes. First pass: **merge after fixes** (no blocker; two should-fix, test gaps, nits). Re-check of the fixes: **merge after fixes**, two failing tests the change caused, both fixed in the commit that adds this record. Section "The review" |

## What was built

| Change | Where |
|--------|-------|
| `ContactRelease`: looks up the accept grant that names the caller as grantee, for this negotiation or this accepted offer; evaluates the field policy (`ContactEmail`, `ShareOutbound`) for the grantor and the caller; reads the grantor's contact email. No grant, a refused policy, or a deleted grantor: nothing is released | `src/Dealoware.Api/Endpoints/ContactRelease.cs` |
| `GET /negotiations/{id}`: a party holding the grant gets `identitySealed: false`, `includesContactEmail: true` and `counterpartyContactEmail`; so does the Accepted offer embedded in the read. Other offers stay sealed | `NegotiationEndpoints.cs`, `NegotiationMapper.ReleaseContact` |
| `GET /offers/{id}`: the same, only for an Accepted offer | `OfferEndpoints.cs` |
| Two optional fields on `NegotiationResponse` and `OfferResponse`, both left out of the JSON when not set, so a sealed read has no contact field at all | The two DTOs |
| README identity-seal section and the Postman collection's `View Final Negotiation State` test | `README.md`, the collection |

The login email is never read by this path. Lists (`GET /negotiations`, `GET /offers`) do not release.

## Tests

| Test | Proves |
|------|--------|
| `ContactRereadTests.AfterAccept_BothParties_ReadTheOthersContact_OnTheNegotiationAndTheAcceptedOffer` | Each side reads the other's contact email (not its own, not a login email) on the negotiation, on the embedded Accepted offer and on `GET /offers/{id}`; a superseded offer stays sealed; both lists stay sealed for both parties |
| `…AfterAccept_ALaterChangeOfContactEmail_IsWhatTheOtherPartyReads` | The read is live: a changed contact email is what the other party reads |
| `…BeforeAccept_AReadHasNoContact` | Nothing before accept, on either read |
| `…AfterAccept_ARivalNegotiationOnTheSameSingleItem_PausedByTheAccept_StaysSealed` | The rival's Paused negotiation and its offer are sealed for the rival and for the seller (who holds a grant on the deal, so this proves the grant is keyed on the negotiation); the rival gets 404 on the deal's negotiation and offer |
| `…AfterAccept_ADeletedOtherParty_LeavesTheReadSealed_AsTheAcceptAnswerDoes` | A deleted grantor seals the re-read, as the accept's answer seals itself for a deleted counterparty |
| `IdentitySealTests.AcceptOffer_SubsequentGet_ReleasesContact_NoLoginEmail` | Replaces the PoC test that required a sealed read after accept |
| `NegotiationDealPrivacyTests.T13_37_…` | Updated: the owner's read of the Agreed negotiation carries the buyer's contact marker and no other marker, and no reservation ID; the Paused read and the list stay under the strict check |

## The review

**First pass (at `5575dd5`).** Checked clean, with evidence: who can call the two reads (JWT and API key resolve to the participant; non-parties get 404 before any release; the admin console never uses these DTOs); grants are written only at accept, as a pair inside the accept's transaction; T13's states (Agreed never expires, reopen leaves it, admin cannot edit it, a Paused or later negotiation has no grant); the field-policy roles; every other mapper use stays sealed. Findings and what was done:

| # | Finding | Done |
|---|---------|------|
| 1 | Should-fix: a deleted grantor (or one with no contact email) gave `identitySealed: false`, `includesContactEmail: true` and no address, where the accept's answer seals for a deleted counterparty | A deleted grantor now seals the read (`15df7e6`). A grantor with no contact email set is still released with the address absent, as the accept releases it (it writes `null`; the read leaves the property out). Documented in the README and the DTO comments; T20 makes the contact email verified and required, which removes the case |
| 2 | Should-fix, for T20: every API key resolves to its participant, so any key, a future assistant key included, receives the contact on these reads; the field policy alone would not keep an assistant out | Known limit below; a hand-off to T20 |
| 3 | Nit: a suspended (not deleted) grantor's email is still released | Known limit below, for the owner |
| 4 | Nit: README and `OfferEndpoints` summary still said "no contact in any response" | Fixed (`15df7e6`). `AcceptGrant.cs:8` ("one per accepted offer"; it is a pair) predates this change and is left |
| 5 | Test gaps: the Paused rival, a non-party, `GET /offers`, a deleted grantor | Added (`15df7e6`) |

**Re-check (at `15df7e6`).** The fixes are correct and the new tests prove what they claim. The reviewer then ran the whole suite and found two failures this change caused, which both targeted runs had missed and CI confirmed:

| # | Failure | Fixed |
|---|---------|-------|
| 1 | `EmailAddressScanTests.TD_ADM_150_…`: the T14 tests used the domain `login.secret`, not on the allowlist | Changed to `login.example` |
| 2 | `NegotiationDealPrivacyTests.T13_37_…`: T13's privacy test required the owner's read of the Agreed negotiation to hold no marker; T14 now puts the buyer's contact there by design | The test treats that read as it treats the accept's answer (see Tests) |

The six other local failures in the reviewer's full run are this Windows machine's (PostgreSQL host, a locked SQLite file, `/bin/chmod` for the Newman script); they pass on CI's Linux runners.

## Known limits

1. **Any API key receives the contact on these two reads (for T20).** There is no key type yet, and the assistant doorway is still a stub that never calls these endpoints, so E5.6 holds today. T20, which adds assistant-scope keys, must refuse them on `GET /negotiations/{id}` and `GET /offers/{id}`, or skip the release for them.
2. **The contact email is not yet verified.** It is the participant's self-declared contact email; decision 31's "verified email" holds once T20 requires verification. Until then a party with no contact email set is released with no address.
3. **A suspended party's email is still released after a deal.** Defensible (the deal is made), not yet decided; for the owner.

## Not done

- The Postman test does not check `counterpartyContactEmail` (the collection sets no contact email).
- `PocNegotiationScenarioTests.cs:275` has an outdated comment over an assertion that is correct; it predates this change.
