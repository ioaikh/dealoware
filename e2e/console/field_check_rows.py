"""Sets the field check rows of the run's database, behind the page's back, for the
Field checks page's browser tests (e2e/console/field-checks.spec.ts).

Called with one JSON object on standard input:

    db         the run's SQLite file
    proposals  optional, a list of {"kind", "list", "term"}: words the AI model
               proposed, waiting in the queue; each in its matching form (small
               letters, digits and single spaces)

The chains, the entries of the word lists and the proposed words are emptied first,
so a call without proposals leaves the setup of a new engine. The tests cannot make a
proposed word themselves: only an outside service proposes one, and none runs here.

Nothing else is changed. It works on one kind of database only, as seed_owner.py does:
the file e2e.db of a browser-test run, in the folder the runner made and marked for it.
"""
import hashlib
import json
import sqlite3
import sys
import uuid
from datetime import datetime, timezone
from pathlib import Path

# The run-folder check is seed_owner.py's own. Imported without leaving a
# __pycache__ folder in e2e/sign-in.
sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "sign-in"))
from seed_owner import a_runs_own_database  # noqa: E402

TABLES = ("FieldTermProposals", "FieldCheckTerms", "FieldCheckChains")


def main() -> None:
    request = json.load(sys.stdin)
    database = a_runs_own_database(request.get("db"))
    now = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%f") + "0Z"

    con = sqlite3.connect(database, timeout=15)
    try:
        with con:
            for table in TABLES:
                con.execute(f"DELETE FROM {table}")
            for proposal in request.get("proposals") or []:
                term = str(proposal["term"])
                con.execute(
                    """INSERT INTO FieldTermProposals (Id, Kind, List, Term, TermHash, Adapter, State, CreatedAt,
                         DecidedAt, Version) VALUES (?, ?, ?, ?, ?, 'model', 'pending', ?, NULL, 0)""",
                    (str(uuid.uuid4()).upper(), str(proposal["kind"]), str(proposal["list"]), term,
                     hashlib.sha256(term.encode("utf-8")).hexdigest(), now),
                )
    finally:
        con.close()


if __name__ == "__main__":
    main()
