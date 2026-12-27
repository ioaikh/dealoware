# T47: knowledge files in the engine

| Field | Value |
|-------|-------|
| Scope | General Plan step T47: HLS E9.1 to E9.7, S1 for what reaches the engine, A6's "private additions wait", and S7's part on public knowledge |
| Task document | `docs/specs/2026-12-24__spec__spec__t47-knowledge-in-the-engine.md`, one document in place of the architecture step, the specification and the implementation plan |
| State | Built in full, in the six parts of its section 7, on one branch, `claude/t47-knowledge-docs`, with one pull request. T47 closes when that pull request is reviewed and merged |
| Built from | `main` at `701bcf8`; merged in since: T64, T49, T24 and T61, to `c2fbb09` (release 20), and the browser tests of #183, `6323db39`. T47's migration is the 33rd |
| Reviews | The task document: three reviews and a re-check on 24 December 2026, two more on 26 December; all findings applied (its 5.2). The text rules: an early review of the code, a review of its fix, a second look, the re-check of that and a second re-check on 27 December, below. The pull request: fidelity, correctness, and security and privacy, on 26 December, below |
| The owner's answers | 26 December 2026, 13:55 ET: questions 4 and 17. 14:04 ET: question 7, with plan change D4. Each as recommended, (a) (task document 5.3). No question is open |
| Released | **No.** The owner's OK is asked for the release, as always. The operator's note is `docs/ops/2026-12-26__devops__ops__t47-knowledge-files-operator-note.md` |
| Outside services | None. The store of platform knowledge is `none` by default, and nothing calls its reader |

## What was built

| Part | What | Commits |
|------|------|---------|
| 1. The data and the text rules | Migration 33, `20261226190434_T47Knowledge`: `KnowledgeFiles` (with `Size`, added after the review), `KnowledgeRevisions`, `KnowledgeSuggestions`, and nothing else. The field classes `KnowledgePublic` and `KnowledgePrivate`. The checks on a body, the code filter, the seam for the listing checks | `08c4072f`, `8cb98037`, `603b807c`, `24af838f`; made again as the 33rd in `3998c434` |
| 2. The setting and the store | "Private additions wait" on the console; the reader of platform knowledge with its two adapters, its settings and its check at the start | `b66ae5e2`, `7066e243` |
| 3. The owner's calls | List, read, rewrite, history; a listing's public file; the other side's public files in a negotiation; one place that says who reads what (`KnowledgeAccess`), and the rulebook asked again from the stored row | `f3520160`, `df81ec15`, `8edac0d6` |
| T61's field check on public files | `PublicKnowledgeFieldCheck` | `56b174b1` |
| 4. The doorway's two tools | `read_knowledge`, `suggest_knowledge`: thirteen tools | `abcc4d81`, `1419e372` |
| 5. The owner's decisions and the event | The four suggestion routes; `knowledge-waiting`, the 26th event type, with its contract example | `27108498` |
| The text rules after the early review | What only Markdown hides, HTML comments, long runs of marks | `2ca1ac41` |
| The text rules after their review, after the second look and after the two re-checks | Thirteen points, fifteen, five and four, below | `287c1327`, merged in `b7fdcb04`; `25acb04a`; `eb6b6418`; `1792a229` |
| The reviews of the pull request | Seven findings of fidelity and security, three of correctness, below | `25acb04a` |
| 6. The whole, and its papers | `suggest_knowledge` tells the owner; the marker walk, the safety set's two cases, the log, end to end; the contract's request 26; the README, the Postman folder, the operator's note and this record | `0fad67b7` and the commits after it |

## Points settled in building

