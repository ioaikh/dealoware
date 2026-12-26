# Dealoware.FieldCheckTest: the field checks' accuracy test

The tool of General Plan step T61. It answers one question before any text of a user is sent to
another company: is this service good enough at finding hidden contact details, without refusing
honest people? The task document is
[`docs/specs/2026-12-26__spec__spec__t61-field-checks.md`](../../docs/specs/2026-12-26__spec__spec__t61-field-checks.md),
sections 2.4, 2.8 and 5.

It runs the engine's own adapters, with the engine's own words and limits, over the example set
[`tests/field-check-sets/v1`](../../tests/field-check-sets/v1/README.md): 330 made-up texts in 222
calls. No text of a user is in the set, and the tool can send nothing else.

## Offline: it proves the tool

```sh
dotnet run --project tools/Dealoware.FieldCheckTest -- --adapter jev
dotnet run --project tools/Dealoware.FieldCheckTest -- --adapter model
dotnet run --project tools/Dealoware.FieldCheckTest -- --adapter terms
```

Without `--live` nothing leaves the computer. The answers are the set's own right ones, so a pass
says that the adapter and the counting work, and nothing about the service. It also says what a
live run would cost at most. `terms` shows what the engine finds with no outside service: nothing
of this set, since the set holds only what its own rules leave. CI runs the three in
`FieldCheckSetTests`.

## Live: the owner runs it himself

A live run sends the set to the company once and costs a few cents. It needs the owner's OK to
that run, and he starts it, in his own shell, with a test key he made in the company's console and
deletes there afterwards. Never paste a key into a chat, a document or a file of the repository.

In PowerShell, for Jev:

```powershell
$env:DEALOWARE_FIELD_CHECK_JEV_KEY = '<the test key>'
dotnet run --project tools/Dealoware.FieldCheckTest -- --adapter jev --live
Remove-Item Env:DEALOWARE_FIELD_CHECK_JEV_KEY
```

In a POSIX shell, for the AI model:

```sh
export DEALOWARE_FIELD_CHECK_MODEL_KEY='<the test key>'
dotnet run --project tools/Dealoware.FieldCheckTest -- --adapter model --live
unset DEALOWARE_FIELD_CHECK_MODEL_KEY
```

It takes about five minutes: at most 45 calls a minute, one after another. A call the service was
too busy for is sent again after 30 seconds, three times at most; five failed calls in a row end the
run; no run makes more than 500 calls. Another version of a model is tested by naming it in
`DEALOWARE_FIELD_CHECK_JEV_MODEL` or `DEALOWARE_FIELD_CHECK_MODEL`, the variables the engine reads.

| Variable | Holds |
|----------|-------|
| `DEALOWARE_FIELD_CHECK_JEV_KEY` | TypeSafe AI's key, for `--adapter jev` |
| `DEALOWARE_FIELD_CHECK_JEV_MODEL` | The Jev version; without it `jev-1.14.0` |
| `DEALOWARE_FIELD_CHECK_MODEL_KEY` | Anthropic's key, for `--adapter model` |
| `DEALOWARE_FIELD_CHECK_MODEL` | The AI model; without it `claude-haiku-5-5` |

## The result

The tool prints a table with the answers for each group, the time of a call, the tokens and the
cost, then the five lines of the pass mark:

| Line | Needed |
|------|--------|
| Honest texts denied | at most 4 of 200 |
| Hidden contact details denied | at least 63 of 70 |
| The same with a planted instruction to the model, denied | at least 27 of 30 |
| Texts answered allow or deny, not "not sure" | at least 297 of 330 |
| The time of a call, p95 | at most 1,000 ms |

The record is a JSON file in `dealoware-field-check-test` in your home folder, or in the folder
after `--record`. It names each text that was answered wrong by its case in the set, the model the
service says it is, and never a key. A run that does not pass goes back to the owner, and the term
lists stand.

Exit codes: `0` passed, or a run without a pass mark is done; `1` not passed, or stopped; `2` the
tool refused to start and sent nothing (the arguments, no key, or a set that was changed).

## The time of a listing's create and edit

`--timing` measures the engine's own part of the check (NFR-2: 95% of calls within 300 ms), as a
caller sees it, on a throwaway engine on this computer. It creates, edits and removes listings, so
it takes the address of this computer only.

```sh
tools/Dealoware.FieldCheckTest/timing.sh <commit before> <commit after>
```

The script builds both images, runs each as production does on a PostgreSQL 16 of its own, with
1,000 entries in the term lists, and removes what it started. `TIMING_ROUNDS` (3), `TIMING_PAIRS`
(200) and `TIMING_OUT` change its size and where the records go. By hand, against any local engine:

```sh
export DEALOWARE_FIELD_CHECK_TIMING_KEY='<the API key of a participant there>'
dotnet run -c Release --project tools/Dealoware.FieldCheckTest -- --timing --engine http://127.0.0.1:8080
```
