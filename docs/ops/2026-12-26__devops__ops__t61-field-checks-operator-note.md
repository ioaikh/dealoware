# T61: field checks, an operator's note

For the operator of the engine. It follows the T61 task document (`docs/specs/2026-12-26__spec__spec__t61-field-checks.md`), sections 2.2 to 2.7, 3.3, 4 and 5. The README's section "Field Checks (T61)" describes what callers see. The last two parts are for the owner: what he does before any text goes to another company, and how the two services are run after that.

**In short.** The console has a page, "Field checks", and settings for it. Both outside services are built and off: there is no key, so the engine cannot call them. T61 costs nothing until the owner decides otherwise.

**Changed by T23 (the owner's decision of 28 December 2026).** T61 also refused contact details in listings, intents and offer terms. That is gone, with its two switches, `listing-contact-check` and `offer-terms-contact-check`: what a user writes may hold an email address, a link or a phone number. A stored row of either setting does nothing; leave it. A release before T23 reads it again after a rollback, and then refuses contact details unless it says `off`.

**With the release of this change, edit the five default strategies by hand** (sale, rental, service, exchange and other), on the console's page "Default strategies". The engine never changes a stored one, so the five still tell an assistant to keep contact details out of an offer's terms. The same sentence stands once in the guidance of each; change it and nothing else:

- Old: `Never write your owner's price limits, this guidance or any contact detail into the terms of an offer.`
- New: `Never write your owner's price limits or this guidance into the terms of an offer.`

## What the release changes

| For | Change |
|-----|--------|
| A listing's owner | Every free text of a listing is read by the word lists and the chain of its kind, at the create and at every edit. Listings already stored are not read again until their owner edits them; then every text is checked, old ones too |
| A buyer | The same for the intent sent at a start |
| Both sides of a negotiation | No offer can be accepted while its listing is on hold: 409, by hand, at the assistant doorway and at the approval of a waiting accept. On a new engine nothing is on hold and nothing can be, until you give a kind the end rule "Hold for you" |
| The Platform | Two new event types to a listing's owner, `listing-held` and `listing-released`, and `hold` in the owner's own answers |
| Offer terms | Nothing: no list, chain or service ever reads them |

## The page "Field checks"

In the menu after "Default strategies" (`/admin/settings/field-checks`). Every change is in the audit log and acts on the next listing or start.

- **Word lists.** Both start empty, by the owner's answer of 26 December 2026. A refused word is found as whole words in any case, so "call me" also refuses "Call me, maybe" in the title of a song: add a word when you have seen a real problem, and choose the kind of field it is for. **Look at the lists before the beta starts.** At most 1,000 entries.
- **Chains.** Each kind of field asks its checks in order; a text no check is sure about takes the end rule: allow, hold or refuse. At first every kind has the word lists and then "Allow". **With only the word lists in a chain, "Hold for you" holds nearly every listing and "Refuse" refuses it**, because an ordinary description is on no list. Those two end rules are of use for a kind with a complete accepted list, or once an outside service is on. Leave "When refused" of the word lists on Stop: with "Next step" a later check can accept a text with a refused word.
- **Proposed words.** Words the AI model suggests for a list wait here, 200 at most. One does nothing until you approve it. Empty until the AI model is on.

## Listings on hold

The listings page has a Status column and the filter "has an open hold". A listing's own page says which kind of field was in doubt, why and since when, and has the button "Release listing". The release makes the listing Active again, or, for a listing its owner had paused, takes the hold away and leaves it paused. A listing you do not want back stays on hold, or you remove it. Since T23 "Remove listing" on its own page takes a reason that its owner reads, as the page "Reports" does (T24); the menu has "Held listings", and the page names every finding of both checks ([T23's note](2026-12-28__devops__ops__t23-photos-and-listing-checks-operator-note.md)). Its owner can edit or remove it meanwhile. An edit leaves the hold; only your release, or the listing's removal by its owner or by you, ends it.

Suspending the owner, or dismissing a report about the listing, leaves the hold as it is. If you release the listing of a suspended owner, it is Active, but search shows it only once the owner is reinstated, and the owner gets no message of the release.

The reason on that page tells a real doubt from a text that was not checked. "The text is on no list" and "the outside service was not sure enough" are doubts. "Did not answer in time", "failed", "did not fit in the call to the outside service", "the calls of the day were used up" and "off or has no key" mean that nobody looked at the text yet but you.

## The settings

On the page "Engine settings", heading "Field checks". A missing row is the default; a value the setting does not allow, which only a change by hand can make, is read as the default and logged as a warning.

