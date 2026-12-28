# T23: photos of a listing, the prohibited list and contact details, an operator's note

For the operator of the engine. It covers the page "Prohibited list", listings on hold, removing a listing with a reason, removing one photo, what to do with a picture that must be reported, the release, a rollback and the known limits. It follows the T23 task document (`docs/specs/2026-12-26__spec__spec__t23-photos-and-listing-checks.md`), sections 3.7 to 3.14 and 6. The README's sections "The Prohibited List (T23)" and "Photos of a Listing (T23)" have the routes and what callers see.

**In short.** A listing can show up to 10 photos. Nobody and nothing checks what a photo shows: reports, and what you remove, are the answer to a bad one. The text of listings and of public notes is compared with one list that you keep. Contact details are allowed everywhere a user writes, and in photos.

Everything here needs a sign-in to the admin console as the CoreOwner. Every change is in the audit log.

## The page "Prohibited list"

In the menu after "Field checks" (`/admin/prohibited-list`). It starts with 60 rows, 4 categories and 56 words, as the owner approved them.

- **A word** is a word or phrase of up to 100 characters. **Block** refuses the listing and tells its writer the word. **Hold** stores the listing and lets it wait for you. A word without an outcome of its own takes its category's. A public note has no state to wait in, so either outcome refuses it.
- **A category's name matches nothing.** It is a heading, shown to the writer in brackets; its words do the work.
- **What is found**: whole words in any case, whatever accents, punctuation or invisible characters are put in, and the plural with `s` or `es`. A listed `rifle` finds `rifles`, but a listed `guns` does not find `gun`. Add another spelling as a word of its own.
- **Think of honest listings before you add a word.** "gun" alone would hold every glue gun and "passport" every passport holder, so the starting list leaves them out. "guns" is on it, so "glue guns" waits for you.
- **A change counts for listings and notes written from now on.** Nobody's stored listing is read again until its owner edits it.
- **Deleting** takes two steps. A category that still has words cannot be deleted: delete or move them first. A starting word you delete stays deleted, also after a restart or a release.
- At most 1,000 rows.

This list and the word lists of the page "Field checks" are two things. "Field checks" asks whether a text fits its field; "Prohibited list" says what a listing may not be about. The prohibited list is read first.

**When you edit a listing's text yourself**, a word set to Block is refused, and a word set to Hold passes, since you are the one it would wait for.

## Held listings

"Held listings", in the menu after "Reports", opens the listings page with its filter "Has an open hold" on. It shows the holds of both checks, the listings that are `Paused` too.

The listing's own page shows, beside "Hold", every finding: which check, which kind of field, and the listed word. At most 50 words are kept, and the page says how many more there are. Read the listing, then choose:

| Choice | When | What happens |
|--------|------|--------------|
| "Release listing" | The text is all right | The listing is Active again, or stays Paused if its owner had paused it. Its owner is sent `listing-released` |
| "Remove listing" | It should not be there | See below |
| Nothing | You wait for the owner to change it | The owner sees the words and can edit. The findings change with each edit; the hold stays until you release it |

- **"Nothing matches any more"**: the owner has taken the words out. The listing still waits: release it.
- **After a release** the same words do not hold the listing again while all of its checked text stays as it was, so the owner can change the price. Any change of the text is checked in full. A word you add or change after the release holds again. **The field checks can hold the listing again too**, after an edit of any kind, if you have set them to hold: a release does not count for them.
- While a listing is on hold it is in no search and takes no new negotiation, no offer on it can be accepted, and the rest of its running negotiations goes on.
- Its owner is sent `listing-held` once, when the hold opens, also for a paused listing. No message holds a word of the text or of the list; the owner reads the words on the listing.

## Remove a listing with a reason

"Remove listing" is now on every listing's own page, on hold or not, reported or not. It works as from the queue of reports ([T24's note](2026-12-26__devops__ops__t24-reports-suspension-operator-note.md)):

1. The dialog shows how many negotiations end, how many open offers are cancelled and how many deals stay.
2. Write the reason, 1 to 500 characters, and confirm within five minutes. **The listing's owner will read this**, so the rules of T24's note hold: say which rule it breaks, never who reported it, no names and no contact details.
3. The listing is gone for good, its photos with it. Every open report about it is settled.

If the listing, or what would end with it, changed after you opened the page, nothing is removed and the page says so.

"Delete" on the same page is the older one: it asks for no reason, its owner is told none, and it is refused while a negotiation refers to the listing. Use "Remove listing".

## Remove one photo

