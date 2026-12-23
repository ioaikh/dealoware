# T11 — Specification: search

| Field | Value |
|-------|-------|
| Task | T11 of the General Plan, version 9 (Stage 1): search with a text index, filters and pages |
| Date | 2026-11-29 |
| Implements | High Level Specification, version 10, items **E2.1** and **E2.3**, and nothing else |
| Follows | The [T11 architecture step](../architecture/2026-11-29__sa__architecture__t11-search.md): fits the General architecture, version 10, whose section 3.7 lists the three changes to what is built (C13, C14 and C15) and whose section 6 carries the design |
| Followed by | The [T11 implementation plan](../plans/2026-11-29__devplan__plan__t11-search.md) |
| The owner's answers | All five questions of the architecture step were answered on 29 November 2026 (section 1.3). Three named limits were accepted by the owner on 29 November 2026 at 18:08 ET (section 5.10, items 7 to 9). The known limits of speed at 10 million listings, and the time limit, by PRD decision 87 (2 December 2026, 15:08 ET) and PRD decision 90 (3 December 2026, 04:29 ET and, after a correction, before 06:36 ET), are in section 10.2 ("Known limits at 10 million listings"). |
| Corrected at T11's close | Where the build departed from this text with a reason that its reviews accepted, or a review asked for the text to say what was built, the text now says it. Each such place is marked "Corrected at T11's close": sections 1.1, 5.1, 5.5, 5.10, 6.2, 7.6, 9.4, 9.5, 10 (its opening), 10.1, 10.2 (rule 6, the time limit as the owner decided it, and the known limits at 10 million listings), 13.3, 13.5 to 13.8, 17, and tests T11-38 and T11-54. No other rule changed. |
| Where it is kept | In the public engine repository, by General Plan rule 6. The private plan documents are cited by name, version and item or section number only. |

Short names: **HLS** is the High Level Specification, version 10. **GA** is the General architecture, version 10. **GP** is the General Plan, version 9. **PRD** is the Product requirements, version 11. "Architecture step" means the T11 architecture step. **The first measurement** is the groundwork run of 29 November 2026 on 10 million made-up listings (architecture step, section 4.4); its record is kept privately, and only its results are cited here. Code is cited as `file:line`.

## 1. Scope

### 1.1 What T11 builds

| HLS item | In short | Sections |
|----------|----------|----------|
| E2.1 | The search call: its parameters, its refusals and its answer | 3 |
| E2.1 | Who is shown: only Active listings, never an owner, not the caller's own listings | 4 |
| E2.1 | Search by words over name, description, properties and intent | 5 |
| E2.1 | Two orders, newest and best match, and pages by a cursor | 6, 8 |
| E2.1 | Filters: intent, category, state, city, ZIP, a value range, a time window | 7 |
| E2.3 | The text and the word list on the listing row, the word index and the filter indexes | 9, 12 |
| E2.3 | The proof that newest-first searches meet the speed target on 10 million listings | 13 |
| E2.1, E2.3 | What one call may cost, and what is kept out of logs and traces | 10, 11 |

HLS version 10 splits E2's finish line. T11's part is the signed-in search, inside the speed target, proved locally. GA version 10 and HLS version 10 were written on 29 November 2026 and waited for the owner's acceptance; no T11 piece was built before he accepted both (architecture step, section 8.1). *(Corrected at T11's close: he accepted both on 29 November 2026, before the first piece was started.)* Section 16 lists the tests for each rule.

### 1.2 What T11 does not build

