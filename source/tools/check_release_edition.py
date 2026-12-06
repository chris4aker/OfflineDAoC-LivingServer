"""The release world's edition check (#848, owner decision 2A): a world that ships is the normal edition.

    python check_release_edition.py --world <opendaoc.sqlite3.db>
    python check_release_edition.py --game <playable folder>

Fails (exit 1, one line per problem) unless the world has
- exactly one ServerProperty row `enable_sluaghbinder`, with Value 'False' (the server's own default for the switch stays
  True, so a world without the row would offer the custom class to new players; decision 2A keeps that default);
- no Sluaghbinder trainer or wisp spawn (build_release_037.SLUAGH_MOBS, or a Mob row whose ClassType is the trainer);
- no character of the custom class (DOLCharacters.Class 63), and no gamebot of it (offline_world_bots.ClassId 63).

The world is opened read-only. build_release_037.py runs it on the 0.37 world it builds, and
tools/installer/test-installer.ps1 (the classoff scenario of candidate-install.yml) on the world a new install from
Setup gets.
"""
from __future__ import annotations

import argparse
import sqlite3
import sys
from pathlib import Path

SWITCH_KEY = "enable_sluaghbinder"
CUSTOM_CLASS = 63   # the Sluaghbinder (its novice is stored as 16 and the client slot is 62; neither is the class itself)
# The two spawns build_release_037.no_custom_class_database removes (kept equal to its SLUAGH_MOBS; a test pins it).
SLUAGH_MOBS = ("sluaghbinder_trainer_tir_na_nog", "sluaghbinder_bound_wisp_tir_na_nog")
TRAINER_CLASS = "DOL.GS.Trainer.SluaghbinderTrainer"
WORLD = Path("runtime/data/opendaoc.sqlite3.db")


def _tables(con: sqlite3.Connection) -> set[str]:
    return {name.lower() for (name,) in con.execute("SELECT name FROM sqlite_master WHERE type='table'")}


def problems(con: sqlite3.Connection) -> list[str]:
    """Every way the world differs from the normal edition; empty when it is a release world."""
    found: list[str] = []
    tables = _tables(con)
    if "serverproperty" not in tables:
        return ["no ServerProperty table: not a world database"]
    rows = con.execute("SELECT `Key`, Value FROM ServerProperty WHERE lower(`Key`)=?", (SWITCH_KEY,)).fetchall()
    if not rows:
        found.append(f"ServerProperty {SWITCH_KEY}: no row (the server would use its built-in default, True, and offer "
                     "the custom class)")
    elif len(rows) > 1:
        found.append(f"ServerProperty {SWITCH_KEY}: {len(rows)} rows, expected exactly one")
    if rows and any(value != "False" for _, value in rows):
        found.append(f"ServerProperty {SWITCH_KEY}: Value {[value for _, value in rows]}, expected 'False'")
    if "mob" in tables:
        marks = ",".join("?" * len(SLUAGH_MOBS))
        columns = {row[1].lower() for row in con.execute("PRAGMA table_info(Mob)")}
        where = f"Mob_ID IN ({marks})" + (" OR ClassType=?" if "classtype" in columns else "")
        args = list(SLUAGH_MOBS) + ([TRAINER_CLASS] if "classtype" in columns else [])
        spawns = [mob for (mob,) in con.execute(f"SELECT Mob_ID FROM Mob WHERE {where} ORDER BY Mob_ID", args)]
        if spawns:
            found.append(f"Sluaghbinder trainer or wisp spawns in Mob: {spawns}")
    if "dolcharacters" in tables:
        chars = con.execute("SELECT COUNT(*) FROM DOLCharacters WHERE Class=?", (CUSTOM_CLASS,)).fetchone()[0]
        if chars:
            found.append(f"{chars} character row(s) of class {CUSTOM_CLASS} (Sluaghbinder) in DOLCharacters")
    if "offline_world_bots" in tables:
        bots = con.execute("SELECT COUNT(*) FROM offline_world_bots WHERE ClassId=?", (CUSTOM_CLASS,)).fetchone()[0]
        if bots:
            found.append(f"{bots} gamebot row(s) of class {CUSTOM_CLASS} (Sluaghbinder) in offline_world_bots")
    return found


def check_world(database: Path) -> list[str]:
    if not database.is_file():
        return [f"{database}: no world database"]
    con = sqlite3.connect(database.resolve().as_uri() + "?mode=ro", uri=True)
    try:
        return problems(con)
    finally:
        con.close()


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    where = ap.add_mutually_exclusive_group(required=True)
    where.add_argument("--world", type=Path, help="the world database")
    where.add_argument("--game", type=Path, help="a playable folder (its runtime/data/opendaoc.sqlite3.db)")
    args = ap.parse_args(argv)
    database = args.world if args.world else args.game / WORLD
    found = check_world(database)
    for problem in found:
        print(f"EDITION CHECK FAILED: {problem}")
    if not found:
        print(f"EDITION CHECK OK: {SWITCH_KEY}=False (one row), no Sluaghbinder spawns, no class-63 characters or gamebots")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main())
