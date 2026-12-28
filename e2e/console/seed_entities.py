"""Puts made-up participants, artifacts, negotiations and offers into the run's
database, for the list and detail pages of the console browser tests.

Called by e2e/console/entities.ts with one JSON object on standard input:

    db      the run's SQLite file
    empty   optional: names of tables to leave empty after seeding
            (for the "No {type} yet." state), from Participants, Artifacts,
            Negotiations, Offers
    edit    optional, true: also the rows the edit-mode tests change
            (e2e/console/edit.spec.ts), listed under EDIT ROWS below
    reports optional, true: also the reports of the Reports page's tests
            (e2e/console/reports.spec.ts), listed under REPORT ROWS below
    holds   optional, true: also two listings on hold
            (e2e/console/field-checks.spec.ts), listed under HOLD ROWS below
    words   optional, true: also a listing on hold for listed words
            (e2e/console/held-listings.spec.ts), WORD HOLD below
    photos  optional, true: also three photos of a listing (the same file), PHOTOS below

Every run starts from the same rows: the four tables (and the subject
entities of artifacts, the listings' reservations and holds, and the reports)
are emptied, then filled. It prints one JSON object
with the ids the tests look for. Nothing here is real: names are invented,
addresses are on example.test.

Because it empties tables, it works on one kind of database only: the file
e2e.db of a browser-test run, in the temporary folder the runner made and
marked for it (e2e/signed-out/harness.sh). Given any other path it stops
before it opens anything.
"""
import json
import sqlite3
import sys
import uuid
from datetime import datetime, timedelta, timezone
from decimal import Decimal
from pathlib import Path

RUN_DATABASE = "e2e.db"
RUN_MARKER = ".dealoware-e2e-run"
RUN_MARKER_TEXT = "dealoware e2e run"

# Children first: the reservations hold keys of the listings, negotiations and offers (T13), a hold
# the key of its listing (T61). A report names what it is about by its identifier, with no key (T24).
TABLES = ("Reports", "ListingPhotos", "ListingHolds", "ListingReservations", "Offers", "Negotiations", "SubjectEntities", "Artifacts", "Participants")
MAY_BE_EMPTIED = {"Participants", "Artifacts", "Negotiations", "Offers"}

# Status numbers as the app stores them.
NEGOTIATION = {"Open": 0, "Closed": 1, "Expired": 2, "Paused": 3, "Agreed": 4}
LISTING_PAUSED = 1
LISTING_HELD = 2
LISTING_RESERVED = 3
OFFER = {"Open": 0, "Accepted": 1, "Declined": 2, "Superseded": 3, "Cancelled": 4}

NAMED_PEOPLE = [
    # display name, active
    ("Alex Rivera", True),
    ("Blair Chen", True),
    ("Casey Novak", False),
    ("Dana Okafor", True),
    ("Eli Moreau", True),
]
DELETED_PERSON = "Robin Hart"

NAMED_THINGS = [
    # name, owner, description
    ("Red bicycle", "Alex Rivera", "A red city bicycle.\nNew tyres, one owner."),
    ("Oak desk", "Blair Chen", "Solid oak, 140 by 70 cm."),
    ("Vintage camera", "Dana Okafor", "35 mm film camera with its case."),
    ("Garden tools", "Eli Moreau", "Spade, rake and shears."),
]
DELETED_THING = ("Broken lamp", "Alex Rivera", "Does not switch on.")

# T13: a single item agreed in one negotiation, so Reserved, with its holding reservation; and
# one other negotiation on it, Paused by that deal, its open offer kept frozen. A Paused
# negotiation is seeded only on a Reserved listing, as only an accept makes one.
RESERVED_THING = ("Pine bookcase", "Blair Chen", "Five shelves, 180 cm tall.")
DEAL_OFFERS = 2  # the agreed negotiation's accepted offer and the paused one's frozen offer

# EDIT ROWS, only with "edit": an artifact with two subject entities; an open negotiation with
# three open offers and an accepted one, one with no offers, one with a start and an end time,
# and one whose end time has passed though its status still says Open.
EDIT_THING = ("Bike parts", "Dana Okafor", [("Frame", "Steel frame, 54 cm."), ("Wheel", "Front wheel, 28 inch.")])