The [architecture step, section 5](../architecture/2026-11-29__sa__architecture__t11-search.md#5-boundaries) lists each item left out and the task that builds it. Section 17 repeats them with what T11 leaves ready. In short: search without sign-in (T39), starting a negotiation from a result (T12), lists of negotiations and offers in pages (T15), speed limits (T18), key scopes (T20), search through the assistant doorway (T22), suspended participants (T24), the load test (T43), order by score (T51).

### 1.3 The owner's answers

The architecture step, section 8.2, asked five questions. All were answered on 29 November 2026. They are recorded as PRD version 11, decisions 75 to 78, and GA version 10, changes C13 to C15. A rule that rests on an answer is marked **(question n)** where it is stated.

| Question | Answer | Rules here that rest on it |
|----------|--------|----------------------------|
| 1. How search matches words | Whole words, plus the start of the last word (05:51 ET) | 5.3, 5.5 |
| 2. A local proof of the speed target | Yes (08:32 ET) | 13 |
| 3. What comes with question 1 | Yes (08:32 ET): every word, in any order; English word rules; the start-of-word match for a last word of 3 letters or more; the known gap; accented letters folded; a very common word matched as a start of a word when typed alone, and left out after other words | 5.1, 5.3 to 5.6 |
| 4. Own listings, and the first page | Yes to both (08:32 ET) | 4, rule 4; 8.1 |
| 5. Best match on a word that very many listings hold | Best match is exact over all matches, with no bound. The speed target covers newest-first searches. A best-match search that runs past the time limit is refused (10:07 ET). | 6, 10.2, 13 |

## 2. Words used here

| Word | Meaning |
|------|---------|
| Listing | What the code calls an *artifact*. The route keeps the name `/search/artifacts`. |
| Caller | The signed-in participant who sends the search. Their ID is the `sub` that the sign-in helper returns (`src/Dealoware.Api/Auth/AuthHelper.cs:28-60`). |
| Search text | The value of the `q` parameter. |
| Word | A run of the letters `a` to `z` and the digits `0` to `9`, cut from the search text by the rule in section 5.1, after accented letters are folded. |
| Fold | To replace an accented letter by its plain letter: `é` becomes `e`. Section 5.1 gives the fixed table. |
| Digit | One of `0` to `9`, and no other character, everywhere in this document. |
| Character (in a length) | One UTF-16 unit, which is what the engine's length checks count today (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:55`). Most characters are one unit; some, such as emoji, are two. |
| White space | One of these characters, and no other: U+0009 to U+000D, U+0020, U+0085, U+00A0, U+1680, U+2000 to U+200A, U+2028, U+2029, U+202F, U+205F, U+3000. It is the set the engine's runtime uses. |
| Trimmed | With every white-space character removed from both ends, and none removed inside. |
| Blank | Empty, or made only of white-space characters. It is today's test for a missing `q` (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:68`). |
| Control character | One of U+0000 to U+001F or U+007F to U+009F. |
| Word list | For one listing, the list of its words after the word rules, each with a weight for where it stands. PostgreSQL keeps it on the listing row (section 9.2). |
| Word index | The database's list of which listings hold which word, so that a search does not have to read every row. |
| Stale | Said of a listing row whose text columns may be older than its content (section 9.4). |
| English word rules | PostgreSQL's built-in rules for English text: a word is reduced to its stem, its form without the ending (so "lamps" and "lamp" are the same word, and "running" is kept as "run"), and very common words are dropped. |
| Ignored word | A very common word, such as "the", that PostgreSQL's English rules drop. Technical writing calls these stop words. |
| Start-of-word match | A match in which the typed letters are the beginning of a word in the listing: "lam" matches "lamp". |
| Filter | A parameter that narrows the result by a field of the listing, such as its category. |
| Unit | The unit a value is given in. In the code it is the value's `currency` field (`src/Dealoware.Domain/Artifacts/ArtifactValue.cs:26`). |
| Rank | A whole number that says how well a listing matches the search text. Best match orders by it. |
| Cursor | A bookmark: a short string the engine hands back with a page, which the caller sends again to get the next page. |
| Parameter (database) | A value sent to the database beside the query text, never as part of it. The database cannot read it as an instruction. |
| Plan (database) | The database's own description of how it will run a query: which indexes it reads and in what order. |
| Span, trace | A record of one step of a request (a span) and of the whole request (a trace), sent to a tracing service when tracing is switched on. |

## 3. The call

### 3.1 Route and sign-in

`GET /search/artifacts`. The route is kept (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:34-40`). The answers it declares gain 422 beside 200, 400 and 401 (`:38-40`).

- A signed-in caller only: a key or a short-lived token. Anyone else gets **401** with no body, as today (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:60-66`). The sign-in check comes before every parameter check the engine makes, so a call with no sign-in learns nothing from a bad parameter. One exception is kept from today: `limit` is read by the web framework before the engine's code runs (section 3.3, rule 6).
- The route reads the caller and the parameters. One search function in the application layer does the rest, so that T22 and T39 can call the same function (architecture step, section 4.3).

### 3.2 Parameters

All travel in the query string. Only `q` is required.

| Name | Type | Trimmed | Check | Left out |
|------|------|---------|-------|----------|
| `q` | text | For its checks. It is echoed in the answer as sent. | Required: not blank. At most **200** characters after trimming. At most **10** words (section 5.2). | 400 |
| `limit` | whole number | As the web framework reads it (3.3, rule 6) | A whole number that fits in 32 bits. Below 1 it counts as 1; above 100 it counts as 100. | 50 |
| `sort` | text | Yes | `newest` or `best`, read without regard to the case of the 26 English letters. `best` is the second order that E2.1 names. | `newest` |
| `cursor` | text | No | A cursor that the engine handed out for the same `sort` (section 8.4) | the first page |
| `intent` | text | Yes | No control character. 1 to 256 characters after trimming. | no filter |
| `category` | text | Yes | One of the six category keys, read without regard to case | no filter |
| `state` | text | Yes | The two-letter code of a US state or DC, read without regard to case | no filter |
| `city` | text | Yes | No control character. 1 to 100 characters after trimming. Needs `state`. | no filter |
| `zip` | text | Yes | Exactly 5 digits | no filter |
| `valueUnit` | text | Yes | No control character. 1 to 16 characters after trimming. Needed when `valueMin` or `valueMax` is given, and refused without one of them. | no filter |
| `valueMin` | number | Yes | A plain number (section 7.5) | no lower bound |
| `valueMax` | number | Yes | A plain number (section 7.5). Not below `valueMin`. | no upper bound |
| `timeFrom` | date and time | Yes | A date and time with its offset (section 7.6) | no lower bound |
| `timeTo` | date and time | Yes | A date and time with its offset (section 7.6). Not before `timeFrom`. | no upper bound |

The reasons for the numbers:

- **200 characters.** The longest search text in `tests/Dealoware.Api.Tests/DiscoverySearchTests.cs` is 51 characters (`:152-155`). 200 leaves room for a long product name and still bounds what one call can ask.
- **10 words.** Each word is one more condition that the database checks on every listing it looks at. Ten covers a long product name.
- **`limit` 50, 1 and 100.** Kept as built (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:73`).
- **256, 100, 5, 16.** The widths of the columns the filters are compared with, so a filter value can be anything a listing can hold and nothing more (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:18`, `:21`; `src/Dealoware.Domain/Artifacts/Artifact.cs:117-119`).

### 3.3 How the parameters are read

The words "character", "white space", "trimmed", "blank" and "control character" have the exact meanings of section 2.

1. **Names.** A parameter's name is matched without regard to case, as today: `Q=lamp` is `q=lamp`.
2. **A parameter given more than once** is read as the web framework reads `q` today: its values are joined with commas, in the order given, into one value. `?q=red&q=lamp` is the search text `red,lamp`. The joined value then goes through the parameter's own check, so `state=TX&state=TX` is refused as a state. T11 adds no refusal of its own for a repeat, so that a call that works today is read as it is today.
3. **Blank.** A parameter whose value is blank counts as left out. Two exceptions are kept from today: a blank `q` is refused (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:68-71`), and an empty `limit` is refused by the framework (rule 6).
4. **Trimming.** Every parameter but `limit` and `cursor` is trimmed before its check. `q` is trimmed for its checks only: the answer echoes it as sent, and the cut of section 5.1 is the same either way.
5. **Other names.** A parameter with any other name is ignored, as today. So `owner`, `kind` and `status` change nothing (section 11.4).
6. **`limit` is kept exactly as built.** The web framework reads it as a whole number before the engine's code runs (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:53`). It takes digits with an optional `+` or `-` in front and optional white space around, from -2,147,483,648 to 2,147,483,647. Anything else, an empty `limit=`, and a `limit` given more than once, are refused by the framework with 400 and no body, before the sign-in check. Values outside 1 to 100 are moved to the nearest bound, not refused (`:73`). Test T11-04 pins all of this as it is today.
7. **Order.** The engine's checks run in the order of the table in section 3.5. The first one that fails is the answer. Nothing is sent to the database for a call that is refused there.

### 3.4 The answer

**200**, with this body:

`{ "query": "red lamp", "results": [ { "id": "…", "entities": [], "intent": "sell", "values": [], "locations": [], "timePeriods": [], "createdAt": "…" } ], "totalCount": 1, "nextCursor": null }`

| Field | Rule |
|-------|------|
| `query` | The `q` parameter exactly as sent. Kept (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:80`). |
| `results` | The listings on this page, in the order asked for. Each has the seven fields it has today and no other: `id`, `entities`, `intent`, `values`, `locations`, `timePeriods`, `createdAt` (`src/Dealoware.Application/Artifacts/Dtos/DiscoverableArtifactResponse.cs:25-68`). |
| `totalCount` | The number of results **on this page**. Kept (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:82`). It is not the number of listings that match the whole search; T11 never counts those. |
| `nextCursor` | **New.** A string when the search found at least one more listing after this page. `null` on the last page. The field is always present. |

An answer with no results is still 200: `results` is empty and `totalCount` is 0. `nextCursor` is then `null`, but for the rare page of section 8.2, rule 7.

### 3.5 Refusals

Every refusal but rows 1 and 6 uses the route's existing shape, `{ "error": "..." }` (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:68-71`). The wording is exact. Row 3's message is kept as it is today, without a full stop. A refusal names a parameter and never a listing or a person.

| # | Case | Code | `error` |
|---|------|------|---------|
| 1 | No sign-in, or one that is not valid | 401 | (no body) |
| 2 | A control character in `intent`, `city` or `valueUnit` after trimming. When more than one holds one, the first of them in that order is named. | 400 | `Query parameter '<name>' must not contain control characters.` |
| 3 | `q` left out or blank | 400 | `Query parameter 'q' is required` |
| 4 | `q` longer than 200 characters after trimming | 400 | `Query parameter 'q' must be at most 200 characters.` |
| 5 | `q` with more than 10 words | 400 | `Query parameter 'q' must have at most 10 words.` |
| 6 | `limit` that the framework cannot read (3.3, rule 6). Kept from today. It is not one of the engine's checks and comes before row 1. | 400 | (no body) |
| 7 | `sort` not `newest` or `best` | 400 | `Query parameter 'sort' must be newest or best.` |
| 8 | `intent` longer than 256 characters | 400 | `Query parameter 'intent' must be at most 256 characters.` |
| 9 | `category` not one of the keys | 400 | `Query parameter 'category' must be one of: goods, vehicles, property, services, rentals, other.` |
| 10 | `state` not in the list | 400 | `Query parameter 'state' must be the two-letter code of a US state or DC.` |
| 11 | `city` without `state` | 400 | `Query parameter 'state' is required when 'city' is given.` |
| 12 | `city` longer than 100 characters | 400 | `Query parameter 'city' must be at most 100 characters.` |
| 13 | `zip` not 5 digits | 400 | `Query parameter 'zip' must be 5 digits.` |
| 14 | `valueMin` or `valueMax` without `valueUnit` | 400 | `Query parameter 'valueUnit' is required when 'valueMin' or 'valueMax' is given.` |
| 15 | `valueUnit` with neither `valueMin` nor `valueMax` | 400 | `Query parameter 'valueUnit' needs 'valueMin' or 'valueMax'.` |
| 16 | `valueUnit` longer than 16 characters | 400 | `Query parameter 'valueUnit' must be at most 16 characters.` |
| 17 | `valueMin` or `valueMax` not a plain number (7.5) | 400 | `Query parameter '<name>' must be a plain number with at most 4 decimal places, smaller than 100,000,000,000,000 in size.` |
| 18 | `valueMin` above `valueMax` | 400 | `Query parameter 'valueMin' must not be greater than 'valueMax'.` |
| 19 | `timeFrom` or `timeTo` not a date and time of section 7.6 | 400 | `Query parameter '<name>' must be a date and time with a time zone, such as 2026-12-01T00:00:00Z.` |
| 20 | `timeFrom` after `timeTo` | 400 | `Query parameter 'timeFrom' must not be later than 'timeTo'.` |
| 21 | `cursor` that cannot be read (8.5) | 400 | `Query parameter 'cursor' is not valid. Start the search again without it.` |
| 22 | `cursor` made for the other order (8.5) | 400 | `Query parameter 'cursor' belongs to another sort order. Start the search again without it.` |
| 23 | The search reached its time limit (10.2) | **422** | `This search took too long. Add a word or a filter to narrow it.` |

Rows 2 to 22 are decided before anything is sent to the database. Row 23 is decided while the database works.

**Why row 2.** PostgreSQL does not accept the character U+0000 in a text, even as a parameter, and answers with an error. Without the row, one such character in a filter would end as a server error with a log line at Error level. The whole group of control characters is refused, not only that one, because none of them has a place in an intent, a city or a unit. `q` needs no such row: its control characters are separators and never reach the database (section 5.1). The other parameters need none either: each is checked against a fixed shape or list that has no control character in it.

### 3.6 Old-style calls keep working

A call of the previous release, `?q=word` or `?q=word&limit=n`, is accepted and answered 200 with every field it got before, in newest-first order as before. It gains `nextCursor`. What changes for such a call is listed in section 15.1.

## 4. Who is shown

These four rules hold for every search: every order, every filter, every page, whatever the cursor says.

1. **Only Active listings.** Kept from T10 (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:196-197`).
2. **Not removed.** A listing whose `DeletedAt` is set is never shown. Kept.
3. **Never the owner.** The answer has no owner field and T11 adds none (`src/Dealoware.Application/Artifacts/Dtos/DiscoverableArtifactResponse.cs:8-13`). No refusal, no cursor and no log line of T11 holds an owner.
4. **Not the caller's own listings (question 4).** A listing whose owner is the caller is left out. Today it is returned: the query is given the caller's ID and does not use it (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:184`). The comparison is the listing's `OwnerParticipantId` against the caller's `sub`, exactly as stored. The interface's comment that says the caller's ID is not used for filtering is corrected (`src/Dealoware.Domain/Artifacts/IArtifactRepository.cs:103`, `:106`).

**Every statement that reads a listing for the answer applies all four rules.** Today the search runs two statements: the first finds the IDs, and the second loads those listings by ID with no check of status, removal or owner (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:220-226`). A listing paused or removed between the two would be returned. After T11, a statement that loads listings for the answer carries the same four conditions as the statement that found them.

The four rules are written in one place in the code, so that T24 can add "owner not suspended" beside them (architecture step, section 6).

## 5. Words: how the search text is matched

### 5.1 How the search text is cut into words

One rule, applied by the engine's own code, on both databases. It has two steps.

**Step 1: fold accented letters (question 3).**

1. Each letter of the fold table below is replaced by its plain letter: `é` becomes `e`, `Ñ` becomes `N`, `ø` becomes `o`.
2. Each accent mark that stands as a character of its own, U+0300 to U+036F, is removed. Some keyboards and programs write `é` as `e` followed by such a mark; this makes both spellings the same.

**Step 2: cut.**

3. A **word** is a run of the 26 English letters and the ten digits: `a` to `z`, `A` to `Z`, `0` to `9`.
4. **Every other character is a separator** and is dropped: white space, punctuation, symbols, control characters, and any letter that is neither one of the 26 nor in the fold table, such as `ß`, `æ` or a letter of another script.
5. Capital letters are made small. So "LAMP", "Lamp" and "lamp" are one word.
6. The words are kept in the order typed. A word typed twice is kept twice: it counts twice toward the limit of 10, and it asks nothing more of a listing than the word typed once.
   - **How a repeat is sent.** *(Corrected at T11's close; T11c review, finding 3.)* Read literally, one condition for each kept word (sections 5.4 and 9.5) would make "lam lam" ask for the whole word "lam" as well as a word that starts with "lam", which is more than "lam" asks. So a word typed more than once is sent **once**. When the word typed last is matched as the start of a word (section 5.5, rule 2), an earlier copy of that same word is not sent as a whole word: it gives way to the last word's start. "lamp red lamp" sends `red`, matched whole, and `lamp`, matched as a start: exactly what "red lamp" sends. When the last word is matched whole (it is short, or it is ignored), each kept word is sent once, matched whole. The rank (section 6.2) is taken over the words as sent.

The words are the only part of the search text that reaches the database, and they reach it only as parameters (section 11.1).

**The fold table.** It holds 172 letters. 161 are the letters from U+00C0 to U+017F that Unicode itself describes as one of the 26 letters with accent marks. Eleven are the Latin letters with a stroke, and the dotless i, each of which stands for one plain letter: `Ø ø`, `Ł ł`, `Đ đ`, `Ħ ħ`, `Ŧ ŧ` and `ı`. Each letter is replaced by its plain letter, a capital by a capital and a small letter by a small one.

| Plain | Folded to it | Plain | Folded to it |
|-------|--------------|-------|--------------|
| A, a | À Á Â Ã Ä Å Ā Ă Ą, à á â ã ä å ā ă ą | C, c | Ç Ć Ĉ Ċ Č, ç ć ĉ ċ č |
| D, d | Ď Đ, ď đ | E, e | È É Ê Ë Ē Ĕ Ė Ę Ě, è é ê ë ē ĕ ė ę ě |
| G, g | Ĝ Ğ Ġ Ģ, ĝ ğ ġ ģ | H, h | Ĥ Ħ, ĥ ħ |
| I, i | Ì Í Î Ï Ĩ Ī Ĭ Į İ, ì í î ï ĩ ī ĭ į ı | J, j | Ĵ, ĵ |
| K, k | Ķ, ķ | L, l | Ĺ Ļ Ľ Ł, ĺ ļ ľ ł |
| N, n | Ñ Ń Ņ Ň, ñ ń ņ ň | O, o | Ò Ó Ô Õ Ö Ø Ō Ŏ Ő, ò ó ô õ ö ø ō ŏ ő |
| R, r | Ŕ Ŗ Ř, ŕ ŗ ř | S, s | Ś Ŝ Ş Š, ś ŝ ş š |
| T, t | Ţ Ť Ŧ, ţ ť ŧ | U, u | Ù Ú Û Ü Ũ Ū Ŭ Ů Ű Ų, ù ú û ü ũ ū ŭ ů ű ų |
| W, w | Ŵ, ŵ | Y, y | Ý Ŷ Ÿ, ý ÿ ŷ |
| Z, z | Ź Ż Ž, ź ż ž | | |

- **Why a fixed table.** The cut must be the same in the engine and in the database, on every database the engine runs on. What a database counts as a letter outside the 26 depends on how that database was set up. A table written into the code does not. It is kept once, in the one class of section 9.7, and both the engine's cut and the database's expression take it from there. Test T11-52 proves that the two fold every character alike.
- **Why these letters.** Without the fold a listing that says "Pokémon" would be kept as two fragments, "pok" and "mon", and "pokemon" would not find it. The table stops at U+017F because that covers the accented letters of English loanwords and of Spanish and French names, which is what a launch in the United States meets.
- **Letters not in the table stay separators.** `ß`, `æ`, `œ` and `þ` stand for two plain letters or for none, and the table maps one letter to one letter. They are a known limit (section 5.10).

### 5.2 The longest text and the most words

The bounds and their reasons are in section 3.2; the refusals are rows 4 and 5 of section 3.5. A `q` over a bound is refused, never cut short. A `q` that holds no word at all, such as `%` or `!!!`, is answered 200 with no results, and nothing is sent to the database. A search never runs without a text condition.

### 5.3 The match rule

1. **Every word must be in the listing (question 3).** A listing matches when each word that is not ignored is found in it.
2. **In any order (question 3).** The order typed does not matter. "lamp red" finds "red lamp".
3. **In the listing as a whole (question 3).** A word may be found in any of five fields, and different words in different ones: an entity's name, an entity's description, a property's name, a property's value, and the listing's intent. Section 9.1 says where each is kept on the listing row, and section 6.1 what each weighs. These are the fields searched today (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:198-207`). A property's type, an entity's facts and the free-text locations are not searched, as today. The route's comment that says locations are searched is corrected (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:47`).
4. **A word matches whole (question 1, answered).** "amp" does not find "lamp".
5. **The last word may be the start of a word (question 1, answered).** "lam" finds "lamp". Section 5.5 gives the exact rule.

### 5.4 What PostgreSQL does

PostgreSQL is the production database (GA §2). There the match uses PostgreSQL's own text search with its English word rules **(question 3)**.

**The listing's side.** The listing row holds the listing's searchable text, in three new text columns and its own intent column, and one word list that PostgreSQL makes from those four by itself (sections 9.1 and 9.2). The word list is made in four steps, all inside the one expression of section 9.2:

1. The fold of section 5.1, step 1, with the same table.
2. The cut of section 5.1, step 2: every run of characters that are not `A-Z`, `a-z` or `0-9` is replaced by one space. So the listing's text and the search text are cut in the same way. Without this step PostgreSQL would cut by its own rules: it keeps "3.5" as one number, "well-known" as one word beside its parts, and "bob@example.com" as one address.
3. PostgreSQL's English rules turn what is left into words: small letters, stems, and no ignored words.
4. Each word gets the weight of its column (sections 6.1 and 9.1).

**The search's side.** Two statements, given in full in section 9.5.

1. **Which words are ignored.** The first statement asks PostgreSQL this, and nothing else. The words go to it as parameters. It reads no table. For each word it answers whether PostgreSQL's English rules leave anything of it.
2. **The search itself.** The engine leaves the ignored words out in its own code, and sends one condition for each word that is kept. No condition is sent for an ignored word. So "the lamp" sends exactly what "lamp" sends, and finds what "lamp" finds. PostgreSQL turns each kept word into a query by the same English rules:
   - A word that is **not** the last one typed, or a last word of fewer than 3 characters, is read as plain text and must match as a whole word (the database function `phraseto_tsquery('english', word)`). It cannot hold a query symbol, because plain text has none.
   - A last word of 3 or more characters is read as the start of a word (the database function `to_tsquery('english', word || ':*')`; the mark `:*` is the engine's own). The word holds only letters and digits, so the only query symbol in it is the engine's.

When no word is kept, no second statement follows, with the one exception of section 5.5, rule 5.

**One row decides.** A word is found in a listing when it is in that listing's word list. Because the whole match is decided on the listing row, PostgreSQL can choose by itself between the word index and the newest-order index. That is what the first measurement found to matter (section 13.2).

**Reads only.** The search sends only statements that read. It writes nothing and opens no transaction (architecture step, section 2). Test T11-35 asserts it. *Corrected after the speed proof (T11g):* on PostgreSQL the find and the loads run in one read-only transaction that holds only the search's reads and the two settings of section 10.2; it writes nothing and ends with the search. On SQLite no transaction is opened.

### 5.5 The last word

The exact rule **(question 3)**:

1. **The last word is the word typed last.** The start-of-word match belongs to that word alone. When it is ignored, the match does not pass to the word before it.
2. If the last word is not an ignored word and has **3 or more** characters, PostgreSQL first reduces it to its stem, as it does for a whole word. The listing matches when it holds a word whose stem **begins with** that stem. So the last word matches as a whole word and as the start of a word: "lamps" finds "lamp", and "lam" finds "lamp".
3. If it is not an ignored word and has **1 or 2** characters, it must match as a whole word. "tv" finds "TV stand". "la" does not find "lamp".
4. **An ignored last word, with another usable word in the search,** is left out like any other ignored word. "trash can" finds what "trash" finds, and "red can" finds what "red" finds.
5. **When every typed word is an ignored word,** the last word is tried as the start of a word, if it has 3 or more characters. "of the" finds "Theatre". The listing matches when it holds a word whose stem begins with the typed letters, taken as they stand, with no English rule applied to them (the database function `to_tsquery('simple', word || ':*')`, against the same word list). So a search for "can" finds "canoe" and "candle". It never finds the bare word "can", because the word list does not keep ignored words. With fewer than 3 characters, as in "of", the search returns no results and no search statement is sent.

**Why rule 5.** Without it, the English rules would make an empty query of "can", and a person typing "canoe" would see nothing at "can". Many ordinary starts of words are on PostgreSQL's list: "can", "the", "for", "over", "down", "out".

**Why 3.** The owner's answer to question 3 fixes it: the start-of-word match applies to a last word of 3 letters or more, so that "lam" always finds "lamp". It is not set lower, because a start of one or two letters matches a large share of all listings and is the most costly search there is. *(Corrected at T11's close: as built, the shortest length is one named number in the search function, 3, used by rules 2, 3 and 5 alike. The architecture step allowed a lower one; none was chosen.)*

Section 5.9 shows each of these rules on a listing.

**The known gap.** Rule 2 compares stems. A half-typed word that has run past the stem of the full word finds nothing:

| Typed | Listing says | Kept in the word list as | Found? |
|-------|--------------|----------------------|--------|
| `run` | Running shoes | `run` | Yes |
| `runn` | Running shoes | `run` | **No**: "runn" is not the start of "run" |
| `runnin` | Running shoes | `run` | **No** |
| `running` | Running shoes | `run` | Yes: "running" is reduced to "run" |

So a person typing "running" letter by letter sees the listing at "run", loses it at "runn", and sees it again at "running". It is a known limit, accepted with the owner's answer to question 3. Test T11-15 pins the four rows, so that a later change to the gap is seen.

### 5.6 Ignored words

**(Question 3.)**

1. Which words are ignored is PostgreSQL's English list, and nothing else. The engine keeps no list of its own, so the search and the word list can never disagree. The engine asks the database, in the first statement of the search (section 5.4).
2. An ignored word places no condition on the listing: none is sent for it. "the lamp" finds what "lamp" finds.
3. A search whose words are **all** ignored never runs as a search with no text condition, which would return every Active listing. It runs with the one condition of section 5.5, rule 5, when its last word has 3 or more characters. Otherwise it returns 200 with no results, and no search statement follows the first one.
4. An ignored word still counts toward the limit of 10 words, because the limit is checked before the database is asked.

### 5.7 What the SQLite path does

SQLite is used by local development and by most tests. It has the same three text columns, written by the same code (section 9.3), beside the intent column, and no word list. There the same call runs a plain match:

1. The search text is folded and cut into words by the same rule (section 5.1), with the same bounds (section 5.2).
2. A listing matches when **each** word is found, as a run of characters without regard to the case of the 26 English letters, somewhere inside one of the three text columns or the intent column. Different words may be found in different columns.
3. The match is `LIKE`, with the word between two `%`. The characters that `LIKE` reads specially (`%`, `_` and the escape character) are escaped in the word first. A word can hold none of them, so the escape never changes anything; it is there so that the match stays safe if the cut is ever changed.
4. There are no English word rules. No word is ignored, no statement asks which words are, "lamps" does not find "lamp", and a fragment does match: "amp" finds "lamp".
5. The listing's text is **not** folded there. So a listing that says "Pokémon" is found neither by "pokemon" nor by "pokémon" on SQLite: the search text is folded and the listing's text is not.
6. Every match has rank 0 (section 6.2).
7. Who is shown, the filters, the orders, the pages and the cursor are the same conditions as on PostgreSQL (section 9.5), in SQLite's own SQL.

The characters `%` and `_` typed by a caller never reach the match. Today they do, and they match anything (architecture step, section 4.2, item 2).

### 5.8 Which rules are tested on which database

| Rule | SQLite | PostgreSQL |
|------|--------|------------|
| Sign-in, parameters, refusals, the answer's shape, who is shown (section 4) | Yes | Yes |
| The cut into words, the bounds, every word in any order in the listing as a whole | Yes | Yes |
| Query symbols and operators are separators | Yes | Yes |
| Filters, pages, the cursor | Yes | Yes |
| The text columns are written on every write path, capped, and refilled when stale | Yes | Yes |
| A word matches whole, not as a fragment | No: a fragment matches | Yes |
| Word endings, ignored words, the last word's rule and its gap | No | Yes |
| Accented letters in a listing's text are folded | No | Yes |
| Best-match order and the rank | Only that every rank is 0 | Yes |
| The word list, the indexes and their use | Only that the model's indexes exist | Yes |

A test that runs on both databases searches by whole words that are not ignored words and have no accented letter, so that it means the same on both. The PostgreSQL-only tests run in the PostgreSQL CI job, which must name their classes (test T11-46).

### 5.9 Worked examples

What a search finds on PostgreSQL. Each line is pinned by test T11-16 on PostgreSQL 16, the version CI runs (`.github/workflows/ci.yml:102`). The right-hand column says what the SQLite path does where it differs.

| Listing text | Search text | Words | Found? | Why |
|--------------|-------------|-------|--------|-----|
| Headphones with 3.5mm jack | `3.5mm` | `3`, `5mm` | Yes | The listing is cut the same way: `3`, `5mm` |
| | `jack 3.5mm` | `jack`, `3`, `5mm` | Yes | Any order |
| | `3.5` | `3`, `5` | **No** | The last word `5` is under 3 characters, so it must be a whole word, and the listing's word is `5mm`. SQLite: yes. |
| A well-known mid-century lamp | `well-known` | `well`, `known` | Yes | A hyphen is a separator on both sides |
| | `mid-cent` | `mid`, `cent` | Yes | The last word is the start of "century" |
| | `centuries` | `centuries` | Yes | Both are kept as the same stem. SQLite: no. |
| | `lamps` | `lamps` | Yes | Word endings are ignored. SQLite: no. |
| | `lam` | `lam` | Yes | Start of the last word |
| | `la` | `la` | No | Under 3 characters: a whole word only. SQLite: yes. |
| | `amp` | `amp` | No | Not a whole word and not a start. SQLite: yes. |
| | `lam mid` | `lam`, `mid` | No | Only the last word may be a start. SQLite: yes. |
| | `LAMP` | `lamp` | Yes | Capital letters do not matter |
| | `the` | `the` | No | The only word is an ignored word, so it is tried as the start of a word (section 5.5, rule 5), and no word of this listing starts with "the" |
| | `of` | `of` | No results | The only word is ignored and under 3 characters: no search is run. SQLite: searched as a fragment. |
| | `the lamp` | `the`, `lamp` | Yes | "the" is ignored. SQLite: no, the listing does not hold "the". |
| | `lam the` | `lam`, `the` | No | "the" is ignored, and `lam` is not the word typed last, so it must be a whole word |
| | `lamp red` | `lamp`, `red` | No | Every word must be in the listing |
| Mail bob@example.com | `bob@example.com` | `bob`, `example`, `com` | Yes | An e-mail-shaped text is three words on both sides |
| 100% wool, hand_made | `100%` | `100` | Yes | `%` is a separator |
| | `%`, or `_` | none | No results | No word, so no search is run |
| | `w%l` | `w`, `l` | No | `%` is not a wildcard. SQLite: yes, because the letters `w` and `l` are both in the text; still not as a wildcard. |
| | `hand_made` | `hand`, `made` | Yes | `_` is a separator on both sides |
| Rock & roll records | `rock & roll` | `rock`, `roll` | Yes | `&` is a separator |
| | `rock \| jazz` | `rock`, `jazz` | No | `\|` does not mean "or": every word must be in the listing |
| | `!rock` | `rock` | Yes | `!` does not mean "not" |
| | `roc:*` | `roc` | Yes | Found because `roc` is the last word and a start, not because of `:*` |
| | `ro:*` | `ro` | No | Under 3 characters. SQLite: yes. |
| | `'rock'`, or `(rock)` | `rock` | Yes | `'`, `(` and `)` are separators |
| | `rock <-> roll` | `rock`, `roll` | Yes | `<`, `-` and `>` are separators |
| | `rock' OR 1=1 --` | `rock`, `or`, `1`, `1` | No | "or" is ignored; `1` is not in the listing. Nothing else happens. |
| O'Brien's (old) clock | `o'brien` | `o`, `brien` | Yes | The listing is cut the same way |
| | `brien's` | `brien`, `s` | Yes | "s" is an ignored word |
| Theatre seats | `the` | `the` | Yes | An ignored word typed alone is tried as the start of a word |
| Red canoe | `can` | `can` | Yes | The same: "can" is an ignored word, and "canoe" starts with it |
| | `red can` | `red`, `can` | Yes | "can" is ignored, because "red" is usable. Every listing with "red" is found. |
| Trash can | `can` | `can` | **No** | The bare word "can" is not kept in the index. SQLite: yes. |
| | `trash can` | `trash`, `can` | Yes | Finds what "trash" finds |
| Café table | `café` | `cafe` | Yes | `é` is folded to `e` on both sides. SQLite: no, the listing's text is not folded there. |
| | `cafe` | `cafe` | Yes | The same. SQLite: no. |
| Pokémon cards | `pokemon` | `pokemon` | Yes | The same. SQLite: no. |
| Pokémon cards, written with `e` and a separate accent mark | `pokemon` | `pokemon` | Yes | The accent mark is removed on both sides. SQLite: no. |
| Smørrebrød plate | `smorrebrod` | `smorrebrod` | Yes | `ø` is folded to `o`. SQLite: no. |
| Straße sign | `straße` | `stra`, `e` | Yes | `ß` is not in the fold table, so it is a separator, on both sides |
| | `strasse` | `strasse` | **No** | The listing has two fragments, not this word |
| Sea kayak3f2a9c1e5d7b | `kayak3f2a9c1e5d7b` | `kayak3f2a9c1e5d7b` | Yes | A long run of letters and digits is one word. The engine's tests search for such runs. |
| Item 12e45abcdef0 | `12E45ABC` | `12e45abc` | Yes | PostgreSQL reads `12e45` as a number in scientific form and cuts the run in two, but it does so on both sides, so the match holds |

### 5.10 Limits that are known and accepted

1. **The gap on the last word:** section 5.5.
2. **Letters outside the 26 and outside the fold table (question 3).** `ß`, `æ`, `œ`, `þ` and every letter of another script are separators. A listing that says "Straße" is found by "straße" and not by "strasse". Adding a letter to the table later means a new word list (section 9.7).
3. **A short last word beside a unit:** "3.5" does not find "3.5mm" (section 5.9).
4. **Ignored words cannot be searched for as words (question 3).** "not", "no" and "can" are on PostgreSQL's list. A search for "watering can" finds what "watering" finds. A search for "can" alone finds words that start with "can", and never the word "can" itself (section 5.5, rule 5).
5. **A very long run.** PostgreSQL does not index a run of 2,047 or more letters and digits. Such a run in a listing cannot be found. A search word can never be that long, because `q` is at most 200 characters.
6. **The English rules are PostgreSQL's.** A new major version of PostgreSQL can change them. The word list is then made again, and T11-16 run again, as part of that upgrade.

*(Corrected at T11's close.)* Three more limits were found or named while T11 was built. Nothing a review finds may stay open without the owner's acceptance (GP, "When a task is closed", item 3), so each was put to him as a plain question with a recommended answer. **The owner accepted all three on 29 November 2026 at 18:08 ET**, as recommended. Each stays until the task named.

7. **Very large listings on one page can make a search answer 422, until T18.** The time limit covers loading the page (section 10.2), and a page is loaded whole (section 10.1). Measured on PostgreSQL in the T11b review: one listing at the largest size the engine accepts takes 1.1 to 2.1 seconds to load; with two on one page, one search in two was refused; with three, every search was. So two or three such listings that share a word can make every search for that word, by every caller, answer 422 when they fall on one page. T18 sets size limits on every endpoint and closes this.
8. **No speed limit for each caller on search, until T18.** Each call is bounded (section 10.1): a page of at most 100, at most 200 characters and 10 words, and the time limit. How many calls one caller may send is not, and registering is open until T20 (section 10.4, point 6; architecture step, section 4.5).
9. **One route to lift a listing in best match, until T51.** A word that PostgreSQL cuts in two, such as "12e45abc", repeated in a listing's properties, can lift that listing above one that holds the word once in its name (section 6.2, "One route is left"; T11-19). It needs a word of that odd shape and `sort=best`. It is looked at again with order by score.

*(Corrected at T11's close.)* The known limits of **speed** at 10 million listings, which the owner decided after the speed proof (PRD decisions 87 and 90), are not repeated here: they are in section 10.2, "Known limits at 10 million listings".

## 6. Best match

Best match is exact **(question 5)**: every listing that matches is scored, and the best are returned. There is no bound on how many are scored, on any page. So its cost grows with the number of matches (section 13.2), and a best-match search that runs past the time limit is refused (section 10.2).

### 6.1 The weights

A word found in a name counts most, then in a description, then in a property, then in the intent (architecture step, section 4.4). The weights are 1.0 for a name (A), 0.4 for a description (B), 0.2 for a property (C) and 0.1 for the intent (D). These are PostgreSQL's own default values for the four weights. They are used as they are because they are already in the order asked for, and no search data exists yet to choose other values by. Order by score, and any tuning, is T51's.

### 6.2 The rank

The rank of a listing for a search is a **whole number**. PostgreSQL computes it from the listing's one word list:

`round(ts_rank('{0.1, 0.2, 0.4, 1.0}', "SearchWords", <any whole word>, 0) * 1000000)::bigint`

- **`ts_rank`** is PostgreSQL's own ranking function. Its first argument is the four weights, written in the order D, C, B, A.
- **`<any whole word>`** is every kept word as a **whole word** (`phraseto_tsquery('english', word)`), joined with "or". In the rank, and only there, the last word is a whole word too. A listing that holds the last word only as the start of a longer word still matches (section 5.5); it scores 0 for that word. While the last word is half-typed, the order comes from the other words, then from the newest. The same holds for an ignored word typed alone (section 5.5, rule 5): every match has rank 0.
- **"Any", not "all".** A listing must hold every word to match; only the scoring asks for "any". For a query joined with "and", PostgreSQL scores by how close the words stand to each other, and in that formula many repeats come near the top score.
- **The last argument, 0,** means no adjustment for the listing's length. With one, a short listing that holds a word only in a property could outrank a long one that holds it in its name.
- **Multiplied by 1,000,000 and rounded.** PostgreSQL's score is a fraction with about seven meaningful digits. A million keeps six of them. A whole number comes back from the cursor exactly as it was computed, which a fraction might not (section 8.3).

**Neither repeats nor look-alike words outrank a match in a name.** PostgreSQL counts the first place a word stands in full, the second at a quarter, the n-th at one part in n times n, so any number of repeats inside one weight stays under that weight. And because the last word is scored as a whole word, other words that merely begin with it add nothing. Measured on PostgreSQL 16 for the word "lamp": once in a name 607,927; 300 times in a description 399,048; 300 times in the properties 199,524; once in the properties beside seven other words that begin with "lamp" 121,585; once in the intent 60,793; and a listing with only the seven other words 0. Test T11-19 proves the order.

**One route is left.** PostgreSQL cuts a few runs of letters and digits in two, such as "12e45abc" (section 5.9). Such a word is scored by how close its two halves stand, and there repeats do count: 120 times in the properties scored 1,000,000, against 991,032 for once in a name. It needs a word of that odd shape, and best match. T11 does not close it; T11-19 records it. *(Corrected at T11's close: the owner accepted it as a named limit until T51 on 29 November 2026; section 5.10, item 9.)*

A listing matches by the rule of section 5.3, not by its rank. The rank only orders the listings that match. The rank is not a field of the answer. It is not a score of the listing or of its owner (that is E10's, in T51). Its exact value is PostgreSQL's and may differ between PostgreSQL versions; the tests pin the order it gives, not the numbers. On SQLite every match has rank 0, so `sort=best` gives the newest-first order there, through the same code path and with a best-match cursor.

## 7. Filters

### 7.1 Rules for all filters

1. A filter narrows the result. Filters are joined with "and", with each other and with the words.
2. A filter never widens who is shown. Section 4 holds with every filter.
3. A filter's value is checked before the database is asked, and reaches the database only as a parameter.
4. `q` stays required. A search by filters alone is not built (architecture step, section 6, T39).

### 7.2 Each filter

| Filter | Parameters | How it matches | A listing that lacks the field |
|--------|------------|----------------|--------------------------------|
| Intent | `intent` | The listing's whole intent equals the value, not a word of it. The exact comparison is in section 7.3. | Cannot happen: every listing has an intent |
| Category | `category` | The listing's category is exactly the key | Cannot happen: every listing has a category, `other` by default |
| State | `state` | The listing's state is exactly the code | Left out: a listing with no structured location is never matched by a location filter |
| City | `city` with `state` | The listing's state is exactly the code, and its city equals the value. The exact comparison is in section 7.3. | Left out: no location, or a location with no city |
| ZIP | `zip` | The listing's ZIP is exactly the five digits | Left out: no location, or a location with no ZIP |
| Value range | `valueUnit` with `valueMin`, `valueMax` or both | The listing has a value in that unit, and its amount is at or above `valueMin` and at or below `valueMax`. Both ends are included. | Left out: no value, or no value in that unit |
| Time window | `timeFrom`, `timeTo` or both | One of the listing's time periods overlaps the window (section 7.6) | Left out: a listing with no time period is never matched by a time window |

When several location filters are given, all must hold: `state=TX&zip=78701` finds only listings with both.

### 7.3 Category, state, intent and city: the exact comparisons

**Category and state** are checked against the same fixed lists the create uses, by the same functions (`src/Dealoware.Domain/Artifacts/ListingCategories.cs:25-41`; `src/Dealoware.Domain/Artifacts/UsStates.cs:27-39`). Those functions give the key or the code as it is stored, and the filter compares that with the column exactly. A category added later is accepted by the filter with no change here.

**Intent and city** are compared by the database, in these exact forms on PostgreSQL:

| Filter | Comparison |
|--------|------------|
| Intent | `lower(btrim("Intent")) = lower(<parameter>)` |
| City | `"LocationState" = <state> AND lower("LocationCity") = lower(<parameter>)` |

- **Trimming.** The engine trims the parameter (section 3.3). A stored city is already trimmed (`src/Dealoware.Application/Artifacts/Mapping/ArtifactMapper.cs:53`). A stored intent is not: it is kept as sent (`:46`). So the database removes ordinary spaces (U+0020) from both ends of the stored intent, which is all `btrim` removes. A stored intent that begins or ends with another white-space character, such as a tab, is not matched by the intent filter.
- **Capital letters.** Both sides are made small by the database's own `lower()`, never by the engine, so the two sides can never be folded by different rules. For the 26 English letters the result is the same on every database: `intent=SELL` finds "sell". For any other letter it depends on how the database was set up. A PostgreSQL database set up with plain byte rules (the "C" setting) changes only the 26 letters, so "CAÑON CITY" does not find "Cañon City" there. SQLite also changes only the 26.
- **No wildcards.** Both comparisons are plain equality. `_` and `%` in a filter value mean themselves: `intent=_ell` does not find "sell".
- On SQLite the same two comparisons are made with SQLite's own `lower` and `trim`.

### 7.4 City needs a state

A city filter without a state is refused (section 3.5, row 11). Two reasons. A listing cannot hold a city without a state (the T10 specification, section 3.4). And the same city name stands in many states, so a city alone is not one place. A ZIP may be given alone: it names one place in the whole country.

### 7.5 The value range and its unit

- **The unit is always named.** A listing can hold values in several units, at most one for each (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:237-258`). A range with no unit would compare amounts that cannot be compared.
- `valueUnit` is trimmed and then made upper case by the engine, by the rule the engine uses when it stores a unit (`src/Dealoware.Domain/Artifacts/ArtifactValue.cs:26`). It is then compared exactly with the stored unit. `usd` and `USD` are the same. The stored unit is made upper case but is **not** trimmed (`:26`; `src/Dealoware.Application/Artifacts/Mapping/ArtifactMapper.cs:28-30`). So a value stored with white space at an end of its unit, such as `"USD "`, is never matched by the filter.
- `valueMin` and `valueMax` are **plain numbers**: an optional `-`, then 1 to 15 digits, then optionally a `.` followed by 1 to 4 digits. Zeros in front are allowed. No `+`, no exponent, no thousands separator, no white space inside. The size must be below 100,000,000,000,000.
  - **4 decimal places** because the column keeps 4 (`src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:170-171`). A finer bound could not be compared exactly.
  - **100,000,000,000,000** because it is the bound a listing's amount has (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:27`).
- Amounts are compared as numbers on both databases: 9 is below 10, and 10 is below 100.
- One of the two bounds may be left out. Then the range is open on that side.

### 7.6 The time window

- `timeFrom` and `timeTo` have this shape: `yyyy-MM-ddTHH:mm:ss`, then an optional `.` with 1 to 7 digits, then a capital `Z` or an offset `+hh:mm` or `-hh:mm`. For example `2026-12-01T00:00:00Z`. The `T` is a capital letter. A date alone, or a time with no offset, is refused: the engine would have to guess the zone. In a URL the `+` of an offset is written `%2B`.
- It must be a **real** date and time: a year from 0001 to 9999, a month from 01 to 12, a day that the month has in that year, an hour from 00 to 23, a minute and a second from 00 to 59. So 30 February, hour 24 and second 60 are refused.
- The offset is at most 14 hours either way, with minutes from 00 to 59: from `-14:00` to `+14:00`. That is the widest offset the engine's time type holds. The moment, taken to UTC, must still lie in the years 0001 to 9999.
- Times are compared as moments, whatever zone they were written in. A listing's periods are stored in UTC (`src/Dealoware.Domain/Artifacts/TimePeriod.cs:22-23`).
- A period **overlaps** the window when it starts at or before `timeTo` and ends at or after `timeFrom`. A period that only touches the window's edge overlaps it. With `timeFrom` alone, a period matches when it ends at or after it. With `timeTo` alone, a period matches when it starts at or before it.
- **A bound finer than the database keeps.** *(Corrected at T11's close; T11d review, findings 1 and 8.)* A bound may carry seven digits after the point; PostgreSQL keeps a time to the microsecond, and its driver would round a finer bound to the nearest one, which can widen the window. So on PostgreSQL a bound finer than a microsecond goes to the whole microsecond on its own side: `timeFrom` up and `timeTo` down. Because a stored time is a whole microsecond, a period then matches exactly when it matches the bound as given. The last moment the engine's time type holds is kept as it is. SQLite keeps the 100-nanosecond step, and there the bound is compared as given.
- A listing with several periods matches when any one of them overlaps.

## 8. Orders and pages

### 8.1 The two orders

| `sort` | Order | Ties |
|--------|-------|------|
| `newest` | Creation time, newest first | Then the listing's ID, larger first |
| `best` | Rank, highest first (section 6) | Then creation time, newest first. Then the listing's ID, larger first. |

- **A call that names no order gets `newest` (question 4).** It is the order today's answer has (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:228`). What changes is which matches a call gets when more match than fit a page: today an arbitrary set chosen by listing ID (`:210-211`), after T11 the newest.
- **The ID as the last tie-break.** Two listings can have the same creation time and the same rank. The ID is different for every listing, so the order is always complete, and a page edge can never fall between two listings that the order cannot tell apart.
- The ordering is done by the database, and "larger" is as that database orders IDs. PostgreSQL and SQLite can order two IDs differently. On each database the order is the same in every call.
- The order is a named choice, so T51 can add one more name with no change to the rest (architecture step, section 6).

### 8.2 Pages

1. A page holds at most `limit` listings.
2. To know whether a further page exists, the engine asks the database for one listing more than `limit`. If it comes, it is not returned, and `nextCursor` is the place of the **last listing returned**.
3. The next call sends that cursor. It gets the listings that come **after** that place in the order.
4. `nextCursor` is `null` exactly when no further listing existed at the time of the call. A caller walks the whole result by calling until it is `null`.
5. There is no cap on how many listings a search may match, and none on how many pages a caller may walk (PRD DSC-6; architecture step, section 4.4).
6. `limit` may differ from one page to the next. The cursor does not hold it.
7. The listings of a page are loaded by statements of their own (section 9.5, statements 3 to 7). A listing that stopped being Active after statement 2 is not on the page. So a page can hold fewer than `limit` listings while `nextCursor` is set. The cursor is made from what statement 2 returned, never from what was loaded.

What a caller walking the pages can rely on, while listings change:

| Change between two pages | Newest | Best match |
|--------------------------|--------|------------|
| A listing is created | It is newer than the cursor's place, so it is not on a later page. No listing is shifted. | It appears on a later page only if its place is after the cursor's. No listing is shifted. |
| A listing is paused, removed or reserved | It is on no later page. No listing is shifted. | The same |
| A listing is edited | Its place does not change: the creation time does not move | Its rank can change, so it can be missed or shown a second time. Listings that did not change are neither missed nor repeated. |

### 8.3 What the cursor holds

A cursor is one place in one order. It holds, in this order:

| Part | Value | Shape |
|------|-------|-------|
| Version | `1` | The digit `1` |
| Order | `n` for newest, `b` for best match | One letter |
| Rank | Only for `b`: the rank of the last listing returned | 1 to 19 digits, no sign, no leading zero unless the number is 0, at most 9,223,372,036,854,775,807 |
| Time | The creation time of the last listing returned, as a whole number of 100-nanosecond steps since the start of year 1, in UTC | 1 to 19 digits, no sign, no leading zero unless the number is 0, at most 3,155,378,975,999,999,999 |
| ID | The ID of the last listing returned | 32 hexadecimal digits, small letters, no hyphens |

Why these:

- **The rank travels as the whole number it is** (section 6.2). It is written as digits and read back as the same number, so it returns to the database exactly as it was computed. No fraction is ever written or read.
- **The time is the stored one.** PostgreSQL keeps a time to the microsecond, and the engine's memory to a tenth of that. The cursor is made from the time as read from the database, never from a value held in memory, so it compares exactly with the stored row. The 100-nanosecond step is the unit the engine and the SQLite store both use (`src/Dealoware.Infrastructure/Persistence/SqliteSortableUtcDateTimeOffsetConverter.cs:25`); a microsecond is ten of them, so nothing is lost.
- **The bounds** are the largest whole number the engine holds in 64 bits, and the last moment the engine's time type can hold. A larger number is not a place in any order.
- A cursor holds nothing about any owner, any caller, the search text or the filters.

### 8.4 How the cursor is coded

1. The parts are joined with colons: `1:n:<time>:<id>` or `1:b:<rank>:<time>:<id>`.
2. That text is coded as base64url without padding. Base64url is a standard way to write bytes with the characters `A-Z`, `a-z`, `0-9`, `-` and `_`, all of which are safe in a URL.
3. The longest cursor is **102** characters: the longest joined text is 76 characters, which codes to 102.

The coding is one small piece of code with no knowledge of listings, so that T15's lists can use it with their own sort values (architecture step, section 6).

### 8.5 Decoding, and each way a cursor is refused

A cursor is untrusted input on every call. It is decoded strictly. Each of these is refused with 400 and the message of section 3.5, row 21, and nothing is sent to the database:

1. It is longer than 102 characters.
2. It holds a character outside the base64url set, or padding.
3. It cannot be decoded at all: its length is one that no base64url text has (one more than a multiple of four).
4. It does not decode to text made only of digits, the letters `a` to `f`, `n`, and colons.
5. It does not have exactly four parts for `n`, or exactly five for `b`.
6. Its version is not `1`.
7. Its order is not `n` or `b`.
8. A number in it breaks its shape or its bound (section 8.3): a sign, a space, a zero in front of another digit, a letter, too many digits, too large a value. The number `0` alone is allowed.
9. Its ID is not exactly 32 small hexadecimal digits.
10. Coding the decoded parts again does not give back the same string, character for character. This refuses a second spelling of the same cursor.

**A cursor belongs to one order.** A cursor whose order is not the order of the call it comes with is refused with 400 and the message of row 22. A `n` cursor with `sort=best`, or a `b` cursor with `sort=newest` or with no `sort`, is such a call.

A cursor that passes all of this is used, whatever place it names. Its parts go to the database as parameters. A place that no listing holds, such as a time far in the future, simply gives the listings after that place.

A cursor does not hold the search text or the filters. A caller who sends a cursor with another `q` or other filters gets a page of that other search, starting from the same place. Nothing is exposed by it, so it is not refused.

## 9. The text on the listing row, the statements and the indexes

This is the design the first measurement chose (architecture step, section 4.4; GA §6). The first version of this specification kept a text index on each of the three tables that hold a listing's words. Measured on 10 million listings, a common word took 46 to 186 seconds there, newest first. That design is dropped.

### 9.1 The text columns

Three new columns on `Artifacts`. Each is text with no length limit of the database's own, may be null, and has no default. The fourth text, the intent, is not copied: the word list reads the listing's own `Intent` column.

| Column | Weight | Holds | Cap |
|--------|--------|-------|-----|
| `SearchNames` | A | The name of every entity of the listing | 5,000 characters |
| `SearchDescriptions` | B | The description of every entity that has one | 20,000 characters |
| `SearchProperties` | C | For every property of every entity: its name, one space, its value | 20,000 characters |
| `Intent` (existing) | D | The intent, as today | None needed: the column holds at most 256 characters |

1. **The text is copied as stored** into the three new columns. No fold, no cut, no change of case. Those are made by PostgreSQL in the word list (section 9.2), so the rule that turns text into words is in one place.
2. **Pieces are joined with one line feed** (U+000A). A piece is one name, one description, or one property's name and value. An empty piece is left out. A listing with no piece for a column gets an empty text there.
3. **A fixed order,** so that the same listing always gives the same text: entities by name, then by description; within an entity, properties by name, then by value; each compared character code by character code. The order matters only when a cap is reached.
4. **The cap.** A text longer than its cap is cut at the cap. If the cut would fall inside a character of two units, it is made one unit earlier.
5. A row written by a release that does not know the three columns has null in them. Null is read as empty text.
6. **Why the intent is not copied.** It is already on the listing row, and PostgreSQL may make the word list from any column of the same row. A copy could only go stale. Read directly, the intent's words are right after every write, by any release, with no refill. On PostgreSQL the column is 256 characters wide (`src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:25-27`), and the validator allows no more (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:18`, `:55`), so it needs no cap.
7. The three columns, the mark of section 9.3 and the word list are in no answer of the engine or of the admin console. They hold only text that search already returns for the same listing (architecture step, section 4.5). Test T11-38 checks it.

**Why caps.** PostgreSQL refuses a word list of more than 1,048,575 bytes, and the write of the row then fails with an error. The largest listing the engine accepts has 50 entities with 50 properties each, with names and values of up to 1,024 characters (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:8-15`): over five million characters of property text. Checked on PostgreSQL 16: a text of that kind is refused. Without caps, creating such a listing would end as a server error.

**Why these values.** Two reasons. The first is what an honest listing holds: 5,000 characters is a full-length name (4,096) and more, and 20,000 is about four pages of description, or several hundred properties of ordinary length. The second is the cost of a write. PostgreSQL writes the whole row again, word list included, on **every** write to it, a pause as much as an edit. In the review of this specification, a row at caps ten times and five times as large (50,000, 100,000 and 100,000 characters) cost 115 ms and 13 MB of the database's write log for a pause, and 602 ms and 36 MB for a change of text. At these caps the worst text, in which every word is different and as short as different words can be, makes a word list of 133,598 bytes on PostgreSQL 16: an eighth of the limit. The speed proof times the three writes on a row at the caps (section 13.8).

**What a cap costs.** Text beyond a cap is not searchable. The listing itself is stored and shown whole. Reaching a cap is never an error, and writes no log line. Test T11-55 writes the largest listing the engine accepts.

### 9.2 The word list

`SearchWords` is a column on `Artifacts`, on PostgreSQL only. PostgreSQL fills it by itself whenever a row is written (a *stored generated column*). The engine never writes it, and PostgreSQL refuses a write to it. It is not in the engine's model (section 12.2, rule 7).

Write **clean(x)** for: `regexp_replace(translate(x, <from>, <to>), '[^A-Za-z0-9]+', ' ', 'g')`.

- `<from>` is one text: the 172 letters of the fold table (section 5.1), followed by the 112 accent marks U+0300 to U+036F. `<to>` is the 172 plain letters, in the same order.
- `translate` is built into PostgreSQL. It replaces each character of `<from>` by the character at the same place in `<to>`, and removes a character of `<from>` that has no partner. So the letters are folded and the accent marks are removed. Nothing is installed in the database.

The column is added by this statement, and this is its exact expression:

```sql
ALTER TABLE "Artifacts" ADD COLUMN IF NOT EXISTS "SearchWords" tsvector
GENERATED ALWAYS AS (
  setweight(to_tsvector('english'::regconfig, clean(coalesce("SearchNames", ''))), 'A') ||
  setweight(to_tsvector('english'::regconfig, clean(coalesce("SearchDescriptions", ''))), 'B') ||
  setweight(to_tsvector('english'::regconfig, clean(coalesce("SearchProperties", ''))), 'C') ||
  setweight(to_tsvector('english'::regconfig, clean(coalesce("Intent", ''))), 'D')
) STORED;
```

- The English rules are named in the expression itself, so the result does not depend on a setting of the database.
- PostgreSQL allows in such a column only functions it marks as always giving the same result for the same input. Every function here is so marked.
- Checked on PostgreSQL 16: the statement is accepted; run a second time it changes nothing; a change to a text column or to the intent gives a new word list; a change to another column leaves it as it was; and "Pokémon Café" in a name is kept as `pokemon` and `cafe`, and "Smørrebrød" as `smorrebrod`.

### 9.3 The writes that keep the text current

One more new column, **the mark**: `SearchTextVersion`, of the type of `Version`, may be null, no default. It holds the listing version at which the three text columns were last made. A listing is **in step** when its mark equals its `Version`. Every write that changes a listing's text also moves its version (`src/Dealoware.Domain/Artifacts/Artifact.cs:189`, `:230`), so a mark that lags shows that the text may be old.

| Write | Where | Text columns written | The mark |
|-------|-------|----------------------|----------|
| Create | The one place that sets a listing's content (`src/Dealoware.Domain/Artifacts/Artifact.cs:196-213`), reached from the create (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:149`, `:157-176`) | All three | Set to the version |
| The owner's edit, when it changes something | The same place, reached from the edit (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:264-287`; `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:120-171`) | All three. A changed intent is in `Intent` itself, and PostgreSQL makes the word list again from it. | Set to the new version |
| The operator's correction of a name or a description | `src/Dealoware.Api/Admin/AdminEditEndpoints.cs:381-393`. It changes one entity directly (`src/Dealoware.Domain/Artifacts/SubjectEntity.cs:57-83`) and has the listing's entities loaded, but not their properties (`:335-337`). | `SearchNames` and `SearchDescriptions`, each from all of the listing's entities | Moves with the version, if it was in step |
| Pause, resume, the owner's removal, the admin delete, a change of owner | `src/Dealoware.Domain/Artifacts/Artifact.cs:219-301` | None | Moves with the version, if it was in step |
| The claims that offers, counters, starts, edits and removals take on the listing row | `src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:66-109` | None | Untouched: a claim moves no version |
| The refill pass (section 9.4) | | All three | Set to the version; the version does not move |

1. **In the same transaction** as the write itself. A write that fails leaves the text as it was.
2. **One piece of code** builds the three texts from a listing's entities and properties, with the order and the caps of section 9.1. Every write that makes a text uses it; the operator's correction uses it for the two texts it makes.
3. **A named limit of the operator's correction.** The properties text follows the order of the entities (section 9.1, point 3), and the correction of a name can change that order without making `SearchProperties` again, because it does not load the properties. The words in it are the same. Only when a listing's property text is over the cap can the part that was kept differ from the part a fresh build would keep, with the mark in step. T11 accepts this: making the text again would need the properties loaded in the admin console's edit, for a case that needs a listing over the cap and a rename that changes the order.
4. **"Moves with the version, if it was in step."** A write that moves the version without making all three texts again may not turn a stale row into one that looks current. So it moves the mark only when the mark equalled the version before the write.
5. An owner's edit that changes nothing writes nothing, as today (the T10 specification, section 5.7).
6. Any later task that changes a listing's names, descriptions, properties or intent writes the text columns in the same way (architecture step, section 6).

### 9.4 Stale rows, and the refill pass

A row is **stale** when its mark is null or differs from its version: `"SearchTextVersion" IS DISTINCT FROM "Version"`. Three things make rows stale. The migration adds the columns empty, so at first every row is. A release that does not know the columns creates a listing: null mark, and no words but those of its intent. Such a release edits, corrects or pauses a listing: the version moves and the mark does not, and the words are the old ones.

**The refill pass** is one function. It works one listing at a time:

1. **A round** reads the IDs of up to **500** stale rows, lowest ID first, with exactly the condition above, so that index 7 serves it (checked on PostgreSQL 16: the same test spelt another way does not use the index). The 500 only bounds what one round reads, so that a long backlog is worked off in steps.
2. **For each ID, in a transaction of its own,** it reads the listing row, and with it the version; then the listing's entities and properties; builds the three texts; and writes them with the mark set to the version it read. The write is one conditional update: it matches only while the row's version is still the one read. The version is read **before** the content, so an edit that lands between the reads moves the version and the write matches nothing. Old words can never get a current mark.
3. It does **not** move `Version`, `UpdatedAt` or `ContentVersion`, so an owner's `If-Match` and an operator's edit token stay good.
4. A row that another write changed meanwhile is skipped; the next round sees it. So two engine tasks, or the migrate step and an engine task, may run the pass at the same moment: at worst both write the same text to the same row, and neither can write over a newer version.
5. Rounds repeat until one finds no stale row. The pass covers every listing, whatever its status, removed ones too.
   - **Sweeps, and when the pass stops.** *(Corrected at T11's close; T11a review, findings 2, 3, 4 and 7.)* As built, rounds run in **sweeps**: a sweep starts at the lowest ID, and each round of it reads after the last ID of the round before, so a listing that fails or is skipped never holds up the ones after it. When a sweep wrote or skipped a listing, another sweep starts from the lowest ID. The pass ends when a sweep finds no stale row at all. It also ends, and leaves what is stale to the next pass, when only listings that failed in this pass are left, or after **three sweeps in a row that fill nothing** because another write changed each row first. That last stop keeps the pass from spinning while another writer keeps changing rows; those rows wait for the next pass. A pass that finds no stale row at all sends one statement, the first round's read, and counts nothing (point 6).
6. **Its line.** `Search text refilled: Listings=<n>, StaleLeft=<m>, StaleNew=<k>`, at Information level, with nothing of the text. The pass notes the time at which it starts. `n` is the rows it filled. `m` is the rows that are still stale at its end and were last changed **before** it started: their `UpdatedAt`, or their `CreatedAt` when they have none, is earlier than that time. `k` is the rows still stale at its end that were changed **after** it started: an older version, still serving, wrote them during the pass, and the engine's own pass takes them later. The engine writes the line when `n` is not 0. The migrate step prints it always. *(Corrected at T11's close: always, but on a fault. When the pass fails in the migrate step, the step prints `Search text refill failed: <the fault's type>` in place of the line, and ends with 1; T11a review, finding 6. When the last sweep found nothing stale, `m` and `k` are 0 without being counted.)*
7. **A fault** in the engine's pass is caught and logged at Error level, with nothing of the text. The pass tries again at its next round. It never stops the engine. In the migrate step a fault, or a `StaleLeft` that is not 0, ends the step with a code that is not 0, so the release stops there. `StaleNew` never fails the step: such rows are no fault of the pass.
   - **A fault in one listing, as built.** *(Corrected at T11's close; T11a review, findings 4 and 7.)* In the engine's pass, a fault while one listing is refilled rolls back that listing's transaction; the pass goes on with the next listing, and the next pass tries that one again. Ten such faults in a row end the pass, since they most likely share one cause, such as the database being away; the next pass starts after the last listing tried, so the listings after a run of failing ones are still reached. A pass writes **at most two lines at Error level**, because the alarms outside the engine count them (section 10.3): its first fault, with the fault's type, and, at its end when any listing failed, `Search text refill: <n> listings failed (<the faults' types>)`. A fault outside one listing, in a round's read or in the counts, ends the pass, and the next pass tries again. In the migrate step the first fault of any kind ends the pass and the step.

**Who runs it.**

- **The migrate step of every release,** right after the migrations (`src/Dealoware.Api/DatabaseMigrateCommand.cs:72-74`), before the new version starts. This is how the first T11 release fills the listings that exist, and how the rows an older release wrote are refilled after a rollback and a roll forward. The release note's checks after a release read the pass's line from the migrate step's log.
- **The engine,** once after it has started and then every **5 minutes**, as a background service of the kind the engine already has (`src/Dealoware.Api/Admin/AdminMailQueueHostedService.cs:7`). The reason: during a release the old version keeps serving, and writing, after the migrate step has run and until it is stopped. A pass tied to the migrate step alone would leave those listings out of search until the next release. Five minutes is longer than a restart takes and short enough that a missed listing appears soon. A round that finds nothing reads one index that is empty (section 9.6, index 7).
- **Tests** call the function directly. The test host does not run the timer. *(Corrected at T11's close: the engine's pass is turned off by the setting `DEALOWARE_SEARCH_REFILL_DISABLED` set to `true`. Only the test project sets it, once for its whole run; a production engine must never have it set. A test checks that an engine host without it runs the pass.)*

Until a stale row is refilled, search finds it by its old words, or by its intent alone. In particular an operator's correction made under an older release is not in effect in search until then (architecture step, section 7). The release note says so.

### 9.5 The statements

On PostgreSQL. A name with `$` is a parameter. Everything else is fixed text; none of it is ever built from a typed value (section 11.1).

**Statement 1: which words are ignored.** It reads no table.

```sql
SELECT n, numnode(phraseto_tsquery('english', w)) = 0 AS ignored
FROM unnest($words::text[]) WITH ORDINALITY AS t(w, n)
ORDER BY n;
```

**Statement 2, newest first.**

```sql
SELECT a."Id", a."CreatedAt"
FROM "Artifacts" AS a
WHERE a."DeletedAt" IS NULL AND a."Status" = 0                  -- section 4, rules 1 and 2
  AND a."OwnerParticipantId" <> $caller                         -- section 4, rule 4
  AND a."SearchWords" @@ phraseto_tsquery('english', $word1)    -- one such line for each kept word matched whole
  AND a."SearchWords" @@ to_tsquery('english', $last || ':*')   -- the last word, when section 5.5 makes it a start
  AND lower(btrim(a."Intent")) = lower($intent)                 -- each filter line only when its filter is set
  AND a."Category" = $category
  AND a."LocationState" = $state
  AND lower(a."LocationCity") = lower($city)
  AND a."LocationZip" = $zip
  AND EXISTS (SELECT 1 FROM "ArtifactValues" AS v WHERE v."ArtifactId" = a."Id"
              AND v."Currency" = $unit AND v."Amount" >= $min AND v."Amount" <= $max)
  AND EXISTS (SELECT 1 FROM "TimePeriods" AS t WHERE t."ArtifactId" = a."Id"
              AND t."Start" <= $to AND t."End" >= $from)
  AND (a."CreatedAt", a."Id") < ($cursorTime, $cursorId)        -- later pages only
ORDER BY a."CreatedAt" DESC, a."Id" DESC
LIMIT $limitPlusOne;
```

- For rule 5 of section 5.5 the one word line is `a."SearchWords" @@ to_tsquery('simple', $last || ':*')`.
- *(Corrected at T11's close.)* A word typed more than once has one line, and an earlier copy of the last word has none when the last word is a start (section 5.1, rule 6).
- Of `$min`, `$max`, `$from` and `$to`, only the bounds that were given have their comparison.
- The two conditions of the first line are fixed text, never parameters. Otherwise PostgreSQL cannot tell that the statement fits an index that covers only Active listings (section 9.6).

**Corrected after the speed proof: newest first is sent in two steps.** The statement above defines the answer, but on PostgreSQL it is not sent as written. Sent alone, it leaves PostgreSQL to choose between the word index (index 1) and a walk of index 2 on its guess of how many listings match, and on 10 million listings it walked index 2 and checked millions of rows whenever the matches were few, none, all old, or ruled out by the filters: a rare word 45 s, a word in no listing 96 s, a word held only by year-old listings 41 s, a one-month time window 2.3 s. So the search sends one statement in two steps, and no guess chooses between them:

1. **The newest K.** At most K Active listings, the newest after the cursor's place, read by index 2 under a row bound; the lines above applied to those; the first `$limitPlusOne` in newest order.
2. **By the words.** Run only when step 1 did not fill its `$limitPlusOne` rows: every match of the lines above, after the place, in a common table expression kept apart (`MATERIALIZED`) with no order and no row bound inside, so that PostgreSQL finds the matches through the word index or a filter's index and never walks index 2; then ordered and bounded outside.

```sql
SELECT s."Id", s."CreatedAt" FROM (
WITH "Recent" AS MATERIALIZED (
  SELECT a."Id", a."CreatedAt"
  FROM (SELECT "Id", "CreatedAt", "DeletedAt", "Status", "OwnerParticipantId", "SearchWords",
               "Intent", "Category", "LocationState", "LocationCity", "LocationZip"
        FROM "Artifacts"
        WHERE "DeletedAt" IS NULL AND "Status" = 0
          AND ("CreatedAt", "Id") < ($cursorTime, $cursorId)     -- later pages only
        ORDER BY "CreatedAt" DESC, "Id" DESC
        LIMIT $recent) AS a                                       -- K
  WHERE ...                                                       -- every line above but the cursor line
  ORDER BY a."CreatedAt" DESC, a."Id" DESC
  LIMIT $limitPlusOne),
"Matched" AS MATERIALIZED (
  SELECT a."Id", a."CreatedAt" FROM "Artifacts" AS a
  WHERE ...)                                                      -- every line above, the cursor line too
  SELECT r."Id", r."CreatedAt" FROM "Recent" AS r WHERE (SELECT count(*) FROM "Recent") = $limitPlusOne
  UNION ALL
  SELECT m."Id", m."CreatedAt" FROM "Matched" AS m WHERE (SELECT count(*) FROM "Recent") < $limitPlusOne
) AS s
ORDER BY s."CreatedAt" DESC, s."Id" DESC
LIMIT $limitPlusOne;
```

- **The answer is always that of the statement above.** When step 1 fills its rows, no listing outside the K newest after the place comes before any of them in newest order, and the order (time, then ID) has no ties: they are the first rows of the statement above. Otherwise step 2's rows are, by construction. PostgreSQL runs step 2 only when step 1 did not fill; its plan then shows step 2 as never run. That rests on PostgreSQL turning the condition on step 1's count, which reads no row of step 2, into a one-time filter that it checks before it starts step 2: a matter of how it builds the plan, not of a cost it estimates. T11-59's plan test pins it on PostgreSQL 16 by step 2's "never executed", so a major upgrade that changed it would show. T11-59 compares every page and cursor of whole walks, with ties, against the statement above.
- **K is 50,000**, a named number in the code (`ListingSearchStore.RecentListings`), sent as a parameter. Measured on 500,000 listings (section 10.2): a step 1 that fills nothing reads about 6,000 pages, 27 to 36 ms with them in memory; at 20,000 it reads 2,400 pages (11 to 19 ms) and at 100,000 12,000 pages (51 to 69 ms). A search whose matches are at least about 0.1% of the newest Active listings fills its page in step 1. Below that, step 2 reads about one page a match, and at 10 million listings that costs fewer pages than walking on from about 0.09%: K is set near that point. At 20,000, searches of 0.1% to 0.25% would go to step 2 and, at 10 million, read 8,000 to 20,000 pages where walking on reads 6,000 to 2,500.
- It stays **one statement**, and it starts with `SELECT`, the two steps inside it, like every other statement of the search (T11-35): the count of section 10.2, rule 1, the time limit and the rules of section 11 are unchanged. Every value, K too, is a parameter.
- **A small table.** When the Active listings after the place are not many more than K, PostgreSQL may read them whole and sort them in place of the walk: at most about K rows either way. Measured: on 1,200 listings it sorts; on 15,000 and 60,000 it walks.
- **A value range or a time window alone sends the single statement.** When the filters set are a value range, a time window or both, with no intent, category, state, city or ZIP, no index narrows them (section 9.6), and step 2 would read every match of the words and the periods or values in full, however close to the newest K the matches lie: in review, on 2 million listings, a common word with a window whose matches lay just past the newest K took 398 to 419 ms in two steps and 44 to 56 ms as the single statement, which walks index 2 under the page's row limit. So for that filter set newest first sends the statement above, as written (`ListingSearchStore.NoIndexNarrowsTheFilters`). Step 1 is not sent first: it is a bounded start of that same walk, so it saves nothing when it fills the page and costs up to K rows when it does not. For a rare word under such a filter the statement above still lets PostgreSQL take the word index, on its guess at the target of section 10.2.
- **Best match keeps its single statement**, below: it scores every match anyway. **SQLite keeps the single statement**: it has no word index to choose.

**Statement 2, best match.** The same conditions, with the rank of section 6.2, in which the last word is a whole word:

```sql
SELECT s."Id", s."CreatedAt", s."Rank"
FROM (
  SELECT a."Id", a."CreatedAt",
         round(ts_rank('{0.1, 0.2, 0.4, 1.0}', a."SearchWords",
                       phraseto_tsquery('english', $word1) || phraseto_tsquery('english', $last),
                       0) * 1000000)::bigint AS "Rank"
  FROM "Artifacts" AS a
  WHERE ...                                                      -- every line of newest first, but the cursor line
) AS s
WHERE (s."Rank", s."CreatedAt", s."Id") < ($cursorRank, $cursorTime, $cursorId)   -- later pages only
ORDER BY s."Rank" DESC, s."CreatedAt" DESC, s."Id" DESC
LIMIT $limitPlusOne;
```

**Statements 3 to 7: the listings of the page.** Five statements, one for each table: the listing rows, their entities, the properties, the values, the time periods. Each takes the IDs statement 2 returned and applies the rules of section 4 again to the listing: `a."Id" = ANY($ids) AND a."DeletedAt" IS NULL AND a."Status" = 0 AND a."OwnerParticipantId" <> $caller`. The engine puts the listings in the order statement 2 gave.

- **Why one statement for each table.** Today one joined statement loads everything (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:220-226`). A join of properties, values and time periods returns one row for every combination: 2,500 times 20 times 50 rows for one listing of the largest size. Loaded table by table, the same listing is 2,621 rows.
- **The text columns are not loaded.** No statement but the refill pass reads `SearchNames`, `SearchDescriptions` or `SearchProperties`: not the search, not the owner's read or list, not the admin console. They can hold 45,000 characters a listing, and no answer shows them. *(Corrected at T11's close; T11b, departures: on SQLite, statement 2 compares the words with the three text columns in its `WHERE` clause (section 5.7), so there it reads them, but it selects none of them. The rule is that no statement but the refill pass **selects** a text column, and T11-38 checks that.)*
- **The load runs without a transaction (section 5.4), so a page can show a listing that is changing.** *(Corrected at T11's close; T11b review, finding 4.)* Each of statements 3 to 7 applies the rules of who is shown on its own. A listing paused, removed or reserved between two of them can come back with its row but with fewer of its entities, properties, values or periods, or none. It is a known race, recorded by the review: such a page shows less than was visible a moment before, never more, and never a listing that the rules leave out.

Statements 1 and 2 have the shape the first measurement timed. Checked on PostgreSQL 16: both forms of statement 2 are accepted, and where the planner takes the words first its plan reads `Bitmap Index Scan on "IX_Artifacts_Search_Words"` with `Index Cond: ("SearchWords" @@ ...)`. For a common word newest first it reads `Index Scan using "IX_Artifacts_Search_Newest"` and checks the words on each row. That plan is fast while matches are found soon, and slow when they are not (section 10.2). *Corrected after the speed proof:* newest first is now sent in the two steps above, whose first step is that walk under a row bound and whose second reads `Bitmap Index Scan on "IX_Artifacts_Search_Words"` or a filter's index, never the walk.

**On SQLite** statement 1 is not sent. Statements 2 and 3 are the same, with each word line replaced by the match of section 5.7 over the three text columns and `Intent`, with `"Rank"` as 0, and with SQLite's own `lower` and `trim`.

### 9.6 The indexes

Seven new indexes, all on `Artifacts`. Indexes 1 to 6 hold only Active listings that are not removed: each ends with `WHERE "DeletedAt" IS NULL AND "Status" = 0`. Active is stored as 0 (`src/Dealoware.Domain/Artifacts/ListingStatus.cs:11-12`). Each of the six is there because a search of the first measurement used it.

| # | Name | Columns | Declared | The measured search that uses it |
|---|------|---------|----------|----------------------------------|
| 1 | `IX_Artifacts_Search_Words` | `USING gin ("SearchWords")` | Raw SQL, PostgreSQL only | A rare word, two words, a word in no listing, and best match while the matches are few |
| 2 | `IX_Artifacts_Search_Newest` | `("CreatedAt" DESC, "Id" DESC)` | In the model | A common word, an intent word, a three-letter start, and a late page, newest first |
| 3 | `IX_Artifacts_Search_State_Category` | `("LocationState", "Category", "CreatedAt" DESC, "Id" DESC)` | In the model | A word with category, state, value range and time window: 2.0 seconds without it, 0.24 to 0.47 seconds with it |
| 4 | `IX_Artifacts_Search_Zip` | `("LocationZip", "CreatedAt" DESC, "Id" DESC)` | In the model | A common word with a ZIP |
| 5 | `IX_Artifacts_Search_City` | `("LocationState", lower("LocationCity"), "CreatedAt" DESC, "Id" DESC)` | Raw SQL, PostgreSQL only | An intent word with a state and a city |
| 6 | `IX_Artifacts_Search_Intent` | `(lower(btrim("Intent")), "CreatedAt" DESC, "Id" DESC)` | Raw SQL, PostgreSQL only | A common word with an intent filter |
| 7 | `IX_Artifacts_Search_Stale` | `("Id") WHERE "SearchTextVersion" IS DISTINCT FROM "Version"` | Raw SQL, PostgreSQL only | No search. The refill pass finds stale rows through it. It holds only stale rows, so it is empty in normal running. |

- **Index 1** is PostgreSQL's index type for lists of words (its name is GIN). It is built in: nothing is installed in the database (GA §3.3).
- **"In the model"** means the index is declared with the table in the engine's code, so both databases get it. **"Raw SQL, PostgreSQL only"** means it is written as SQL (section 12).
- **Not added:** an index on category alone, on state alone, on the value, or on the time period. No measured search used one. The value and the time period were found through the existing indexes from those tables to their listing (`src/Dealoware.Infrastructure/Persistence/Migrations/DealowareDbContextModelSnapshot.cs:644`, `:728`). A listing can hold up to 20 values and 50 time periods (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:11`, `:13`), so neither can be copied onto the listing row. A search by state alone and one by category alone were not measured; both are in the final proof (section 13.5), and an index is added, by a change here, only if one of them misses.
- The listing's one index of today, on its owner, stays (`src/Dealoware.Infrastructure/Persistence/ArtifactEntityConfiguration.cs:59`).

### 9.7 One place

1. One class holds the fold table, **clean**, the word list's expression, the statement that adds the column, the four raw index statements and the Active condition.
2. Four things take their text from it and spell none of it themselves: the migration, the schema of test and development databases (section 12.2, rule 7), the search statements, and the engine's own fold (section 5.1).
3. Once released, that text is frozen, like the migration that used it. A change to the expression or to the fold table is a new migration that adds a new column and a new index under new names, with the search moved to them in the same release.
4. Test T11-41 pins the text and compares it with what the database holds. Test T11-42 proves that the database uses each index. Test T11-52 proves that the engine and the database fold alike.

## 10. What one call may cost

Until T18 there is no speed limit on search (architecture step, section 4.5). T11 bounds what one call can cost. *(Corrected at T11's close: the owner accepted this as a named limit until T18 on 29 November 2026; section 5.10, item 8.)*

### 10.1 The bounds

The bounds are: the page of at most 100 listings and the search text of at most 200 characters and 10 words (section 3.2); the start-of-word match for the last word only, from 3 characters (5.5); no search statement for a refused call or for a search with nothing to search by (3.3, 5.2, 5.6); and the time limit (10.2).

**Not bounded by T11: the size of a page in bytes.** A page holds up to 100 listings, and one listing may hold up to 50 entities with up to 50 properties and 100 facts each (`src/Dealoware.Application/Artifacts/Validation/ArtifactValidator.cs:8-10`). The answer returns them whole, as today. A bound on the size of an answer is left to T18, with the speed limits. *(Corrected at T11's close: because the time limit covers the load of the page, two or three listings at the largest allowed size on one page can make a search answer 422. The owner accepted this until T18; section 5.10, item 7.)*

### 10.2 The time limit

1. The database's work for one search call may take at most **2,000 ms**. The limit covers every statement the search function sends, added together: on PostgreSQL up to seven (section 9.5), and, *corrected after the speed proof (T11g)*, the wait for a place among the searches at once and the command that opens the search's transaction with its settings, so up to eight statements, the transaction's end not counted. It does not cover the sign-in check.
2. **The mechanism.** The search call has one cancellation source. It is joined to the caller's own cancellation (rule 4), it is set to fire at the limit, and it is passed to every statement the search sends, so the time of all statements is counted together. When it fires on PostgreSQL, the database driver sends the database its cancel request, and the database stops working on the statement. Waiting no longer for the answer is not enough.
   - It is **not** a command timeout of the driver and **not** a statement timeout set in the database. Both end the statement as a database error, and the database layer logs such an error at Error level, which section 10.3 forbids.
   - **On SQLite** a statement that is running cannot be cancelled. There the limit is checked between statements and after the last one: a search whose statements together took longer than the limit is refused in the same way, once the statement that was running has ended.
3. The caller gets **422** with the message of section 3.5, row 23. It is not a server error and carries no retry hint: sending the same search again would take as long. The message tells the caller what does help.
4. A call that the caller drops is cancelled too, as today (`src/Dealoware.Api/Endpoints/SearchEndpoints.cs:58`, `:75-76`). It is not a time-limit refusal: it gets no answer, writes no line and is not counted. The engine tells the two apart by which of them fired: the caller's cancellation, or the limit.
5. The limit holds for every order, every filter and every page.
6. **The first search of a process.** *(Corrected at T11's close; T11b review, finding 2.)* The first search after the engine starts would also pay, inside its limit, for the database layer building its statements once (216 to 516 ms, measured in the T11b review). So once after it starts, the engine sends the find in each order and the page load, as a search would, for a caller ID that no participant can have, one fixed word and a place before every listing, and keeps nothing. This warm-up has its own cap of 60 seconds, not the search's limit; it is reached by no caller and changes nothing about how the limit is measured. It writes no line when it succeeds and one line at Warning level, with the fault's type only, when it fails; it never stops the engine. The setting `DEALOWARE_SEARCH_WARMUP_DISABLED` set to `true` turns it off. Only the test project sets it, for its whole run; a production engine must never have it set.

**Why 422.** The architecture step asks for a status in the 400 family, because the caller's request is at fault and not the server. 400 would say a parameter is malformed, and every parameter passed its check. 408 invites clients and relays to send the same request again by themselves. 422 says the request was understood and cannot be answered as asked. It is also a status no other refusal of this route uses, so a caller can tell "narrow your search" from "fix a parameter" without reading the text.

**Why 2,000 ms, and when it is fixed.** The limit should stand above the newest-first searches the proof times (architecture step, section 4.4). 2,000 ms is the starting value. It is fixed after the final proof: it stays 2,000 ms if that is at least **twice the slowest single newest-first call** of the proof, cold first calls included (section 13.6). If it is not, it is raised to twice that call, rounded up to the next 500 ms, by a change here. **The ceiling is 5,000 ms:** if twice that call is more, the value goes to the owner. The verification record states that call and confirms the value.

**The time limit as the owner decided it.** *(Corrected at T11's close; PRD decision 90, of 3 December 2026, 04:29 ET and, after a correction, before 06:36 ET; and the owner's answer at T11's close on how the rule reads.)* It replaces the rule of the paragraph above.

- **The limit stays 2,000 ms** (PRD decision 90).
- **The rule:** the limit stays at least about **1.5 times the slowest single call of the searches expected to answer**, cold first calls included. Those are every search of section 13.5 but the known limits below, which are refused at the limit by design; the five searches near the target are counted. Best match on a word of 1% or more (B4 to B6) is not judged and is not counted (question 5). The rule is checked again at each growth step's load test.
- **At T11's close** that call was 1,128.6 ms (N11, the clean run 4) and 1,206.3 ms (N2, run 3), so 2,000 ms stands about 1.7 times above it.
- **If a later measurement breaks the 1.5 times**, the value goes to the owner.
**Newest first can be slow too.** It is fast when a word's matches are spread over time and over the filters, as they were in the first measurement. When a word's matches are all old, or a filter leaves few of them or none, PostgreSQL may walk much of the newest-order index before it has a page, and so read much of the table. The review of this specification measured 264 to 392 ms for such a search on one million listings, and the cost grows with the table. T11 keeps the design: PostgreSQL has no built-in index that gives both the words and the newest order. The final proof measures these searches (section 13.5, N17 to N19), and such a search can reach the time limit.

**Corrected after the speed proof: what newest first costs now.** The proof on 10 million listings, in 2 cores and 4 GB, found the walk of the paragraph above at 41 to 96 s for a rare word, a word in no listing and a word held only by year-old listings, and over the limit for a common word under filters with no match, a one-month time window and the two many-filter mixes. Newest first is now sent in the two steps of section 9.5, and its cost is bounded by K or by the matches, not by how far a walk must go. Measured in T11f on 500,000 listings of the proof's data, PostgreSQL 16 in 2 cores and 4 GB, with the data in memory:

- **A search whose matches are among the newest K** is answered by step 1 alone: 0.2 to 10 ms for words of 0.4% and more, with or without a filter.
- **Any other search** costs step 1's full K (about 6,000 pages, 27 to 36 ms) and then step 2, which reads the matches through the word index or a filter's index, about one page a match: a rare word, a word in no listing, a ZIP with no match, and a common word under a state and a category with no match, 26 to 46 ms; the proof's two mixes of four filters, 35 to 68 ms; a word held only by old listings, 37 to 53 ms, where the single statement took 75 to 232 ms.
- **A value range or a time window alone** is sent as the single statement (section 9.5): it walks index 2 under the page's row limit until it has a page, as before T11f. On 500,000 listings a 10% word in a one-month window whose matches lie past the newest 50,000 took 53 to 151 ms (42,000 pages).
- After a restart, with PostgreSQL's cache empty, a step 1 that fills nothing took 0.9 s. The newest listings are the ones every newest-first search reads first, so in use they are mostly in memory.

**What remains bound by memory.** Some newest-first searches still read many rows, and on a server whose memory does not hold the listing table they wait on the disk:

1. **A word held only by old listings.** Step 2 reads every match: at 1% to 5% of 10 million listings, 100,000 to 500,000 of them, 9.3 s from a cold start on the proof's 4 GB server, and so refused at the limit. In memory, a fraction of a second (37 to 53 ms on 500,000 listings).
2. **A common word under a value range or a time window whose matches lie far back.** It is walked under the page's row limit (section 9.5), reading the listings in newest order, and each listing's periods or values, until it has a page. The proof's plan of a one-month window on 10 million listings read 1.7 million listings that way, 2.3 s, and was over the limit cold in the timed run. With no match at all the walk reads every Active listing and is refused at the limit, as before T11f. A word held only by old listings under such a filter is walked, or read through the word index, as PostgreSQL chooses on its guess.
3. **Best match on a word of middling frequency**, cold. Its single statement scores every match (the paragraph below); the proof measured 0.9 s at the median from 0.1% of listings, and over the limit from 0.4%.

Each is refused at the time limit (422) with its line (section 10.3), not an error. Making them fast needs the listing table in memory or a smaller table to search: that is for the owner to decide with the growth steps (architecture step, section 6), not for T11.

**Known limits at 10 million listings.** *(Corrected at T11's close.)* The final speed proof (section 13) ran on 10 million made-up listings, PostgreSQL 16 in 2 cores and 4 GB, with the settings below. Its judged searches that missed the target went to the owner before T11 closed (section 13.6, rule 7), and he recorded each kind as a **known limit at 10 million listings on a database server with 4 GB of memory**, decided at the growth step that reaches that size, among options measured then, such as more database memory, a narrow search table, or a cap that answers "results cut short". The speed target for every other search stays as it is. Each known limit is answered as this section says: in time, or refused at the limit with its line, never with an error. The searches are those of section 13.5; the figures are the 95th percentile and the calls refused at the limit, of 200, in the proof's two final runs (the closing record, section 5).

| Known limit | Searches | Decided | Run 3 | Run 4 (clean) |
|---|---|---|---|---|
| A word in 1% to 5% of listings whose matches are all older than a year | N17 | PRD decision 87 | 4,154 ms; 124 refused | 2,130 ms; 134 refused |
| A word in at least 10% of listings inside a one-month time window | F9 | PRD decision 87 | refused 200 of 200 | refused 200 of 200 |
| A search that uses all five filters at once (word, category, state, value range, time window) | M1, M2 | PRD decision 87 | M1 refused 200; M2 4,111 ms, 22 refused | M1 refused 200; M2 2,125 ms, 65 refused |
| Best match on a word in about 0.4% of listings: on its first run (decision 87), and beyond it (decision 90, which widens the first) | B2, B3 | PRD decisions 87 and 90 | B2 996 ms, B3 1,173 ms; 4 and 2 refused | B2 1,041 ms, B3 1,455 ms; 2 and 2 refused |
| Two common words that rarely appear together | N13 | PRD decision 90 | 4,139 ms; 36 refused | 2,056 ms; 14 refused |
| A common word with a state and a category under which it has no match | N18 | PRD decision 90 | 4,102 ms; 15 refused | 2,104 ms; 19 refused |
| A common word in the smallest state | F5 | PRD decision 90 | 4,123 ms; 26 refused | 1,860 ms; 8 refused |

The three kinds decision 90 adds are each a common word that, with the rest of the search, leaves only a few matches spread over the whole table: step 2 (section 9.5) then reads them across the table, and on a server whose memory does not hold it they wait on the disk. Over both runs about 1 call in 25 to 1 in 5 of them is refused at the limit, and the rest typically take 0.5 to 1.6 s.

**Near the target at 10 million listings** (PRD decision 90). Five searches passed in run 3 and missed narrowly in the clean run 4: a rare word (N1), a word of 0.1% (N2), a common word with 100 results on a page (N10), ten words of mixed frequency (N11) and best match on a word of 0.1% (B1). Their 95th percentiles were 548, 508, 541, 640 and 597 ms in run 4, against 304, 280, 404, 366 and 423 ms in run 3, and their medians about 270 to 390 ms in run 4 (145 to 233 ms in run 3). Whether they pass depends on what happens to be in memory, because a 4 GB server cannot hold the 10-million-listing table. They are not a further kind of slow search, only searches near the line, and are decided at the same growth step.

Best match on a word in 1% or more of listings (B4 to B6) is recorded and not judged **(question 5)**; it is refused at the limit as section 6 says.

**Corrected after the speed proof (T11g): the search's own settings, and a bounded number of searches at once per engine task.** On PostgreSQL the find and the loads of the page (statements 2 to 7) run in one read-only transaction, at read committed as each statement ran before, whose first command is fixed text, here with production's `work_mem` of 16 MB:

```sql
SET TRANSACTION READ ONLY; SET LOCAL effective_io_concurrency = 64; SET LOCAL work_mem = '16MB'; SET LOCAL hash_mem_multiplier = 1; SET LOCAL max_parallel_workers_per_gather = 0; SET LOCAL jit = off
```

**Two engine settings** (*corrected after the second review of T11g*), read and checked at start-up like the engine's other options; a value out of range, or not a whole number, refuses the start with a line that names the setting and its range (`ListingSearchOptions`, `ListingSearchOptionsValidator`):

| Setting (environment variable) | Range | Default | What it is |
|---|---|---|---|
| `Search:Places` (`Search__Places`) | 1 to 16 | 1 | How many searches read PostgreSQL at once in one engine task |
| `Search:WorkMemMegabytes` (`Search__WorkMemMegabytes`) | 16 to 64 | 16 | The `work_mem` of the search's statements, in MB |

The defaults are for production's database server, db.t3.micro with 1 GB: one search at a time, which production's small data answers in milliseconds, until the growth step. `hash_mem_multiplier` stays fixed at 1. **The text stays fixed:** `SET` takes no parameter, so the one value that varies goes in as an integer, from the checked option, checked again against 16 to 64 where the text is made, and written with the invariant culture: digits only. No text from configuration or from a caller reaches it (section 11.1).

- **`effective_io_concurrency = 64`** (`ListingSearchStore.SearchReadAhead`) lets PostgreSQL ask the disk for many pages at once, in page order, when it reads the matches of a bitmap. At the server's default, 1, it reads one page after another, and a cold search waits on each.
- **`work_mem`** (`Search:WorkMemMegabytes`) keeps the bitmap of a large set of candidates exact. At the server's default, 4 MB, it turns lossy, and PostgreSQL reads whole pages and checks every row on them: 330,000 pages for one many-filter search on 10 million listings. An exact bitmap takes about 64 bytes a heap page, so 32 MB holds about 524,000 pages and 16 MB about 262,000, against 111,920 for M1, the largest bitmap measured on 10 million listings: both keep the measured bitmaps exact. A hash larger than `work_mem` goes to disk in batches rather than failing. The measurements below ran at 64 MB; the final speed proof runs at 32 MB and confirms it.
- **`hash_mem_multiplier = 1`** (`ListingSearchStore.SearchHashMemMultiplier`): a hash step of the search may use `work_mem`, as every other step, and not twice it (the server's value, 2). *Corrected after the review of T11g.* Measured in T11g on the 500,000 listings below, under the other settings: of 1,440 statements as sent (four words of 0.1% to 10% and a pair of words, both orders, every mix of intent, category, state, city or zip, value range, and no, a one-month or a one-year time window), none planned differently at 1 than at 2, and the largest hash used 4.5 MB. Timed warm, 15 runs of each interleaved, the median at 1 against 2: M1 51.5 ms against 48.5 ms (+6%), M2 27.4 against 30.7 (-11%), F9 42.2 against 40.8 (+3%), and best match with a value range and a time window 56.4 against 54.8, 58.3 against 57.4, and 79.8 against 72.3 (+3%, +2%, +10%); the ranges of the two overlap in every case, so with the same plans the differences are noise. Those runs were at a `work_mem` of 64 MB. On 10 million listings a hash can outgrow `work_mem` and then works in batches on disk instead of in twice that memory; that was not measured.
- **`max_parallel_workers_per_gather = 0`**: no parallel workers for the search. Each worker would take its own `work_mem`, and the gate below counts searches, not workers. Measured in T11g on 500,000 listings of the proof's data, PostgreSQL 16 in 2 cores and 4 GB, warm, under the two settings: of 17 kinds of search as sent (12 newest first, 5 best match), PostgreSQL planned workers for two only, the many-filter mixes. Without them M1 took 172 to 228 ms against 133 to 174 ms (about 30% slower) and M2 62 to 79 ms against 80 to 109 ms (faster); the 15 others were unchanged. The loss is small, so they stay off.
- **`jit = off`** (*corrected after the final speed proof, T11h*): no JIT compilation for the search. PostgreSQL compiles a statement when its estimated cost passes `jit_above_cost` (100,000), and inlines and optimizes it past 500,000. PostgreSQL 16's default for `jit` is on; the live database's own value is not assumed, and the setting is right either way. The two-step statement's estimate counts its second step whether it runs or not: on 10 million listings N7 (`q=beside`) was estimated at about 1,080,000, almost all of it the `Matched` step that was never executed. Its work took 0.5 ms; JIT took 248 ms (generation 1 ms, inlining 12 ms, optimization 134 ms, emission 100 ms). JIT fired in 24 of the 36 plans of that run, up to about 1,050 ms, and common-word newest-first searches went from medians of 35 to 90 ms to 215 to 400 ms; N6 to N12, N14, F2 to F4 and B1 to B3 failed the 500 ms mark. The search's statements are short reads whose time is in reading pages, not in evaluating expressions, so compiling them buys nothing. Measured in T11h on 500,000 listings of the proof's data (PostgreSQL 16, 2 cores, 4 GB, 1 GB of shared buffers, warm; the statement as sent, under the settings text at 32 MB, with `SET LOCAL jit = on` added for the runs with JIT; median of 7 interleaved runs). At this size the common words' statements are estimated at about 48,000, below the thresholds, so JIT does not fire and both ways take about 1 ms. With the thresholds lowered for the session by the data's scale, 1/20 (5,000, and 25,000 to inline and optimize), as 10 million listings cross the server's own: `q=beside` took 1,049 ms with JIT (271 to 1,640 ms; JIT 271 ms of one run: optimization 164 ms, emission 80 ms) and 1.1 ms without; "mountains" 208 ms against 0.4 ms; "contact" 296 ms against 0.6 ms; two words, 1% and 10% (N13), 60 ms against 37 ms; a 0.1% word 43 ms against 30 ms.
- **Measured** for the two settings by the T11 measurement of 2 December 2026 (round three): on the proof's 10-million-listing database, PostgreSQL 16 in 4 GB, the settings set for the session, on statement 2 alone, on one connection, with no loads of the page and no other search at once, and on a local disk, not Amazon's (EBS). Cold and interleaved, best match on a 0.1% word fell from a 95th percentile of 3,122 ms to 445 ms; a 10% word with a 1% word, rarely together (N13), from 9,437 ms to 545 ms; a 0.1% word newest first from 3,619 ms to 589 ms. Best match on a 0.4% word (1.6 s), a word held only by old listings, and the state-and-category searches stay over 500 ms. **A common word under a one-month window (F9) was not helped at all**: over 10 s with and without the settings. The first many-filter mix (M1) was over 10 s without them and 7.8 to 9.8 s with them, over the limit either way. One search measured slower in the same interleaved run: a common word with a state and a city, 298 ms to 1,481 ms at the 95th percentile, in a mix that pushed every search's pages out of memory; the record of the measurement reads such figures as pessimistic, and the final proof times it again. On EBS a single read takes longer, so read-ahead should matter more there; that was not measured.
- **Only for the search.** `work_mem` is the memory of each sort, bitmap or hash, per connection: as a server or connection default it would let every connection of the pool take that much at once and could exhaust a small server. `SET LOCAL` keeps the settings to the search's own transaction; they end with it. The transaction holds nothing but the search's reads, writes nothing, and is ended by a rollback when the search ends, by an answer, at the time limit or by the caller's cancel; a cancelled statement leaves it aborted, and the rollback ends it, so the connection goes back to the pool with no transaction and the server's own values. Statement 1, which reads no table, runs before it, outside it.
- **Allowed on Amazon RDS.** All five (`effective_io_concurrency`, `work_mem`, `hash_mem_multiplier`, `max_parallel_workers_per_gather` and `jit`) are PostgreSQL settings of the `user` kind, which any login may set for its own session or transaction; checked on PostgreSQL 16 as a login with no special right. Amazon RDS lists `effective_io_concurrency` and `work_mem` as dynamic parameters of its PostgreSQL parameter groups and does not restrict `SET` of a `user` setting. Not yet tried on the live database: check 4 after the release (the implementation plan's "Checks after the release": a live search finds a listing) proves it there, because a refused `SET` fails the search.
- **At most `Search:Places` searches at once per engine task** (`ListingSearchGate`; *corrected after the reviews of T11g*, from a fixed 8). The pool allows 100 connections and search has no speed limit until T18, so without a bound 100 searches at once could ask for many times the server's memory. So on PostgreSQL a search waits for one of the places, one gate for the engine task, before it opens its transaction, and gives the place back when the transaction has ended. The proof's timed calls run one at a time, so its 3 places do not change what it measures. A search waits for a place within its time limit; one that gets none in time is refused as any search that reaches the limit is (422, its line of section 10.3). Waiting is counted in the limit (rule 1).
- **The worst case of memory.** Each step of a statement that holds rows in memory takes its own allowance of `work_mem`: each sort, each bitmap, each stored step of the two-step statement (`Recent` and `Matched`), and each hash, at `work_mem` as the others under `hash_mem_multiplier = 1`. A search runs one statement at a time, with no parallel worker. So the bound is places × (sorts, bitmaps and stored steps + hash steps) × `work_mem`. The most steps in one plan of the 1,440 measured above was 7, all newest first with a category, a value range and a one-month window: 2 sorts, 1 bitmap, the 2 stored steps, and 2 hashes, one of the time filter in each step. The statement can also take a hash for the value filter in each step, as best match did in the review, on 1 million synthetic listings on the reviewer's own server: **9 steps** (`ListingSearchOptions.MostStepsOfASearch`). An allowance is a cap, not what a step takes: on the 500,000 listings the largest hash held 4.5 MB and every sort at most 32 kB. A plan that joins the bitmaps of several filter indexes would take one allowance more for each; none of the 1,440 did.
- **The rule: engine tasks × places × 9 × `work_mem` ≤ a quarter of the database server's memory.** The rest of the server's memory holds its shared buffers, the routine analysis of `Artifacts` at statistics target 1,000 (340 MB to 1 GB, below), autovacuum and every connection's own memory; the measurement of 2 December 2026 (round three) records an out-of-memory kill in the 4 GB proof container. `work_mem` stays at least 16 MB; below that, lower the places. The cap is per engine task: each task has its own gate, so the database sees the places of every task. The two cases:

  | Database server | Engine tasks | Places | `work_mem` | Searches at most | A quarter of the memory |
  |---|---|---|---|---|---|
  | The 4 GB proof server | 1 | 3 | 32 MB | 3 × 9 × 32 MB = 864 MB | 1,024 MB |
  | Production, db.t3.micro, 1 GB | 1 | 1 (default) | 16 MB (default) | 1 × 9 × 16 MB = 144 MB | 256 MB |

  Both fit at the full 9 steps, and the allowances are caps that the measured steps stayed far below. **The rule is checked** at every change of the database server's size or of the number of engine tasks, and as the table grows, beside the check of the statistics target (release note point 10, and point 10 of section 10.4). A second engine task on the 1 GB server, for example, would make 2 × 1 × 9 × 16 MB = 288 MB, over its quarter: it needs a larger server first, or the rule recomputed for it.
- **The time limit** covers the wait for a place and the opening command with the rest (rule 1). **SQLite** is unchanged: no search waits, nothing is opened and nothing is set.
- **A release's migrate step can wait behind running searches.** An `ALTER TABLE` of the listing table waits until the searches that hold their transaction on it have ended: at most about the time limit, 2 seconds. While it waits, every new read and write of the listing table, searches and changes of listings alike, queues behind it for that time.
- **Read committed, not one snapshot.** Each statement of the transaction sees the data as it is when it starts, as before. One snapshot for the find and the loads (repeatable read) was considered in review and is recorded as an option, not taken.
- T11-60 tests it.

**Corrected after the speed proof: the word list's statistics.** PostgreSQL guesses how many listings hold a word from the most common words it keeps for the column; a word below them is guessed at half the share of the rarest one kept. At the default (the column's statistics target 100, so 1,000 words kept) every rare word was guessed at about 0.2% of the listings, about 15,900 of 10 million, and plans built on that guess, such as best match's and step 2's joins to values and periods, were made for a hundred times the true count. T11f's migration (section 12.1) sets the target of `SearchWords` to **1,000** (10,000 words kept), from the one class (`ListingSearchRules.SetWordListStatisticsSql`), on PostgreSQL only; the start-up schema sets it too. Measured on 500,000 listings of the proof's data:

| Target | A rare word is guessed at | Peak memory of one `ANALYZE "Artifacts"` | Time |
|--------|---------------------------|------------------------------------------|------|
| 100 (default) | 0.198% | 37 MB | 1.3 s |
| 250 | 0.068% | 88 MB | 2.4 s |
| 500 | 0.027% | 172 MB | 4.2 s |
| 1,000 | 0.011% | 339 MB | 8.9 s |

- Words of 0.1% and more are guessed within a few percent of the truth from 500 up.
- **Why 1,000.** From the proof's plan costs, on 10 million listings PostgreSQL prefers walking index 2 to the word index above about 9,500 guessed matches (0.095%). At 1,000 a rare word is guessed at about 1,100 of 10 million, nine times under that point; at 500, 3.5 times under; at 250, barely under. 10,000 was tried on the proof's server: a rare word was guessed at 52, but one analysis needed more than 4 GB and the server was killed.
- **The memory.** An analysis keeps a sample of 300 listings for each unit of the target, whole: 300,000 at 1,000, or the whole table when it is smaller, so the memory only becomes large past about 300,000 listings. The sample follows the largest target of any column of the table, so every column of `Artifacts` is analysed over that sample. Measured, that took 1.13 KB a sampled listing, about 1.6 times its stored size: 339 MB on the proof's data, and up to about 1 GB if every listing were near the 2 KB that PostgreSQL keeps in the row itself. At 10,000 it is 3,000,000 listings, over 3 GB.
- The migration sets the target and **does not analyze the table**: on a large table that is heavy. The routine (auto) analysis applies it by itself, at any time, with the same memory; or an operator's `ANALYZE "Artifacts"` does. Setting it blocks no read or write (section 12.1). The operator's note says so (section 10.4, point 10).

**Best match and the limit (question 5).** Best match scores every match and has no bound, so on a word that very many listings hold it runs past the limit and gets this refusal. That is the design, not a fault. By the first measurement it is under 250 ms up to about 30,000 matches, 0.4 to 0.6 seconds near 80,000, and about 5 seconds at 3% to 5% of listings. The message tells the caller what helps: another word, or a filter.

The value is one named number in the code. Raising it is a code change through this specification. Tests replace it with a short one.

### 10.3 The log line

A search that reaches the limit writes **one** log line:

It is written at level `Warning`, in the category `Dealoware.Api.Search`, with this message: `Search time limit reached: Sort=<newest or best>, Words=<number>, Filters=<names>, Page=<first or later>, LimitMs=<number>`

- `Words` is how many words the search text was cut into. `Filters` is the names of the filters that were set, from `intent`, `category`, `state`, `city`, `zip`, `value`, `time`, joined with commas in that order, or `none`. `Page` is `later` when a cursor was sent.
- The line holds **no search text, no word, no filter value, no cursor and no caller**. The log format adds the request's ID by itself (`src/Dealoware.Api/Observability/JsonLineConsoleFormatter.cs:57-61`).
- **Warning, not Error.** The existing alarms outside the engine count log lines at Error and Critical level and server-error answers (`docs/verification/2026-11-27__qa__verification__t09b-monitoring.md:59`, `:67`). A caller can make a search slow on purpose. So reaching the limit must write **no line at Error or Critical level, from any part of the engine**, the database layer included, and must not answer with a server error. Test T11-33 checks all of it.

### 10.4 Alarms and the operator's note (GP, close rule 6)

**T11 adds no alarm.** The alarms are not in the engine repository: they are kept with the deployment, outside it (`docs/verification/2026-11-27__qa__verification__t09b-monitoring.md:7`, `:65`). A new one is a deployment change, and waits for the owner's OK (architecture step, section 4.5).

The **operator's note** is part of T11's release note, in the implementation plan. It must contain:

1. **What the line is.** The exact message start, `Search time limit reached:`, with its level and category, and that one line is one refused search.
2. **How to count them.** How to read, from the engine's logs, the number of these lines in a period, by matching the level, the category and the message start. What to expect on a healthy system: few or none with `Sort=newest`. A newest-first search is refused only when its matches are all old, or when a filter leaves few or none (section 10.2). Lines with `Sort=best` are expected: best match on a very common word is refused by design (section 10.2).
3. **What a run of them means.** For `Sort=newest`, one of three things: a kind of search has become slow as the data grew (the line's `Sort`, `Words`, `Filters` and `Page` say which kind); the database is under load from something else; or a caller is sending broad searches on purpose.
4. **What to do.** A few a day: nothing. A run: look at the kind named in the lines and at the database's load. The time limit is not raised to make a run go away; a slow kind of search comes back to a task.
5. **What the line does not hold,** so that nobody looks for it: the search text, the filter values, the caller.
6. **That search has no speed limit until T18,** and that registering is open until T20 (architecture step, section 4.5).
7. **The access log in front of the engine.** The search text travels in the URL. Any access log in front of the engine must be checked not to keep query strings (architecture step, section 4.5).
8. **The tracing setting that must never be set.** The setting named in section 11.3 switches off the hiding of query strings in traces. With tracing on, it would send every sampled search text to the tracing service. The note names it and says it must stay unset.
9. **The refill.** What the line `Search text refilled: Listings=<n>, StaleLeft=<m>, StaleNew=<k>` means (section 9.4), that the checks after a release read it from the log of the migrate step, and that after a rollback and a roll forward the listings an older release wrote are found again only once the refill has run.
10. **The word list's statistics** (corrected after the speed proof, section 10.2). The release sets the statistics target of `SearchWords` to 1,000 and does not analyze the table. The routine (auto) analysis of `Artifacts` applies the target by itself, at any time and with no one asking; `ANALYZE "Artifacts"`, run by the operator at a quiet time, applies it too. Either holds a sample of 300 × 1,000 listings, or the whole table when it is smaller, in memory: about 340 MB on the proof's data, up to about 1 GB if listings are large, on top of what the database already uses. The sample follows the largest target on the table, so every column of `Artifacts` is analysed over it. So the memory only becomes large past about 300,000 listings: **before the table reaches about 300,000 listings, the operator checks the database server's memory**, and if it lacks the room, lowers the target by a change here or moves to a larger server, with the owner's OK. The target is not raised to 10,000: that needed more than 4 GB on 10 million listings. At the same checks, and at every change of the server's size or of the number of engine tasks, the operator checks the search's memory rule of section 10.2: engine tasks × `Search__Places` × 9 × `Search__WorkMemMegabytes` MB ≤ a quarter of the server's memory.

**A proposal for an alarm** on a run of these lines goes to the owner with the release note. Its threshold is set there, not here. It is a proposal, not a part of T11: it is built only on the owner's OK, as a deployment change.

## 11. Privacy, logs and traces

### 11.1 Parameters only

The search words, every filter value and every part of the cursor reach the database **only as parameters**. No query text is ever built with one of them inside it.

- This is the rule that keeps the search text out of the logs and the traces: both can show a query's text, and neither shows parameter values (11.2, 11.3).
- It is also what makes the search text data and never instructions.
- The one thing the engine adds to a word is the start-of-word mark of section 5.4. It is the engine's own fixed text, added to a word that holds only letters and digits.
- Test T11-35 reads the text of every database statement a search sends, and fails if a search word, a filter value or a cursor part stands in it.

### 11.2 Logs

- T11 adds one log line, that of section 10.3, and no other. No line of T11 holds the search text, a word, a filter value, a cursor or a caller.
- At the shipped log level the database command log is on (`src/Dealoware.Api/appsettings.json:4-5`). It shows no parameter value: nothing in `src/` switches that on, and T11 must not. The log format writes only the first line of a database message (`src/Dealoware.Api/Observability/JsonLineConsoleFormatter.cs:16-19`, `:87-96`).
- The request line is not logged at the shipped level. If it were, the log format replaces a URL's query string (`src/Dealoware.Api/Observability/JsonLineConsoleFormatter.cs:24-26`, `:99-105`).
- Test T11-36 runs searches whose words, filter values and cursor are marker texts, with every log category captured through the engine's own format, and fails if a marker appears, plain or URL-coded.

### 11.3 Traces

Tracing is off unless it is switched on (`src/Dealoware.Api/Observability/ObservabilityExtensions.cs:38-49`, `:54-56`). When it is on, the engine makes a span for each incoming request and takes the spans the database driver makes for each database call (`:44-45`). The search text travels in the URL, so both kinds matter.

1. **The database call.** T11 does not rely on what the driver puts in its span. Rule 11.1 keeps every word, filter value and cursor part out of the statement, so they are in the span only if the driver wrote parameter values there, and test T11-37 reads what is sent to find out.
2. **The URL.** The engine sets nothing about query strings in traces today (`src/Dealoware.Api/Observability/ObservabilityExtensions.cs:38-49`). The tracing library the engine uses (`OpenTelemetry.Instrumentation.AspNetCore`, version 1.21.0, `src/Dealoware.Api/Dealoware.Api.csproj:12`) states in its own README that a request's span carries the URL's query, that the values in it are replaced with the text `Redacted` by default, and that one environment setting, `OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_DISABLE_URL_QUERY_REDACTION`, switches that off. T11 does not take the README's word: test T11-37 proves the default for the search route.
3. **The setting.** T11 adds no code about it. It goes into the operator's note as a setting that must never be set (section 10.4, point 8).
4. A library update that changed the default would be caught by the same test.

The names of the parameters (`q`, `city` and so on) may appear in a span. Their values may not.

### 11.4 Fields a listing is found by but that are not shown

Category, state, city and ZIP are not in a search result (section 3.4). But a signed-in caller can learn them for an Active listing by filtering: a listing that appears with `state=TX` is in Texas. That is intended. They are the fields a listing is meant to be found by. Kind is neither shown nor filtered.

**How the one privacy rulebook treats this: it is not changed.** No file in `src/Dealoware.Domain/FieldAcl/` changes in T11. The rulebook has no rule for a participant reading any listing field (`src/Dealoware.Domain/FieldAcl/FieldClass.cs:47-54`; `src/Dealoware.Domain/FieldAcl/FieldPolicy.cs:96-99`, `:154-169`), and search does not consult it: what a result shows is fixed by the answer's own type (`src/Dealoware.Application/Artifacts/Dtos/DiscoverableArtifactResponse.cs:25-68`; architecture step, section 4.5). A new class for four fields, which no code would ask, would be the larger change and would guard nothing.

So the rule is kept where the rule for shown fields already is, with tests:

- **Shown:** exactly the seven fields of section 3.4. The comment on the answer's type gains one paragraph that names the four fields found by but not shown, and says that adding a shown field or a filter is a specification change. An existing T10 test pins the seven (`tests/Dealoware.Api.Tests/ListingStatusTests.cs:288-304`) and stays.
- **Found by:** exactly the filters of section 7.2. No other parameter narrows a result (section 3.3, rule 5).
- Test T11-38 pins both lists, and checks that the rulebook's list of classes is as it was.

## 12. Database changes

T11 changes one table, `Artifacts`. It gains the three text columns and the mark (sections 9.1 and 9.3), the word list (9.2) and seven indexes (9.6). Nothing that exists is changed or removed.

### 12.1 The migration

One migration, named in the engine's pattern as `<14-digit time>_ListingSearchWordList` (`src/Dealoware.Infrastructure/Persistence/Migrations/20261128000100_ListingStatusKindCategoryLocation.cs:25`). The plan sets the time. It has two parts, in this order:

| Part | Adds | How |
|------|------|-----|
| 1 | `SearchNames`, `SearchDescriptions`, `SearchProperties` and `SearchTextVersion`, each nullable with no default; indexes 2, 3 and 4 | Through the model, on both databases |
| 2 | `SearchWords`, by the statement of section 9.2; indexes 1, 5, 6 and 7, each as `CREATE INDEX IF NOT EXISTS` | Raw SQL. Runs on PostgreSQL only and does nothing on SQLite, in the pattern of `src/Dealoware.Infrastructure/Persistence/Migrations/20261006000380_AdminAuditLogAppendOnly.cs:21-22`, `:62-66`. |

**The migration fills no row.** The listings that exist are filled by the refill pass, which the migrate step runs right after the migrations, one listing at a time, **before the new version starts** (section 9.4). Until the pass has run, a listing that exists is found only by the words of its intent, not by its name, its description or its properties. The text is built by one piece of engine code; a second copy of that rule, written in SQL for the migration, could drift from it.

**Corrected after the speed proof: a second migration.** `20261130000100_ListingSearchWordStatistics` runs `ListingSearchRules.PostgresStatisticsStatements`, one `ALTER TABLE "Artifacts" ALTER COLUMN "SearchWords" SET STATISTICS 1000`, on PostgreSQL only, and nothing else; its `Down` puts back the default. It changes no column, index or row, passes the release migration check (no `TYPE`, `DROP` or other refused word), is safe to run twice and does not analyze the table (section 10.2). Setting the target takes a ShareUpdateExclusiveLock on `Artifacts`: it blocks no read or write, but it can wait behind a running manual `ANALYZE` or an anti-wraparound vacuum of the table, and the migrate step with it. The start-up path of rule 7 runs the same statement after part 2. T11-58 tests it.

### 12.2 Rules

1. **Additions only.** Every new column may be null and has no default, so an insert of the previous release, which does not name them, still works. No index is unique. The release migration check enforces this (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:11-36`).
2. **The raw SQL passes that check's word list** (`tests/Dealoware.Api.Tests/ReleaseMigrationRules.cs:57`, `:150-156`). It holds one `ALTER TABLE ... ADD COLUMN` and four `CREATE INDEX` statements. The check refuses `ALTER` when the word `TYPE` follows it anywhere in the same SQL; the statements hold no such word. Tried against the check's own pattern: no match.
3. **The raw SQL is safe to run twice.** Its `ALTER TABLE` and its `CREATE INDEX` statements carry `IF NOT EXISTS`. Checked on PostgreSQL 16. Part 1 runs once, as every model migration does.
4. **Reads and writes wait while it runs.** Adding the word list rewrites the listing table once, and until the migration's transaction ends, every read of that table waits as well as every write. Each index build after it holds up writes. The table is small today. Doing this on a large live table is recorded for the growth step (architecture step, section 6).
5. **`BaselineSchema` is not edited**, and the SQLite model must show no pending change, as for T10 (the T10 specification, section 10, rules 4 and 5).
6. **The model's snapshot** gains the four columns of part 1 and indexes 2, 3 and 4. `SearchWords` and indexes 1, 5, 6 and 7 are not in the model.
7. **Test and development databases get the same raw SQL.** A test host, and the engine started in Development, make their schema from the model and not by the migrations (`src/Dealoware.Api/Program.cs:386-391`; `src/Dealoware.Infrastructure/Persistence/DatabaseSchemaBootstrap.cs:31-36`; `tests/Dealoware.Api.Tests/TestCollection.cs:76-90`). The model has no `SearchWords`, so on a PostgreSQL test host every search would fail. So the raw SQL of part 2 is written once, in the one class of section 9.7, and run from two places: the migration, and the start-up path that makes the schema from the model, on PostgreSQL, right after it has done so. It is safe on every start (rule 3). Test T11-39 makes one database by the migrations and one by that path, and compares them in PostgreSQL's own catalog: the word list's expression and the seven index definitions must be the same.
8. **The schema-change login** needs no new right: it may create things in its schema (`src/Dealoware.Infrastructure/Persistence/DatabaseRoles.cs:131-132`). No add-on is installed.

### 12.3 The previous release, a rollback and a roll forward

The previous release (the last `release-*` tag) must keep working on the new schema, because a rollback redeploys it and the schema is not rolled back (GP, "When a task is closed", item 4; GA §12).

- **It reads and writes as before.** Its inserts do not name the new columns, which stay null. PostgreSQL makes the word list for every row written, whichever release wrote it. That must not fail: the upgrade rehearsal has the previous release write a listing on the new schema, on PostgreSQL 16 (`scripts/upgrade-rehearsal/run.sh:10-16`).
- **While it runs,** its own search reads every row, and T11's rules are not applied: own listings are shown, a fragment matches, and there are no filters and no pages.
- **What it leaves behind is stale rows** (section 9.4). A listing it created is found only by its intent, which PostgreSQL reads directly, and not by its name, description or properties. One it edited or corrected is found by its old words. No data is lost.
- **After the roll forward** the migrate step's refill pass fills those rows before the new version starts, and the engine's own pass fills what the old version wrote while the two were switched. Test T11-54 plays this through.

### 12.4 Every place that must follow the schema

| Place | Where | T11's change | What enforces it |
|-------|-------|--------------|------------------|
| The database check's hash of a known record, which covers all stored columns of a row | `src/Dealoware.Infrastructure/Persistence/DatabaseCheck.cs:23-27`, `:320` | For `Artifacts` the hash leaves out the three text columns, the mark and the word list. The refill pass writes them without moving `UpdatedAt`, so a listing refilled after the cutoff would look different on the live database and on the restored copy, and the restore test would report a mismatch that is not real. The output keeps its shape. | T11-57 |
| The database check's lists of creation times, change times and deletes | `src/Dealoware.Infrastructure/Persistence/DatabaseCheck.cs:45`, `:88`, `:121` | None: no new table, no new time column, no new delete | The existing `DatabaseCheckCommandTests` |
| The SQLite time columns | `src/Dealoware.Infrastructure/Persistence/SqliteDateTimeOffsetRewrite.cs:28-90` | None: no new column holds a time | `TD_ADM_066_SqliteRewrite_ColumnsMatchModel` |
| The tables each database login may change | `src/Dealoware.Infrastructure/Persistence/DatabaseTableGrants.cs:27-32` | None: `Artifacts` is in the list already, and the refill pass needs no more | The existing grants tests |
| `BaselineSchema` and the frozen baseline lists | Section 12.2, rule 5 | Not edited | T11-40 |
| The model's snapshot, and the pinned list of migrations | `tests/Dealoware.Api.Tests/DatabaseMigrationBaselineTests.cs:721-736` | Section 12.2, rule 6; the list gains the T11 migration | T11-39, T11-45 |
| The schema of test and development databases | `src/Dealoware.Infrastructure/Persistence/DatabaseSchemaBootstrap.cs:31-36` | Section 12.2, rule 7 | T11-39 |
| The PostgreSQL CI job's list of classes, and the upgrade rehearsal | `.github/workflows/ci.yml:141`; `scripts/upgrade-rehearsal/run.sh` | The new classes; one search step | T11-46, T11-43 |

## 13. The speed proof (E2.3)

### 13.1 What is proved

HLS version 10, E2.3, asks that 95 of 100 **newest-first** searches finish within 500 ms on 10 million listings (PRD NFR-2, NFR-5, decision 78). Best match is exact and has no such target above about 30,000 matches **(question 5)**. T11 closes on a **local** proof **(question 2)**; the hosted check at that size joins the load test before the growth step that reaches it (HLS X6). The proof is for one caller at a time. The peak, with many callers at once, is the load test's.

### 13.2 What the first measurement showed

The first measurement was groundwork, not a T11 piece, and nothing of it is merged. The architecture step, sections 4.4 and 7, gives its results. In short, on 10 million made-up listings: a text index on each of the three tables took 46 to 186 seconds for a common word, newest first, and was dropped. With the word list on the listing row, newest-first searches took 1 to 19 ms for the words tested, with or without a single filter; the matches of those words were spread evenly over time. Best match stayed under 250 ms for 95 of 100 runs up to about 30,000 matches, and took about 5 seconds at 3% to 5% of listings. A word with category, state, value range and time window took 2.0 seconds, and 0.24 to 0.47 seconds with index 3 of section 9.6; a rarer mix still took 0.3 to 0.7 seconds. **Its limits.** It ran on PostgreSQL 15, timed the database only, warm, on a machine with far more memory than the target, repeating one word of each kind, with the listing rows on disk in no order. A pass there is not the proof. The final proof below differs in each of these points.

### 13.3 The data set

Made-up data, made by a program kept in the repository (the "data maker") from a fixed seed. It holds no real person, listing or address.

| What | Amount | Why |
|------|--------|-----|
| Listings | **10,000,000** in all, **inserted in the order of their creation times** | E2.3's number. A live table is written in time order, so listings of one period lie together on disk. |
| Status | Active 80%; Paused 5%, Held 1%, Reserved 4%, Completed 5%, removed 5% | No live mix exists to copy. One in five not Active is set high on purpose; how that fifth is split only makes sure that each status is present. |
| Owners | 500,000 made-up owner IDs | 20 listings each on average, well under the listing limit of 100 |
| Entities and properties | One entity for 90% of listings, two for 10%. 0 to 6 properties for each entity, 3 on average. | The engine's tests and its simple page make one entity for a listing; a second one exercises the joined text columns |
| Values | None for 25%; one in USD for 70%; USD and a second unit for 5%. Amounts from 1 to 1,000,000, small ones more common. | So that a value range is neither empty nor everything |
| Time periods | One for 30% of listings | So that a time window leaves most listings out |
| Location | For 85%: state, city and ZIP. The largest state holds about 12% of them, the smallest under 0.2%. 20,000 cities, 40,000 ZIPs. | So that a location filter can be wide or narrow |
| Category | goods 50%, services 15%, vehicles 10%, rentals 10%, other 10%, property 5% | The same |
| Intent | `sell` 50%, `buy` 20%, `rent` 10%, `offer` 10%, `exchange` 5%, others 5% | The intent is searched, so `sell` is the most common word there is |
| Creation times | Spread evenly over two years | So that the newest order has real work to do |
| Words that are not spread evenly | Three words, each held by 1% to 5% of listings and **only by listings older than a year**. Three common words, held by 1%, 3% and 5% of listings and spread over time, which a narrow filter of a category, a state and a city leaves to exactly 30 shown listings (N19). *(Corrected at T11's close; T11e review, finding 1: the first wording named three words held only by listings of one category and one state. Such a word is rare, so N19 could not show the hard case; nothing else used that set, and it is dropped.)* | The hard case for newest first (section 10.2): the newest listings hold no match, or a filter leaves few or none |

**Word classes.** The first measurement repeated one word of each kind, which keeps that word's pages in memory. The proof uses many different words for each share of listings:

| Class: share of Active listings that match the word | Different words | Class | Different words |
|-------|------|-------|------|
| 50% | 1: the intent `sell` | 1% | 10 |
| 10% | 5 | 0.4% | 20 |
| 5% | 5 | 0.1% | 20 |
| 2% | 10 | 0.001% | 200 |

- The share is counted after filling, with the word typed as the last word, so as a start of a word. The record gives the count for every word. 0.1% is about 8,000 matches and 0.4% about 32,000.
- The class words are ordinary English words, placed by thirds in names, descriptions and property values. All other text is drawn from a list of 20,000 ordinary English words, the n-th most common about 1/n as often, so that the word index holds a few very common words and many rare ones, as real text does. The lists are written into the repository with the data maker.
- **The calling participant** is a real participant record with a key, and owns 100 Active listings that hold a 10% word.

### 13.4 The machine

| What | Limit | Why |
|------|-------|-----|
| The database | PostgreSQL 16 in a container, on a local machine, with nothing else at work on it. Its shared memory is set (for example `--shm-size=1g`), and its data sits on a Docker volume, not in a folder of the host. | The version CI and the upgrade rehearsal use (`.github/workflows/ci.yml:102`). The first measurement's times were uneven when the machine was busy. |
| Its processor and memory | 2 cores and 4 GB, of which 1 GB is PostgreSQL's own buffer | The target size (architecture step, section 4.4). The listing table with its words does not fit in 4 GB, so the proof includes reading from disk. |
| Its other settings | PostgreSQL 16's defaults, apart from `shared_buffers = 1GB` (the buffer named in the row above) | So that the result does not rest on tuning that nobody would remember to repeat |
| The engine | The merged code, built for release, production settings, logs at the shipped level, tracing off. On the same machine, outside the container. | The whole call is timed, so the engine is part of it |

The record names the machine's processor, memory and disk.

### 13.5 The timed searches

Every search is a real HTTP call to the engine, signed in **with a key**, the sign-in path with more database work (`src/Dealoware.Api/Auth/AuthHelper.cs:107-110`). `limit` is left out unless named, so a page is 50. "A word of a class" means a different word of that class on each run. *(Corrected at T11's close; T11e review, finding 2: within one round, each search has a word of its own, so that no search reads its word warm from another search of the same round. Only the 10% class, with 5 words for 20 uses a round, must share, and then no search that is only recorded reads a word before a judged search that uses it.)*

| # | Search | Judged? |
|---|--------|---------|
| N1 to N8 | Newest first, one word of each class: 0.001%, 0.1%, 0.4%, 1%, 2%, 5%, 10%, 50% | Yes |
| N9 | Newest first, the three-letter start of a word that has the most matches in the data | Yes |
| N10 | A 10% word with `limit=100` | Yes |
| N11 | Ten words: two of each class from 10% down to 0.4% | Yes |
| N12 | Two common words that are often together: a 10% word and `sell` | Yes |
| N13 | Two common words that are rarely together: a 10% word and a 1% word | Yes |
| N14 | The 100th page of a 10% word. Its cursor is read once, before the run; the call with that cursor is timed. | Yes |
| N15, N16 | A word in no listing; the ignored word `the` alone, which is searched as a start of a word (section 5.5) | Yes |
| N17 | A word held only by listings older than a year | Yes |
| N18 | A 10% word with a state and a category under which it has **no** match | Yes |
| N19 | A common word (1%, 3% or 5% of listings, spread over time), with a category, a state and a city under which it has **fewer than 51** matches: 30 as built. *(Corrected at T11's close; T11e review, finding 1: the first wording was "a word of one category and one state", a rare word that the word index finds at once.)* | Yes |
| F1 to F9 | A 10% word with one filter alone: `intent=sell`; `category=goods`; `category=property`; the largest state; the smallest state (state alone, and category alone, were not timed in the first measurement); a state and a city; a ZIP; a value range of 10 to 500 USD; a time window of one month. City and ZIP differ on each run. | Yes |
| M1 | A 10% word with `category=goods`, the largest state, the value range and the time window together | Yes |
| M2 | The same with `category=services` and a state of about 8%: the rarer mix of the first measurement | Yes |
| B1, B2 | Best match, a word of class 0.1% and of class 0.4% | Yes |
| B3 | The 20th page of a 0.4% word under best match, timed in the same way | Yes |
| B4 to B6 | Best match, a word of class 1%, 5% and 10% | **No.** Recorded, with how many runs ended in the time-limit refusal. |

### 13.6 How it is measured, and the pass mark

1. **What is timed.** The whole call, at the client: from sending the request to the last byte of the answer. The sign-in check is inside it.
2. **Cold start.** Before the run the database is stopped and the machine's file cache is emptied; the record says how. There are **no warm-up runs**. *(Corrected at T11's close; T11e review, finding 4 and nits: as built, the database is stopped, the page cache of Docker's Linux machine is emptied, and the database is started again, with one direct disk read recorded. The engine is then started and the run waits until the engine's own start-up work, its search warm-up (section 10.2, rule 6) and its refill pass, is done; both are part of the engine, as in production. Before round 1 one signed-in call is sent that is refused before anything reaches the database (no `q`), so that the engine process's own first-request work is in no search's time. Neither reads a word or a page of the listing table, so neither is a warm-up run of a search.)*
3. **Interleaved.** The run is 200 rounds. In each round every search above is called once, in a fixed mixed order. So the first call of every search is a cold one, and no search lives off the pages its own last run left in memory. 200 is chosen so that the 95th percentile is a run that was measured, the 190th, with ten slower runs above it.
4. **The pass mark.** **Each** judged search, on its own, must have its 95th percentile at or below **500 ms** over its 200 calls, the cold first call among them. A fast search cannot make up for a slow one.
5. **Best match.** B1 to B3 are judged, because their words match up to about 30,000 listings. B4 to B6 are recorded and not judged **(question 5)**.
6. **Every answer must be right.** A call counts only if the answer is 200 and holds what the data maker says it must: the right number of results, none the caller's own, none not Active. For a judged search, a 422 from the time limit is a failed call. *(Corrected at T11's close; T11e review, finding 3: as built, every answer is compared with a reference written from this specification and run on the database: newest first must return the same listings in the same order, and best match the same listings in the reference's exact order of rank, creation time and ID. The raw calls are written before any check, so that a fault in the checker loses no timed run.)*
7. **A miss.** If a judged search misses, it goes to the owner with its numbers, before T11 closes, to become a named limit or a rule, as best match on a very common word did. It is never settled by a silent cap, by taking the search off the list, or by raising the time limit. The searches most likely to miss are N17 to N19, M1, M2, F5 and the cold first calls of B1 to B3; all stay judged as this section says. *(Corrected at T11's close: the misses of the final proof went to the owner and are recorded as known limits, or as searches near the target, by PRD decisions 87 and 90, section 10.2. Every one stays judged and on the list.)*
8. **The time limit.** The slowest single newest-first call of the whole run, cold calls included, is recorded, and the time limit is fixed against it (section 10.2). *(Corrected at T11's close; PRD decision 90: the limit stays 2,000 ms, and stays at least about 1.5 times the slowest single call of the searches expected to answer, every search but the known limits of section 10.2, cold first calls included; section 10.2.)*

### 13.7 The index-use test

A test on PostgreSQL, in CI (T11-42). It runs the real migration into a database of its own, writes a few thousand listings, and asks the database for its plan. It guards against a later change that quietly turns a search back into a read of every row (architecture step, section 4.4).

1. **Each index is usable for what it was made for.** For each of the seven indexes, the condition it serves is taken from the one class of section 9.7 and planned alone. The plan must name that index, with a condition on its first column. For index 1 the condition is a word; for index 7 it is the stale-row condition.
2. **Newest first does not read the table in full.** For each kind of newest-first search (one word; several words; each filter; a first and a later page), the search's own statement is planned. No plan may read `Artifacts`, `ArtifactValues` or `TimePeriods` from end to end. A plan may walk index 2 with no word condition on it, because the statement stops at one page.
3. **Best match** must name index 1 for a word that few listings hold.
4. On a small table a database may rightly prefer to read every row. So the test tells the database, for the planning only, not to choose a full read where an index can be used. A full read that still appears means no index fitted.

*(Corrected at T11's close; T11a review, finding 5; T11c review, findings 1 and 2; T11d review, findings 4 and 5, and departures.)* As built:

- **Rule 1, index 7.** Its condition is the index's own `WHERE` clause, so its plan names the index with no condition on a column. The test checks it by its name; T11-54 shows `Index Only Scan using "IX_Artifacts_Search_Stale"`.
- **Rule 2, what counts as a full read.** Besides a read of a whole table, a read of a whole index, or of an index with only the Active condition, counts as a full read and fails the test. A plain walk of index 2 is allowed, as rule 2 says. For a filter, the plan must use that filter's index with a condition on its first column.
- **The harness** runs `VACUUM ANALYZE` after writing its listings: rows written after the word index sit in its list of entries not yet merged, and the planner then avoids it. For the filter plans it also switches off hash and merge joins, for the planning only.
- **What the test proves.** Switching planner routes off proves that a plan with no full read exists, not that PostgreSQL chooses it on its own. The guard for that is the plans read at full size in the speed proof (section 13.8, item 4). F2 to F5 and F9 are the plans to read there first. In production, how many entries wait in the word index's list depends on autovacuum and on `gin_pending_list_limit`.

### 13.8 What goes in the verification record

1. The data maker's commit and seed; the row count of each table; the shares of section 13.3 as counted, and the count of matches for every class word.
2. The machine, the container's limits and shared memory, the volume, PostgreSQL's version and settings, how the cache was emptied, and the engine's commit.
3. For each search: its parameters, the first (cold) call, the median, the 95th percentile and the slowest of its 200 calls, and pass or fail. For B4 to B6 also the number of calls refused at the time limit.
4. For each search: PostgreSQL's plan for statement 2 as run on the full data, with the time and the reads it reports. *Corrected after the final speed proof (T11h):* each plan is taken inside a transaction that begins with the engine's own settings text (`ListingSearchStore.SearchSettingsSql`, at the `work_mem` the proof gives the engine, 32 MB), so the plan recorded is the plan the engine runs: before, the plan step ran with the server's own settings, so its plans showed parallel workers the engine never uses and a `work_mem` that was not the engine's.
5. The size of the listing table, of each of the seven indexes, and how long the column, the fill and each index took to make.
6. The slowest single newest-first call, and the time limit as confirmed against it. *(Corrected at T11's close: the slowest newest-first call of all, and the slowest single call of the searches expected to answer, which the rule of section 10.2 counts, with the limit's ratio to it.)*
7. The time of 200 listing creates, 200 owner edits and 200 offer writes on the filled table, and of a pause, an edit of the text, an offer write and the refill of one listing, on a listing whose text columns are at the caps. An offer write takes a claim on the listing row (`src/Dealoware.Infrastructure/Persistence/ArtifactRepository.cs:106-109`), and the row is now wider. T11 sets no pass mark for these: the target for calls other than search belongs to the load test (HLS X6). The numbers are reported to the project owner with the record.
8. A plain statement that this is a local proof for one caller at a time, and that the hosted check at this size joins the load test of the growth step that reaches it.

The data maker and the list of searches stay in the repository, so that each load test reuses them.

*(Corrected at T11's close; T11e review, departures.)* What the tool fixed that this section leaves open, and what the record must say about it:

- The data ends on 1 November 2026: creation times are spread over the two years before it, and "older than a year" means created before 1 November 2025. The time window of F9, M1 and M2 is May 2026. N18's state and category are California and services. The state weights and the share of the "other" intents are those the tool's header records.
- To load 10 million rows in creation order, the data maker drops every key, index and foreign key of the five listing tables, loads the rows, and makes them again, each timed; it then checks that the catalog is the same as the migration made it. So the indexes are freshly packed and the word index has no entries waiting to be merged: in that one way the data is kinder than a live table. The record says so.
- The plans of item 4 are taken of the statement the engine's public search call sends, read after the timed run, so on a warm cache: they show each plan's shape, not a cold call.
- A call refused at the time limit is timed at about the limit, so its time is a lower bound of what the search would have taken.
- *Corrected after run 3 of the final proof (on `5f6f11d`, 3 December 2026 UTC):* the script connects the tool and the engine to the database by `127.0.0.1`, never `localhost`, and the server's throwaway certificate names `127.0.0.1`. The port is published on `127.0.0.1` only, and on Windows a name that resolves to `::1` first waits about 2 s for the refused IPv6 connect before it tries IPv4. The database driver opens a new connection for each cancel request, so with `localhost` each search refused at the limit reached the client about 2 s late, and its statement kept reading for those 2 s. Runs 1 to 3 connected that way; run 3 is recorded beside the clean one; a refusal of the clean run reaches the client at about 2.05 to 2.15 s.

## 14. Details the HLS leaves to this task (HLS §6)

| Point HLS §6 leaves open | T11's answer |
|--------------------------|--------------|
| Names of fields and calls | The route is kept. The parameter names are in section 3.2, and `nextCursor` in section 3.4. |
| Exact sizes | The search text: 200 characters, 10 words. The page: 50 by default, 1 to 100, kept. The start-of-word match: a last word of 3 characters or more. The caps on the text columns: section 9.1. The cursor: at most 102 characters. The filter values: sections 3.2, 7.5 and 7.6. |
| The time limit after which a search is refused, and the pass mark of the local speed proof (E2.3) | 2,000 ms to start with, fixed after the proof (section 10.2). The pass mark: section 13.6. |
| The wording of each refusal | Section 3.5 |

## 15. Compatibility

- Every new parameter is optional. The one new answer field, `nextCursor`, is added. Nothing is removed, renamed or given a new type.
- What a caller of the previous release can newly meet: their own listings are gone from their results (section 4, rule 4); words are matched by the rules of sections 5.3 to 5.6, so a fragment and the wildcards `%` and `_` no longer match; a page holds the newest matches (8.1); and three new refusals, rows 4, 5 and 23 of section 3.5. Each rests on one of the owner's answers (section 1.3).
- Nothing else changes for such a call. In particular a repeated parameter and `limit` are read as they are today (section 3.3, rules 2 and 6).
- The engine's simple web page no longer shows a user their own listings in its search box (`src/Dealoware.Api/wwwroot/app.js:259-285`). The page is not changed.
- Until T20 adds key scopes, any key of a participant can call search, because a key carries only its owner (`src/Dealoware.Api/Auth/AuthHelper.cs:98-114`). T20 must refuse an assistant key at this route (GA §5).
- The previous release on the new schema: section 12.3. Releasing T11 to production needs the owner's OK, as a separate step after the pieces merge (implementation plan).

## 16. Tests that prove T11 done

Each HLS item has at least one test (GP, "When a task is closed", item 2). **Both** means the test runs on SQLite in the main CI job and on PostgreSQL in CI's PostgreSQL job. **PG** means the PostgreSQL job only; such a test is skipped on SQLite with its reason, as the existing ones are (`tests/Dealoware.Api.Tests/PostgresOnlyFactAttribute.cs:3-10`). **SQLite** means the main job only. **Rehearsal** is CI's upgrade rehearsal from the last release. **Proof** is the run of section 13, outside CI.

No test of the first version is withdrawn. T11-17, T11-19, T11-38, T11-39, T11-41 to T11-45, T11-47 and T11-48 are reworded for the word list on the listing row, and T11-53 to T11-57 are new. T11-58 and T11-59 were added after the speed proof (T11f), T11-60 in T11g.

### Each rule and its tests

| Item | Rule, in short | Tests |
|------|----------------|-------|
| E2.1 | The fields in which words are looked for (section 5.3) | T11-10, T11-16, T11-17 |
| E2.1 | A word matches whole, and the word typed last also as a start | T11-13, T11-15, T11-16 |
| E2.1 | Each usable word, in any order, anywhere in the listing | T11-10, T11-17, T11-51 |
| E2.1 | Word endings, ignored words, folded letters | T11-13, T11-14, T11-16, T11-52 |
| E2.1 | The search text is data: symbols and operators are separators | T11-11, T11-35 |
| E2.1 | The SQLite path, and how it differs | T11-18 |
| E2.1 | The intent filter | T11-21 |
| E2.1 | The category filter | T11-21, T11-25 |
| E2.1 | The location filters: state, city, ZIP | T11-21, T11-22, T11-25 |
| E2.1 | The value range, in one unit | T11-21, T11-22, T11-24 |
| E2.1 | The time window | T11-21, T11-22, T11-24 |
| E2.1 | Filters join with "and", and take no wildcard | T11-21, T11-23 |
| E2.1 | The newest order, which is the default | T11-01, T11-26, T11-27 |
| E2.1 | The best-match order; a repeated word cannot outrank a name | T11-19, T11-20, T11-27 |
| E2.1 | Pages through the whole result | T11-26 to T11-32 |
| E2.1 | Listings in any status but Active, and removed ones, are left out | T11-07, T11-17, T11-31 |
| E2.1 | No answer names who owns a listing | T11-08, T11-29, T11-38 |
| E2.1 | The caller's own listings are left out | T11-06, T11-09, T11-31 |
| E2.1 | The call, its refusals, and old-style calls | T11-01 to T11-05, T11-12, T11-49 |
| E2.1 | What one call may cost | T11-12, T11-33, T11-34, T11-50 |
| E2.1 | Nothing typed reaches logs or traces | T11-35, T11-36, T11-37 |
| E2.1 | Nothing that works today is lost | T11-01, T11-04, T11-09, T11-45 |
| E2.3 | The text on the listing row: current after every write, capped, refilled when stale | T11-53, T11-54, T11-55 |
| E2.3 | The word list and the word index | T11-39, T11-41, T11-42, T11-56 |
| E2.3 | The filter indexes | T11-39, T11-41, T11-42 |
| E2.3 | The PostgreSQL-only rules are in fact run on PostgreSQL | T11-39, T11-46 |
| E2.3 | The speed target for newest-first searches; best match recorded | T11-47, T11-48. The peak with many callers is the load test's (HLS X6). |
| E2.3 | The database change keeps existing data, the previous release and the restore test's check | T11-40, T11-43, T11-44, T11-57, T11-58 |
| E2.3 | Newest first in two steps, with the same answer as the single statement (corrected after the speed proof) | T11-59 |
| E2.3 | The search's reads in one read-only transaction with settings of its own, at most the set places of searches at once per engine task, both numbers engine settings checked at start-up (corrected after the speed proof, T11g) | T11-35, T11-60 |

### The call

1. **T11-01** (Both) An old-style call, `?q=word` and `?q=word&limit=2`: 200. The answer has `query`, `results`, `totalCount` and `nextCursor`, and no other field. Each result has exactly the seven fields of section 3.4. The results are newest first. With no `limit`, at most 50 come back. `limit=0` and `limit=-5` count as 1, and `limit=1000` as 100. `totalCount` is the number of results on the page.
2. **T11-02** (Both) No sign-in, a token that is not valid and a key that is not valid: 401 with no body, also when a parameter is bad. A key works, and a short-lived token works.
3. **T11-03** (Both) Each refusal of section 3.5, rows 2 to 5 and 7 to 22, gives its code and its exact wording, and sends no statement to the database. For row 2: each of `intent`, `city` and `valueUnit` with U+0000, U+0001, a tab, U+007F and U+0085 inside the value is refused with that parameter's name; with two of them at fault, the first in the order of row 2 is named; the answer is never a server error, and no line at Error or Critical level is written. A tab at an end of the value is trimmed and not refused.
4. **T11-04** (Both) How parameters are read (section 3.3). A call with two faults gets the message of the earlier row. A blank value counts as left out, except for `q`. `Q=word&LIMIT=2` is read as `q=word&limit=2`. `?q=red&q=lamp` is the search text `red,lamp`, answered 200, and echoed so in `query`. `state=TX&state=TX` is refused as a state. `owner`, `ownerParticipantId`, `kind` and `status` change nothing. `limit` is as today: `+5` and `5` with white space around it are 5; `2147483647` counts as 100; `2147483648`, `5.0`, `abc`, an empty `limit=` and `limit=2&limit=2` are each 400 with no body, also for a call with no sign-in.
5. **T11-05** (Both) A `q` with no word, such as `%`, `_`, `!!!` and `ß`: 200 with no results, `nextCursor` `null`, and no statement sent, while a listing that today's `%` would find exists.
49. **T11-49** (Both) The number and time refusals, case by case. `valueMin` and `valueMax` (row 17): refused are an empty sign `-`, `+5`, `1e3`, `1,000`, `1.`, `.5`, `1.23456`, `0x10`, `NaN`, a number with white space inside, a number of 16 digits, and `100000000000000`; accepted are `0`, `-0`, `007`, `5`, `-5.5`, `0.0001` and `99999999999999.9999`. `timeFrom` and `timeTo` (row 19): refused are a date alone, a time with no offset, a small `t` or `z`, a space in place of `T`, `2026-02-30T00:00:00Z`, hour 24, minute 60, second 60, month 13, eight digits after the point, the offsets `+14:01`, `-15:00` and `+05:60`, an offset with no colon, and `0001-01-01T00:00:00+01:00`, whose moment lies before year 1; accepted are `2026-12-01T00:00:00Z`, the same with one and with seven digits after the point, `+14:00`, `-14:00`, and `2024-02-29T23:59:59-05:00`. Rows 18 and 20: a lower bound above the upper one is refused, and equal bounds are accepted.

### Who is shown

6. **T11-06** (Both) Own listings. Two participants each hold a listing with the same word. Each finds the other's and not their own, with a key and with a token, in both orders, and on every page of a walk.
7. **T11-07** (Both) Only Active. Six listings that match the same word, one in each status (the T10 test of this stays unchanged). The same holds with each filter set, in both orders, and on later pages.
8. **T11-08** (Both) The owner is absent. A walk of several pages, in each order: no page's body holds `ownerParticipantId`, the text `participant:`, or any owner's ID. No refusal body does. The decoded cursor holds none.
9. **T11-09** (Both) The six tests in `tests/Dealoware.Api.Tests/DiscoverySearchTests.cs` that search for a listing the caller has just made (`:328-342`, `:344-370`, `:372-386`, `:426-444`, `:466-483`, `:499-515`) create the listing as one participant and search as a second. Their assertions are not changed. The test at `tests/Dealoware.Api.Tests/StageCBasicUITests.cs:326-344`, which would still pass but prove nothing, is switched the same way and asserts that the listing is found.

### Words

10. **T11-10** (Both) The cut and the every-word rule. A listing whose name, description, one property name, one property value and intent each hold one distinct word. A search for all five, in any order, finds it, and so does a search for each one alone. A search with a sixth word that it does not hold finds nothing. Capital letters do not matter.
11. **T11-11** (Both) The operator and symbol test. Each of these is sent in `q`, alone, between two words and attached to a word: `&`, `|`, `!`, `:*`, `:`, `*`, `'`, `"`, `(`, `)`, `<`, `>`, `<->`, `\`, `%`, `_`, `;`, `--`, `/*`, `@`, `.`, `-`, a tab, a line break, and the control characters U+0000, U+0001, U+007F and U+0085. None gives a server error, and none writes a line at Error or Critical level. Each acts as a separator and as nothing else: `%` and `_` do not match everything, `|` does not mean "or", `!` does not mean "not", and `:*` does not make a start-of-word match by itself. `red` and `lamp` with U+0000 between them find what `red lamp` finds.
12. **T11-12** (Both) The bounds. A `q` of 200 characters is accepted and one of 201 is refused. A `q` of 10 words is accepted and one of 11 is refused.
13. **T11-13** (PG) Word endings. "lamps" finds "lamp" and "lamp" finds "lamps"; "running" finds "run". A fragment does not match: "amp" does not find "lamp".
14. **T11-14** (PG) Ignored words. "the lamp" finds what "lamp" finds, and the search statement sent for it is the one sent for "lamp". "lamp the" finds the listings that hold the whole word "lamp". "of" alone, "of a" and "the of" return 200 with no results while Active listings exist, and no statement follows the one that asks which words are ignored. No search is ever sent without a text condition.
15. **T11-15** (PG) The last word. "lam" finds "lamp". "la" does not, and "tv" finds "TV stand". "lam red" does not find "red lamp", because only the last word may be a start. The four rows of the known gap in section 5.5 are pinned as they stand. The rules for an ignored last word hold: "can" finds "Red canoe" and "Candle holder" and not "Trash can"; "the" finds "Theatre seats"; "of the" finds it too; "trash can" finds what "trash" finds; "red can" finds a listing with "red" and no word that starts with "can"; "lam the" does not find "lamp".
16. **T11-16** (PG) Every line of the worked examples in section 5.9, on PostgreSQL 16.
17. **T11-17** (PG) The listing as a whole, on the one row. Two words, one only in an entity's name and one only in a property's value, find the listing. A listing with two entities is found by one word from each. A word that stands only in a paused, a held, a reserved, a completed or a removed listing finds nothing.
18. **T11-18** (SQLite) The SQLite path, pinned so that its differences are known: a fragment matches, "lamps" does not find "lamp", "the" is searched, "pokemon" does not find "Pokémon", and the cut and the bounds are the same as on PostgreSQL. Every "SQLite:" note of section 5.9 holds.
51. **T11-51** (Both) A word typed twice, and the word limit. "lamp lamp" finds what "lamp" finds. Ten words of which two are the same are accepted, and eleven are refused. (PG) Ten words of which nine are ignored words are accepted and find what the tenth finds; eleven words of which ten are ignored are refused with row 5, because ignored words count toward the limit.
52. **T11-52** (PG, and one part on Both) The fold. (Both) The fold table in the one class holds exactly the 161 letters that Unicode's own decomposition gives for U+00C0 to U+017F by the rule of section 5.1, the eleven stroke letters named there, each with its plain letter, and the 112 accent marks. (PG) For every character from U+0001 to U+FFFF that is not half of a pair, the engine's fold and the database's expression give the same result. The same holds for a text that mixes folded letters, accent marks and letters not in the table.

### Best match

19. **T11-19** (PG) The order of the weights, and repeats (section 6.2). Four listings hold the same word, one in the name, one in the description, one in a property and one in the intent: `sort=best` returns them in that order. A listing with the word once in its name comes before one with the word 300 times in its description, and before one with it 300 times in its properties. A listing whose properties hold seven other words that begin with the word, and not the word, matches and has rank 0. With a half-typed last word every match has rank 0 for it, and the order is newest first. For two words, a listing with both in its name comes before one with both 120 times in its properties. The one route left is recorded as it stands: for "12e45abc", 120 repeats in the properties come before one match in a name.
20. **T11-20** (PG) The rank. It is a whole number. The same search gives the same rank for the same listing in repeated calls. Listings with the same rank come newest first, then by ID. (SQLite) Every rank is 0, and `sort=best` gives the newest-first order.

### Filters

21. **T11-21** (Both) Each filter alone, with a word: it finds the listings that match and leaves out those that do not. Intent: without regard to capital letters and outer spaces, and only the whole intent. Category: each of the six keys, in any case. State: in any case. City: without regard to capital letters, and only with its state. ZIP. Value range: both ends included; only a lower bound; only an upper bound; the unit in any case; a listing with the right amount in another unit is left out. Time window: a period inside it, one that covers it, one that only touches its edge, one before it and one after it; only `timeFrom`; only `timeTo`; times written with an offset. Wildcards mean themselves: with a listing whose intent is "sell", whose city is "Austin" and whose unit is "USD", `intent=_ell`, `intent=s%25`, `city=%25` (a `%`), `city=Aust_n` and `valueUnit=US_` each find nothing.
22. **T11-22** (Both) A listing that lacks the field is left out: no structured location with `state`, `city` or `zip`; a state with no city with `city`; no ZIP with `zip`; no value, or no value in the unit, with a value range; no time period with a time window.
23. **T11-23** (Both) Filters joined: all seven together, and several pairs, find only the listings that meet every one, and the words too. `state` with a `zip` of another state finds nothing.
24. **T11-24** (Both) Amounts are compared as numbers: with amounts 9, 10 and 100, a range from 10 to 100 finds two. Times are compared as moments: the same moment written in two zones gives the same result.
25. **T11-25** (Both) The filter's lists are the create's lists: every category key and every one of the 51 state codes is accepted as a filter, and `PR`, `XX` and an unknown category are refused.

### Pages

26. **T11-26** (Both) A walk. With 25 matching listings and `limit=10`, the pages hold 10, 10 and 5. No listing is repeated, none is missed, and the order holds across the pages. `nextCursor` is `null` on the third page. With exactly 20 matching listings, the second page's `nextCursor` is `null`. Both orders. A different `limit` on a later page works. (PG) Under best match the 25 listings have at least three different ranks, so that the walk crosses from one rank to the next inside a page and at a page's edge.
27. **T11-27** (Both) Ties. Listings given the same creation time directly in the database are walked with `limit=1`: each comes exactly once. (PG) Under best match, listings with at least three different ranks, with two or more listings of the same rank inside one of them, and with two of those sharing a creation time, are walked with `limit=1`: each comes exactly once, in the order of section 8.1.
28. **T11-28** (Both) Changes between pages (section 8.2): a listing created after the first page is on no later page of a newest walk and shifts none; a listing paused or removed after the first page is on no later page, and the walk does not fail.
29. **T11-29** (Both) The cursor's coding. It decodes to the text of section 8.4, is at most 102 characters, and holds only base64url characters. Its time is the stored creation time of the last listing returned, and its ID that listing's. It holds no owner, no search text and no filter value.
30. **T11-30** (Both) Cursor tampering, malformed. One cursor for each of the ten ways of section 8.5 is refused with 400 and the message of row 21, with no statement sent: too long; a character outside the set; padding; a length that cannot be decoded; bytes that are not such text; three parts and six parts; version `2`; order `x`; a rank and a time with a sign, a zero in front of another digit, a letter, 20 digits and a value over its bound; an ID with capital letters, with hyphens and of 31 digits; and a second spelling of a valid cursor. A cursor whose rank is `0`, and one whose time is `0`, are not refused. A newest cursor sent with `sort=best`, and a best-match cursor sent with `sort=newest` and with no `sort`, are refused with the message of row 22.
31. **T11-31** (Both) Cursor tampering, well formed. Cursors built by hand that name a time far in the future, a time in year 1, an ID that no listing has and the largest rank are answered 200. No such cursor ever brings back a listing that is not Active, a removed one or one of the caller's own. A cursor sent with another `q` gives a page of that other search.
32. **T11-32** (PG) The stored time. For a listing whose creation time in memory has digits finer than a microsecond, the time in the cursor of a page that ends with it equals the value of the listing's `CreatedAt` column as read back from the database, and not the value in memory. The walk that follows misses none and repeats none.

### Cost bounds

33. **T11-33** (Both) The time limit. With the limit set short and the search's statement made slow in the test, the answer is 422 with the message of row 23. Exactly one line of section 10.3 is written, at Warning level, with its five values, and with no search word, filter value or cursor in it. No line at Error or Critical level is written by any part of the engine. (PG) The statement is cancelled while it runs: the answer comes at the limit and not when the slow statement would have ended, and after the answer the database is no longer running it. (SQLite) The answer comes when the slow statement has ended, as section 10.2 says.
34. **T11-34** (Both) A call that the caller drops while the statement runs gets no answer, writes no line of section 10.3 and no line at Error or Critical level. The limit also holds on a later page and under `sort=best`.
50. **T11-50** (Both) The limit counts all statements together. With two statements of one search each made to take a little over half the limit, the answer is 422, though neither is over the limit alone. With each made to take a third of it, the answer is 200. On PostgreSQL one of the two is the statement that asks which words are ignored.

### Privacy

35. **T11-35** (Both) Parameters only. Searches are run whose words, filter values and cursor parts are marker texts. The text of every database statement the engine sends is read. No marker stands in any of them. Every statement the search function sends only reads. *Corrected after the speed proof (T11g):* on PostgreSQL each search that sends a find opens exactly one transaction, read only, whose one command besides the reads is the fixed settings text of section 10.2; on SQLite none.
36. **T11-36** (Both) Logs. The same searches, with every log category captured from the lowest level through the engine's own log format, in the manner of the existing log-privacy test (`tests/Dealoware.Api.Tests/RequestIdAndLogTests.cs:202`): no marker appears, plain or URL-coded. This includes a search that reaches the time limit.
37. **T11-37** (Both; the database statement on PG) Traces. With tracing switched on and every trace sampled, in the manner of the existing export test (`tests/Dealoware.Api.Tests/TracingExportTests.cs:44-45`), the same searches are run and everything sent to the stand-in receiver is read: no marker appears, plain or URL-coded. The test runs with the library's default, with the setting of section 11.3 left unset.
38. **T11-38** (Both) Found by, not shown. The answer's fields are exactly those of section 3.4, and no result holds a category, a state, a city, a ZIP or a kind. The parameters that narrow a result are exactly the filters of section 7.2. The rulebook's list of field classes is what it was before T11, and the existing field-policy tests pass unchanged. No answer holds `SearchNames`, `SearchDescriptions`, `SearchProperties`, `SearchTextVersion` or `SearchWords`, and no statement that loads a listing reads the three text columns: checked for search, the owner's read and list, and the admin console's read of a listing. *(Corrected at T11's close: for search the check is that no statement **selects** a text column, since SQLite's statement 2 compares the words with them in its `WHERE` clause (section 9.5); the owner's read and list and the admin console's read keep the full check.)*

### Indexes and migrations

39. **T11-39** (SQLite, PG) The migration applies. The SQLite model shows no pending change. After it the four columns of section 12.1 exist on both databases and are null on existing rows; on PostgreSQL `SearchWords` and all seven indexes exist; on SQLite indexes 2, 3 and 4 do. On PostgreSQL the raw SQL is run a second time and changes and fails nothing. A PostgreSQL database made by the test host's start-up path and one made by the migration hold the same word-list expression and the same seven index definitions, read from PostgreSQL's catalog (section 12.2, rule 7).
40. **T11-40** The release migration check passes for T11's migrations (`tests/Dealoware.Api.Tests/ReleaseMigrationRulesTests.cs`). `BaselineSchema` and the baseline lists are unchanged.
41. **T11-41** (PG) The definitions and the one place. The word list's expression and each of the seven index definitions, as PostgreSQL holds them, are those of sections 9.2 and 9.6. PostgreSQL stores an expression in its own rewritten form, with types written out, so the test compares what is stored with PostgreSQL's rewritten form of the text in the one class, not letter for letter. The text in the class is pinned, and the migration, the test schema and the search are shown to take their text from it.
42. **T11-42** (PG) Index use, as section 13.7 describes: each of the seven indexes is named in the plan of the condition it was made for, with a condition on its first column; no newest-first search reads `Artifacts`, `ArtifactValues` or `TimePeriods` in full; best match on a word that few listings hold names index 1.
43. **T11-43** (Rehearsal) The upgrade rehearsal from the last release passes: the previous release's seeded records read back unchanged after T11's migration, and the previous release writes a listing on the new schema, with the word list and the indexes in place, and reads it back (`scripts/upgrade-rehearsal/run.sh:10-16`). T11 adds one step to the rehearsal: the previous release, signed in as a second participant, searches for a word of the listing it wrote and finds it.
44. **T11-44** (SQLite, PG) Rows written with only the previous release's columns are stale; after the refill pass the new search finds them by a word of their name, of a property and of their intent. The existing check of this (`tests/Dealoware.Api.Tests/ListingMigrationTests.cs:634`) calls the query method directly, so it changes with the method's shape, and gains the pass before its search; what it asserts stays.
45. **T11-45** Existing tests keep passing with no assertion weakened. Every existing test class for listings, search, negotiations, offers, the admin console and the database check passes. An existing test changes only where T11 forces it, and each piece's verification record lists its changes. The changes foreseen: the seven tests of T11-09, which change who searches and nothing they assert; the one call of T11-44; the pinned list, count and newest name of the migrations; the model snapshot; old-schema inserts, which must name only the old columns; and the snapshots of every table's rows, which now include the new columns. The tests that already search on PostgreSQL in CI (`ListingPauseRemoveTests`, `AdminDeleteApiTests`, `ListingMigrationTests`) stay green without change to what they assert. The Postman collections pass their hygiene test.
46. **T11-46** The PostgreSQL CI job names the classes. Every new T11 test class has a name that starts with `ListingSearch`, and the job's filter (`.github/workflows/ci.yml:141`) gains `FullyQualifiedName~ListingSearch` and `FullyQualifiedName~DiscoverySearchTests`, which is not in it today. A T11 test marked PG that is not run by the job is a failed check of the piece's review.
53. **T11-53** (Both) Every write path keeps the text current (section 9.3). After a create, the three text columns hold the listing's names, descriptions and properties, in the order and with the joins of section 9.1, and the mark equals the version. After an owner's edit of a name, a description, a property and the intent, the columns hold the new text; the old words, the old intent among them, find nothing and the new ones find the listing, with no refill in between. After the operator's correction of a name, and of a description, `SearchNames` and `SearchDescriptions` hold the new text, `SearchProperties` is as it was, the old name finds nothing and the new one finds the listing. After a pause, a resume, a change of owner by the operator, a removal and an admin delete, the text is unchanged and the mark is still in step. A start, an offer and a counter change neither. A write that fails inside its transaction leaves the text and the mark as they were. On a stale row, a pause and an operator's correction leave the row stale.
54. **T11-54** (Both) The refill pass, and a rollback played through (sections 9.4 and 12.3). Listings are written as the previous release writes them: one inserted with only its columns, and one whose name is changed and whose version is moved with the mark left behind. Both are stale: the new search finds the first by its intent and by nothing else, and the second only by its old name. After the pass both are in step and found by their current words. `Version`, `UpdatedAt` and `ContentVersion` are as they were, and an owner's edit with the `If-Match` read before the pass succeeds. The pass works through more rows than one round reads. A row that another write changes between the pass's read and its write is skipped, and is right after the next round. A second pass writes nothing. Each listing is written in a transaction of its own, and an edit made between the pass's read of the row and its read of the content leaves the row stale, never current with old words. A fault in one round is logged at Error level and the next round goes on. *(Corrected at T11's close, as section 9.4 now says: in the engine's pass a fault in one listing is logged and the pass goes on with the next listing; ten in a row end the pass, and the next starts after them; a pass writes at most two lines at Error level; a pass with nothing stale sends one statement and counts nothing.)* Run as the migrate step, the pass prints its line with `Listings=0, StaleLeft=0, StaleNew=0` when nothing was stale, and ends with a code that is not 0 when it fails or when `StaleLeft` is not 0. A listing made stale after the pass started, as an older version does while it still serves, is counted in `StaleNew`, does not fail the step, and is filled by the next pass. (PG) The pass finds its rows through index 7.
55. **T11-55** (Both; the size on PG) The caps (section 9.1). The largest listing the engine accepts (50 entities, each with a name and a description of 4,096 characters, 50 properties with names and values of 1,024 characters and as many facts as are allowed; 20 values; 50 time periods; every word different) is created with 201 and edited with 200. The request must fit the web server's limit on the size of a body; the implementation plan checks that it does, and sets the length of the facts by it. A second participant finds it, and the page that holds it comes back whole within the time limit. Each text column is at its cap and no longer, and a cut never splits a character of two units. A word from before a cap finds the listing; a word from beyond it does not. No log line is written for it. (PG) The stored word list is under 1,048,575 bytes.
56. **T11-56** (PG) The word list is PostgreSQL's. It follows a change to a text column in the same statement. A direct write to it is refused. An insert that names none of the new columns, as the previous release's do, is accepted and gives a word list that holds the words of the intent and nothing else.
57. **T11-57** (PG) The database check and the refill (section 12.4). Two databases hold the same data at the cutoff. On one, the refill pass then fills the listings. The known records of `Artifacts` have the same hashes on both, a listing whose name is changed after the cutoff drops out as before, and the check's output keeps its shape.
58. **T11-58** (Both; the catalog on PG) The word list's statistics target, *added after the speed proof* (sections 10.2 and 12.1). The statement is pinned. T11f's migration runs exactly it on PostgreSQL and nothing on SQLite, is the last migration, and passes the release migration check; neither it nor the start-up path spells the statement. On PostgreSQL the target is 1,000 after the migrations, the default after `Down`, 1,000 again after `Up`, and 1,000 after the start-up path, twice; the word list and the seven indexes are the same both ways. `ListingSearchWordStatisticsTests`.
59. **T11-59** (PG; the choice of statement on both) The two steps of newest first, *added after the speed proof* (section 9.5). A word the newest listings hold is answered by step 1 alone: PostgreSQL never runs step 2. A rare word, a word in no listing, a word held only by the oldest listings, and a common word under filters with no match are answered by step 2. A value range or a time window alone is sent as the single statement, and any filter set an index narrows as the two steps. Over whole walks of 17 searches (each kind of word search, a common word under each filter, and a common word and a rare word with a time window just older than the newest K), at two page sizes and five values of K from the page's own size up, every page and every cursor is that of the single statement, with three listings at each creation time so that pages and step 1 end inside ties; the store's own walk too. The plans: step 1 walks index 2 under its row bound, from the cursor's place, and run with a small K returns K rows; step 2 reads index 1 or a filter's index with its condition, never walks index 2 and has no row bound; the T11-42 checks hold, with no exception, for every kind of word search and every filtered search as the store sends it: no newest-first search reads a table in full. A common word with a window just older than the newest K is sent as the single statement, reads no table in full and finds each period by its listing. Best match and SQLite send the single statement; no typed value stands in the two steps' text. `ListingSearchStepsTests`, and the T11f methods of `ListingSearchPlanTests`.
60. **T11-60** (PG; SQLite where it says) The search's settings and its gate, *added after the speed proof* (T11g, section 10.2). The settings are the named values, sent as the fixed text, which holds no parallel workers, with the `work_mem` of the engine setting written as digits; a value outside 16 to 64 is refused where the text is made. The two engine settings: their defaults (1 place, 16 MB), the computed bound of each case of section 10.2 within a quarter of its server, whole numbers in range accepted, others (out of range, signed, decimal, with a unit, not a number) refused at start-up with the setting's line, by the test host and by the real process (exit code 1); the engine's gate and store take the places and `work_mem` it read (5 and 32 in the test), or the defaults when none is set, and say them in one line at start with the computed bound (144 MB at the defaults). Every statement of the find and the loads runs in one transaction, read only, with `effective_io_concurrency` 64, the `work_mem` of the setting (16MB by default, and 32MB in a test at a value other than the default, so a fixed value fails one of the two), `hash_mem_multiplier` 1, no parallel workers and `jit` off, read on the same connection before it runs; statement 1 runs before it with the server's own values; for newest first, best match, a later page size, a rare word and filters. With one connection in the pool and no reset when it goes back, the next command on the same server process finds no transaction and the server's own values: after an answer; after a time-limit cancel of a slow statement inside the transaction, which is answered at the limit and leaves nothing running; and after the settings command fails or is cancelled, which rolls the transaction back and gives the place back. The search ends its transaction itself, before its database context is disposed. With a gate of 4 places, five searches at once: at most 4 read at once, and the fifth waits for a place and is answered; with a time limit it cannot meet after waiting, 4 are answered and the fifth is refused at the limit; every place is given back. Every place held 3 s by searches with a longer limit: one more search with a limit of 1 s is refused near 1 s, while it still waits, with its find and its settings command never sent; the holders are answered and every place is given back. That the wait is counted in the limit is proved by this test: with the wait made deaf to the limit (`CancellationToken.None`), it fails. After the search, on the same server process, `jit` is back to the server's own value. *Added after the final speed proof (T11h):* the speed proof's plan step explains a find inside a transaction under the engine's settings text at 32 MB: on a session made eager for JIT and parallel workers, the same find explained without the settings shows them, and under them its plan shows no `JIT:`, no `Gather` and no `Workers Planned`, and the session's own values are back afterwards. (SQLite) No transaction is opened, no setting is sent, and no search waits at the gate. The largest-listing test expects the search's reads in that one transaction on PostgreSQL. `ListingSearchSettingsTests`.

### The speed proof (E2.3)

47. **T11-47** (Proof) The data set. After filling, the counts in the database match section 13.3: 10,000,000 listings, inserted in the order of their creation times; the share in each status; and, for every class word, the number of Active listings it matches. Made again from the same seed, the data maker gives the same counts.
48. **T11-48** (Proof) The timed run of sections 13.4 to 13.6 on the merged code: every judged search has its 95th percentile at or below 500 ms over its 200 interleaved calls, the cold first call among them; every counted call has the right answer; B4 to B6 are recorded; and the time limit is confirmed against the slowest newest-first call (section 10.2). The verification record holds everything section 13.8 lists. By the owner's answer to question 2, this local run closes E2.3 for T11.

## 17. Left to later tasks

The architecture step, [section 6](../architecture/2026-11-29__sa__architecture__t11-search.md#6-points-recorded-for-later-tasks), records what T11 leaves for later tasks, and its section 5 names the items and the task that builds each. Where this specification leaves the hook for each task:

T12: the listing's ID in a result, with no owner (3.4). T15: the cursor's coding and its refusal (8.4, 8.5). T18: the one route, the bounds until then, and the unbounded size of a page (10.1). T20: the caller's ID from the one sign-in helper, and an assistant key to refuse here (15). T22: the one search function (3.1); and, *corrected at T11's close (T11d review, finding 6)*, a direct caller of that function could pass a free-text filter value that holds half of a two-unit character with no other half, which HTTP cannot carry to the route today; T22 makes sure such a value is refused with 400 and never reaches the database. T24: the one place for the rules of who is shown (4). T39: the caller as one argument of the search function, `q` required until T39 decides (7.1), and the pinned lists of shown and found-by fields (11.4). T43 and the growth steps: the data maker and the list of timed searches (13.8), and best match measured on real data (HLS X6). T51: the order as a named choice, and the cursor naming its order (8.1, 8.3).

Not asked for by any T11 item, and so not built: a filter by kind, search by distance, search of the free-text locations or of the facts, and saved searches, alerts and suggested matches (architecture step, section 5).
