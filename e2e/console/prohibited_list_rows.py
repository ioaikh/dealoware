"""Puts the prohibited list of the run's database back to its starting rows, behind the
page's back, for the Prohibited list page's browser tests (e2e/console/prohibited-list.spec.ts).

Called with one JSON object on standard input:

    db    the run's SQLite file

The first call of a run keeps the rows the app's own setup made in a file beside the
database; every call puts exactly those rows back. No other suite changes the list, so
the first call finds the setup of a new engine.

Nothing else is changed. It works on one kind of database only, as seed_owner.py does:
the file e2e.db of a browser-test run, in the folder the runner made and marked for it.
"""
import json
import sqlite3
import sys
from pathlib import Path

# The run-folder check is seed_owner.py's own. Imported without leaving a
# __pycache__ folder in e2e/sign-in.
sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "sign-in"))
from seed_owner import a_runs_own_database  # noqa: E402

TABLE = "ProhibitedEntries"
KEPT = "prohibited-list-start.json"


def main() -> None:
    request = json.load(sys.stdin)
    database = a_runs_own_database(request.get("db"))
    kept = database.parent / KEPT

    con = sqlite3.connect(database, timeout=15)
    try:
        # A word names its category, so the rows go out and in whatever their order.
        con.execute("PRAGMA foreign_keys = OFF")
        with con:
            if not kept.exists():
                rows = con.execute(f"SELECT * FROM {TABLE}")
                start = {"columns": [c[0] for c in rows.description], "rows": rows.fetchall()}
                kept.write_text(json.dumps(start), encoding="utf-8")
            start = json.loads(kept.read_text(encoding="utf-8"))
            columns = ", ".join(f'"{c}"' for c in start["columns"])
            marks = ", ".join("?" for _ in start["columns"])
            con.execute(f"DELETE FROM {TABLE}")
            con.executemany(f"INSERT INTO {TABLE} ({columns}) VALUES ({marks})", start["rows"])
    finally:
        con.close()


if __name__ == "__main__":
    main()
