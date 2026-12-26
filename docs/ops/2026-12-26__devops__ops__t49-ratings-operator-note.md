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
2. The migrate step applies one migration more, `20261226112752_T49Ratings`, which only adds. T49 adds no line to what the step prints. The previous version runs on the new schema.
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

A rollback that also goes past T64 or T63 follows their notes too (`docs/ops/2026-12-26__devops__ops__t64-assistant-mark-and-counter-operator-note.md`, `docs/ops/2026-12-25__devops__ops__t63-default-strategies-operator-note.md`). T63's steps wait for every event type, so they cover step 2 here.

After a rollback the previous version answers 404 on the standing, the feedback and the rating calls. The stored ratings and feedback stay, and the next release with T49 reads them as they were.

## After the Platform's key has leaked

Whoever held the key could set ratings on the participants the Platform made, their bots and their listings. With a pass, or with the key of a `full` bot, they could also read those people's level and reasons and give their feedback in their name.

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

3. **Have the Platform set the ratings again**, every subject's: a set replaces the whole rating, so a forged one is gone. A participant's comes before its bots', since a bot is refused above its participant's level.
4. **Find the feedback that may be forged.** Feedback cannot be changed in the engine, so the Platform leaves it out of its scoring. This lists every feedback given for a person after the leaked key made a pass or a bot's key for them. It holds true feedback too, since the Platform's own calls carried the same key ID; the times and the Platform's own records tell them apart.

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

Both queries read IDs and times only. Use a read-only session.

## The log line

One new line, a Warning, from the delivery pass:

```text
Feedback event with no stored answers: sent without them, event <event ID>
```

The event's feedback row was not found, so its message went to the giver and the Platform without `wentThrough` and `thumb`. The row and the event are written in one transaction and the row is never changed or removed, so this should not happen; it points to a row removed by hand or a database restored in part. The Platform ignores such a message (the contract's README). No line holds a score, a level, a reason or a feedback answer.

T49 adds no alert.
