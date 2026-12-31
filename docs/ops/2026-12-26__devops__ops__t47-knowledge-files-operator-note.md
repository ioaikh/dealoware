# T47: knowledge files, an operator's note

For the operator of the engine. It covers the setting "Private additions wait", the connection to the store of platform knowledge, the log lines, the release that carries T47, and a rollback past it. It follows the T47 task document (`docs/specs/2026-12-24__spec__spec__t47-knowledge-in-the-engine.md`), sections 2.8, 2.9, 2.15, 3.7 and 4.5. The README's section "Knowledge Files (T47)" describes the calls and who reads what.

**In short.** A person, each of their bots and each of their listings has two files of text, one public and one private. An assistant reads them and suggests additions, which wait for its owner. The release needs no new setting: the console has one new switch, which starts on, and the store of platform knowledge is off.

## What the release changes

| For | Change |
|-----|--------|
| A person | Their own files, to read and rewrite, with the history; what their assistants suggested, to approve or reject |
| Whoever a search shows a listing to | The listing's public file, beside the listing |
| The other party of an open or paused negotiation | The person's public file, and that of an assistant of theirs that made a move there |
| Assistants | Two tools more at the doorway, `read_knowledge` and `suggest_knowledge`: thirteen in all (fifteen since T67). Their calls count toward the safety limit and, when they name a negotiation, the daily limit, as every doorway call does |
| The Platform | One new event type, `knowledge-waiting`, to one person at a time and at most once a day each |
| You | One switch on "Engine settings". No page shows a knowledge file |

No answer that existed before changes.

## The setting "Private additions wait"

Sign in to the console as the CoreOwner, open "Engine settings"; it is the last one under "The assistant" (`assistant-private-additions-wait`).

- **On, as at first**: what an assistant suggests for a private file waits for its owner, as for a public one.
- **Off**: what it suggests for a private file is added at once, after the cleaning by code. The owner sees every such addition, with the bot that made it, in the file's history, and can rewrite the file. A full file takes nothing more: the addition then waits.
- **What it suggests for a public file always waits**, whatever the switch says. No setting changes that.

**When to turn it off.** Not in the beta. T54 decides at the end of the beta whether private additions go on waiting; this is then done by hand, once:

1. Open "Engine settings", "Private additions wait", and choose "Off". Save.
2. Look at the audit log: one row for the change.
3. Nothing that waits already is added by it: those stay for their owners to decide.

A change acts at the next suggestion. A missing row is on, and so is any stored value but the exact text `off`. A value that is neither word, which only a change by hand can make, is read as on and logged as a warning at most once a minute.

## The store of platform knowledge

What the platform itself notes about people, bots and listings goes into a secure store of its own, which T48 builds. The engine has a reader for it and nothing calls that reader yet (the first caller is the review queue of T51). No route, doorway tool or event ever gives such a note to a person or a bot. **Until T48, leave the three settings unset.**

| Setting | Value |
|---------|-------|
| `DEALOWARE_PLATFORM_KNOWLEDGE_ADAPTER` | Unset or `none`: no store. `https`: a store that answers the reading form in the README |
| `DEALOWARE_PLATFORM_KNOWLEDGE_ADDRESS` | With `https`: its address, `https://` only, with no user name, query or fragment |
| `DEALOWARE_PLATFORM_KNOWLEDGE_KEY` | With `https`: its key. A secret: it goes into the hosted service's secret store, never into a plain setting, a chat or the repository |

At the start the engine writes one line, `[PlatformKnowledge] Adapter: none` (or `https`), and never the address or the key. **An address set without the adapter shows as `none`**, so look at this line after a change. A wrong setting stops the start (exit code 1) with one of these; each names the setting and never its value:

| Message | Do |
|---------|----|
| `DEALOWARE_PLATFORM_KNOWLEDGE_ADAPTER must be none or https.` | Correct the name |
| `DEALOWARE_PLATFORM_KNOWLEDGE_ADDRESS must be set when DEALOWARE_PLATFORM_KNOWLEDGE_ADAPTER is https.`, or the same for `..._KEY` | Set it, or go back to `none` |
| `DEALOWARE_PLATFORM_KNOWLEDGE_ADDRESS must be an https:// address with no user name, query or fragment.` | Correct the address |
| `DEALOWARE_PLATFORM_KNOWLEDGE_KEY must be visible ASCII characters with no space.` | The key was copied with a space, a line break or a special character |

The start does not call the store, so a store that is down stops nothing.

## The checks of public files and the page "Field checks"

A public file is checked as a listing's description is, with the word lists and the chain you set for the kind "Description and facts" on the page "Field checks" (T61's note, `docs/ops/2026-12-26__devops__ops__t61-field-checks-operator-note.md`). Four things differ:

- **The prohibited list is read first** (T23): a word that would hold a listing refuses the file too ([T23's note](2026-12-28__devops__ops__t23-photos-and-listing-checks-operator-note.md)).
- **Nothing is put on hold.** A file has no such state, so where a listing would be held for you, the text is refused. Think of it before you choose "Hold for you" for descriptions: with only the word lists in the chain, it refuses nearly every public file.
- **Hidden characters and HTML comments are refused** in a public file whatever the lists and the chain say. Contact details are not: since T23 (the owner's decision of 28 December 2026) they are the writer's to give, in a public file as in a listing. What an assistant suggests is still cleaned of them before it waits.
- **Once an outside service is on, the text of public files goes to it too**, also what an assistant suggests for one, before its owner has approved it. So the owner's OK in T61's list, item 6, names public notes. Each call counts in the calls of the day and in the share of the person who writes. Nothing is sent for a write that is refused anyway: a rewrite from an old version, a suggestion where 50 wait already, an approval for which the file has no room.

A file stored earlier is not read again when you change a list or a chain, until its owner rewrites it or approves an addition.

## The log lines

One line for each rewrite, suggestion and decision, never with a text, a person or a listing's ID. Information, but for the last three:

| Category | Line | Means |
|----------|------|-------|
| `Dealoware.Api.Knowledge` | `Knowledge rewritten: participant public, version 3, 412 characters, by pass` | An owner's rewrite. `by` is `participant`, `full` (a bot with a full key) or `pass` (the website) |
| `Dealoware.Api.Knowledge` | `Knowledge rewrite refused: listing public, by participant: Public knowledge cannot contain hidden characters.` | A check refused the text. For a refusal of the field checks the line ends with `a registered check of public text`, since their own sentence could quote the text |
| `Dealoware.Api.Knowledge` | `Knowledge suggestion approved: listing public, version 4, 520 characters, by pass` | The lines are in the file |
| `Dealoware.Api.Knowledge` | `Knowledge suggestion rejected: participant private, by pass` | |
| `Dealoware.Api.Knowledge` | `Knowledge suggestion's decision refused: ...`, with the reason | It no longer waits, the file would be too long, or a check refused the new text |
| `Dealoware.Api.Assistant.Doorway` | `Knowledge suggestion: assistant bot <bot ID>, participant private, 2 lines kept, 1 dropped, outcome waits` | What an assistant suggested. The outcome is `waits`, `done` (added at once) or `refused` with `nothingKept`, `publicCheck` or `suggestionsFull` |
| `Dealoware.Api.Assistant.Doorway` | Warning `Doorway fault: <type>` | A fault; the assistant was answered 500 and nothing was stored |
| The teller's | Warning `The owner could not be told that a suggestion waits (<type>); the suggestion stands.` | The event was not written. The suggestion waits all the same, and the next one that day tells the owner |
| The settings' | Warning on `assistant-private-additions-wait` | A row was changed by hand: save it again in the console |

Many `nothingKept` lines from one bot mean that its model files instructions or contact details and not facts; `suggestionsFull` means that its owner does not look at what waits. Neither needs you: the limits bound both.

T47 adds no alert.

## The release

- **Migration 33** (`20261226190434_T47Knowledge`) adds three tables, `KnowledgeFiles`, `KnowledgeRevisions` and `KnowledgeSuggestions`, and nothing else. The live release is release 20 (`c2fbb09`), with 32 migrations; it runs on the new schema, as CI's upgrade rehearsal from the last tagged release proves. The migrate step prints the same lines as before.
- **While it is rolling out**, the previous release's copy answers 404 on the new routes and `TOOL_NOT_ALLOWED` for the two tools. If it holds the delivery lease when a `knowledge-waiting` is recorded, that one message goes to nobody. No clean-up is needed for either.
- **After it**, look at "Engine settings": "Private additions wait" is on. And at the start-up line of the store: `none`.
- **The restore test**: run it after the migrate step, never across it. The three tables are compared like any other.
- The owner's recorded OK is asked, as for every release.

## A rollback past T47

The previous release, release 20, does not know the tables. Nothing needs to be done before the rollback:

1. **Roll back without the migrate step**, as for the steps before: release 20's migrate step refuses tables it does not know (exit 1, and it changes nothing). Leave the three tables in place.

What release 20 then does:

| Subject | Under release 20 |
|---------|------------------|
| Files, their history and suggestions | Stay stored; nobody reaches them. The routes are 404 |
| The doorway | `TOOL_NOT_ALLOWED` for the two tools; the other eleven as before |
| A `knowledge-waiting` recorded and not yet sent | Goes to nobody. The owner finds what waits once T47 is back |
| The setting | Its row stays, unused |
| `dbcheck` and the restore test | No restore test can pass while release 20 serves on this schema: its lists do not know the three tables |

Going forward again needs nothing: files, history, suggestions and the setting are as they were left.

**When the rollback goes past release 20 too**, the steps of the releases before hold, and T61's note has their order ([its part "A rollback past T61"](2026-12-26__devops__ops__t61-field-checks-operator-note.md)). T47 adds no step to them:

1. T61's steps 1 to 3: the end rules to "Allow", the listings on hold released, both outside services off.
2. [T49's](2026-12-26__devops__ops__t49-ratings-operator-note.md): stop every outside write, and wait until every `deal-feedback` event is expanded.
3. Only to release 18 or earlier: make the September counter's empty table again with the SQL of [T64's note](2026-12-26__devops__ops__t64-assistant-mark-and-counter-operator-note.md). Release 19 does not need it.
4. The rollback, once for all of them, without the migrate step.
5. [T24's](2026-12-26__devops__ops__t24-reports-suspension-operator-note.md): what the older release does with suspended people, blocks and reports.

**Forward again after that**: follow "Forward again after that" of T64's note, with one difference. Release 20's own migrate step refuses T47's three tables, as release 19's refuses those of T49, T24 and T61. So where that note deploys release 20, deploy the newest release that has T47 instead.
