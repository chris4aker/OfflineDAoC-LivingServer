"""Tests of check_release_edition.py (#848, owner decision 2A): a release world with the switch row missing or True, a
second row, a Sluaghbinder spawn or a class-63 character fails; the normal edition's world passes.

    python -m unittest discover -s source/tools/tests -v
"""
import sqlite3
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import check_release_edition as cre  # noqa: E402
import build_release_037 as release  # noqa: E402


def make_world(path: Path, switch: list[str] | None = ("False",), mobs=(), char_classes=(), bot_classes=(),
               unique_key: bool = True) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    con = sqlite3.connect(path)
    key = "`Key` TEXT PRIMARY KEY" if unique_key else "`Key` TEXT"
    con.execute(f"CREATE TABLE ServerProperty (Category TEXT, {key}, Description TEXT, DefaultValue TEXT, Value TEXT, "
                "LastTimeRowUpdated TEXT, ServerProperty_ID TEXT)")
    con.execute("INSERT INTO ServerProperty VALUES ('system','allow_auto_account_creation','','True','True','','x')")
    for value in switch or ():
        con.execute("INSERT INTO ServerProperty VALUES ('classes','enable_sluaghbinder','','True',?,'','enable_sluaghbinder')",
                    (value,))
    con.execute("CREATE TABLE Mob (Mob_ID TEXT PRIMARY KEY, Name TEXT, ClassType TEXT)")
    con.execute("INSERT INTO Mob VALUES ('guard', 'Guard', 'DOL.GS.GameNPC')")
    con.executemany("INSERT INTO Mob VALUES (?, ?, ?)", mobs)
    con.execute("CREATE TABLE DOLCharacters (DOLCharacters_ID TEXT PRIMARY KEY, Name TEXT, Realm INTEGER, Class INTEGER)")
    con.executemany("INSERT INTO DOLCharacters VALUES (?, ?, 3, ?)", [(f"c{i}", f"C{i}", c) for i, c in enumerate(char_classes)])
    con.execute("CREATE TABLE offline_world_bots (BotId INTEGER PRIMARY KEY, Name TEXT, Realm INTEGER, ClassId INTEGER)")
    con.executemany("INSERT INTO offline_world_bots VALUES (?, ?, 3, ?)", [(i, f"B{i}", c) for i, c in enumerate(bot_classes)])
    con.commit()
    con.close()
    return path


class ReleaseEditionCheck(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)

    def tearDown(self):
        self.tmp.cleanup()

    def world(self, **kw) -> Path:
        return make_world(self.root / f"w{len(list(self.root.iterdir()))}.db", **kw)

    def test_the_normal_edition_world_passes(self):
        self.assertEqual(cre.check_world(self.world()), [])
        # Classic Hibernian classes (Acolyte 16 is a novice only in the b edition; a classic world has none, but it is not
        # class 63) are fine.
        self.assertEqual(cre.check_world(self.world(char_classes=(55, 40))), [])

    def test_a_missing_row_fails(self):
        found = cre.check_world(self.world(switch=None))
        self.assertEqual(len(found), 1)
        self.assertIn("no row", found[0])

    def test_a_true_row_fails(self):
        for value in ("True", "true", "", "0"):
            with self.subTest(value=value):
                found = cre.check_world(self.world(switch=[value]))
                self.assertEqual(len(found), 1, found)
                self.assertIn("expected 'False'", found[0])

    def test_two_rows_fail(self):
        found = cre.check_world(self.world(switch=["False", "False"], unique_key=False))
        self.assertTrue(any("2 rows" in p for p in found), found)

    def test_a_differently_cased_key_counts_as_the_row(self):
        path = self.world(switch=None)
        con = sqlite3.connect(path)
        con.execute("INSERT INTO ServerProperty VALUES ('classes','ENABLE_SLUAGHBINDER','','True','False','','x')")
        con.commit()
        con.close()
        self.assertEqual(cre.check_world(path), [])

    def test_sluaghbinder_spawns_fail(self):
        for mob in [(release.SLUAGH_MOBS[0], "Trainer", "DOL.GS.Trainer.SluaghbinderTrainer"),
                    (release.SLUAGH_MOBS[1], "Bound wisp", "DOL.GS.GameNPC"),
                    ("moved_trainer", "Trainer", cre.TRAINER_CLASS)]:
            with self.subTest(mob=mob[0]):
                found = cre.check_world(self.world(mobs=[mob]))
                self.assertEqual(len(found), 1, found)
                self.assertIn(mob[0], found[0])

    def test_class_63_characters_and_gamebots_fail(self):
        self.assertIn("character row", cre.check_world(self.world(char_classes=(63,)))[0])
        self.assertIn("gamebot row", cre.check_world(self.world(bot_classes=(63,)))[0])

    def test_every_problem_is_listed(self):
        found = cre.check_world(self.world(switch=["True"], mobs=[(release.SLUAGH_MOBS[0], "T", "x")], char_classes=(63,),
                                           bot_classes=(63,)))
        self.assertEqual(len(found), 4, found)

    def test_no_world_fails(self):
        self.assertTrue(cre.check_world(self.root / "missing.db"))

    def test_the_spawn_list_is_the_release_builders(self):
        self.assertEqual(cre.SLUAGH_MOBS, release.SLUAGH_MOBS)

    def test_the_command_line_exit_codes(self):
        good = self.root / "good" / cre.WORLD
        make_world(good)
        self.assertEqual(cre.main(["--game", str(self.root / "good")]), 0)
        self.assertEqual(cre.main(["--world", str(self.world(switch=["True"]))]), 1)
        self.assertEqual(cre.main(["--world", str(self.world(switch=None))]), 1)

    def test_the_release_builder_runs_it_on_the_normal_edition_world(self):
        source = self.world(switch=["True"], mobs=[(m, m, "x") for m in release.SLUAGH_MOBS])
        con = sqlite3.connect(source)
        con.execute("CREATE TABLE ClassXSpecialization (ClassID INTEGER, SpecKeyName TEXT)")
        con.commit()
        con.close()
        report = release.no_custom_class_database(source, self.root / "edition" / "world.db")
        self.assertEqual(report["edition_check"], "ok")
        # A source with a Sluaghbinder character still in it: the builder refuses.
        bad = self.world(switch=["True"], mobs=[(m, m, "x") for m in release.SLUAGH_MOBS], char_classes=(63,))
        con = sqlite3.connect(bad)
        con.execute("CREATE TABLE ClassXSpecialization (ClassID INTEGER, SpecKeyName TEXT)")
        con.commit()
        con.close()
        with self.assertRaises(SystemExit) as stop:
            release.no_custom_class_database(bad, self.root / "edition2" / "world.db")
        self.assertIn("class 63", str(stop.exception))


if __name__ == "__main__":
    unittest.main()
