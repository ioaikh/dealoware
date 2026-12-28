# T24: reports, suspension and blocking, an operator's note

For the operator of the engine. It covers suspending and reinstating a person, working through the reports queue, what the people concerned see, what not to write in a reason, and T24's release and rollback. It follows the T24 task document (`docs/specs/2026-12-26__spec__spec__t24-reports-suspension-blocking.md`), sections 3, 4 and 6. The README's section "Reports, Suspension and Blocking (T24)" has the routes and their answers.

Everything here needs a sign-in to the admin console as the CoreOwner. Every action is audited, with its reason.

## Suspend a person

1. Open the person in "Participants" and choose "Edit".
2. Under the status choose "Suspended". A box opens: "Reason for the suspension". Write why, in 1 to 500 characters.
3. Press "Save". A dialog names the person and what happens: they are signed out everywhere within a minute, their listings leave search, their negotiations stay open, and every open report about them is settled. "Suspend participant" does it.

A save that also changes the name or another field saves both, or, when someone else changed the person in the meantime, neither.

**The person reads the reason.** It is in the answer to every call they make, and the website is given it, to show to them alone. So:

- Say what they did and which rule it breaks, in words they can act on.
- **Never say who reported it**, or anything from which that can be worked out, such as the words of the report or when it was made.
- No names, emails or phone numbers, of them or of anyone else. The reason is also kept in the audit log for good.

While a person is suspended, their record page shows the reason and the time.

**What stops**: their keys and tokens, and what the website does for them; their assistants, which are told only that the account is suspended; new negotiations on their listings, which leave search; and their contact email, which nobody is given.

**What does not stop**: their negotiations, offers and deals stay as they are. The other person is not told and sees nothing special; they can still accept, counter, decline or close. If they accept, the deal is made, with no email for the suspended person. To end a negotiation, close it on its own page.

**What they are sent**: one message that they were suspended, with no reason text, and a message when the operator removes a listing of theirs. No other message reaches them, and those they miss are not sent later.

## Reinstate a person

Edit the person again, choose "Active", write a reason and confirm. This reason is for the audit log only; the person does not see it. They can sign in on their next call, their listings are in search again with the status they had, and their email is shown again to the parties of their deals. They are sent no message.

A deal signed while they were suspended keeps no email for them, since a signed deal is never rewritten. The other party reads the email on the negotiation instead.

## The reports queue

"Reports", in the menu after "Offers". It opens with the open reports, the oldest first. Each shows what was reported, with links to the record pages, what the report says, who made it, and how many open reports there are about the same listing or person. The filter shows the decided ones: "Dismissed", "Listing removed", "Participant suspended".

**A report's text is what a person claims, not a fact**, and it may hold contact details. Look at the listing or the person before acting, and do not copy the text into a reason.

| Action | When | What it does |
|--------|------|--------------|
| Dismiss | Nothing has to be done | Closes this report only. Nobody is told. Other reports about the same listing or person stay |
| Remove listing | The listing breaks a rule | Removes it for good, as when its owner removes it. The dialog first shows how many negotiations end, how many open offers are cancelled and how many deals stay. The owner reads the reason. Every open report about the listing is settled |
| Suspend participant | The person should not go on | As above. For a listing's report it is the listing's owner; the dialog names them. Every open report about them is settled, and every open report about that listing |

