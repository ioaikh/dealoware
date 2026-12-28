# T23 — Task document: photos and listing checks, the held queue and the prohibited-list editor

| Field | Value |
|-------|-------|
| Step | T23 of the General Plan, version 21 (Stage 2, engine) |
| Implements | High Level Specification, version 22, items **E1.5** (photos), **E1.6** (listing checks), **A2** (the queue of held listings), **A5** (the prohibited-list editor); T23's part of E1's finish line; the listing held, released and removed events of **E7.1**; the listing checks on public knowledge of **E9.6**. And the owner's change of 28 December to **E1.8**, **E3.12** and **E9.6**: the contact checks removed |
| Keeps | HLS **S7** for the engine's own account fields; **S5**; **E1.3**, **E1.4**; **X13** (the contract examples) |
| General Plan row | T23: after T10, T25 and T36, which it depends on; T28 and T38 depend on it |
| Form | One document in place of the architecture step, the specification and the implementation plan, as for T15 to T22, T53, T62 and T63 |
| Source | The plan items above; `main` at `83f09eda`; the approved prohibited list, version 1 (T36); the private infrastructure repository; the T61, T24, T47 and T25 task documents; the owner's decision of 28 December 2026 (below) |
| Status | **Accepted by the owner on 28 December 2026, 09:48 ET**, with D1 to D10 and the new wording of the three published texts (section 5). An earlier text, with an image check, was accepted the same day at 09:04; he changed it at 09:17 and confirmed the whole rule at 09:25. An independent review said "accept after fixes" at 09:43; its ten findings are written in |
| Where it is kept | In the public engine repository. The private plan documents are cited by item number only; what this copy leaves out of the accepted text is about the hosting, the work's planning and the wording of plan documents and published texts |

Short names: **HLS**, **GA**, **PRD** and **General Plan** are versions 22, 20, 21 and 21. **The owner** is the owner of the product. **The listing's owner** is the participant who made a listing. **The operator** is the person signed in to the admin console. **The list** is the prohibited list. A path without a repository is in the engine repository at `83f09eda`.

**The owner's decision, 28 December 2026.** At 09:17: no image service and no other look at what a photo shows, and people are not limited in passing on their own contact details: they may write them on the thing they negotiate about and show them in a photo. At 09:25 he confirmed it for all four places: photos, listing text, offer terms and public notes. Four things stay: account details (name, login email, contact email) are private until an accept; the prohibited list still checks listing text and public notes; hidden data is removed from photos; reports, and the operator's removal, are the tool against bad photos.

**The design in short**
1. The browser sends a photo to a closed folder of the store, with an address the engine signs.
2. When it says "uploaded", the engine opens the file, writes two new pictures from the pixels alone, stores them and answers. The photo is then shown. There is no waiting state, no worker, no lease and no try later.
3. Nobody and nothing looks at what a photo shows. A file is refused only when it is not a picture or is too large.
4. No write of a user is refused or held for a contact detail, anywhere. The two switches and the rules behind them are removed.
5. The prohibited list checks the text of listings and of public notes, as built.
6. The operator sees the held words on the listing's own page and releases it, or removes it with a reason. There he can also remove one photo.

## 1. Scope

| Plan item | In short | Section |
|-----------|----------|---------|
| E1.5 | Up to 10 photos on a listing; a short-lived upload address; written again as a plain image, which removes hidden data; anything else refused; the listing's owner can delete one | 3.1 to 3.6 |
| E1.6, text; E9.6 | Every free-text field checked against the list on create and on edit: pass, hold or block; public knowledge too | 3.7 |
| E1.6, photos | **Dropped** by the owner's change | 5 |
| E1.6, hold | Status Held, the listing's owner told, the operator decides | 3.8, 3.9 |
| A2 | Held listings: release, or remove with a reason the listing's owner sees | 3.10 |
| A5 | The list's editor: terms and categories, each hold or block | 3.11 |
| The owner's change to E1.8, E3.12 and E9.6 | No check for contact details | 3.14 |
| E1's finish line | "A listing has photos, and a listing containing a prohibited term is blocked or held" | 7 |

**Not in T23**, each with its own step: the field check's chains and term lists (T61, built); reports, suspension and blocking (T24, built); the website's pages for photos (T28); public pages and the delivery network (T39); account deletion (T52). Offers and negotiations are not checked against the list. **A field of its own for contact information**, on a profile or a listing (PRD 2.2), is not in T23 and in no step: a person can write it in the text or show it in a photo.

## 2. What exists

### 2.1 On `main`

- **Statuses and moves.** `ListingStatus.Held` exists, and since T61 the field check sets it: `Artifact.Hold` works from Active only, `Artifact.Release` gives Active back or leaves another status as it is (`Artifact.cs:404`, `:413`). `ListingMoves` has no move from Paused to Held.
- **Create and edit** (`src/Dealoware.Api/Endpoints/ArtifactEndpoints.cs:153`, `:312`): one validator, then T61's field check (`:187`; `:370`), then one transaction, in which a doubt opens or renews the hold (`:234`, `:397`).
- **The removal** by the listing's owner and by the operator share `ListingRemoval` (`src/Dealoware.Api/Moves/ListingRemoval.cs`). After the operator's removal, `GET /artifacts/{id}` answers the listing's owner 404 with the reason (`:734-771`). The console's own delete of a listing (`AdminDeleteEndpoints.cs`) takes no reason and is refused while a negotiation refers to the listing, so it is not enough for A2.
- **An accept** is refused with 409 while a hold of any source is open (`src/Dealoware.Api/Moves/DealMoves.cs:473-481`, `:620`).
- **Reads by others.** Search and the doorway's `get_listing` show Active listings of others only, and none of a suspended or removed owner, by one rule (`ListingSearchStore.WhoIsShown`, `src/Dealoware.Infrastructure/Persistence/ListingSearchStore.cs:78`). The fields are fixed at seven (`DiscoverableArtifactResponse.cs`; `DoorwayToolExecutor.cs:392`).
- **Where contact details are refused today.** Offer terms and a strategy's accepted terms (`OfferTerms.Refusal`, `src/Dealoware.Domain/Negotiations/OfferTerms.cs:32`), by the switch `offer-terms-contact-check`. A listing's texts and a start's intent (`FieldCheckRunner.cs:73`), by the switch `listing-contact-check`; public notes pass the same rule, and a second one that no switch reaches (`KnowledgeText.cs:53`). Neither switch has a stored row at first: a missing row means **on** (`FieldCheckSetting.cs:66`).
- **Requests to AWS without a client library**: `AwsSigV4Signer`; temporary credentials come from the container.
- **A body** is at most 1,048,576 bytes (`src/Dealoware.Api/Program.cs:60`), so a photo cannot pass through the API. **An assistant key** is refused outside the doorway (`CallerScopeGate.cs:76-81`).

### 2.2 Points earlier steps left to T23

| Point | From | Here |
|-------|------|------|
| Paused to Held is missing | T10 | 3.8: no move is added; accepted 09:04 |
| The checks read the city too; a Held listing stays Held after an edit | T10 | 3.7; 3.8 |
| The operator's removal reuses the owner's; the reason can be read | T10 | built by T24; 3.10 |
| Offers and accepts on a Held listing | T10, T13, T21 | question 3, answered; built by T61 |
| Public knowledge passes the listing checks | T47 | 3.7 |
| A source of holds of its own, a removal with a reason from a hold | T61 | 3.2, 3.10 |

### 2.3 What T25 gives

- **The store**, in production and in the test copy: private, encrypted, **versioned: a deleted or replaced file stays 7 days as an earlier copy**. T23's hosting part gives the engine's role put, get and delete on its files, lets a browser upload, and empties the upload folder (section 6).
- **Every release makes a test copy first**, checks it and removes it, and only then touches production.

