# T22: the assistant doorway, an operator's note

For the operator of the engine. It covers the four settings of the assistant doorway, the one step done by hand at the public launch, and the log lines that show a stopped assistant. It follows the T22 task document, sections 2.5 to 2.10 and 4.5, and the General Plan's closing rule 6 (question 18 (a)). The README's section "The Assistant Doorway and Waiting Accepts (T22)" describes the doorway itself.

## Two tools more since T67, and the contact of a deal

The doorway has fifteen tools. T67 adds two to T47's thirteen:

- `start_negotiation`: an assistant starts a negotiation on a listing for its owner, by the code and every check of `POST /negotiations` (which stays closed to an assistant key). It counts toward the safety limit and toward the owner's own daily starts (the speed setting, 100 in 24 hours by default), and is its side's first call of the day on the negotiation it makes. A refused start counts toward the safety limit only. No guard judges a start, and it is no round.
- `list_negotiations`: the owner's negotiations, in pages. It counts toward the safety limit only.

No setting is new and none changes. `get_negotiation` can also answer the contact email the other party gave for a deal, only to an assistant that took part there and only on a call the Platform signed. When it does, one line more is logged, never with the address (below).

## The one step by hand: "every accept waits" off at the public launch

Until the public launch, every accept an assistant asks for waits for its owner, whatever the owner's strategy says. At the public launch (T46's row of the General Plan), the operator turns it off:

1. Sign in to the admin console as the CoreOwner.
2. Open "Engine settings". Under "The assistant", find "Every accept waits".
3. Change it from `on` to `off` and save. The page's version check refuses a save over a newer change; read the page again and repeat.
4. Check the audit viewer: one row, entity type `EngineSetting`, for the change.

It acts at once: the engine reads this setting inside each accept. From then on an accept waits only for the owner's own reasons (the strategy asks the owner, terms not listed, no strategy, no amount, after a stop). Turning it back `on` also acts at once. Only the exact text `off` turns it off: a missing row, or any other value, reads as `on`, so no fault turns it off by mistake.

Accepts already waiting stay waiting after the change; their owners still approve or reject them.

## The four settings

All four are on the console's "Engine settings" page, under "The assistant". Each is changed by its own form, as the speed limits are, with the page's version check, and each change writes an audit row. Behind the page: `PATCH /admin/api/settings/engine/<key>` with `{"value": ...}` and `If-Match`. None is seeded: a missing row means the default.

| Setting | Key | Default | Allowed | What it does | Read |
|---------|-----|---------|---------|--------------|------|
| Every accept waits | `assistant-every-accept-waits` | `on` | `on`, `off` | On: every doorway accept waits for its owner's approval (reason `everyAcceptWaits`). Off: an accept waits only for the owner's own reasons | In each accept; acts at once |
| The round limit | `assistant-rounds-per-negotiation` | 20 | 1 to 100 | The most places and counters one side's assistant may make in one negotiation. At the limit the side is stopped: one final move left (accept, decline or close), then nothing but a withdraw. Both owners are told (`doorway-stopped`, `round-limit`) | With the speed settings, at most a minute old |
| The daily call limit | `assistant-calls-per-negotiation-per-day` | 100 | 1 to 10,000 | The most doorway calls one side's assistant may make on one negotiation in a UTC day, reads and refused calls included. Past it: 429 `dailyLimit` until the next UTC midnight; that side's owner is told once that day (`doorway-stopped`, `daily-limit`) | The same |
| The safety limit | `assistant-calls-per-participant-per-day` | 1,000 | 1 to 1,000,000 | The most doorway calls of one participant, all its assistants and negotiations, in a UTC day, refused calls included. Past it: 429 `safetyLimit` for every doorway call of that participant until the next UTC midnight; the participant is told once that day (`doorway-stopped`, `safety-limit`) | The same |

With the defaults, a participant whose assistants are busy in more than ten negotiations at once meets the safety limit before any negotiation's daily limit. A counterparty that opens many negotiations with an owner makes the owner's assistant spend calls answering, so it can use up the owner's day. A value outside its range in the store is read as the default, and the engine says so in its log once a minute, as for the speed limits.

The repeat stop has no setting: when the same two amounts keep repeating in a negotiation, the engine stops both sides' assistants there (one final move each) and tells both owners (`doorway-stopped`, `repeat`).

## The log lines

Category `Dealoware.Api.Assistant.Doorway`, one Information line per doorway call:

```text
Doorway call: tool <tool>, assistant bot <bot ID>, target <negotiation, offer or listing ID, or none>, outcome <outcome>, <ms> ms
```

The outcome is `done` (a move or a start took effect), `waits` (an accept waits for its owner), `refused <reason>` (a refusal by the doorway's rules or limits), or the status code (for example `400`, `404`, `429` for the search limit, `503`). A read has no outcome word of its own and logs its status, `200`. The line never holds a value of the body, an amount, terms, a guardrail, a strategy's text, a search's words, a participant's sub, a name, an email or a key: a bot's ID and a negotiation's ID name no person.

**A stopped assistant** shows as these outcomes:

| Outcome | Meaning |
|---------|---------|
| `refused platformLimit` | The side reached the platform's round limit in that negotiation (its final move may still be left) |
| `refused repeatStop` | The repeat stop acted in that negotiation |
| `refused dailyLimit` | The side used its daily calls on that negotiation; it can act again after the next UTC midnight |
| `refused safetyLimit` | The participant used its daily doorway calls; every assistant of it is held until the next UTC midnight |
| `refused rounds` | The owner's own strategy's round limit, not the platform's |

To follow one assistant, filter on its bot ID; to follow one negotiation, on the target. Repeated `refused` lines from one bot with no `done` between them are an assistant looping on a bad call; the safety limit stops it at the end of the day's allowance.

Other lines:

- `Doorway: the contact of a deal given to assistant bot <bot ID>, negotiation <negotiation ID>` (Information, T67): a read answered the other party's contact email of a deal to that assistant.
- `Doorway counter could not be reached (<fault type>).` (Warning): the counters' store did not answer, and the doorway failed closed: the call is answered 503. Only a start that is already stored is still answered 200 (T67). Many in a row mean the database is in trouble.
- `Doorway fault: <exception type>` (Warning): a call failed with an unexpected exception and was answered 500, nothing committed. Only the type is logged.
- A participant key, a `full` bot key or a pass refused at the doorway (403) writes no doorway line; the speed limits count it.

## What else records the assistant

- A negotiation an assistant started has its bot's ID on the start's event (`EngineEvents.DoorwayBotId`, T67), shown to its owner only.
- Each move an assistant made has its bot's ID in the offer history (`OfferHistory.DoorwayBotId`, not shown to participants).
- Each waiting accept records its bot, its reasons, its status, and how it was decided (`pass`, `participant` or `full`).
- The settings' changes are in the console's audit.
- The counters' rows (`SpeedWindows`, kinds `doorway-day` and `doorway-safety`) hold a negotiation's ID with a side letter, or a participant's ID, and are deleted after two days.

T22 adds no alert: a counter that cannot be reached fails closed (503), and each refusal is logged with its reason.
