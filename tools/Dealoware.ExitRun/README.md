# Dealoware.ExitRun — the Stage 1 exit run

The tool of General Plan step T19. It runs the Stage 1 exit test against an engine through the
public API only, as three test participants (a seller, a buyer and a second buyer), and reads the
engine's callback messages back from a receiver. The task document is
[`docs/specs/2026-12-21__spec__spec__t19-stage-1-exit-run.md`](../../docs/specs/2026-12-21__spec__spec__t19-stage-1-exit-run.md):
section 2.4 lists the 18 steps, 2.5 the checks C01 to C21, 2.6 the resend rules and 2.8 the record.

The tool holds no engine code and parses every answer itself, so a change in an answer's shape
fails the run. It makes no database call and no cloud call.

## Before a live run

A run against the live engine writes to its database: three test participants, a listing that is
in live search for about five minutes, negotiations, offers and a deal. It needs, in this order
(task document 2.9):

1. the receiver released (its own infrastructure release, with the owner's OK);
2. the engine released with T17 (the signing key) and T18;
3. this tool merged to `main`, with its offline tests passing in CI;
4. the owner's recorded OK for the run (one OK covers up to three runs of the same tool version
   against the same engine version within 7 days);
5. T18's speed limits read in the admin console: the run assumes their defaults (task document 5.4).

## How to run it

In a POSIX shell:

```sh
export DEALOWARE_EXIT_RUN_WRITE_SECRET='<the receiver write secret>'
export DEALOWARE_EXIT_RUN_READ_SECRET='<the receiver read secret>'
dotnet run --project tools/Dealoware.ExitRun -c Release -- \
  --engine https://engine.example.com \
  --expect-version 1a2b3c4 \
  --receiver https://receiver.example.net \
  --owner-ok "<where and when the owner gave the OK>" \
  --record ~/exit-run-records
```

In PowerShell:

```powershell
$env:DEALOWARE_EXIT_RUN_WRITE_SECRET = '<the receiver write secret>'
$env:DEALOWARE_EXIT_RUN_READ_SECRET = '<the receiver read secret>'
dotnet run --project tools/Dealoware.ExitRun -c Release -- `
  --engine https://engine.example.com `
  --expect-version 1a2b3c4 `
  --receiver https://receiver.example.net `
  --owner-ok "<where and when the owner gave the OK>" `
  --record D:\exit-run-records
```

| Argument | Meaning |
|----------|---------|
| `--engine` | The engine's base address. Not a local one: `https` only |
| `--expect-version` | The version `GET /health/ready` must answer: the released engine's short commit hash (7 hex characters) |
| `--receiver` | The receiver's base address, `https`; never the engine's host, never under `dealoware.com` |
| `--owner-ok` | Where and when the owner gave the OK; written into the record. Required for any engine that is not local, and for a local one that answers a released version |
| `--record` | The folder the record is written to. **Outside every git work tree**: the tool refuses a folder inside one, because the record names live IDs and holds the signed deal |

The receiver's two secrets come only from the environment variables above, never from an
argument or a file in the repository. The receiver's stack makes them, 48 letters and digits
each; the tool takes 16 to 200 characters (letters, digits, `-`, `_`), and they must differ.

Exit codes: `0` every check passed; `1` the run failed or was stopped (the record says at which
step and check); `2` the tool refused to start and sent nothing (the arguments, the secrets, the
guard below, or a record folder it may not or cannot use).

## The live guard

- **Refused, nothing sent (exit 2):** an engine that is not `localhost` or a loopback address
  without `--owner-ok`, with an `http` address, or without a 7-hex-character `--expect-version`;
  a receiver at the engine's own host or under `dealoware.com`; a `--record` folder inside a git
  work tree or one that cannot be made. An unknown argument is refused without being repeated.
- **Stopped before the first write (exit 1, the record "failed"):** the tool reads
  `GET /health/ready` first, so a wrong `--expect-version` (or a health answer other than 200)
  ends here with a record, since the health read was sent. So do a local engine that answers a
  released version without `--owner-ok`, a key set with no ES256 key, a receiver that does not
  answer its read with the secret, or answers one without it with anything but 404.
- It reads `GET /health/ready` again after step 15, so a release during the run fails C01.
- It never follows a redirect and uses no proxy. One request may take at most 30 seconds, and
  an answer larger than 2 MB fails the step.
- A `429` or `503` is waited for (`Retry-After`, 5 seconds when missing) and sent again at most
  three times; a wait over 120 seconds is not waited for, and the step fails. Clean-up (steps 16
  and 17) runs after any failure.

