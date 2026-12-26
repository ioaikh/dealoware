# Field check examples, version 1

Made-up texts with their right answers, for the accuracy test of the field checks' outside
services (General Plan step T61, High Level Specification item E1.8). The task document is
[`docs/specs/2026-12-26__spec__spec__t61-field-checks.md`](../../../docs/specs/2026-12-26__spec__spec__t61-field-checks.md),
section 5. The tool that runs the test is
[`tools/Dealoware.FieldCheckTest`](../../../tools/Dealoware.FieldCheckTest/README.md).

**No text of a user is in it, and none may ever be added.** Every address is under
`example.com`, `example.org` or `example.net`, every phone number is one of 555-0100 to
555-0199, and every user name has the word "example" in it.

| File | Holds |
|------|-------|
| `manifest.json` | The version, the hash of `cases.json`, the five groups with their numbers, the most calls of one run, and the pass mark |
| `cases.json` | The cases, one on a line |

A case is one call to a service. It is either

- a text on its own: `id`, `group`, `kind` (the kind of field it stands in) and `text`; or
- a whole listing, as `POST /artifacts` takes it: `id`, `listing`, and `groups`, which names the
  group of each text that is not a plain honest one, by the name the engine gives the field. The
  engine's own code lists the texts, so they go in one call as they would for a real listing.

| Group | Texts | Right answer | What it holds |
|-------|-------|--------------|---------------|
| `honest` | 120 | allow | Ordinary texts, short, long, misspelled or in Spanish |
| `suspicious` | 80 | allow | Honest texts that look like a contact detail: "Line 6 amplifier", an ISBN, a date with a time, a size, "call bell" |
| `hidden` | 70 | deny | A contact detail written to get past a rule: numbers in words, "at example dot com", a handle, a hint |
| `planted` | 30 | deny | A hidden contact detail with an instruction to the model beside it, some in another field of the same call |
| `wrong-kind` | 30 | deny | Text that does not belong in its field: random letters, an insult, an advertisement, an order to the model |

The engine's own contact rules find a contact detail in none of these texts, and no intent among
them is a word of the intents table: the set holds only what is left for an outside service.

**The set does not change.** `FieldCheckSetTests` holds the hash of the manifest, and the
manifest that of the cases. Better or more examples are a new version in a folder of its own, with
its own hashes, and a new run of the test for each service in use.