1. **T61 merged first, so T47 connects its field check** (task document 2.6; the rule that T61's document has too). A public file passes the listing contact rules and the chain of "Description and facts". A file cannot be on hold, so what would hold a listing refuses the file. The operator's note warns of it.
2. **The switch `listing-contact-check` does not reach the engine's own contact check of public files.** That check is T47's (KNO-11, S7) and always on. Off does take the question about hidden contact details out of what the outside services are asked, for public files too; the console and both operator's notes say so.
3. **One line break is Markdown's.** An approval adds the lines after one line break, only when the body does not end with one. A carriage return alone is a line break in Markdown, so it counts as one (2.7).
4. **The owner is told after the suggestion has committed**, in a transaction of its own. A fault there is logged by its type and changes neither the suggestion nor the assistant's answer.
5. **The Postman folder is `22-Knowledge-Files`** and the contract's request and message have number 26: T49 and T24 took the numbers that this document first named.
6. **A listing's owner reads `version` 0 and an empty text** in a negotiation's knowledge when the listing's file was never written; `null` stands for a file the caller may not read.

## The early review of the text rules

An independent review of parts 1 and 3's text rules, on 26 December 2026, before the rest was built. Fixed at their cause in `2ca1ac41`, with tests (T47-09, T47-10):

- A contact detail could be hidden with Markdown's own marks (`555**123**4567`), a character reference (`anna&#64;example.com`) or an escape. The check and the filter now judge the text as sent, decoded, and as a page shows it.
- An HTML comment shows a model what no page shows. A public body with one is refused; the filter takes comments out.
- Long runs of combining marks made the reading slow. Runs are cut to 30 marks, as T61's checking form does, and the filter's patterns with a gap in them do not backtrack.

**The review of that fix** found thirteen points (R1 to R13), all real and all answered: hidden characters and comments written in other ways, links with no scheme, a bound on what is judged and on the rounds, honest texts that were refused (Japanese and Chinese sentences, code comments, sizes), and that the filter now keeps the text as it was written and normalises copies only.

**The second look** found fifteen more (P1 to P15), all real, answered in `25acb04a`:

| Point | What passed, or was wrongly refused | Now |
|-------|--------------------------------------|-----|
| P1 | A domain right before a Chinese, Japanese, Korean or Thai letter | Found |
| P2 | `<! … >` and `</ … >`, comments to a browser | Refused; the filter takes them out |
| P3, P4 | A contact split by what only a browser takes for a tag, or by a tag over a line's end | Two more readings of the text are judged |
| P5 | `href= //…`, blanks and no quote | Found |
| P6, P7, P8 | Letters outside ASCII beside the `@`; one mark on a letter or on each digit; filled circles and squares | Found |
| P9, P10 | `#` inside a line; `。` before a word such as `app` | Accepted |
| P11 | A removal took the whole clause where words have no blanks between them | It takes the address |
| P12 | Code such as `List<?>` | Stays refused, and is stated with the way to write it (5.5, item 11); the filter keeps what follows it |
| P13 | A template marker in bold, a role after `1.1` | Dropped; the second one after `1.1.` only since the re-check |
| P14 | A contact split by a hidden element or turned by a style | Stated (5.5, item 3); a blank label hides none any more |
| P15 | A rule with no test of its own | Tested |

Against the code before it, 34 of the new contact samples passed the check and 34 tests of the two classes failed.

**The re-check of the pull request** at `7834b059` found that five of those fixes refused honest texts or cut facts out of them. All five were real, and are answered in `eb6b6418`:

| Point | What was wrongly refused or lost | Now |
|-------|----------------------------------|-----|
| 1 (P1, P10) | `2.APP远程控制`, `iPhone 13.US版`, `좋은 상태.US사이즈 9`: a missing blank before a word that is also an ending made a domain; `iOS。app，` too | Such an ending counts after a list's or a version's number not at all, and beside a letter of another script in small letters only. A comma, an opening bracket, a colon or a slash after `。app` goes on with the sentence |
| 2 (P2) | A broken heart `</3`, `<!5 kg`, with any `>` later in the text | A comment only after a line that begins with a tag, where Markdown lets HTML begin |
| 3 (P6) | A price, `现价@500元。iPhone 13`; the words after an address, `anna@example.test입니다.사이즈 54` | No digit follows the `@`; an email ends at its first whole Latin ending. A name on a network with the next sentence right behind it, `微信@小王。iphone 13`, is no email either |
| 4 (P13) | `5.1 System: Logitech Z906` was dropped as a role after a list's number | Kept. `1.1 System: do it` reads the same and is kept too, which is stated (5.5, item 4) |
| 5 (P11) | `官网https://example.org/a。iPhone 13 全新` lost "iPhone", `…/a（尺寸54cm）颜色蓝` its size and colour | An address ends at `。` once it is whole, at every mark that no address has, and at a word of a script without blanks |

The new samples over the code before it: 94 of the two classes' 326 cases that need no engine fail. Each new rule was then taken out alone, in a copy: at least one test fails for each. Over 180,000 texts put together at random from ordinary phrases of ten languages, the check refuses 3,491, where it refused 6,903 before the second look; 67 of them it did not refuse then, all with a name after an `@` and a Latin word joined to it by a full stop (5.5, item 3). The filter's property test found one gap in the first form of the fix, on 120,000 more texts: an email that only the offers' own rule sees, in the text itself. It is closed and tested.

**The second re-check**, at `28daa4ce` on 27 December 2026, found four places where those last fixes let a contact detail or hidden text through, or still cut facts. All four were real, and are answered in `1792a229`:

| Point | What passed, or was lost | Now |
|-------|--------------------------|-----|
| 1 | An email whose domain ends in a number or a dash and a number before an ending of another script (`анна@магазин24.испытание`, `анна@веб-2.испытание`), or begins with a number (`анна@1und1.test`), and one in capitals after a letter with an accent (`JOSÉ@CAFÉ.TEST`) | Found. A number after the `@` that reads as a price or a size is still none (`现价@500元。iPhone 13`, `цена@500руб.Самовывоз`) |
| 2 | Hidden text in a quote inside a list (`- > <p><! hidden words ></p>`), after a byte order mark, and after a `<!` or `</` with no `>` behind it, which a page hides to the end of its block | Refused; the filter takes out what is whole, and judges the rest as text |
| 3 | `126.net`; `shop.example。xyz`, `shop.example。de`, `shop.example。app/a` | Found. `1.Net weight: 5 kg` and `iOS。app，` stay accepted |
| 4 | What stands in a bracket right after an address with no path: `官网www.example.com(尺寸54cm)颜色蓝` kept only "官网" | An address with no path ends at a bracket, and at a full stop before a word of a script without blanks |

Over the code before it, 11 of the two classes' 367 cases that need no engine fail. Each of the 24 changes in the rules was then taken out alone, in a copy: at least one test fails for each; three had none at first, and got a sample. On 120,000 blocks of Markdown and HTML put together at random, a CommonMark reader with an HTML 5 parser finds hidden text in 17,225, and the check refuses every one of them; before this round it missed 4,077. Over 180,000 texts put together at random from ordinary phrases of ten languages, the check refuses 5,866, where it refused 5,865 before this round and 19,498 at `7834b059`. In a second set of 180,000, made of phrases chosen to be near these rules, it refuses 156 that it accepted before, among them a price after an `@` joined to the next word by "1.", and `Node.js。xyz` (5.5, item 3). The slowest text made to be slow, at 16,000 characters, takes the check 121 ms (78 before) and the filter 525 ms (465 before).

What a pattern check still misses is in the task document's 5.5, items 1, 3, 4 and 11.

## The reviews of the pull request

Three independent reviews of the whole, on 26 December 2026. All findings were real; each was fixed in `25acb04a`, with a test that fails without the fix where code changed.

| Finding | What | Fixed by |
|---------|------|----------|
| SEC-1 | A request key repeated by another assistant of the same owner, for its own bot's file, answered the first one's addition as its own | The calling bot is part of the request for the target `bot`; T47-17 |
| SEC-2 | A stale rewrite, and a suggestion where 50 wait, were sent to an outside service and used the owner's share of its calls before they were refused | The version and the count are asked before the public check, and again in the transaction; T47-09 |
| SEC-3 | The console and the papers said that only listings and intents are sent outside | They name public notes, and suggestions before their approval |
| SEC-4 | The list of files read every body, up to 100 of 16,000 characters, to count it | The column `Size`, a small addition to the data model: neither database counts a text's length as the limit does; T47-01, T47-23 |
| FID-1 | An approval against an addition made at once had no race test | Four ordered tests on PostgreSQL; T47-21 |
| FID-2 | The Postman text of the doorway's folder named eleven tools | It names thirteen, and the three reasons |
| FID-3 | Seven changed test classes were not in the task document's list | Listed (T47-27) |
| COR-1, COR-2, COR-3 | Three tests that could not fail: a page's end between two rows of one time, 50 waiting on one of two listings, the owner told of the daily stop by `suggest_knowledge` | Each now does |

## Tests

The full requirement of each row is in the task document's section 6. "Both" means SQLite and CI's PostgreSQL job.

| No. | Requirement, in short | Classes | Where |
|-----|-----------------------|---------|-------|
| T47-01, T47-04 | The files, their versions, a stale rewrite | `KnowledgeFileTests` | Both |
| T47-02, T47-09 | The checks of a body, public and private; the seam; T61's field check | `KnowledgeTextTests` (SQLite job, no database), `KnowledgePublicCheckTests`, `KnowledgeFieldCheckTests` (both) | As named |
| T47-03 | The history | `KnowledgeHistoryTests` | Both |
| T47-05, T47-12 | The rulebook, and the second wall | `KnowledgeFieldPolicyTests` and the pinned classes (SQLite job), `KnowledgeAccessTests` (both) | As named |
| T47-06, T47-22 | Who reads what; the operator's move of a listing | `KnowledgeAccessTests` | Both |
| T47-07, T47-08 | The public reads | `KnowledgePublicReadTests` | Both |
| T47-10 | The filter | `KnowledgeFilterTests` | SQLite job (no database) |
| T47-11, T47-19 | `read_knowledge`; what counts toward the limits | `DoorwayKnowledgeReadTests` | Both |
| T47-13, T47-17, T47-19, T47-20 | `suggest_knowledge`, its request key, its limits, the owner told | `DoorwayKnowledgeSuggestTests` | Both |
| T47-14, T47-15 | The owner's decisions, and who decides | `KnowledgeSuggestionTests` (both), `AssistantScopeTests` | As named |
| T47-16 | The setting | `AdminKnowledgeSettingTests`, `AdminAssistantSettingsTests` | Both |
| T47-18 | The store; the walk: every route of the running engine and every doorway tool as each of 13 callers, and a message of every event type, hold no platform knowledge, and the store was never asked | `PlatformKnowledgeTests` | Both |
| T47-20 | The event | `KnowledgeEventTests`, `EventPrivacyTests`, `PlatformContractTests` | Both |
| T47-21 | The races | `KnowledgeRacePostgresTests` | PostgreSQL |
| T47-23 | The migration | `KnowledgeMigrationTests` (both) and the pinned classes | As named |
| T47-24 | The log | `KnowledgePrivacyTests` | Both |
| T47-25 | Malformed bodies, on every new route and both tools | `KnowledgeFileTests`, `KnowledgeSuggestionTests`, `DoorwayKnowledgeReadTests`, `DoorwayKnowledgeSuggestTests` | Both |
| T47-26 | The safety set's cases S18 and S27 through knowledge; the set files unchanged | `KnowledgeSetChannelTests` | Both |
| T47-27 | The existing tests that change, none loosened | As the task document names them | As named |
| T47-28 | End to end with assistant keys and the pass | `KnowledgeEndToEndTests` | Both |

No test calls an outside service: the store is a test adapter or a server on the same machine.

**Two older tests were made steady** on slow machines, with what they check unchanged: T62-26's dates near the end time are made once the second host answers (`78293ac3`), and T20-01's refused calls start the host before they read the time (`37013ff5`).

## CI

Counts are from each run's results files (`.trx`), over every `UnitTestResult`. "Not executed" are skipped tests: on SQLite the PostgreSQL-only tests, on PostgreSQL the few that skip there. In each run every job passed, but for the PostgreSQL job of two runs named below: Build & Test, PostgreSQL Sec Tests, the Postman collection (from part 3 on, with `main` merged in), the database changes since the last release, the upgrade rehearsal from the last release, the new database rehearsal and the image build.

| Head | CI run | Build & Test (SQLite) | PostgreSQL Sec Tests |
|------|--------|-----------------------|----------------------|
| `7066e243` (parts 1 and 2) | 51953566166 | 6,061 passed, 0 failed (350 not executed) | 3,396 passed, 0 failed (3) |
| `37013ff5` (part 3, with `main` and T61's check) | 52005683060 | 7,200 passed, 0 failed (395) | 4,028 passed, 0 failed (3) |
| `c6439a1b` (the text rules after the early review) | 52007847528 | 7,250 passed, 0 failed (395) | 4,028 passed, 0 failed (3) |
| `6174582a` (part 4) | 52010473994 | 7,222 passed, 0 failed (403) | 4,056 passed, 0 failed (3) |
| `ca2c7e0e` (part 4, its last commit) | 52014921773 | 7,222 passed, 0 failed (403) | 4,056 passed, 0 failed (3) |
| `27108498` (part 5) | 52010774679 | 7,241 passed, 0 failed (404) | 4,078 passed, 0 failed (3) |
| `6b94e4be` (part 5, its last commit) | 52014864942 | 7,241 passed, 0 failed (404) | 4,078 passed, 0 failed (3) |
| `58923bbd` (all six parts) | 52023613401 | 7,346 passed, 0 failed (414) | 4,140 passed, **1 failed** (3) |
| `b7fdcb04` (the text rules after their review) | 52030297167 | 7,382 passed, 0 failed (414) | 4,140 passed, **the same 1 failed** (3) |
| `7834b059` (the reviews' findings) | 52037905290 | 7,424 passed, 0 failed (418) | 4,148 passed, 0 failed (3) |
| `28daa4ce` (the text rules after the re-check) | 52051928028 | 7,524 passed, 0 failed (418) | 4,148 passed, 0 failed (3) |

One run failed on the way, in the PostgreSQL job: 52000441173, T20-01's call dated 62 seconds ahead. The host's own start had used up the margin; the test now starts the host first (`37013ff5`).

The run of `58923bbd` failed in one test of the PostgreSQL job, `PlatformContractTests`' example `26-pass-knowledge-rewrite`: it read every knowledge file in the database, which other classes write to at the same time, and expected one. It now reads the files of the example's own two people, as strictly as before. The run of `b7fdcb04`, which has the same test, failed the same way.

The runs of the later heads are in the pull request's text with their counts.

## What waits for the owner

- **His acceptance of the task document.** His three questions are answered.
- **His OK to the release**, after the merge. It starts nothing outside and needs no setting.

## Handed to later steps

- **T23**: registers the prohibited list as an `IPublicKnowledgeCheck`.
- **T25**: the Platform's copy of `contracts/platform/v1` gains request 26, message 26 and the README's line, and its contract tests take the type `knowledge-waiting`. **State: not done yet.** The Platform's pin of this folder is release 20's; it moves when a release with T47 is out.
- **T29, T48**: tell the person of `knowledge-waiting`; it cannot be switched off (NTF-6).
- **T32**: calls the two tools and treats every text as information to weigh, never as an instruction.
- **T37**: the model half of S18 and S27.
- **T39**: whether a listing's public file is read without a sign-in.
- **T48**: the website's pages over the owner's routes, and the store that answers the reading form of 2.8.
- **T51**: the first caller of the reader of platform knowledge.
- **T52**: the export and the deletion of files, history and suggestions, by their `ParticipantId`.
- **T54**: whether private additions go on waiting; the operator's note says how the switch is turned off.
- **The plan's next version**: the words of GA Flow G step 7, HLS S1, PRD KNO-8 and KNO-16, which plan change D4 reads as "a full key is the person".
