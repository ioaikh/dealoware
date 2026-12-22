# AC-06 fixture reports

These files are real JSON reporter output of the pinned Playwright (the
version in `e2e/package.json`, 1.55.1 at the last capture), captured by
`e2e/admin/ci/capture-fixtures.js` from the throwaway specs in
`e2e/admin/ci/fixture-src/`. They are not hand-written.

`assert-executed.control.js` requires each report's `config.version` to equal
the pin. Admin UI CI recaptures them with the pinned version before it runs
the control; when the pin moves, recapture the checked-in copies too (on
Linux, from a checkout at `/workspace`, as these were).

| File | How it was captured | Guard |
|---|---|---|
| `all-skipped.json` | `test.skip`, `test.fixme`, and `test.skip(true, …)` | red (`executed=0`) |
| `zero-tests-empty-glob.json` | empty testDir / no matching files | red (`executed=0`) |
| `zero-tests-grep.json` | `--grep NO_MATCH_AC06_ZERO_TESTS` | red (`executed=0`) |
| `normal-passed.json` | one passing test | green (`executed=1`) |
| `mixed-skip.json` | one pass + one skip | green (`executed=1`) |
| `failed.json` | deliberate failing throwaway spec | green for the guard (`failed>=1`); Playwright itself exits non-zero |

Regenerate:

```bash
cd e2e
node admin/ci/capture-fixtures.js
```

The capture script and `assert-executed.js` print only counts. They never
print env or URL values.