### 2.4 What T23 takes from T61, T24 and T47

| Matter | As built | What T23 does with it |
|--------|------------|-----------------------|
| Holds | `ListingHold`, one open row for a listing with **one** doubt | adds the source `prohibited-list`, two columns and an index (3.2); a hold carries a list of findings |
| `FieldTextMatcher`, `CheckingForm` | the first refused entry only | one method that gives every entry found (3.7) |
| The step where checks run | `FieldCheckRunner.CheckAsync`, before the transaction | the list's check runs just before it, on the same texts (3.7) |
| The operator's removal | The plan shown first, the token and the audit rows are private parts of the reports queue (`AdminReportEndpoints.cs:280-512`) | T23e moves them into a class both use (3.10) |
| The release | `POST /admin/api/artifacts/{id}/release`, no body; a Release button on the listing's page; the filter "Has an open hold" | used as it is |
| Public knowledge | `IPublicKnowledgeCheck` takes any number of checks | registers one more (3.7) |

## 3. Design

### 3.1 The photo's path

1. The listing's owner asks for a slot: `POST /artifacts/{id}/photos`, and gets a photo ID and an upload address good for 10 minutes.
2. The client sends the file straight to the store, with the fields it was given. The store itself refuses another name, another type or more than 10 MB.
3. The client says so: `POST /artifacts/{id}/photos/{photoId}/uploaded`. **In this one call** the engine reads the file, writes the two pictures (3.5), stores them, deletes the original, marks the photo shown and answers with the photo.

**Why no worker.** The old design needed one because an outside service could be slow or down for hours. What is left is work of a few seconds inside the engine. The proof that T23c runs in CI, with 512 MB and a quarter of a processor as hosted, re-encodes the largest file of each type. So the call can wait for it. The work goes on when the client hangs up (3.5), so a client that got no answer simply asks again.

### 3.2 Data (one additive migration, the 34th today)