A listing's page shows its photos, small, the cover first. "Remove photo" under one asks once: "It disappears from the listing at once, for good. The listing stays as it is, and its owner is not told." The next photo becomes the cover, and the offers and negotiations stay as they are.

- **The owner is not told and reads no reason.** When the reason matters, remove the listing instead, with a reason.
- A person reports a listing, not a photo, and may name the photo in the report. Look for "the second photo" and the like.
- **An address already given out can work up to 10 more minutes.** Whoever has the listing open, or copied the picture's address, can still load it until then; no page or answer gives a new one. The same holds when you remove the whole listing.
- The button is not there while you edit the listing, since it loads the page anew and what you typed would be lost.
- "This photo could not be loaded" says that the store did not answer or that photos are off on this engine. "Remove photo" works all the same.

### A picture that seems to show sexual abuse of a child

**Do not press "Remove photo" or "Remove listing"**: that deletes the picture. Do not download it and do not forward it. In this order:

1. **Write down the listing's ID and which photo it is**, "the second photo" for example. You need both later, and a report about the listing can leave the open queue in the next step.
2. **Suspend the account.** Open the person in "Participants", choose "Edit", then "Suspended", write the reason as step 3 says, press "Save" and confirm with "Suspend participant". On a report about the listing the button "Suspend participant" does the same. Nobody else finds the account's listings then, within a minute the person cannot delete anything any more, and the picture stays where it is. Suspending from a report also settles every open report about that listing: they are no longer among the open ones, only under the filter "Participant suspended". Suspended from "Participants", a report about the listing stays open: do not press "Remove listing" there.
3. **The person reads the reason you give.** Write only: "This account breaks the rules for listings". Nothing about the picture, and nothing about a report.
4. **Ask the owner what comes next**: where the picture is reported, and when it is removed. Do nothing more until you have the answer. T55's procedure will say it once it is there.