# REPORT ROWS, only with "reports" (T24), oldest first. Open: two about one listing, which has two open
# negotiations; one about a person; one about that listing's owner; one about another listing; one about a
# listing that is removed; and one about a person who is suspended. Then the decided ones, enough for two pages.
OPEN_REPORTS = [
    # key, what it is about ("listing" or "participant"), its name, reporter, the report's words, days ago
    ("bicycle", "listing", "Red bicycle", "Blair Chen", "The pictures are of another bicycle.\nThe same ones are on another site.", 5),
    ("bicycle-again", "listing", "Red bicycle", "Dana Okafor", "This is not the bicycle that was shown.", 4),
    ("eli", "participant", "Eli Moreau", "Blair Chen", "Asked to be paid before anything was agreed.", 3),
    ("alex", "participant", "Alex Rivera", "Dana Okafor", "Copies listings from another site.", 2),
    ("camera", "listing", "Vintage camera", "Eli Moreau", "The camera has no case.", 1),
    ("lamp", "listing", "Broken lamp", "Eli Moreau", "It is broken.", 0.5),
    ("casey", "participant", "Casey Novak", "Alex Rivera", "Never answers.", 0.25),
]
DECIDED_REPORTS = 60

# HOLD ROWS, only with "holds" (T61): a listing's status, and its open hold's kind of field and
# reason. The second is Paused by its owner, so its hold is not in its status.
HOLDS = [
    ("Garden tools", LISTING_HELD, "description", "not-listed"),
    ("Vintage camera", LISTING_PAUSED, "subject", "not-listed"),
]

# WORD HOLD, only with "words" (T23): this listing is Held, with these findings on its one hold and
# this many further words left out. The negotiations and offers about it stay as they are.
WORD_HOLD = "Red bicycle"
WORD_FINDINGS = [
    {"source": "prohibited-list", "field": "subject", "reason": "listed-word", "entryId": "5f0c1a52-6f8e-4a55-9a43-0d7a6b1c2e01", "word": "made up word"},
    {"source": "prohibited-list", "field": "description", "reason": "listed-word", "entryId": "5f0c1a52-6f8e-4a55-9a43-0d7a6b1c2e02", "word": "<b>second</b> word"},
    {"source": "field-check", "field": "location", "reason": "not-listed"},
]
WORDS_LEFT_OUT = 3

# PHOTOS, only with "photos" (T23): the rows of this many shown photos of this listing, a minute apart.
# The run has no photo store, so the engine has no picture of them: a test gives them itself.
PHOTOS_OF = "Red bicycle"
PHOTOS = 3

BULK = 200
OFFERS = 1234
BASE = datetime(2026, 11, 20, 15, 0, 0, tzinfo=timezone.utc)


def a_runs_own_database(path: object) -> Path:
    """The path, if it is the database of a browser-test run. Otherwise the script stops here."""
    database = Path(path) if isinstance(path, str) and path else None
    marked = False
    if database is not None and database.name == RUN_DATABASE and database.is_file():
        try:
            marked = (database.parent / RUN_MARKER).read_text(encoding="utf-8").strip() == RUN_MARKER_TEXT
        except OSError:
            marked = False
    if database is None or not marked:
        sys.exit(
            "seed_entities.py empties tables, so it only works on the database of a browser-test run "
            f"({RUN_DATABASE} in a folder the runner marked with {RUN_MARKER}). Start it with e2e/console/run.sh."
        )
    return database


def stamp(at: datetime | None) -> str | None:
    """As the app stores a time on SQLite: UTC, seven fractional digits, Z."""
    if at is None:
        return None
    return at.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%f") + "0Z"


def new_id() -> str:
    return str(uuid.uuid4()).upper()


def amount(value: Decimal) -> str:
    """As the app stores a decimal on SQLite: invariant, at least one decimal place."""
    text = format(value.normalize(), "f")
    return text if "." in text else text + ".0"