**`ListingPhotos`**, eleven columns in place of 22: `Id` (random, fixed at the slot; the files' names hold it), `ArtifactId`, `RequestedBySub` (for the daily limit only), `CreatedAt`, `ShownAt`, `Width`, `Height`, `UpdatedAt`, `DeletedAt`, `SweptAt` (its files are gone), `Version`. Every write sets `UpdatedAt`; it and `DeletedAt` are the table's change times in `DatabaseCheck`. Indexes: (`ArtifactId`, `CreatedAt`); (`RequestedBySub`, `CreatedAt`); a partial one on `Id` where `SweptAt` is empty.

**`ListingHolds`**, two new nullable columns on T61's table, and an index on (`ArtifactId`, `HeldAt`):
- **`Findings`** (JSON), a list of entries and the number of entries left out. **At most 50 entries of the list are kept**, in the order of the fields, and a word counts once for each kind of field, since an entry names only the kind (T23b's choice); T61's entry is always kept. A block is looked for in every match, not only in those kept. Each entry has source, field and reason; for a word, also the entry's ID and the word as listed. An edit replaces all entries, also when the new text gives none. `Source`, `Field` and `Reason` repeat the newest entry. A row where `Findings` is null, made before T23, is read as one entry made from those three; so is one more entry when the three differ from the newest, which only the previous release can cause. For this the JSON holds two more values: `last`, the newest entry when an edit has left none, and `notTold`, when the hold opened on a Paused listing without an event (3.9).
- **`ReleasedTextHash`**, set at the release with `EndedAt`: one hash of the listing's checked texts in matching form, each with its kind of field (3.7). The database keeps no order for entities, properties and values, so the hash sorts them by a fixed rule.

**`ProhibitedEntries`**: `Id`, `Kind` (`category` or `term`), `Text` (up to 100 characters), `Normalized` (the text in the matching form of 3.7), `CategoryId` (terms only, optional), `Outcome` (`hold` or `block`; empty on a term means its category's), `CreatedAt`, `UpdatedAt`, `DeletedAt`, `Version`. Unique on `Kind` and `Normalized` among those not deleted. At most 1,000 live rows. The approved six rows and the words of Appendix A, **60 rows**, with fixed IDs, are `HasData` of the entity's configuration, so the migration and a Development database both hold them. They are never changed there afterwards; a later change is made in the console. The row `Sexual, gory or hateful pictures` is not among them any more.

Both tables go to `MayChange` (`DatabaseTableGrants.cs:51`), and to the lists of `DatabaseCheck` and the SQLite date rewrite. No existing column changes. Files are never in the database (GA section 9).

### 3.3 What a photo can be

There is no state column. A photo is **uploading** (`ShownAt` empty), **shown** (`ShownAt` set) or **deleted** (`DeletedAt` set). A file that is no picture is refused in the answer of "uploaded", and its row is marked deleted.

- **The limit of 10** counts the shown ones and the slots younger than 20 minutes. The slot's transaction claims the listing's row, then counts, so two requests at once cannot pass it. The daily limit is counted without a claim of its own: requests at the same moment on two listings can go a few over (known limit, harmless).
- "Uploaded" works until 20 minutes after the slot, 10 more than the upload address, so that a client can ask again.
- No slot and no "uploaded" on a Reserved, Completed or removed listing, as an edit (E1.2). A delete works in every status but removed.
- Photos belong to the listing: its present owner reads, adds and deletes them. When the operator moves a listing, its photos go with it.
- A photo change cancels no offer and moves neither the listing's version nor its content version.
- The order is the order of the slots. The first shown photo is the cover. A signed deal does not list photos (known limit).

### 3.4 Routes

For the listing's owner, by session, by a pass or by a full API key; an empty 404 for anyone else and for a removed listing, before any 409.

| Route | Answer |
|-------|--------|
| `POST /artifacts/{id}/photos` `{ "contentType": "image/jpeg" }` | 201 `{ photoId, upload: { url, fields, expiresAt } }`; 400 another type; 409 `This listing already has 10 photos.`; 409 the status; 429 the daily limit; 503 `Photos are not available on this engine.` |
| `POST /artifacts/{id}/photos/{photoId}/uploaded` | 200 the photo, as in the list below, the same again when repeated; 404 when the photo was refused or deleted before; 400 `not-an-image`, `too-large` or `took-too-long` with its sentence (3.5); 409 `The photo did not arrive. Send it again.`; 409 `This upload has expired. Ask for a new one.`; 429 with `Retry-After` when the turn is taken (3.5); 503 when the store does not answer or the 45 seconds are over, and the slot stays open |
| `GET /artifacts/{id}/photos` | 200, the shown photos, each: `photoId`, `cover`, `large`, `small` (address, width, height), `expiresAt` |
| `DELETE /artifacts/{id}/photos/{photoId}` | 204, also when repeated |
| `GET /artifacts/{id}`, `GET /artifacts`, create, edit | as built, and `photos` for the owner; T61's `hold` gains `findings` (field and word) and `findingsLeftOut` |

**Any other signed-in caller**: `GET /artifacts/{id}/photos` answers for a listing that a search would show them, by the search's own rule (`WhoIsShown`), and 404 otherwise, with the same body whatever the cause. Each search result gains `cover` (small address or null) and `photoCount`, read by one more query for the page. The doorway shows no photo. A person who already negotiates sees the photos only while a search would show the listing (section 5, row 7).

**The read address** is signed by the engine and ends after 10 minutes, or earlier when the engine's own credentials do. It holds a random photo ID and nothing about the listing or its owner. T39 replaces it with the delivery network's address. Known limit: an address already given out works until its end, unless the file is gone first.

### 3.5 The picture

**One at a time in each engine copy**, since the memory is small. Another person's photo waits up to 10 seconds for its turn, then answers 429, which no alarm counts. **A person who already has a photo being written or waiting in this copy gets 429 at once**, also for the same photo, so nobody takes the turn from everybody. The turn is taken before the file is read, so a waiting call holds nothing in memory, and the row is read again after the turn: a photo shown meanwhile is answered.

**The work runs under its own 45 seconds, not under the client's connection**: a client that hangs up finds the photo shown when it asks again. The 45 seconds hold the wait for the turn and stay under the load balancer's 60. At 45 seconds the answer is 503 and the slot stays open. Only the decoder's own 20 seconds refuse the photo. No database transaction is open while a file is read or written.

1. **Read** the original, at most 10 MB. The store answers "forbidden" for a file that is not there. Then the row is read once more, after a second, since the engine's other copy may just have finished the same photo: if it is shown, it is answered; if not, 409, and the client may send the file again.
2. **Look at the header only**, by content, never by the name or type sent: JPEG, PNG or WebP, so the library's other decoders are never reached. No side over 10,000 pixels; at most 25 million pixels for a JPEG and 12 million for PNG and WebP.
3. **Write it again**: turned upright, first frame only, on white, standard colours, as JPEG in two sizes, large (longest side 2,048) and small (480), never enlarged, at a fixed quality. The new files are made from the pixels alone, so location, camera, time, names, embedded thumbnails and anything appended are gone. **This looks at nothing the picture shows.**
4. **Store** both files under fixed names, `photos/{photoId}/large.jpg` and `small.jpg`. Two calls at once write the same names; both pictures come from the owner's own upload, so either may win.
5. **Delete** the original. When that fails, 503, and the client asks again. So every shown photo has no original left.
6. **Record** `ShownAt`, `Width` and `Height` by one conditional update: not deleted, not shown yet, the listing not removed and still open to edits. When it changes nothing, the row is read again and answered as it is: the photo when it is shown, else 404 or 409; the files stay for the clean-up.

**After a crash** at any step the client asks again within the slot's 20 minutes; when the original is already gone, it sends the file again or asks for a new slot. What is left behind is removed by the clean-up, at most about 70 minutes after the slot. **One case stays**: the upload address works for the rest of its 10 minutes, so a file sent again after "shown" waits for the store's rule, about two days and its earlier copy about a day more. It is never served.

**A refusal** marks the row deleted, only while it is not shown, and deletes the original; when that fails, the clean-up does it. The answer names the reason once: asked again, the photo is a 404, and the client takes a new slot.

| Reason | Sentence |
|--------|----------|
| `not-an-image` | This file could not be read as a photo. Use a JPEG, PNG or WebP picture. |
| `too-large` | This photo has too many pixels. Make it smaller and add it again. |
| `took-too-long` | This photo took too long to prepare. Please add it again, or use a smaller picture. |

**The decoder still runs apart**, in a short-lived process of the same image, with none of the engine's settings or keys, at low priority, the first to be stopped when memory runs out, for at most 20 seconds. A crash or a stop for memory refuses the photo `not-an-image`; a stop at the 20 seconds refuses it `took-too-long`. It keeps its place without an image check: it guards the engine against a file built to crash the decoder or fill the memory, which has nothing to do with what a photo shows. It is built and proven (T23c).

**What no longer earns its place, and goes:** the worker, the states `checking`, `held` and `refused`, leases, attempts, turns between people, tries later, the 5 MB and the 80 pixel rules (the image check's own limits), the check again at an edit, and **the self-check at start**. The self-check proved mainly that the image check answered. The store is proven with a real photo on the test copy, which uses the same code and the same kind of permission; on production a wrong store name would show as a 503 at the first photo, and the release's own checks read the permission before.

**The clean-up**, every 10 minutes: it takes each photo with `SweptAt` empty that was deleted at least 10 minutes ago, whose listing was removed at least 10 minutes ago, or whose slot is an hour old and never shown. It deletes the original and the two pictures, by their fixed names, marks the row deleted if it is not, and sets `SweptAt`. Two copies doing it at once do no harm. So a removal in any way, account deletion included, is covered by this one rule. The store keeps what was deleted as an earlier copy for 7 days, the original 1 day.

**The library** is SkiaSharp (MIT licence, no fee) with its self-contained Linux build.

### 3.6 The store

`IPhotoStore` (upload address, read address, get, put, delete) has one adapter, Amazon S3, signed by the engine's own signer. A store in memory exists for tests and local work and refuses to start outside Development. There is no image-check interface.

### 3.7 The text check

**Fields**: T61's kinds, every one, as `ListingFieldTexts.Of` gives them: intent; each entity's name, description, facts and properties (name, type, value); the free-text locations and the city; a value's currency or unit. The whole listing is checked on create and on every edit that changes something. The operator's own edit is checked as T61 checks it: only the texts he changes, a block is an error with T61's kind of fixed sentence, and a hold passes.

**Where it runs**: just before T61's field check, before the transaction. A block ends the write there, so no outside call is made for a text that is refused anyway. Findings that hold go with the write; when T61's check has a doubt too, both go into the one hold.

**Matching**: the text and the entries are first put in T61's checking form (`CheckingForm.Of`), then in Unicode form KD, and every character of category Mn, Me or Cf, and U+115F, U+1160, U+3164 and U+FFA0, is dropped (the code drops the characters nobody sees, control characters among them, before T61's form as well), and what is left is put together again (form KC), so that T61's matcher leaves it as it is. So accents, strokes and invisible characters hide nothing. **One function makes this form, for the text, for the entries and for `Normalized`**. The order matters: T61's form first removes what makes the engine's own conversion slow or fail (very long runs of marks, broken characters). Then T61's matcher: lower case, everything but letters and digits as one space, whole words and phrases in order, one pass over the text however long the list. It gains one method that gives every entry found, not only the first refused one, since a block must win over a hold and the queue marks each match. A listed word or phrase also matches when its last word stands in the text with `s` or `es` added: listed `rifle` matches `rifles`, listed `birth certificate` matches `birth certificates`. T23 does this by adding those two forms of each entry to the matcher, so T61's own terms keep matching as they do. It never works the other way: listed `guns` does not match `gun`. No pattern language, so nothing the operator types can slow the engine. A category's own name is a heading and matches nothing: its words do. Known limits: look-alike letters of other alphabets; words split or run together ("co caine", "cocaine5g"), also by a line break, for which U+000B, U+000C and U+0085 count too; a different spelling, such as "fake drivers license" for the listed `fake driver's license`. The operator can add spellings in the console; the starting words stay as the owner approved them.

**Outcomes**
- **Block**: 400 in the validator's shape, as T61 writes it, at most 10 lines: `Entities[0]: Description cannot contain "cocaine" (Controlled substances).` Nothing is saved; an edit leaves the listing as it was.
- **Hold**: the listing is saved and Held (3.8): 201 or 200, `status` Held, `hold` with the findings.
- **Pass**: as today.

**After a release**: the ended hold keeps one hash of the listing's checked texts, each with its kind of field, in a fixed order (3.2). A later edit that leaves that text as it was (a price, a time period, the kind) is not held again for the listed words that stood there at the release. The rule: when the text's hash equals that of the newest hold the operator released, an entry whose outcome is `hold` is passed over if neither it nor its category changed after that release (`UpdatedAt` at or before the hold's `EndedAt`). It depends on the text alone, not on which findings that hold had. A word added or changed since holds again. An edit that changes any of the text is checked in full. A block is never skipped. This is about the list only: T61's field check looks at every edit that changes something, and where the operator has set it to hold what it is not sure of, it can hold the listing again.

The list is read from the database at each create and edit, one query of at most 1,000 short rows, so a change counts from the next one, and never for a listing nobody edits.

**Public knowledge** (HLS E9.6): T47 built the place for it, `IPublicKnowledgeCheck`, which answers pass or a refusal, and T61's check is there already. T23b registers one more, **before** T61's (`src/Dealoware.Api/Program.cs:133`), so that no outside call is made for a text the list refuses. A block and a hold both refuse the file, since a file has no held state: `Public knowledge cannot contain "cocaine" (Controlled substances).` That is 400 when the owner writes the file and 409 when the owner approves a waiting text, and an assistant's suggestion for a public file is asked too, as T47 built it. Two known limits, both as for T61's check: the text is read as it is written, so formatting marks inside a word can hide it; and a file already stored is checked only when it is next written.

### 3.8 Held

**No move is added**, as T61 built it: a new or Active listing is stored and moved to Held in the same transaction. A Paused listing stays Paused with an open hold; its owner's resume then makes it Active and at once Held. A release gives back Active, or leaves Paused as it is, so nobody's pause is undone (accepted 09:04).

| While a hold is open | |
|----------------------|--|
| Search, doorway reads, others' reads, photos included | not there, as any listing that is not Active |
| New negotiation | refused, as today |
| The listing's owner | may edit (stays held; the findings are replaced by those of the new text), change photos and remove it |
| Open negotiations | offers, counters, declines, withdrawals and closing go on |
| Accept (question 3) | 409, as T61 built it: `This listing is on hold, so the offer cannot be accepted now.` |
| The limit on active listings | counts it, as today |

Only the operator's release or the listing's removal ends a hold (T10's rule): when an edit leaves no finding, the page says "nothing matches any more" and the operator releases it. Photos never open, keep or end a hold.

### 3.9 Telling the listing's owner

| Event | When | Actor, reason |
|-------|------|---------------|
| `listing-held` (built) | a hold opens, once for each hold, **also on a listing that stays Paused**; the resume then sends no second one | engine; `prohibited-list`, beside T61's `field-check` |
| `listing-released` (built) | released, **also when the listing stays Paused** | operator |
| `listing-removed` (exists) | the operator's removal | operator |

Each goes to the listing's owner only and holds no word and no reason text. T23b changes T61's code for the Paused case, as accepted at 09:04; a hold on a Paused listing whose `Findings` is null was opened before T23, so its event goes at the resume, or when T23 first adds a finding to it. **A photo has no event**: a refusal is the answer of the call, and a photo the operator removed is simply gone from the owner's list (section 5, D4).

**The Platform contract**: `contracts/platform/v1/requests/` gains four examples, a pass asking for a slot, saying "uploaded", listing and deleting, with the next free numbers (`27` to `30` today). The README names the reason `prohibited-list` and says that both events can come while the listing stays Paused. The contract stays version 1.

### 3.10 The operator's side (A2)

**No new pages for the queue.** The listings page and the listing's own page do the work:
- **Held listings**: a nav entry that opens the listings page with T61's filter "Has an open hold" on.
- **The listing's page** gains three things:
  - the hold's findings: field and word, and how many were left out. Today `HoldWhy`, the console's read of a hold and the release's audit row show only source, field and reason; T23e brings the first two to the findings, and the audit row gains the IDs of the entries, not the words;
  - **Remove with a reason**, for any listing, on hold or not, beside T61's Release: a reason of 1 to 500 characters under the line "The listing's owner will read this.", then what will end, then the confirmation. `ListingRemoval.ByOperatorAsync` removes, as from a report. T23e takes the plan, its hash and the audit rows out of the reports queue's code into a class both use, with a token type of its own; open reports about the listing are settled by T24's rule;
  - **its photos**, small, each with **Remove photo** and one confirmation. A report names a listing, so its page is where the operator gets to anyway.

| Route | |
|-------|--|
| `POST /admin/api/artifacts/{id}/removal-intent`, `POST /admin/api/artifacts/{id}/remove` | `If-Match`, `X-Admin-Confirm-Token`, `{ reason }`, as T24's pair on a report, with the same answers |
| `GET /admin/api/photos/{photoId}` | the re-encoded picture through the engine, `no-store`; the page's image policy does not change |
| `POST /admin/api/photos/{photoId}/remove` | 204, also when repeated; the photo is marked deleted; one audit row |

Each action writes its audit rows in its transaction, with no text of the listing; the removal's row holds the reason. Removing one photo is cheap, about an hour of the piece, since delete and clean-up are there; without it the operator would have to remove the whole listing.

**The operator note** says what to do with a picture that seems to show sexual abuse of a child: "Suspend the account first: nobody else sees its listings then, and nothing is deleted. Do not press Remove, since that deletes the picture. Do not download or forward it. Report it, and only then remove it as T55's procedure says." An address already given out works for up to 10 minutes more.

### 3.11 The list's editor (A5)

**`/admin/prohibited-list`**, nav label **Prohibited list**, as T23e has built it: categories with their words, each with its outcome; add, change, delete in two steps with the confirm token, `ETag` and `If-Match`, one audit row for each change. Routes `GET`, `POST /admin/api/prohibited-list`, `GET`, `PATCH`, `DELETE …/{id}` and `POST …/{id}/delete-intent`. A word needs a letter or digit after the normal form, holds no NUL character (`NulInText`, whose sentence the page still needs), and must not repeat a live one. A change writes `UpdatedAt` with the console's clock. A category with words cannot be deleted (409); **every other one can**: no category is protected any more. The page carries one line: "A change counts for listings created or edited from now on. Listings already published are not checked again. Photos are not checked." The lines beside single categories go.

### 3.12 Limits and settings

| Name | Value |
|------|-------|
| Upload slots a participant in 24 hours | 200, an engine setting beside T18's limits (`src/Dealoware.Domain/Speed/SpeedLimit.cs:80`), changed on the engine settings page |
| Upload and read address | 10 minutes; "uploaded" 20 minutes after the slot |
| `Photos:Bucket`, `Photos:Region` | the store, set by the hosting part; both empty: photo routes answer 503 and the rest of the engine works |

`Photos:ImageCheck` goes, and with it the rule that a store without a check stops the start.

### 3.13 Logs and alerts

One line at start says whether photos are on. One line for each photo: photo ID, outcome, milliseconds. One for each text outcome other than pass: listing ID, outcome, entry IDs; the operator's own edit that passes writes none. A clean-up that fails writes a warning. Never a word matched, a text, a file name or a signed address. **No new alarm**: no photo waits in a queue, and a store that does not answer is a 503, which the present alarm on server errors counts. **One alarm changes**, the one on slow answers: "uploaded" takes seconds by design, so on a quiet site one person adding photos would set it off (section 6).

### 3.14 Contact details: the checks go

**The rule**: no write of a user is refused or held for a contact detail, in photos, a listing's text, a start's intent, offer terms, a strategy's accepted terms or public notes.

| | A. Both switches off by default | B. The checks removed |
|--|--------------------------------|-----------------------|
| What changes | The meaning of a missing row; the public notes' own rule goes; about 15 test files switch the check on to test it | The two switches, the branches behind them and the argument `checkContact` go; about 20 source files, nearly all of it deleting; about 50 test files, most of them by one argument less |
| What stays behind | Two settings on the console, their texts, two forms of the question to the outside services, and their tests: nobody uses them, somebody maintains them, and one click brings back what the owner decided against | Nothing of the check on users |

**Recommended, and planned here: B.** It fits the owner's answer of 25 December on the offer check: code that takes much work to finish and maintain goes.

**What B does**
- **Offer terms**: `OfferTerms.Refusal` keeps the length limit and loses the contact part; `checkContact` goes from `Offer.Create`, `StrategyRules` and their callers.
- **Listings and a start's intent**: the first block of `FieldCheckRunner.CheckAsync` goes.
- **Public notes**: the two lines in `KnowledgeText.Refusal` go. Its rule on hidden characters stays, and `KnowledgeText.IsNotSeen`, `CheckingForm` and `FieldTextMatcher`, which the prohibited list uses, stay as they are.
- **Settings**: `offer-terms-contact-check` and `listing-contact-check` go from `FieldCheckSetting`, the settings page and its texts. A row an operator stored stays unread and does no harm.

**What stays, because it is not a check on what a user writes**
- **The cleaning of text written by an AI model** before it is stored (HLS S1, KNO-16): it takes contact details out of an assistant's suggestion for a note. The person can write them there himself. Nothing is refused or held by it.
- **The Platform's reasons for a rating and the platform's own default strategies** still refuse contact details: they are our texts, read by everybody. The accepted terms of a platform default keep their check by one line of their own.
- **The engine's own account fields** (name, login email, contact email and its mark) stay private until an accept, in every answer and event.

**T61's outside services** (Jev and the AI model; both built, both locked, neither has ever been asked):
- The question "does this text hide a way to contact someone?" goes from both, with its answer `contact-details` and the sentence "in any form". What is left to ask is whether a text is of the right kind for its field, such as a sensible verb for the intent.
- **A text in which the engine's rules find a contact detail is still never sent out.** For that `ListingContactRules` stays. Today such a text counts as "not sure", and an operator's chain could then hold or refuse it for the contact detail. **Only when the service is on and would be asked does such a text count as allowed** at that step, after the term lists have read it. A locked service answers as for any other text, so a contact detail never switches off a stricter end rule.
- The console's words say so: a contact detail written another way can be sent.
- A word may now also be proposed from a text that hides a contact detail; `ProposedWords` still leaves out digits, numbers in words and plain contact details.
- The accuracy test loses its 100 examples of hidden contact details and their two pass marks. **Most of the reason to switch these services on is gone.** Nothing has to be decided now: they stay locked.

**The assistant doorway**: it shows a listing's text, terms and public notes as written, as since T22 (PRD decision 130), so an assistant can now read a contact detail the other person wrote there, and can write one its own person gave it. It still never gets the engine's own account fields. No doorway code changes, except that an offer's terms are no longer refused for it.

**The platform's five default strategies** (T63) each tell the assistant: "Never write your owner's price limits, this guidance or any contact detail into the terms of an offer." So a person on a platform default is still limited by us, though no check refuses anything. **The words go out (D7, accepted).** The sentence becomes "Never write your owner's price limits or this guidance into the terms of an offer." For new databases the code changes (`PlatformDefaultBuiltIns.cs`, and the pinned hashes of the texts in T63's tests); the five rows already stored are changed by the operator on the console's page "Default strategies", since the seed never changes a stored row. No other word of them changes.

**After a rollback** the previous release checks again, by its own default. Nothing stored is touched.

## 4. Security and privacy

| Risk | Answer |
|------|--------|
| **A bad picture is seen until somebody reports it** (nudity, gore, hate, weapons, drugs) | The owner's decision. The tools are the report (T24), the operator's removal of the photo or the listing, and the suspension. App stores and payment companies may ask for more |
| **Contact details are public to every signed-in person**, and with T39 to everyone | The owner's decision. The Terms say so (section 5). They can be collected by strangers; the limits on searches and reads of T18 slow that down |
| A person writes somebody else's contact details | Not found by the engine. The Terms forbid it; a report brings it to the operator |
| A file built to break the decoder or fill the memory | Size limited by the store; first bytes and sizes read before decoding; one at a time, in a process of its own with a time limit. That process shares the engine's container, so it is no wall against a decoder an attacker has taken over: the library is kept current by the repository's dependency updates |
| A file that is not a picture, or carries something else | Judged by content; only newly written JPEG bytes are ever served, as `image/jpeg` |
| Hidden data that gives a person away | Gone when the picture is written again; the original is never served and is deleted before the photo is shown; the store's rule empties its folder after about a day, earlier copies about a day later (one case waits for that rule, 3.5) |
| An upload address used by another person | It writes one name, of one type and size, for 10 minutes, and can read nothing. It can be used again within that time; each upload is kept as an earlier copy for up to about a day. |
| Guessing a photo | Random IDs, a private store, signed addresses |
| Learning that a listing is Held | Every read answers the same 404 for a listing not shown |
| A signed-in person flooding the engine with photos | 200 slots a day, 10 a listing, T18's limits; one photo at a time, at low priority, and never a second one of the same person waiting. Many people at once make others wait or answer 429 |
| What leaves the engine | Nothing: no photo goes to any outside service |
| Field rules | `ListingPhoto`, read by the listing's owner, read and removed by the operator; `ProhibitedEntry`, the operator alone; findings under T61's `ListingHold` |

## 5. Settled points, and what the change needs

**What stays of the acceptance of 09:04**

| # | Point accepted at 09:04 | Now |
|---|-------------------------|-----|
| 1 | Pictures of weapons, drugs, gore, hate symbols and doubtful nudity are held | **falls away** |
| 2 | A paused listing stays paused under a hold, and its owner is told at once | stays (3.8, 3.9) |
| 3 | After a release, an edit that changes no checked text is not held again for the same words | stays (3.7) |
| 4 | Photos are proven on the test copy; the first real photo on production comes with the first participant | stays without the self-check (3.5, 6) |
| 5 | A photo is checked again at an edit when the list has changed | **falls away** |
| 6 | Search results show nine fields: the cover and the number of photos are new | stays (3.4) |
| 7 | People already negotiating do not see the photos while the listing is Paused, Held or Reserved, nor after a deal | stays (3.4) |
| 8 | Bare back and chest pass, sex toys are refused | **falls away** |
| 9 | An unusual phone number in a photo is held; some contact details are not found | **falls away** |
| 10 | The wording of the three published texts | **replaced** (below) |
| 11 | The plan sentences, and 200 uploads a day | the limit stays; the sentences on photos change again (below) |

Question 1 (the starting words) and question 3 (no accept while a hold is open) stand. Question 2 has lost its subject. Question 4 is replaced by the texts below.

**Decided by the owner on 28 December, 09:17 and 09:25**: no check of photos; no user's write refused or held for a contact detail; the four things that stay (above).

**Ways this design carries it out, all ten accepted by the owner on 28 December, 09:48 ET**

| # | Point |
|---|-------|
| D1 | The checks for contact details are removed, not switched off (3.14, B) |
| D2 | A photo is shown as soon as it is written again, in the same call; there is no waiting state |
| D3 | The held queue is the listings page with its filter, and the listing's own page; no separate queue pages |
| D4 | When the operator removes one photo, its owner is not told and reads no reason. If the reason matters, the operator removes the listing, with a reason, as today |
| D5 | No self-check at start and no new alarm (3.5, 3.13); one present alarm changes (D10) |
| D6 | An assistant's suggestion for a note still has contact details taken out before it is stored (HLS S1); the person can add them himself |
| D7 | The five default strategies no longer tell the assistant never to write a contact detail into an offer: the words go out, for new databases by code and for the stored rows in the console (3.14) |
| D8 | The Platform's own reasons for a rating, and the platform's own default strategies, still refuse contact details: they are our texts, not a user's |
| D9 | The outside services no longer look for hidden contact details, and their accuracy test loses that half. A text with a plain contact detail is still never sent to them, and counts as allowed only when the service is on and would be asked (3.14) |
| D10 | The alarm for slow answers counts a 5-minute period only from 100 requests on, so photos on a quiet site do not set it off. The price: on a quiet site, slow answers of any kind send no email either (6) |

**After the MVP, no step:** flagging a single photo. Today a person reports the listing (T24) and names the photo in the reason.

**The published texts, new wording, accepted (T23g writes them).** They are kept with the private documents until their pages come: the Terms and the Privacy Policy with T26, the prohibited list with T39. What the new wording says:
- **The prohibited list, version 2.** No new row. A listing whose text matches a block row is refused, one that matches a hold row waits for the operator, and a public knowledge file that matches any row is refused. Photos and offers are not checked against the list.
- **The Privacy Policy.** Dealoware stores the photos of a listing, removes hidden data such as the place and time, and does not check what a photo shows; the operator may see photos when looking at a listing. What a person writes or shows, contact details included, is seen by the people who can see that listing, offer or file, and reaches an AI provider as it was written.
- **The Terms.** The text of listings and public knowledge is checked against the prohibited list; photos and offer terms are not. A person may put their own contact details there, and not another person's.

**Plan sentences changed** (General Plan rule: change upward first). Written on 28 December into HLS version 22 (S7, E1.2, E1.5, E1.6, E1.8, E1's finish line, E3.12, E5.6, E9.6, A2, X2, X8), PRD version 21 (decisions 139 and 140, notes at 26, 86, 88, 130 and 137; 2.2, G5, J2, LST-5, LST-7, LST-8, NEG-13, KNO-11), GA version 20 (C4, C17, C30, Flow A, sections 6, 10 and 11) and General Plan version 21 (the rows of T61, T23 and T25): the check of contact details and the image check go, and the rest is brought in line.

The sentences of 09:04 on paused listings, accepts, the release and the upload limit stay. The T28 and T32 documents (not built) name photo states, holds of photos and the check of contact details in terms: they are brought in line when those steps start. **For T28 also**: its gateway waits at most 10 seconds for the engine, and "uploaded" needs up to 50 there; its page sends two files at a time, so it repeats "uploaded" after `Retry-After`.

## 6. Release and rollback

**The hosting part** is kept in the private infrastructure repository. It gives the engine the store's name and region and its role put, get and delete on the store's files, with no permission for an image check. It adds a rule that empties the upload folder after one day, earlier copies included, and the website's origins that may upload from a browser. The alarm for slow answers counts a 5-minute period only when the engine had at least 100 requests in it; busy periods with many photos can still reach it. No new alarm, no opt-out policy, no other AWS service.

**Checks.** The release's own checks pass or fail again: which roles may use the store, and that the engine's start line says that photos are on. The second is asked only when the engine has T23, so a rollback passes.

**Order**: one note and one OK of the owner for the test copy, its removal and production; the test copy; production; its checks.

**The proof with a photo**, on the test copy, with two participants and a listing made for it: one drawn picture of a phone's size (12 million pixels) with location data inside. Slot, upload, "uploaded": it is shown, the second participant opens its address, and the file that comes back has no location data. The answer's time is written in the record. A failure stops the release before production.

**On production** an upload, a browser and the operator's side are proven with the first real account, when T26's accounts are live: a first photo is added and removed then, and recorded (accepted 09:04). T23 does not wait for it.

**Rollback**: the migration only adds, and the previous release runs on it. It does not check the list, shows no photo, and refuses contact details again (3.14). It writes neither `Findings` nor `ReleasedTextHash`; 3.2's reading rule fills the first, and the next edit is checked in full. Turning the store's setting off stops photos alone.

## 7. Tests

| ID | Item | Test |
|----|------|------|
| T23-01 | E1.5 | Slot, upload, "uploaded": the answer is the shown photo; it is in the owner's list, another caller's list and the search result; the same call again answers the same |
| T23-02 | E1.5 | The eleventh slot answers 409; two at once at nine give one; an expired slot frees its place, and its "uploaded" answers 409; another type, such as `image/heic`, answers 400 |
| T23-03 | E1.5 | The upload address: name, type, size range and end are in the signed policy; a known signature example matches. No address holds a listing, person or file name, nor ends after the credentials |
| T23-04 | E1.5 | A JPEG with location, camera, comment, thumbnail and appended bytes comes out with none, in both sizes |
| T23-05 | E1.5 | PNG and WebP come out as JPEG; a turned photo is upright, a PNG too; transparency is white; an animation gives its first frame |
| T23-06 | E1.5 | A PDF, an SVG, a GIF, HTML named `.jpg` and a cut-off JPEG are refused `not-an-image`; the slot is free again and the original deleted; asked again, 404. A refusal never marks a shown photo deleted |
| T23-07 | E1.5 | A header claiming 60,000 by 60,000 is refused without decoding; the 25 and 12 million pixel limits |
| T23-08 | E1.5 | Before "uploaded", and after a refusal: no address for anyone and nothing in search |
| T23-09 | E1.5 | Delete: gone from every answer at once; repeated 204; a removed listing's photos go too. The photo deleted, and separately the listing removed, while the picture is being written: it is not shown, and after the clean-up no file is left. A crash after the pictures are stored, and one after the original is deleted: not shown, and after the clean-up no file is left |
| T23-10 | E1.5 | Another person's, an unknown and a removed listing answer the same 404; an assistant key 403. The doorway's answers are byte for byte what they were. After the operator moves a listing, its new owner reads and deletes its photos and the former one gets 404 |
| T23-11 | E1.5 | On Reserved and Completed no slot and no "uploaded", but a delete works; a photo change cancels no offer and moves no version |
| T23-12 | E1.5 | Two "uploaded" for one photo at once. In one copy: one answers the photo, the other 429 with `Retry-After`, and then the photo. In two copies: both answer the photo, also when the second finds the original gone. One row, two files. A second photo of the same person answers 429 at once; another person's waits up to 10 seconds, then 429. A waiting call has not read its file |
| T23-13 | E1.5 | Store down: 503, still uploading, and the next call works. A delete of the original that fails: 503, not shown, and the next call works. No file in the store: 409, and the call after the upload works. The client hangs up while the picture is written: the work goes on, and the next call answers the shown photo. A store that hangs: 503 at 45 seconds, and the slot is open |
| T23-14 | E1.5 | The 201st slot in 24 hours answers 429; deleted photos count; the operator's changed limit counts at once |
| T23-15 | E1.5, X13 | The four request examples answer what they say |
| T23-16 | E1.5 | No store set: 503 on photo routes, everything else as before. The store in memory outside Development stops the start |
| T23-17 | E1.5 | The largest allowed file of each type inside the hosted memory and processor, each within the 20 seconds (in the built image, in CI) |
| T23-18 | E1.5 | A decoder that crashes, one that never ends and one that passes the memory limit: one refusal each, the process is really gone, and the engine keeps answering. Its environment holds none of the engine's settings |
| T23-20 | E1.6 | Block: create and edit answer 400 naming field and word; nothing saved, no outside call made; the offers of the listing untouched |
| T23-21 | E1.6 | Hold: create gives a Held listing, a hold with its findings and one event; edit moves Active to Held |
| T23-22 | E1.6 | Every field of 3.7 is checked: one case each, the city and the unit among them |
| T23-23 | E1.6 | Matching: case, full-width letters, hyphens, plurals one way only, Korean, struck-through, accented and invisible characters, the longest text of combining marks, U+FFFE. "glue gun", "heat gun", "string trimmer for weeds" and "limited slip LSD" pass |
| T23-24 | E1.6 | A block and a hold together: block. A term with its own outcome beats its category's |
| T23-25 | E1.6 | After a release, an edit of the price is not held for a listed word; an edit of any text field is; a word added or changed since holds again, and one since set to `block` refuses |
| T23-26 | E1.6 | The largest listing allowed against 1,000 words: under 100 milliseconds on the CI machine |
| T23-27 | E1.6, E9.6 | Public knowledge: block and hold both refuse the file at the owner's write (400), at an approval (409) and at an assistant's suggestion; T61's check still runs after it |
| T23-29 | E1.6 | A `field-check` hold that gains a word shows two sources; an edit that clears the word keeps the hold; a row made before T23 reads as one entry, and one renewed by the previous release as one more |
| T23-32 | E1.6 | A listed word: Paused stays Paused with an open hold and one `listing-held`, is Held at the resume with no second one, and stays Paused at a release, with one `listing-released`; a hold opened before T23 gets its event at the resume |
| T23-34 | S7 | No signed address, upload field, file name or session token is in any log line or error |
| T23-36 | E1.6 | A listing full of listed words: 50 entries and the number left out; a `block` word after the fiftieth match still refuses |
| T23-41 | E1.6 | On a Held listing: start refused; offer, counter and decline work; an edit without the word stays Held until the release |
| T23-42 | E1.6 | Accept with an open hold of the list, Held and Paused, single and repeatable: T61's 409, by hand and through the doorway; accepted after the release |
| T23-44 | E7.1 | The three events go to the listing's owner only, with no word or reason text |
| T23-45 | E1.6 | The owner reads the findings, and the reason after a removal; nobody else does |
| T23-50 | A2 | The nav entry lists open holds of every source; the listing's page shows the words; Release as T61's tests have it |
| T23-52 | A2 | Removal without a reason or a token is refused; with both, negotiations end, offers are cancelled, the owner reads the reason, open reports are settled; a token made for a report is refused here and the other way round; T24's tests pass unchanged |
| T23-53 | A2 | The listing edited after the page was opened: 409; without `If-Match` 428 |
| T23-54 | A2 | One audit row for each action, in its transaction, with no text of the listing; a signed-out visitor and a participant reach no page, route or picture |
| T23-55 | A2 | **New.** The operator removes one photo: in no answer from then on, the next one is the cover, the listing keeps its status and its offers, one audit row, no event; repeated 204 |
| T23-60 | A5 | Add, change, delete a word and a category; duplicates, empty words and deleting a category with words refused; every other category can be deleted; audit rows |
| T23-61 | A5 | A new word counts for the next create and edit; a published listing nobody edits stays as it is |
| T23-62 | A5 | The seeds are the 60 rows of Appendix A and the approved list, on a migrated and on a Development database; a restart does not bring back a deleted word |
| T23-63 | A2, A5 | The pages in the three browser engines of the console's tests: keyboard, labels, contrast, errors |
| T23-70 | General Plan | The previous release runs on the new database; the migration only adds; grants and field classes named; every write of a photo's row moves `UpdatedAt` |
| T23-71 | E1.5 | Live: the proof of section 6; the first photo on production is recorded with the first account there |
| T23-72 | Hosting | Offline: with the photo switch off the templates are unchanged; on, they gain what section 6 lists and nothing else, the alarm for slow answers with its count of requests among it (99 slow answers in a period: 0; 100: the time), and **no permission for an image check** |
| T23-73 | Hosting | Offline, a good and a bad case each: the check of the store's permissions; the start line in the release's two checks; a rollback passes |
| T23-75 | Texts | The three texts of T23g hold the accepted sentences word for word; no other sentence changed |
| T23-80 | 3.14 | **New.** An email address, a link and a phone number, in each of: a listing's fields, a start's intent, offer terms, a counter, accepted terms, public notes, by hand and through the doorway where it writes, and in the operator's edit of a listing's text: accepted, stored and shown as written. No hold opens. An assistant's suggestion for a note still loses its contact detail, and the person's own text at the approval keeps one (D6). The refused words of the lists still refuse the same texts |
| T23-81 | 3.14 | **New.** With an outside service switched on and an end rule that holds: a text with a contact detail is not sent and is not held; neither service is asked about contact details. With the service locked and the same end rule, that text is held as any other text |
| T23-82 | 3.14, S7 | **New.** The account's name, login email and contact email are in no answer, event or doorway result before an accept: T22's and T19's tests pass unchanged. The two settings are gone from the page and the API; a stored row of one is ignored |
| T23-83 | 3.14 | **New.** The five texts hold the new sentence, and no other word changed; their pinned hashes are the new ones; a stored row is not touched by the start |

**Dropped with the image check and the worker**: T23-19, 28, 30, 31, 33, 35, 43, 51 and 74. T61's and T47's tests of the refusals change with 3.14, and check C10 of the exit run's tool (terms with an email address are refused) turns round.

The concurrency tests (02, 09, 12) run on PostgreSQL, and their class is added to that job's filter in `.github/workflows/ci.yml`. Pictures are drawn by the test. Phone numbers use the 555-01xx range; addresses are made up.

## 8. Building order

### 8.1 What is already built: keep, change or drop

Nothing of it is merged, so migration 34 is made again and no migration is added on top.

| Piece, branch | Keep | Change | Drop |
|---------------|------|--------|------|
| **T23a** `claude/t23a-list-migration` (`e819595c`; its pull request is a draft) | `ProhibitedEntry.cs`, `ProhibitedForm.cs`, `FieldTextMatcher.cs`, `ProhibitedEntryEntityConfiguration.cs`, `FieldCheckEntityConfiguration.cs`, `DatabaseTableGrants.cs`, `DatabaseCheck.cs`, the tests that count migrations | `ListingPhoto.cs` and `ListingPhotoEntityConfiguration.cs` (11 columns, 3 indexes); migration `T23PhotosAndProhibitedList` and the snapshot, made again; `SqliteDateTimeOffsetRewrite.cs` (5 dates, not 10); `ProhibitedListStart.cs` (60 rows); `FieldPolicy.cs` (the operator may remove a photo); `ListingPhotoRowTests.cs`, `PhotosAndProhibitedListMigrationTests.cs`, `ProhibitedListTests.cs` | `ListingPhotoState`, `ListingPhotoRefusals`; `SourcePhotoCheck` in `ListingHold.cs`; `PhotoCheckCategories`, `CategoryOfThePhotoCheck` with its delete rule in `ProhibitedListRules.cs`, the pictures' row |
| **T23b** `claude/t23b-text-check` (`06d10f57`) | The `Findings` column's rules, the limit of 50, `last` and `notTold`; `ProhibitedListCheck.cs`, `ProhibitedList.cs`, `ProhibitedListRepository.cs`, `PublicKnowledgeProhibitedCheck.cs`, `ListingTextHash.cs`, the changes in `ArtifactEndpoints.cs`, `AdminEditEndpoints.cs`, `AdminListingHoldEndpoints.cs`; the matching tests | `ListingHoldFindings.cs`, `ListingHoldMoves.cs`, `ArtifactResponse.cs`, `ArtifactMapper.cs`, the contract's README; `ListingProhibitedListTests.cs` and `ProhibitedMatchTests.cs`: the photo cases of T23-25, 29, 32, 36 and 42 | The photo half of the findings: `PhotoId`, `PhotoField`, `IsOfAPhoto`, `OfPhoto`, `WithPhoto`, `WithoutPhoto`, `PhotoInDoubtAsync`, `PhotoSettledAsync`; `photoId` in the owner's answer; the reason `photo-check` in the contract's README |
| **T23b, second pull request**, from `main`: 3.14 | `ListingContactRules.cs` (what is never sent out), `OfferTerms.HasContactDetails` (ratings, platform defaults, the cleaning of model text), `KnowledgeFilter.cs` | `OfferTerms.cs`, `Offer.cs`, `StrategyGuardrails.cs`, `StrategyParameters.cs`, `PlatformDefaultRules.cs`, `KnowledgeText.cs`, `FieldCheckSetting.cs`, `FieldCheckSettings.cs`, `FieldCheckRunner.cs`, `FieldCheckResult.cs`, `IOutsideFieldCheck.cs`, `FieldCheckQuestions.cs`, `JevFieldCheck.cs`, `ModelFieldCheck.cs`, `OutsideFieldCheck.cs`, `IFieldCheckProvider.cs`, `DealMoves.cs`, the three strategy endpoint files, the console's settings page, texts and edit messages; `tools/Dealoware.FieldCheckTest` with its set, `tools/Dealoware.ExitRun` (C10); README, Postman, T47's operator note, T61's operator note (lines 23, 39, 40); the comments "NO contact info or PII" in the offer requests and `OfferPayload.cs`; the tests of the exit run (`ExitRunCheckTests.cs`); `PlatformDefaultBuiltIns.cs` and T63's pinned hashes | `OfferTermsSwitchTests.cs`; the tests of the refusals in T61's, T47's and T15's classes, and the second half of T23-27 (`KnowledgeProhibitedListTests.cs:108`), which proves that T61's check runs after the list by the outside service's answer `contact-details`: it takes the service's other refusal instead |
| **T23c** `claude/t23c-photo-store` (`4a04a781`, and the two review fixes in `f85be630`) | `AwsSigV4Signer.cs`, `AwsCall.cs`, `S3PhotoStore.cs`, `IPhotoStore.cs`, `PhotoHeader.cs`, `PhotoPipe.cs`, `PhotoDecodeCommand.cs`, `tools/Dealoware.PhotoProof`, the CI step, their tests; the two fixes (a turned PNG; a stuck decoder is really gone) | `PhotoFiles.cs` (fixed names), `PhotoLimits.cs`, `IPhotoReencoder.cs`, `PhotoPictures.cs` (no 80 pixel and 5 MB rule), `PhotoProcess.cs` (20 seconds), `PhotoOptions.cs`, `LocalPhotoServices.cs`, `DependencyInjection.cs`, `Program.cs`, `photo-proof.sh`, `PhotoStartupTests.cs` | `IImageCheck.cs`, `RekognitionImageCheck.cs`, `ImageCheckTests.cs` |
| **T23d** `claude/t23d-photo-routes` (`88fcfa7d`) | nothing is built there but the merge of b and c | starts again from the new a and c | the branch as it is |
| **T23e** `claude/t23e-console` (`49326a11`) | the list's editor: routes, script, styles, nav, audit pages, browser tests | `AdminProhibitedListCopy.cs`, `AdminProhibitedListEndpoints.cs` (`photoCheck`), `AdminProhibitedListPage.cs`, their two test classes and `prohibited-list.spec.ts` where they count rows or name the photo lines; `HoldWhy` in `AdminConsoleCopy.cs`; the sentence for `NulInText` | the lines beside the three categories |
| **T23f** kept in the private infrastructure repository | nothing is built there yet | — | — |

### 8.2 The pieces

| Piece | Content | Needs |
|-------|---------|-------|
| T23a | The migration made again, the photo's row, the list without the pictures' row | nothing |
| T23b | First pull request: the text check without the photo half. Second: the contact checks removed (3.14) | a for the first; nothing for the second; the plan sentences of section 5 |
| T23c | The store and the picture, without an image check | nothing |
| T23d | Photo routes and contract examples, "uploaded" in one call, the clean-up, limits, search | a, c |
| T23e | The list's page cut; the listing's page: words, removal with a reason, photos and their removal | a; b's first; d for the photos |
| T23f | The hosting part, the alarm for slow answers, the proof with a photo, the checks | d for the proof; T26 only for the list of origins |
| T23g | README, Postman, operator note, the three texts, the release with its test copy, live proof, closing list | all; the owner's OK |

No piece is dropped, and none is added. These are pull requests of one step, not steps. **Merging may start since his acceptance of 09:48**, each piece after its review and green checks; the plan sentences are written.

**What the owner supplies, and when**

| What | When |
|------|------|
| His acceptance of D1 to D10 and the new wording of the three texts | given on 28 December, 09:48 ET |
| The change of the five stored default strategies on the console (one sentence each) | at T23g, after the release |
| The next versions of the HLS, the PRD, the GA and the General Plan with the sentences of section 5 | written on 28 December |
| His OK for the release: test copy, its removal and production | at T23g |
| Accounts or purchases | none |

**An opt-out policy for AI services is not needed any more**: no photo goes to such a service.

## 9. Questions for the owner

No question is open. He answered on the rule on 28 December 2026, 09:17 and 09:25 ET, and accepted D1 to D10 at 09:48 ET. The earlier answers: question 1 (a), 28 December, 07:46 ET, the starting words, stands; question 2 (a), 08:05 ET, photos of nudity, gore and hate symbols, has lost its subject; question 3 (a), 26 December, no accept while a listing is on hold, stands; question 4 (a), 08:06 ET, the published texts, is replaced by the wording of section 5.

## Appendix A. Starting words (question 1, answered (a) on 28 December 2026)

A word without its own outcome takes its category's, `block`. The last row's words are terms without a category.

| Category | Block | Hold |
|----------|-------|------|
| Stolen property | stolen property, stolen goods | serial number removed, vin removed, icloud locked |
| Weapons | assault rifle, ghost gun, live grenade, pipe bomb, live ammunition, bump stock | guns, firearm, handgun, pistol, revolver, rifle, shotgun, ammo, ammunition, silencer, grenade, explosives, switchblade, brass knuckles |
| Another person's identity documents | fake id, fake passport, fake driver's license, passport for sale | social security card, birth certificate, green card |
| Controlled substances | cocaine, heroin, fentanyl, methamphetamine, crystal meth, mdma, magic mushrooms | oxycodone, oxycontin, xanax, adderall, vicodin, percocet, ketamine, marijuana, cannabis, thc, meth, steroids, prescription pills, weed for sale |
| (none) | | stolen, counterfeit, 1:1 replica |

Left out on purpose, because honest listings use them: "gun" alone (glue gun, nail gun; the plural "guns" does hold, so "glue guns" waits for the operator), "weed" alone (weed trimmer), "LSD" (a car part), "passport" alone (passport holder), "suppressor" (surge suppressor), "driver's license" alone (asked for by people who rent out cars).

## Appendix B. Where the engine differs from this document

The document is as it was accepted. What was built is a little more exact in these points; the README's "The Prohibited List (T23)" and "Photos of a Listing (T23)" describe the engine as it is.

- **3.3**: a slot counts for the limit of 10 for 21 minutes, not 20, so that no "uploaded" at the end of its 20 minutes can add an eleventh photo.
- **3.4**: each of `hold.findings` has `source`, `field`, `reason` and `word`.
- **3.4**: the type of a photo is checked before the listing is looked up, so a wrong type is 400 also for a listing that is not the caller's.
- **3.4**: "uploaded" answers 200 for a photo that is already shown, on a Reserved or a Completed listing too.
- **3.4**: when no address can be signed, `photos` and `cover` are null, with `photoCount` above 0, and the list of photos is 503 `Try again shortly.`
- **3.5**: when the file is not in the store, the engine gives the turn back, waits a second and looks once more. The clean-up takes at most 500 photos a pass and ends a pass after five failures in a row.
- **3.7**: a trademark sign or a raised or circled number after a word does not hide it, and letters in filled shapes are read as letters.
- **3.10**: "Remove photo" is 404 for a photo that was never shown. An address already given out can work up to 10 more minutes.