For this case the rule of [T24's note](2026-12-26__devops__ops__t24-reports-suspension-operator-note.md) to remove the listing first does not hold.

An address already given out can work up to 10 more minutes.

## Contact details

Since the owner's decision of 28 December 2026 people may give out their own contact details in a listing, in its photos, in an offer and in a public note. Nothing refuses or holds them, and everyone who can see the text can read them. **Somebody else's contact details are not allowed**, and the engine cannot tell the two apart: a report brings it to you.

What stays private until an accept is what the account holds: the name, the login email and the contact email.

## The settings

| Setting | At first | What it does |
|---------|----------|--------------|
| "New photos per participant in 24 hours" (`photo-slots-per-day`), on the page "Engine settings" | 200 | Counts each place asked for, deleted and refused photos too. 1 to 1,000,000. A change counts at once |
| `Photos__Bucket`, `Photos__Region`, in the engine's environment | none | The photo store, set by the hosting part. With both empty photos are off, and everything else works |

`listing-contact-check` and `offer-terms-contact-check` are gone from the page, which has 17 settings now, the photo limit among them. [T61's note](2026-12-26__devops__ops__t61-field-checks-operator-note.md) says what a stored row of either does after a rollback.

## In the log

| Line | What it means |
|------|---------------|
| `[Photos] On, store: s3` or `[Photos] Off` | At start: whether this copy has a store |
| `[Photos] <photo ID>: <outcome>, <n> ms` | One for each "uploaded": `shown`; `not-an-image`, `too-large` or `took-too-long` (over 20 seconds), the file was refused; `not-arrived`, no file in the store; `expired`, the place was over 20 minutes old; `listing-status`, the listing takes no photo; `busy`, another photo had the turn |
| Warning `[Photos] <photo ID>: unavailable (<code>), <n> ms` | The store or the decoder did not answer, or the 45 seconds were over (`time-over`). The person was asked to try again. `changed-meanwhile`: the photo or its listing changed while the pictures were made; the next try gives the answer |
| Error `[Photos] <photo ID>: failed, <kind of fault>, <n> ms` | A fault nobody expected. The person got a server error; the place stays open |
| Warning `[Photos] The picture process <what happened> (exit code <n>, <n> ms); the photo is refused` | The process that opens a photo `failed`, `ran out of time` (20 seconds), `broke off`, `answered too much` or `answered something else`. One now and then is no concern; look into many in a row |
| Warning `[Photos] The picture process could not be given its low priority and its mark ...` | The picture is still made, without that precaution |
| Warning `[Photos] The picture process was stopped and is not gone after 2 seconds` | It may still hold memory |
| Warning `[Photos] No address could be signed (<code>); the answer has no photos` | The engine had no working credentials of its role at that moment |
| Warning `[Photos] The clean-up failed ...` | Some files were not deleted. The next pass, 10 minutes later, tries again |
| `[Prohibited] <what>: <hold or block>, entries <IDs>, left out <n>` | A text that did not pass: `Listing <ID>`, `New listing` for one that was refused, or `Public knowledge` |

Never a word that matched, a text, a file name or an address. The clean-up runs every 10 minutes on every copy and deletes the files of photos that were deleted, whose listing was removed, or that never came.

There is no new alarm: a store that does not answer is a 503, which the alarm on server errors counts. The alarm on slow answers was adjusted, because "uploaded" takes seconds by design; the private release note says how.

## The release

- **Migration 34** (`20261228132148_T23PhotosAndProhibitedList`) adds two tables, `ListingPhotos` and `ProhibitedEntries`, the 60 starting rows, two columns that may be empty and an index on `ListingHolds`, and nothing else. The previous release runs on the new schema: CI's upgrade rehearsal proves it. The migrate step prints the same lines as before.
- It needs the photo store and the engine's permission to put, get and delete its files, which come with the hosting part, and the owner's recorded OK, as every release does. The test copy is proven with a real photo before production is touched.
- **While it is rolling out**, the previous release's copy answers 404 on the photo routes, takes a text with a listed word and refuses contact details. No clean-up is needed: such a listing is checked at its next edit.

**After it, in this order:**

1. Look at the start line: `[Photos] On, store: s3`.
2. Look at the page "Prohibited list": 4 categories and 56 words.
3. **Edit the five default strategies by hand**: one sentence in the guidance of each. The old and the new sentence are in [T61's note](2026-12-26__devops__ops__t61-field-checks-operator-note.md), "With the release of this change". Until then the platform's defaults still tell an assistant to keep contact details out of an offer.
4. Run the restore test, after the migrate step and never across it. The two tables are compared like any other; the files of photos are not in the database and not in the test.

Listings already stored are not checked against the list, and no one goes through them.

## A rollback past T23

Nothing needs to be done before it. **Roll back without the migrate step**, as for the steps before: the previous release's migrate step refuses tables it does not know. Leave the two tables, the two columns and the files in the store in place.

What the previous release then does:

| Subject | Under the previous release |
|---------|----------------------------|
| Photos | Are shown nowhere, and their routes are 404. The files stay. No clean-up runs: photos deleted or of listings removed meanwhile lose their files once T23 is back |
| The prohibited list | Is not read, and has no page. The rows stay |
| Listings on hold | Stay on hold, and "Release listing" works. The page names the newest finding only, a listed word as `listed-word` |
| A paused listing with a hold | Its owner is sent `listing-held` a second time at the resume, and no `listing-released` when you release it while it is paused |
| Contact details | Are refused again in listings, intents, offer terms and public notes, unless the stored setting says `off`; in public notes always. Nothing stored is touched |
| "Remove listing" | Only from a report |
| The five default strategies | Keep the sentence you gave them |
| `dbcheck` and the restore test | No restore test can pass while the previous release serves on this schema: its lists do not know the two tables |

When the rollback goes past T47 or T61 too, the steps of their notes hold ([T47's](2026-12-26__devops__ops__t47-knowledge-files-operator-note.md), [T61's](2026-12-26__devops__ops__t61-field-checks-operator-note.md)); do them first, while the console still has them.

**Forward again** needs nothing. A listing written meanwhile is checked at its next edit, and one released meanwhile is checked in full, since the previous release does not keep which text it released.

**To stop photos alone**, take away the store's two settings, `Photos__Bucket` and `Photos__Region`, both together: with only one of them the engine does not start. It is a release of the hosting part, with the owner's recorded OK, and no switch in the console. Then the photo routes answer 503, the owners' lists are empty, and everything else works. The clean-up stops with it. Addresses already given out can work up to 10 more minutes.

**To slow new photos down at once**, set "New photos per participant in 24 hours" to 1 on the page "Engine settings". It cannot be 0. Photos already shown stay.

## Known limits

- **A bad picture is seen until somebody reports it.** That is the owner's decision.
- A person who negotiates sees the photos only while a search would show the listing: not while it is paused, on hold or reserved, nor after a deal. The signed deal does not list them.
- Nobody can change the order of photos: the first one is the cover.
- Not every spelling or disguise is found.
- Offers and the intent of a start are not compared with the list.
- One copy of the engine writes one photo at a time. When many people add photos at once, some are asked to try again.
- A deleted file stays in the store as an earlier copy for 7 days, an original for about a day. A file that somebody sends again with the same form after its photo is shown stays until the store's own rule deletes it, about two days, and is never served.
- A database restored to an earlier time can show a photo whose files are deleted since. Remove such a photo.