def main() -> None:
    request = json.load(sys.stdin)
    database = a_runs_own_database(request.get("db"))
    empty = set(request.get("empty") or [])
    edit = request.get("edit") is True
    reports = request.get("reports") is True
    holds = request.get("holds") is True
    words = request.get("words") is True
    photos = request.get("photos") is True
    if not empty <= MAY_BE_EMPTIED:
        sys.exit("empty may name Participants, Artifacts, Negotiations and Offers only")

    people = {}  # name -> (id, sub)
    things = {}  # name -> id
    out = {"participants": {}, "artifacts": {}, "negotiations": {}, "offers": {}}

    con = sqlite3.connect(database, timeout=15)
    try:
        with con:
            for table in TABLES:
                con.execute(f"DELETE FROM {table}")

            def person(name, active, created, updated=None, deleted=None, mail=False):
                pid = str(uuid.uuid4())
                sub = f"participant:{pid}"
                slug = name.lower().replace(" ", ".")
                con.execute(
                    """INSERT INTO Participants (Id, Sub, DisplayName, LoginEmail, ContactEmail, CreatedAt,
                         UpdatedAt, IsActive, DeletedAt, Version) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, 0)""",
                    (pid.upper(), sub, name,
                     f"{slug}@example.test" if mail else None,
                     f"{slug}.contact@example.test" if mail else None,
                     stamp(created), stamp(updated), 1 if active else 0, stamp(deleted)),
                )
                people[name] = (pid.upper(), sub)
                return sub

            def thing(name, owner_sub, description, created, updated=None, deleted=None):
                aid = new_id()
                con.execute(
                    """INSERT INTO Artifacts (Id, OwnerParticipantId, Intent, CreatedAt, UpdatedAt, DeletedAt,
                         Locations, Version) VALUES (?, ?, 'sell', ?, ?, ?, '[]', 0)""",
                    (aid, owner_sub, stamp(created), stamp(updated), stamp(deleted)),
                )
                con.execute(
                    """INSERT INTO SubjectEntities (Id, ArtifactId, Name, Description, Facts)
                       VALUES (?, ?, ?, ?, '[]')""",
                    (new_id(), aid, name, description),
                )
                things[name] = aid
                return aid

            def negotiation(artifact, a_sub, b_sub, status, created, updated=None, deleted=None, ends=None,
                            paused=None):
                nid = new_id()
                con.execute(
                    """INSERT INTO Negotiations (Id, ArtifactId, PartyAParticipantId, PartyBParticipantId,
                         PartyAIntent, PartyBIntent, Status, StartsAt, EndsAt, CreatedAt, UpdatedAt, DeletedAt,
                         PausedAt, Version) VALUES (?, ?, ?, ?, 'sell', 'buy', ?, NULL, ?, ?, ?, ?, ?, 0)""",
                    (nid, artifact, a_sub, b_sub, NEGOTIATION[status], stamp(ends), stamp(created),
                     stamp(updated), stamp(deleted), stamp(paused)),
                )
                return nid

            def offer(neg, from_sub, to_sub, status, value, currency, terms, created, updated=None, deleted=None):
                oid = new_id()
                con.execute(
                    """INSERT INTO Offers (Id, NegotiationId, FromParticipantId, ToParticipantId, Status, Amount,
                         Currency, Terms, CreatedAt, UpdatedAt, DeletedAt, Version)
                       VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0)""",
                    (oid, neg, from_sub, to_sub, OFFER[status], amount(value), currency, terms,
                     stamp(created), stamp(updated), stamp(deleted)),
                )
                return oid

            # Participants: five named ones (one suspended), one soft-deleted, and 200 more.
            for i, (name, active) in enumerate(NAMED_PEOPLE):
                person(name, active, BASE - timedelta(days=30 + i), updated=BASE - timedelta(hours=i), mail=True)
            person(DELETED_PERSON, True, BASE - timedelta(days=40), deleted=BASE - timedelta(days=2), mail=True)
            for i in range(1, BULK + 1):
                person(f"Seed participant {i:03d}", i % 10 != 0, BASE - timedelta(days=60, minutes=i))
            sub = {name: value[1] for name, value in people.items()}

            # Artifacts: four named ones, one soft-deleted, and 200 more.
            for i, (name, owner, description) in enumerate(NAMED_THINGS):
                thing(name, sub[owner], description, BASE - timedelta(days=20 + i), updated=BASE - timedelta(hours=2 + i))
            thing(DELETED_THING[0], sub[DELETED_THING[1]], DELETED_THING[2], BASE - timedelta(days=25),
                  deleted=BASE - timedelta(days=1))
            for i in range(1, BULK + 1):
                thing(f"Seed artifact {i:03d}", sub[f"Seed participant {i:03d}"], "Made up for the browser tests.",
                      BASE - timedelta(days=50, minutes=i))

            # Negotiations: named ones in every status, one in summer time and one in winter time, one soft-deleted.
            n = out["negotiations"]
            n["bicycle"] = negotiation(things["Red bicycle"], sub["Alex Rivera"], sub["Blair Chen"], "Open",
                                       BASE - timedelta(days=10), updated=BASE - timedelta(minutes=5))
            n["desk"] = negotiation(things["Oak desk"], sub["Blair Chen"], sub["Dana Okafor"], "Open",
                                    BASE - timedelta(days=9), updated=BASE - timedelta(minutes=10))
            n["camera"] = negotiation(things["Vintage camera"], sub["Dana Okafor"], sub["Eli Moreau"], "Closed",
                                      datetime(2026, 7, 1, 16, 30, tzinfo=timezone.utc))
            n["tools"] = negotiation(things["Garden tools"], sub["Eli Moreau"], sub["Alex Rivera"], "Expired",
                                     datetime(2026, 1, 15, 17, 30, tzinfo=timezone.utc),
                                     ends=datetime(2026, 2, 1, 17, 0, tzinfo=timezone.utc))
            n["second-bicycle"] = negotiation(things["Red bicycle"], sub["Alex Rivera"], sub["Casey Novak"], "Open",
                                              BASE - timedelta(days=8))
            n["deleted"] = negotiation(things["Oak desk"], sub["Blair Chen"], sub["Alex Rivera"], "Open",
                                       BASE - timedelta(days=7), deleted=BASE - timedelta(days=1))
            bulk_negotiations = []
            cycle = ["Open", "Closed", "Expired"]
            for i in range(1, 25):
                bulk_negotiations.append(negotiation(
                    things[f"Seed artifact {i:03d}"], sub[f"Seed participant {i:03d}"],
                    sub[f"Seed participant {i + 100:03d}"], cycle[i % 3], BASE - timedelta(days=12, minutes=i)))

            # Offers: 1,234 not deleted, in five statuses (none Withdrawn: nothing writes it yet), and one deleted;
            # and the two of T13's deal below.
            o = out["offers"]
            o["terms"] = offer(n["bicycle"], sub["Alex Rivera"], sub["Blair Chen"], "Open", Decimal("1250.5"), "USD",
                               "Pick-up in person.\nCash or bank transfer.", BASE - timedelta(days=5),
                               updated=BASE - timedelta(minutes=1))
            o["accepted"] = offer(n["desk"], sub["Dana Okafor"], sub["Blair Chen"], "Accepted", Decimal("300"), "EUR",
                                  None, BASE - timedelta(days=4), updated=BASE - timedelta(minutes=2))
            o["superseded"] = offer(n["bicycle"], sub["Blair Chen"], sub["Alex Rivera"], "Superseded", Decimal("1100"),
                                    "USD", None, BASE - timedelta(days=6), updated=BASE - timedelta(minutes=3))
            o["deleted"] = offer(n["bicycle"], sub["Alex Rivera"], sub["Blair Chen"], "Open", Decimal("999"), "USD", None,
                                 BASE - timedelta(days=6), deleted=BASE - timedelta(days=1))
            statuses = list(OFFER)
            targets = [n["bicycle"], n["desk"], n["second-bicycle"]] + bulk_negotiations
            parties = {
                n["bicycle"]: (sub["Alex Rivera"], sub["Blair Chen"]),
                n["desk"]: (sub["Blair Chen"], sub["Dana Okafor"]),
                n["second-bicycle"]: (sub["Alex Rivera"], sub["Casey Novak"]),
            }
            for i, neg in enumerate(bulk_negotiations, start=1):
                parties[neg] = (sub[f"Seed participant {i:03d}"], sub[f"Seed participant {i + 100:03d}"])
            for i in range(OFFERS - 3):
                neg = targets[i % len(targets)]
                a, b = parties[neg]
                from_sub, to_sub = (a, b) if i % 2 == 0 else (b, a)
                offer(neg, from_sub, to_sub, statuses[i % len(statuses)], Decimal(10) + Decimal(i) * Decimal("1.25"),
                      "USD" if i % 3 else "EUR", None, BASE - timedelta(days=3, minutes=i))

            # T13: the Reserved listing, its Agreed negotiation (the owner is party B) with the
            # accepted offer, its holding reservation, and one Paused negotiation with a frozen offer.
            name, owner, description = RESERVED_THING
            bookcase = thing(name, sub[owner], description, BASE - timedelta(days=14), updated=BASE - timedelta(hours=9))
            agreed_at = BASE - timedelta(hours=9)
            con.execute("UPDATE Artifacts SET Status = ?, Version = 1 WHERE Id = ?", (LISTING_RESERVED, bookcase))
            n["agreed"] = negotiation(bookcase, sub["Dana Okafor"], sub[owner], "Agreed", BASE - timedelta(days=13),
                                      updated=agreed_at)
            o["agreed"] = offer(n["agreed"], sub[owner], sub["Dana Okafor"], "Accepted", Decimal("75"), "USD", None,
                                BASE - timedelta(days=12), updated=agreed_at)
            con.execute(
                """INSERT INTO ListingReservations (Id, ArtifactId, NegotiationId, OfferId, Reason, ReservedAt, ReleasedAt)
                   VALUES (?, ?, ?, ?, 0, ?, NULL)""",
                (new_id(), bookcase, n["agreed"], o["agreed"], stamp(agreed_at)),
            )
            n["paused"] = negotiation(bookcase, sub["Eli Moreau"], sub[owner], "Paused", BASE - timedelta(days=12),
                                      updated=agreed_at, paused=agreed_at)
            o["frozen"] = offer(n["paused"], sub[owner], sub["Eli Moreau"], "Open", Decimal("70"), "USD", None,
                                BASE - timedelta(days=11))

            if edit:
                name, owner, parts = EDIT_THING
                aid = new_id()
                con.execute(
                    """INSERT INTO Artifacts (Id, OwnerParticipantId, Intent, CreatedAt, UpdatedAt, DeletedAt,
                         Locations, Version) VALUES (?, ?, 'sell', ?, NULL, NULL, '[]', 0)""",
                    (aid, sub[owner], stamp(BASE - timedelta(days=15))),
                )
                for part, description in parts:
                    con.execute(
                        """INSERT INTO SubjectEntities (Id, ArtifactId, Name, Description, Facts)
                           VALUES (?, ?, ?, ?, '[]')""",
                        (new_id(), aid, part, description),
                    )
                things[name] = aid
                n["expire-three"] = negotiation(things["Oak desk"], sub["Blair Chen"], sub["Eli Moreau"], "Open",
                                                BASE - timedelta(days=6))
                for i in range(3):
                    o[f"expire-open-{i + 1}"] = offer(n["expire-three"], sub["Blair Chen"], sub["Eli Moreau"], "Open",
                                                      Decimal(100 + i), "USD", None, BASE - timedelta(days=5, minutes=i))
                o["expire-accepted"] = offer(n["expire-three"], sub["Eli Moreau"], sub["Blair Chen"], "Accepted",
                                             Decimal("90"), "USD", None, BASE - timedelta(days=5, minutes=9))
                n["expire-none"] = negotiation(things["Garden tools"], sub["Eli Moreau"], sub["Dana Okafor"], "Open",
                                               BASE - timedelta(days=6))
                n["window"] = negotiation(things["Vintage camera"], sub["Dana Okafor"], sub["Alex Rivera"], "Open",
                                          BASE - timedelta(days=6), ends=datetime(2099, 1, 15, 17, 0, tzinfo=timezone.utc))
                con.execute("UPDATE Negotiations SET StartsAt = ? WHERE Id = ?",
                            (stamp(datetime(2099, 1, 1, 17, 0, tzinfo=timezone.utc)), n["window"]))
                n["lapsed"] = negotiation(things["Vintage camera"], sub["Dana Okafor"], sub["Blair Chen"], "Open",
                                          BASE - timedelta(days=6), ends=datetime(2026, 11, 1, 16, 0, tzinfo=timezone.utc))

            if reports:
                owners = {name: owner for name, owner, _ in (*NAMED_THINGS, DELETED_THING)}

                def report(kind, name, reporter_sub, reason, created, status="open", decided=None):
                    rid = new_id()
                    listing = kind == "listing"
                    con.execute(
                        """INSERT INTO Reports (Id, ReporterSub, SubjectKind, SubjectId, SubjectOwnerSub, Reason,
                             Status, CreatedAt, DecidedAt, Version) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)""",
                        (rid, reporter_sub, kind, things[name].lower() if listing else sub[name],
                         sub[owners.get(name) or name.replace("artifact", "participant")] if listing else None,
                         reason, status, stamp(created), stamp(decided), 0 if decided is None else 1),
                    )
                    return rid

                out["reports"] = {
                    key: report(kind, name, sub[reporter], reason, BASE - timedelta(days=days)).lower()
                    for key, kind, name, reporter, reason, days in OPEN_REPORTS
                }
                for i in range(1, DECIDED_REPORTS + 1):
                    created = BASE - timedelta(days=30, minutes=i)
                    report("listing", f"Seed artifact {i:03d}", sub[f"Seed participant {i + 100:03d}"], f"Seed report {i:03d}",
                           created, "dismissed", created + timedelta(days=1))

            if holds:
                for name, status, field, reason in HOLDS:
                    con.execute("UPDATE Artifacts SET Status = ?, Version = 1 WHERE Id = ?", (status, things[name]))
                    con.execute(
                        """INSERT INTO ListingHolds (Id, ArtifactId, Source, Field, Reason, HeldAt, UpdatedAt, EndedAt, EndedBy)
                           VALUES (?, ?, 'field-check', ?, ?, ?, ?, NULL, NULL)""",
                        (new_id(), things[name], field, reason, stamp(BASE - timedelta(hours=4)), stamp(BASE - timedelta(hours=4))),
                    )

            if words:
                con.execute("UPDATE Artifacts SET Status = ?, Version = Version + 1 WHERE Id = ?", (LISTING_HELD, things[WORD_HOLD]))
                con.execute(
                    """INSERT INTO ListingHolds (Id, ArtifactId, Source, Field, Reason, Findings, HeldAt, UpdatedAt, EndedAt, EndedBy)
                       VALUES (?, ?, ?, ?, ?, ?, ?, ?, NULL, NULL)""",
                    (new_id(), things[WORD_HOLD], WORD_FINDINGS[0]["source"], WORD_FINDINGS[0]["field"], WORD_FINDINGS[0]["reason"],
                     json.dumps({"entries": WORD_FINDINGS, "leftOut": WORDS_LEFT_OUT}),
                     stamp(BASE - timedelta(hours=3)), stamp(BASE - timedelta(hours=3))),
                )

            if photos:
                out["photos"] = []
                for i in range(PHOTOS):
                    pid, at = new_id(), stamp(BASE - timedelta(hours=5) + timedelta(minutes=i))
                    con.execute(
                        """INSERT INTO ListingPhotos (Id, ArtifactId, RequestedBySub, CreatedAt, ShownAt, Width, Height, UpdatedAt, Version)
                           VALUES (?, ?, ?, ?, ?, 1200, 600, ?, 1)""",
                        (pid, things[PHOTOS_OF], sub["Alex Rivera"], at, at, at),
                    )
                    out["photos"].append(pid.lower())

            if empty & {"Offers", "Negotiations", "Artifacts"}:
                con.execute("DELETE FROM ListingReservations")
            if "Artifacts" in empty:
                con.execute("DELETE FROM ListingHolds")
                con.execute("DELETE FROM ListingPhotos")
            for table in ("Offers", "Negotiations", "Artifacts", "Participants"):
                if table in empty:
                    if table == "Artifacts":
                        con.execute("DELETE FROM SubjectEntities")
                    con.execute(f"DELETE FROM {table}")
    finally:
        con.close()

    out["participants"] = {name: {"id": value[0].lower(), "sub": value[1]} for name, value in people.items()
                           if not name.startswith("Seed ")}
    out["artifacts"] = {name: value.lower() for name, value in things.items() if not name.startswith("Seed ")}
    out["negotiations"] = {key: value.lower() for key, value in out["negotiations"].items()}
    out["offers"] = {key: value.lower() for key, value in out["offers"].items()}
    out["counts"] = {"participants": len(NAMED_PEOPLE) + BULK, "offers": OFFERS + DEAL_OFFERS}
    json.dump(out, sys.stdout)


if __name__ == "__main__":
    main()