A local engine is for the offline test (`ExitRunOfflineTests`), which runs the whole tool in
process against the test host and a local receiver.

## Stopping a run (Ctrl+C)

The first Ctrl+C stops the steps where they are; clean-up then still runs, without the cancel:
the callback addresses are removed, the strategy deleted, the listing removed when it was not
completed, and every key revoked. Only the minute's wait before the last read with each key is cut
short. The record ends with the outcome `stopped` and the tool exits with `1`. **A second Ctrl+C
ends the process at once**, clean-up or not, and may leave test data and working keys behind; the
record then still names every ID made, for the owner to remove in the admin console.

## The receiver

The receiver is built and released from the private infrastructure repository; its runbook gives
its whole API. Each participant gets its own address, `{receiver}/in/{write secret}/{run ID}/{role}`
(`role`: `seller`, `buyer`, `buyer2`), which the tool adds as that participant's callback
address. The tool reads the whole run's messages, page by page, with:

```
GET {receiver}/out/{run ID}?limit=50                   (the first page)
GET {receiver}/out/{run ID}?limit=50&after={next}      (each next page, until next is null)
Authorization: Bearer {read secret}
```

The first page has no `since`: the run ID is new for every run, so all of its messages are read
from the start, whatever this machine's clock says. Each page answers 200 with, in arrival order
and every role together:

```json
{"runId":"1a2b3c4d","messages":[{"id":"1766318400000-0123456789abcdef","role":"seller","receivedAt":"2026-12-21T12:00:00.000Z","receivedAtMs":1766318400000,"headers":{"Dealoware-Message-Id":"…","Dealoware-Key-Id":"…","Dealoware-Signature":"…"},"contentType":"application/json; charset=utf-8","size":812,"bodyBase64":"<base64 of the exact body bytes>"}],"next":null}
```

The tool sorts the messages by `role` itself, and counts an engine resend (another item with the
same `Dealoware-Message-Id`) once, after checking that every copy holds the same bytes. A message
at an address that is none of the run's participants fails C13. A read without the secret, or with a wrong one, answers 404
`{"error":"not_found"}`. The task document's 2.3 gives what the tool relies on.

## What it writes

In the `--record` folder, `exit-run-{run ID}.json` and `exit-run-{run ID}.txt` (a short summary),
both rewritten after every change, so a run that stops early still leaves the IDs it made. A write
that fails (a full or locked folder) is tried a few times, then the console says so once and the
run goes on; the next change tries again:

- the run ID, start and end time (UTC), the tool's commit, the engine's version, the owner's OK;
- each check with its result and, on a failure, the step, route name, status code and a reason;
- each request's step, actor, route name, status code and time;
- the IDs the run made (the three subs, the listing, the strategy, the negotiations, the offers,
  the callback addresses' IDs);
- each message received: address role, `id`, `kind`, `eventId`, `type`, `by`, `negotiationId` or
  `listingId`, and time of arrival;
- the signed deal's text and the key ID that signed it (test data only);
- the clean-up's result and the outcome.

It never holds a key, a token, a challenge code, a receiver secret or the receiver's address; as a
second guard, every line written or printed passes a filter that replaces any of them with
`[withheld]`. The record goes to the private operations records. The tool refuses to write
inside any git work tree, that repository's included (junctions and symbolic links are followed),
so give `--record` a folder outside every work tree and copy the two files into the private
operations records after the run. A short verification note without IDs or host names goes to
`docs/verification/`.

## Test data

Every participant's display name is `TEST exit run {run ID} …`, every free-text field starts with
`TEST`, and every email is a reserved `example.com` address
(`{role}-{run ID}@example.com`, `{role}-login-{run ID}@example.com`). The listing is found by a
random word made once per run. At the end the run removes its callback addresses, deletes its
strategy, removes its listing if the run failed before completing it, and revokes its keys; the
owner then deletes the three participants and the listing in the admin console.

## Tests

| Test | Class |
|------|-------|
| T19-01 the whole run in process, on SQLite and on PostgreSQL | `ExitRunOfflineTests` |
| T19-02 each check fails on a wrong input and passes on the right one | `ExitRunCheckTests` |
| T19-03 the resend rules | `ExitRunRetryTests` |
| T19-04 the live guard | `ExitRunGuardTests` |
| T19-05 no secret in the record or the output | `ExitRunRecordTests` |

All are in `tests/Dealoware.Api.Tests` and run in CI.
