# T49: ratings and feedback after a deal, an operator's note

For the operator of the engine. It covers what T49 adds for the operator, the release that carries it, a rollback past it, what to do after the Platform's key has leaked, and the one new log line. It follows the T49 task document (`docs/specs/2026-12-26__spec__spec__t49-ratings-engine.md`), sections 2.2, 2.3, 2.6, 2.7 and 4. The README's section "Ratings and Feedback After a Deal (T49)" describes the calls.

## What T49 adds

- **Ratings.** The Platform sets the score, the level and the reasons of a participant, a bot or a listing with a signed call (power 4). Until the engine is set up with a Platform identity these calls answer 404, and everyone stands at `new`, which is correct. No rating changes a search order, a limit or anything else in the engine.
- **Feedback.** Each side of an agreed negotiation may say once whether the deal went through and give a thumb about the other party. The calls work for every participant as soon as the release serves, for deals agreed before it too.
- **No console page and no setting.** `GET /admin/api/platform-uses` shows each set as `rating-set`, with its participant, its bot or its listing (`listingId`), and never the score, the level or a reason. The operator reads no rating and no feedback in the console; the list of undelivered events can name the type `deal-feedback`, never its answers.
- **The database.** Two tables, `Ratings` (changed in place) and `DealFeedbacks` (the API's login may only read it and add to it), and the column `PlatformUses.ArtifactId`. The restore test's database check compares both tables: a rating is judged changed by `UpdatedAt`, and a feedback row is written once and never changed.

## The event the previous release gets wrong

`deal-feedback` is told to its giver only. The other party must not learn that feedback was given. The release before T49 does not know this. If it expands such an event into its deliveries, it sends it to **both** parties, without the two answers: the other party then learns that feedback was given, not what it said. The Platform gets that event without the answers too, and it is not sent again, so those answers never reach the Platform.

This can happen only while the previous release runs on a database that T49 has written to: during the release, while both versions run side by side, and after a rollback.

## The release

1. Run it only while no outside user exists, or after the previous version's tasks have stopped. This is T63's rule for `parameters-needed` (its note, "Before the release"), for the same reason.
2. The migrate step applies `20261226112752_T49Ratings`, which only adds, after the migration of any earlier step not yet released (T64's `20261226110454_T64DoorwayMoveMark`, which also only adds). T49 adds no line to what the step prints. If the release also carries T64's second pull request, the same step then applies `20261226170903_T64DropParticipantBudgets_Contract`, which drops the September counter's table: deploy it only while the live release has T64's first pull request (release 19), and follow T64's note, "From release N+1 only". The previous version, release 19, runs on the new schema; release 18 does not, once the table is gone.
3. No setting is needed. With no Platform identity set, power 4 stays closed.

## A rollback past T49

1. **Stop every outside write**: no call with a participant key, a `full` bot key, a token of either, or the Platform's pass may reach the engine. Only such a call can record `deal-feedback`; the engine's own passes and the console never do. Keep them stopped until the previous release serves alone. Keep at least one engine task running with event delivery on (`DEALOWARE_EVENT_DELIVERY_DISABLED` not `true`), since its delivery pass does the next step.
2. **Wait until every `deal-feedback` event is expanded.** On the engine's database:

```sql
SELECT COUNT(*) AS not_expanded
FROM "EngineEvents"
WHERE "Type" = 'deal-feedback' AND "ExpandedAt" IS NULL;
```

   Go on only when it reads 0, and read it again just before the rollback starts. An expanded event keeps the deliveries it was given (the giver's own addresses, and the Platform's when its address is set), so the previous release sends it to nobody else.
3. **Roll back and skip the migrate step.** The previous release's migrate step refuses a database that holds a table it does not know, and T49 adds two. Run no down step: the additions stay.

A rollback that also goes past T61, T24, T64 or T63 follows their notes too (`docs/ops/2026-12-26__devops__ops__t61-field-checks-operator-note.md`, which has the order, `docs/ops/2026-12-26__devops__ops__t24-reports-suspension-operator-note.md`, `docs/ops/2026-12-26__devops__ops__t64-assistant-mark-and-counter-operator-note.md`, `docs/ops/2026-12-25__devops__ops__t63-default-strategies-operator-note.md`). T63's steps wait for every event type, so they cover step 2 here.

After a rollback the previous version answers 404 on the standing, the feedback and the rating calls. The stored ratings and feedback stay, and the next release with T49 reads them as they were.

## After the Platform's key has leaked

Whoever held the key could set ratings on the participants the Platform made, their bots and their listings. With a pass, or with the key of a `full` bot, they could also read those people's level and reasons, give their feedback in their name, and add a callback address that keeps receiving those people's events.

1. **Replace the Platform's key** (`DEALOWARE_PLATFORM_KEYS`; two entries allow it without a pause) and remove the old one. That stops the ratings and the passes, since a pass works only on a call the Platform signs.
2. **Have the Platform replace the key of every bot made or re-keyed with the leaked key, or cancel the bot.** A bot's key works without the Platform's signature, so replacing the Platform's key does not stop it. The bots:

```sql
SELECT DISTINCT u."BotId" AS bot_id, u."ParticipantId" AS participant_id
FROM "PlatformUses" u
WHERE u."PlatformKeyId" = '<the leaked key ID>'
  AND u."Power" IN ('bot-create', 'bot-key-replace')
  AND u."Outcome" = 'done'
  AND u."At" >= '<when the leak may have begun>';
```

3. **Remove the callback addresses that may be the leaked key's.** A pass or a `full` bot can add and prove a callback address. The address belongs to the person, so neither step before this one removes it, and it keeps getting that person's events: signed deals with both contact emails, and their own feedback answers, among them. This lists the addresses added or proved after the leaked key made a pass or a bot's key for their person, true ones too. The Platform asks each person about those listed and removes the ones that are not theirs (`DELETE /callbacks/{id}` with a new pass of that person). A removed address gets nothing more, what was still waiting to be sent to it included.

```sql
SELECT c."Id"        AS callback_id,
       c."OwnerSub"  AS owner,
       c."Host"      AS host,
       c."Status"    AS status,
       c."CreatedAt" AS added_at
FROM "CallbackAddresses" c
JOIN "Participants" p ON p."Sub" = c."OwnerSub"
WHERE c."RemovedAt" IS NULL
  AND EXISTS (
    SELECT 1
    FROM "PlatformUses" u
    WHERE u."ParticipantId" = p."Id"
      AND u."PlatformKeyId" = '<the leaked key ID>'
      AND u."Power" IN ('pass-issue', 'bot-create', 'bot-key-replace')
      AND u."Outcome" = 'done'
      AND u."At" >= '<when the leak may have begun>'
      AND u."At" <= COALESCE(c."ProvedAt", c."CreatedAt"))
ORDER BY c."CreatedAt";
```

4. **Have the Platform set again every subject rated with the leaked key**, also those it never rated itself. A set replaces the whole rating, but the engine has no call that removes one, so a forged rating stays until its subject is set again. The subjects:

```sql
SELECT DISTINCT u."ParticipantId" AS participant_id,
                u."BotId"         AS bot_id,
                u."ArtifactId"    AS listing_id
FROM "PlatformUses" u
WHERE u."PlatformKeyId" = '<the leaked key ID>'
  AND u."Power" = 'rating-set'
  AND u."Outcome" = 'done'
  AND u."At" >= '<when the leak may have begun>';
```

   A row with a bot or a listing is about that bot or listing; a row with neither is about the participant. A subject the Platform has a rating for gets that one. A subject it has none for is set to where it would stand with no rating: a participant at `new`, a bot or a listing at its participant's level. Such a bot or listing now has a rating of its own, so the Platform sets it again when its participant's level changes. A participant set lower with the leaked key took its rated bots down with it, so every rated bot of each participant in the list is set again too. A participant's set comes before its bots', since a bot is refused above its participant's level. A cancelled bot (409) and a removed listing (404) can no longer be set.
5. **Find the feedback that may be forged.** Feedback cannot be changed in the engine, so the Platform leaves it out of its scoring. This lists every feedback given for a person after the leaked key made a pass or a bot's key for them. It holds true feedback too, since the Platform's own calls carried the same key ID; the times and the Platform's own records tell them apart.

```sql
SELECT e."NegotiationId" AS negotiation_id,
       e."ActorSub"      AS giver,
       e."CreatedAt"     AS given_at
FROM "EngineEvents" e
JOIN "Participants" p ON p."Sub" = e."ActorSub"
WHERE e."Type" = 'deal-feedback'
  AND EXISTS (
    SELECT 1
    FROM "PlatformUses" u
    WHERE u."ParticipantId" = p."Id"
      AND u."PlatformKeyId" = '<the leaked key ID>'
      AND u."Power" IN ('pass-issue', 'bot-create', 'bot-key-replace')
      AND u."Outcome" = 'done'
      AND u."At" >= '<when the leak may have begun>'
      AND u."At" <= e."CreatedAt")
ORDER BY e."CreatedAt";
```

The four queries read IDs, times, and the host and status of a callback address, and no rating, answer or contact detail. Use a read-only session.

These steps cover the ratings, the feedback and who receives it. The leaked key could also make participants and set contact emails (T20): the Platform checks the `participant-create` and `contact-set` rows of that key against its own records.

## The log line

One new line, a Warning, from the delivery pass:

```text
Feedback event with no stored answers: sent without them, event <event ID>
```

The event's feedback row was not found, so its message went to the giver and the Platform without `wentThrough` and `thumb`. The row and the event are written in one transaction and the row is never changed or removed, so this should not happen; it points to a row removed by hand or a database restored in part. The Platform ignores such a message (the contract's README). No line holds a score, a level, a reason or a feedback answer.

T49 adds no alert.