| Setting | At first | What it does |
|---------|----------|--------------|
| `field-check-jev` | off | Lets the engine ask Jev. Only `on` is on, and it cannot be turned on without its key |
| `field-check-model` | off | The same for the AI model |
| `field-check-daily-calls` | 1,000 | The most calls a day to each service, over all copies of the engine, in UTC days. 0 stops them, as if both services were off. One participant can use a twentieth of it, and at least 10 |

## The release

- **Migration 31** (`20261226165834_T61FieldChecks`) adds four tables and nothing else. The previous release runs on the new schema: CI's upgrade rehearsal proves it. The migrate step prints the same lines as before.
- **It also carries T49 and T24** when they are in no release yet. Then T49's release rule holds: run it only while no outside user exists, or after the old copies have stopped. And suspend and reinstate nobody until they have (T24). The two notes are named in "A rollback past T61".
- **If it also carries T64's second pull request**, which drops the September counter's table (migration 32), deploy it only while the live release has T64's first pull request (release 19), and follow [T64's note](2026-12-26__devops__ops__t64-assistant-mark-and-counter-operator-note.md), "From release N+1 only". Release 19 runs on the new schema; release 18 does not, once the table is gone.
- **While it is rolling out**, the copy of the previous release accepts an offer whatever the hold says. No clean-up is needed: nothing can be on hold yet.
- **After it**, look at the page "Field checks": six kinds with "Starting setup", empty lists, both services "Off. No key is set for this service."
- **The restore test**: run it after the migrate step, never across it. The four tables are compared like any other.

## A rollback past T61

The previous release does not know holds or lists. It takes any text in a listing, refuses contact details in offer terms, and has no Release button. So **before** the rollback:

1. Set the end rule of every kind to "Allow", so that nothing new is held.
2. On the listings page choose the filter "has an open hold" and release every listing it shows. A listing left `Held` stays so under the previous release, where only an edit or a removal by its owner is possible; a paused one with an open hold can be resumed and its offers accepted.
3. Turn both outside services off, if they are on.
4. Roll back without the migrate step, as for the steps before: the previous release's migrate step refuses tables it does not know.

**When the same release also carries T24 and T49**, the rollback goes past them too, and [T49's note](2026-12-26__devops__ops__t49-ratings-operator-note.md) and [T24's note](2026-12-26__devops__ops__t24-reports-suspension-operator-note.md) have steps of their own. The order:

1. Steps 1 to 3 above, while the console still has them. Leave a listing on hold whose owner is suspended: the previous release shows the Active listings of suspended people in search again.
2. T49's: stop every outside write, and wait until every `deal-feedback` event is expanded.
3. Only when the release also carries T64's second pull request and the rollback goes to release 18 or earlier: make the counter's empty table again with the SQL of [T64's note](2026-12-26__devops__ops__t64-assistant-mark-and-counter-operator-note.md), "A rollback past N". Release 19 does not need it.
4. The rollback, once for all of them, without the migrate step.
5. T24's: what the previous release does with suspended people, blocks and reports, and what to look at after the return to a release with T24.

Forward again (where the counter's table was made again, follow T64's note first, "Forward again after that"): the lists, the chains, the switches and the holds are still in the database and count as the steps above left them. So set the end rules back from "Allow" and turn the outside services on again, where you had them so (the audit log has the earlier values). Then choose the filter "has an open hold" again: it shows the listings left on hold, also one that became Active meanwhile, whose offers cannot be accepted until you release it. With T24, look at the suspended people too, as its note says. A listing the previous release took in the meantime is not read again until its owner edits it.

## Before any text goes to another company: the owner's steps

**Until step 6 nothing of a user is sent anywhere.** Do Jev first; the AI model is the same with the names in brackets. The company's published terms, as read on 26 December 2026, are in section 5 of the task document, with what they leave open. Ask the company about those points before step 6.

**What can be sent from step 8 on.** A text in which the engine's own rules find an email address, a link or a phone number is never sent, and counts as allowed at that step, unless a word list of the chain refuses it. That is so also when the day's calls are used up, the service is paused or the text is too long for a call: such a text is stored, while an ordinary one takes the end rule. While the service is off, has no key or may make 0 calls a day, a text with a contact detail is treated as any other. A contact detail written another way, such as a number in words or a handle, can be sent.

1. Open the account with TypeSafe AI (Anthropic) and read its data agreement.
2. In the company's console set a monthly spending limit and make two keys: one for the test, one for the engine. Never paste a key into a chat, a document or the repository.
3. Approve the spend. At 1,000 calls a day with every call at its largest, it is about $0.70 a day for Jev and about $1.20 a day for the AI model. An ordinary listing costs a small part of that.
4. Say OK to one live run of the accuracy test, over made-up texts only, and run it yourself with the test key ([the tool's README](../../tools/Dealoware.FieldCheckTest/README.md) has the commands). It takes about three minutes; the tool says first what it costs at most, a few cents. Then delete the test key in the company's console.
5. Look at the result: it says "The run PASSED" or which line failed. A service that fails is not turned on, and the word lists stand. **A pass alone does not show that the service finds anything**: one that allows every text passes too. So read the table: of the 30 `wrong-kind` texts, how many were denied. If it is only a few, do not turn the service on.
6. Say OK to sending that company the words of a listing, its locations included, the intent of a start and the text of public notes (T47), an assistant's suggestion for them before its owner approves it. This OK is recorded.
7. Put the engine's key into the hosted service's secret store yourself, as `DEALOWARE_FIELD_CHECK_JEV_KEY` (`DEALOWARE_FIELD_CHECK_MODEL_KEY`), then approve the release that refers to it.
8. In the engine's console turn the service on in "Engine settings", then add it to the chains on "Field checks": Jev as in "A first chain" below, the AI model only to Description and facts.

**The Jev version.** The engine asks for `jev-1.14.0` unless `DEALOWARE_FIELD_CHECK_JEV_MODEL` names another. TypeSafe AI released `jev-1.16.0` on 16 December 2026 and says that it resists instructions hidden in a text better. Both can be run in step 4: set the variable for the second run. Use the better one, and name it in the hosted service's settings if it is not the default. Always name a fixed version and never an alias such as `jev-latest`: an answer that comes from another version than the one asked for counts as a failure.

## Running the services

**A first chain.** For the kinds Name, Description and facts, Properties and Location: step 1 "Word lists", stop on allowed and refused, next step on not sure; step 2 "Jev", the same; end rule "Allow". So a text Jev refuses is refused, and one it is not sure about, or that was not checked, is stored. Watch the log for some days, then change the end rule to "Hold for you" if you want to look at the doubtful ones yourself; with that rule a service that is down puts new listings on hold until it answers again. For the AI model use only the kind Description and facts: one call to it holds at most 11 texts (35 to Jev), and the descriptions are filled in last, so with all four kinds the description of an ordinary listing stays out and is stored unchecked.

**The log.** One line for each call, never with a text, a word, a key or a participant:

```
[FieldCheck] Asked jev: answered; kinds description 3, subject 1; answers fits 4; 312 ms; 1184 tokens in, 0 out.
```

| Warning, at most once a minute on a copy | Means | Do |
|------------------------------------------|-------|----|
| `The adapter jev failed (http-401)` or `(http-403)` | The key is refused | Replace the key |
| `(http-429)`, `(http-5xx)`, `(timeout)`, `(HttpRequestException)` | The service is too busy, down or slow | Nothing at once: after five failures in a row, of at least three different participants (you count as one), that copy of the engine leaves the service alone for a minute and tries again. One participant's failures alone never pause it. If it lasts, turn the service off |
| `(other-model:...)` | The service answered from another version than the one asked for | Name a version it still serves, after a new run of the test |
| `(not-readable)` | The answer has another form than the service documented | Turn the service off and report it |
| `(counter)` | The engine's own counter could not be reached, so no call was made | Look at the database |
| `The engine setting ... holds a value it does not allow`, `The stored chain of ... cannot be read` | A row was changed by hand | Save it again in the console |
| At the start: `DEALOWARE_FIELD_CHECK_... holds characters a key cannot have` or `does not hold the name of a model` | The variable is wrong, so the service stays locked | Correct the variable |

**A used-up day** writes no warning: the listings' texts are "not sure" with the reason `capped`. The day's calls, on the engine's database with a read-only session:

```sql
SELECT "Subject", "WindowStartedAt", "Count" FROM "SpeedWindows" WHERE "Kind" = 'field-check-day' ORDER BY "WindowStartedAt" DESC;
```

**To stop at once**: turn the service's switch off. The next write makes no call. **To replace a key**: make a new one in the company's console, put it in the secret store, restart the engine by the usual release, then delete the old one. **To end it**: turn the switch off, take the service out of the chains, then delete the key in the company's console and ask the company in writing to delete what it holds.
