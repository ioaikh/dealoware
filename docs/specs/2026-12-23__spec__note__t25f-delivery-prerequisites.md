# T25f — Engine note: the delivery prerequisites and the give-up line

This note describes the engine side of T25f only. The task is set out in the T25 task document (private), section 2.16, and its test is T25-25 in that document's section 8. The engine work it builds was named in the engine's own T17 task document ([docs/specs/2026-12-21__spec__spec__t17-events-callbacks-signed-deal-delivery.md](2026-12-21__spec__spec__t17-events-callbacks-signed-deal-delivery.md), section 5.4) as things to do before the Platform's address is set on the live service.

Nothing here changes a route, an answer or a message body. The changes are in the delivery task (`EventDeliveryPass`, `DeliveryLease`).

## What changes

1. **A copy with the Platform's address off stands aside.** While a copy of the engine with `DEALOWARE_EVENTS_PLATFORM_URL` set has been seen in the last 10 minutes (`PlatformSeenAt` on the lease row), a copy with it empty neither takes nor renews the delivery lease. The rule is part of the lease's one conditional update, so it is checked in the transaction of every write the lease guards: a copy already in the middle of a pass stops at its next renewal. On PostgreSQL the comparison uses the database's clock. Each pass in which such a copy stands aside writes one Warning line that starts `Event delivery: this copy has the Platform's address off and a copy with it set was seen in the last 10 minutes`, with the number of events not yet expanded. Before, such a copy could hold the lease and leave the newest events unexpanded for as long as both kinds of copy ran.
2. **The Platform's start time is read in each expansion's transaction.** A copy with the address set reads `PlatformDeliveriesFrom` after it renews the lease, in the transaction that expands the event, not once at the start of the pass. `PlatformSeenAt` is read by the renewal itself (point 1). So an event recorded just after the address is first seen is never expanded without its Platform delivery by a copy that read the lease row earlier.
3. **The Platform has its own place, first in each round of sends.** Before the other destinations take their turns (one delivery each, as before), the Platform sends, one at a time and in order, every delivery it may send. It stops when it has none left, when it fails or answers slower than 5 seconds (it is then done with for the pass and paused, as any destination), or when the pass's 60 seconds are spent. A strike in the last hour no longer puts the Platform after the others. So a callback address that answers in just under 5 seconds, which costs about 5 seconds in each round it is in, no longer stands between the Platform and its next message.
4. **One Warning line for each delivery given up.** The give-up after 24 hours writes, after its commit, one line per delivery: `Event delivery given up after 24 hours: <kind>, delivery <ID>, event <ID>`, where the kind is `platform` or `callback`. It names no address and no host. An alert can count the Platform's give-ups alone by the start of the message (`Event delivery given up after 24 hours: platform,`). The earlier single line with a count per pass is gone.

## Tests

`EventDeliveryPlatformTests` (T25-25), on SQLite and in CI's PostgreSQL job:

| Test | What it shows |
|------|---------------|
| `T25_25_ACopyWithThePlatformOff_TakesAndRenewsNoLease_…` | A free lease is not taken and a held one not renewed while a copy with the address set was seen; one Warning line, no address; the copy with the address set then delivers the event to the Platform; after 10 minutes unseen, the copy with it off takes the lease again, with no warning |
| `T25_25_ACopyWithThePlatformOff_StopsInTheMiddleOfAPass…` | A copy with the address off, mid-pass, when the first copy with it set runs: it stops at its next renewal, and the event recorded at the switch reaches the Platform; the one recorded before it does not |
| `T25_25_OnPostgreSql_TheOffCopysConditionRunsOnTheDatabasesClock` | PostgreSQL only: a copy whose clock runs a day ahead still stands aside |
| `T25_25_ACopyWithThePlatformOn_ReadsTheStartTimeInEachEventsTransaction_…` | The start time the expansion uses is the one in the event's transaction |
| `T25_25_AReceiverAnsweringIn4Point9Seconds_DoesNotDelayThePlatformsDeliveries` | All eight Platform messages go before the first of four to a receiver answering in 4.9 seconds, which gets no strike |
| `T25_25_ThePlatformGoesFirst_EvenWhenItWasTriedLast_…` | Neither its last try nor a strike in the last hour puts the Platform after another destination |
| `T25_25_AGivenUpDelivery_WritesOneWarningLine_…` | One line per delivery given up, with its kind and its event, no address or host; none when nothing is given up |

One T17 test changes with point 1: `EventExpansionTests.T17_11_DuringADeployOverlap_…` now expects the copy with the setting off not to hold the lease during the overlap.

## Limits

- **After a rollback** from a release with the address set to one without it (or after the setting is removed), delivery pauses for up to 10 minutes, callback addresses included, until no copy with the address set has been seen for that long. The warning line says why.
- **The copy that stands aside does not hand the lease back.** If it held the lease, the copy with the address set takes it when it lapses, at most 2 minutes later.
- **Events recorded during a pass** are expanded at the next pass. A pass that slow callback addresses keep busy for its full 60 seconds therefore still delays the Platform's next messages by up to about 75 seconds; within a pass, nothing waits behind them.
- **A Platform that answers in just under 5 seconds** gets no strike and, sending first, can take most of a pass from the callback addresses while its backlog lasts. The order favours the Platform on purpose; a Platform that slow is a fault to fix, not a state to share fairly.