- **To do both, remove the listing first.** Then suspend its owner from the person's own page. A suspension from a listing's report settles all the reports about that listing, so the queue no longer offers its removal. Not for a picture that seems to show the sexual abuse of a child: see [T23's note](2026-12-28__devops__ops__t23-photos-and-listing-checks-operator-note.md#a-picture-that-seems-to-show-sexual-abuse-of-a-child).
- A listing removed from the queue cannot be put back.
- The rules above for a suspension's reason hold for a removal's reason too: the owner reads it.
- **"Changed after you opened it"**: the report, the listing or the person is not as it was when the page was loaded. Nothing was changed. Reload, look again and decide.
- A removal has to be confirmed within five minutes of opening it. After that, or when an offer came in meanwhile, the dialog shows the new numbers and asks again; the reason stays in the box.
- A listing that is already removed has no "Remove listing", and a person already suspended no "Suspend participant". When nothing is left to do, dismiss the report.
- The person who reported is not told what was decided. The person reported is never told that there was a report.

One person can have 100 open reports at most, so a queue that is not worked through stops the most active reporters first.

## Blocks

A person can block another, who can then start no negotiation about their listings. The console has no page for blocks and the operator has no part in them. If someone asks why a listing "is not taking new negotiations" while it is in search, a block is one possible cause: the engine never says so, and neither should you.

## In the log

One Information line each, with IDs only: `Participant <id> suspended by the operator` (or `reinstated`), `Report <id> of a listing made` (or `of a participant`), `Report <id> decided by the operator: <outcome>`, `Block <id> made`, `Block <id> lifted`. Never a reason, a report's text, who reported or an email. There is no new alarm.

## The release

An ordinary release: the migrate step, then the new copies. It needs the owner's recorded OK, as every release does. There is no new setting, secret or alarm.

**It also carries T49**, which is on `main` and in no release yet, so that step's release rule holds (`docs/ops/2026-12-26__devops__ops__t49-ratings-operator-note.md`, "The release"): run it only while no outside user exists, or after the old copies have stopped. If it also carries T64's second pull request, follow T64's note too (`docs/ops/2026-12-26__devops__ops__t64-assistant-mark-and-counter-operator-note.md`, "From release N+1 only"): release 19 runs on the new schema, release 18 does not once the counter's table is gone.

- **Migration 30** (`20261226163000_T24ReportsSuspensionBlocking`) only adds: columns that may be empty, two tables (`Reports`, `ParticipantBlocks`) and their indexes. The previous release runs on the new schema: CI's upgrade rehearsal proves it for the last tagged release. The migrate step prints the same lines as before.
- **Suspend and reinstate nobody until the old copies have stopped.** An old copy's console page asks for no reason, and an old copy may take up the message to the person and drop it.
- **After the switch, look at the suspended people**: `/admin/participants?status=Suspended`. Anyone suspended before T24 has no reason; their record page shows a dash. They are told only that the account is suspended. To give one, reinstate the person and suspend them again with a reason.
- From this release on, the listings of people suspended or removed earlier leave search too.
- **The restore test**: run it after this release's migrate step, never across it, because both sides must have the same newest migration.

To list the suspended people with no reason, on the engine's database with a read-only session:

```sql
SELECT "Id", "Sub", "UpdatedAt"
FROM "Participants"
WHERE NOT "IsActive" AND "DeletedAt" IS NULL AND "SuspensionReason" IS NULL;
```

## A rollback past T24

1. The rollback rules of T61, T49, T64 and T63 hold too, if the rollback goes past them (their own notes in this folder). T61's note has the order when one release carries T49, T24 and T61.
2. Roll back **without the migrate step**: the previous release's migrate step refuses a database with tables it does not know (exit 1, and it changes nothing). Leave T24's tables and columns in place.

What the previous release then does:

| Subject | Under the previous release |
|---------|----------------------------|
| Suspended people | Stay suspended. They get the empty 401, without the reason |
| Their listings | Are in search again. A start on one is still refused |
| Their contact email | Is given again to the parties of their deals |
| Blocks | Are not looked at: a blocked person can start. The rows stay |
| Reports | Cannot be made or decided. The rows stay |
| A message `participant-suspended` still waiting | Is dropped, and goes to nobody |
| A listing removed from the queue | Stays removed. Its owner gets the empty 404 |

**After the return to a release with T24**, look at `/admin/participants?status=Suspended` again. A person suspended while the previous release served has no reason, or an old one from an earlier suspension: compare the time on their record page with the audit log, and reinstate and suspend again where it is wrong.
