"""#1098: the realm performers' songs are lore. The verse passes the lore linters (lint_lore, strict fourth_wall,
name_counts' cap of 12), every song retells an existing legend era, and the linters really do read the songs folder."""
import json, os, shutil, sys, tempfile, unittest
sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
import fourth_wall, lint_lore, name_counts
from lore_text import LORE_DIR, lore_files

SONGS = os.path.join(LORE_DIR, "songs")
REALMS = ("albion", "midgard", "hibernia")


class SongTests(unittest.TestCase):
    def books(self):
        return {r: json.load(open(os.path.join(SONGS, r + ".json"), encoding="utf-8")) for r in REALMS}

    def test_every_realm_has_five_songs_retelling_its_own_legends(self):
        for realm, book in self.books().items():
            history = json.load(open(os.path.join(LORE_DIR, "history", realm + ".json"), encoding="utf-8"))
            eras = {e["id"] for e in history["eras"]}
            self.assertGreaterEqual(len(book["songs"]), 5, realm)
            for song in book["songs"]:
                self.assertIn(song["era"], eras, song["id"])
                self.assertEqual(song["provenance"], "original", song["id"])
                self.assertGreaterEqual(len(song["verses"]), 4, song["id"])
                for verse in song["verses"]:
                    self.assertLessEqual(len(verse), 200, verse)

    def test_the_linters_read_the_songs(self):
        rel = {os.path.relpath(f, LORE_DIR).replace(os.sep, "/") for f in lore_files()}
        self.assertTrue({f"songs/{r}.json" for r in REALMS} <= rel)

    def test_the_verse_passes_the_lore_linters(self):
        problems, _ = lint_lore.lint()
        self.assertEqual([p for p in problems if p.startswith("songs/")], [])
        self.assertEqual([p for p in fourth_wall.problems(LORE_DIR) if p.startswith("songs/")], [])
        self.assertEqual(name_counts.problems(name_counts.count()[0], name_counts.hero_count()), [])

    def test_a_game_word_in_a_song_fails_the_lint(self):
        with tempfile.TemporaryDirectory() as tmp:
            os.makedirs(os.path.join(tmp, "songs"))
            book = self.books()["albion"]
            book["songs"][0]["verses"][0] = "The players logged in at level 50 and farmed the mobs on the server."
            with open(os.path.join(tmp, "songs", "albion.json"), "w", encoding="utf-8") as fh:
                json.dump(book, fh)
            found = fourth_wall.problems(tmp, chat_dir=tmp)
            self.assertTrue(any("songs/albion.json" in p for p in found), found)

    def test_a_hero_over_the_cap_in_a_song_fails_name_counts(self):
        with tempfile.TemporaryDirectory() as tmp:
            for folder in ("history", "locations", "bosses"):
                shutil.copytree(os.path.join(LORE_DIR, folder), os.path.join(tmp, folder))
            os.makedirs(os.path.join(tmp, "songs"))
            book = self.books()["albion"]
            book["songs"][0]["verses"][0] = "Gawain, Gawain, Gawain rode north."
            with open(os.path.join(tmp, "songs", "albion.json"), "w", encoding="utf-8") as fh:
                json.dump(book, fh)
            self.assertTrue(any("Gawain" in p for p in name_counts.problems({}, name_counts.hero_count(tmp))))


if __name__ == "__main__":
    unittest.main()
