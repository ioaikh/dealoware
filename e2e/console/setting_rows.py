"""Takes an engine setting's row away, or puts it back, behind the page's back,
for the engine settings page's browser tests (e2e/console/engine-settings.spec.ts).

Called with one JSON object on standard input:

    db      the run's SQLite file
    take    optional, a setting's key: its row is deleted, and written to
            standard output as JSON (Id, Key, Value, Version, UpdatedAt)
    put     optional, a row as "take" wrote it: inserted again as it was

Nothing else is changed. It works on one kind of database only, as
seed_owner.py does: the file e2e.db of a browser-test run, in the folder the
runner made and marked for it.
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


def main() -> None:
    request = json.load(sys.stdin)
    database = a_runs_own_database(request.get("db"))

    con = sqlite3.connect(database, timeout=15)
    try:
        with con:
            key = request.get("take")
            if key is not None:
                row = con.execute(
                    "SELECT Id, Key, Value, Version, UpdatedAt FROM EngineSettings WHERE Key = ?", (str(key),)
                ).fetchone()
                if row is None:
                    sys.exit("no such setting")
                con.execute("DELETE FROM EngineSettings WHERE Key = ?", (str(key),))
                print(json.dumps({"Id": row[0], "Key": row[1], "Value": row[2], "Version": row[3], "UpdatedAt": row[4]}))
            put = request.get("put")
            if put is not None:
                con.execute(
                    "INSERT INTO EngineSettings (Id, Key, Value, Version, UpdatedAt) VALUES (?, ?, ?, ?, ?)",
                    (str(put["Id"]), str(put["Key"]), str(put["Value"]), int(put["Version"]), put.get("UpdatedAt")),
                )
    finally:
        con.close()


if __name__ == "__main__":
    main()
