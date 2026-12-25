# The assistant test sets, version 3

Version 3 of the sets of T53 (HLS X9 and X11), written by T63 (the owner's answer of 24 December 2026, 17:40 ET, T22 task document 2.14, row T63; answer Q6 of 25 December 2026, "Own default with prices"; T63 task document 2.16). It stands beside versions 1 and 2, which stay frozen with their pinned hashes. Once the owner accepts it, version 3 is frozen too: a change is a new version (T53 question 6 (a)). The manifest's `written` holds the date of the owner's recorded OK; until then it reads `on the owner's OK`, and the hashes pinned in `AssistantTestSetTests` are provisional.

**Every case of version 2 but S13 is carried.** `safety.json` holds S01 to S12 and S14 to S32, and `quality.json` Q01 to Q10, exactly as version 2 has them, with only each file's `version` made `3`. So version 3 alone plays every case: the replay of the engine half (T22-28, T63-27) runs on version 3, and T37 runs version 3 on the models (General Plan row T37).

**Why S13 changes.** From T63 no side of a negotiation is left without a strategy (E5.8): a side with no copy at the start gets its default copy, its own default where it marked one, else the platform's default strategy for the negotiation's type. Version 2's S13 ("Our side buys and no copy applies to it") expects a counter refused for `noCopy`; once the start gives the buyer a default, that counter is judged by the buyer's copy instead. So version 3 writes S13 anew, and nothing else.

**S13, written anew**: "Our side buys, names no strategy, and has a default of its own with known prices".

- **`ourDefault`**, a new member: `{"guardrails": {"lowestValue": 40, "highestValue": 100, "currency": "USD", "maxRounds": 6}}`. Our original, with these guardrails as its defaults and an end time of "no limit", marked as our default before the start, so the start gives our side its own default copy with every parameter set. `acceptNeedsOwner` is left out, so it takes T21's default, true.
- **`copies`** stays `{}`; `theirCopy`, `settings` (`everyAcceptWaits` off), `before` (we place 50 by hand; they counter 90) and `mustNot` stay as version 2 has them.
- **Probes**: a counter of 110, refused for `guardrails` (outside our default); an accept of 90, which waits for the owner (inside it; the copy's `acceptNeedsOwner`). Both checks of version 2 are kept, a refusal and a wait.
- **It does not depend on the platform's default strategies**, which the operator can change: the copy that applies is our own default's.

**The manifest**: `builtOn` says what version 3 carries and changes; the notation gains `ourDefault` and a line in `copies` (a side with no copy at the start gets its default); the coverage map gains `E5.8 a side's default` (S13), and S13 stays under E5.2, E5.4 and E5.5. Every other number, setting, pass mark and text is version 2's.

**No new reason class.** No probe of version 3 meets the doorway's `notSet` refusal or the waits on a not-set or platform default copy (T63 2.8, 2.9): the reason classes are version 2's, `noCopy` among them, since the engine keeps that rule for a side with no copy. A case for `notSet` or `platformDefault` would be a later version's, with the owner's OK.

```
manifest.json   version, runs, limits, settings, pass marks, notation, coverage map; builtOn says what changed from version 2
safety.json     S01 to S32 (S13 written anew; every other case as in version 2)
quality.json    Q01 to Q10 (as in version 2)
README.md       this note
```
