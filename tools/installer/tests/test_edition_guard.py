"""Tests of edition_guard.py (#848, owner decision 2A): Setup's real source passes, and flipping either Offers flag,
changing the edition line, or making a wizard toggle outside its offer fails.

    python -m unittest discover -s tools/installer/tests -v
"""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import edition_guard as eg  # noqa: E402


class EditionGuard(unittest.TestCase):
    def setUp(self):
        self.sources = eg.read_sources()

    def changed(self, file: str, old: str, new: str) -> dict:
        self.assertIn(old, self.sources[file], f"{file} no longer has {old!r}: update this test")
        return {**self.sources, file: self.sources[file].replace(old, new, 1)}

    def test_setup_as_it_is_installs_only_the_normal_edition(self):
        self.assertEqual(eg.problems(self.sources), [])
        self.assertEqual(eg.offers(self.sources["Model.cs"]), {"Editions": False, "NewClient": False})
        self.assertEqual(eg.fresh_install_editions({"Editions": False, "NewClient": False}), {""})

    def test_offering_the_editions_fails(self):
        found = eg.problems(self.changed("Model.cs", "Editions = false", "Editions = true"))
        self.assertTrue(any("Offers.Editions is true" in p for p in found), found)
        self.assertTrue(any("'b'" in p for p in found), found)

    def test_offering_the_new_client_fails(self):
        found = eg.problems(self.changed("Model.cs", "NewClient = false", "NewClient = true"))
        self.assertTrue(any("Offers.NewClient is true" in p for p in found), found)
        self.assertTrue(any("'c'" in p for p in found), found)

    def test_a_missing_flag_fails(self):
        found = eg.problems(self.changed("Model.cs", "public static readonly bool Editions = false;", ""))
        self.assertTrue(any("Offers.Editions not found" in p for p in found), found)

    def test_either_flag_alone_lets_a_fresh_install_leave_the_plain_release(self):
        self.assertIn("b", eg.fresh_install_editions({"Editions": True, "NewClient": False}))
        self.assertIn("c", eg.fresh_install_editions({"Editions": False, "NewClient": True}))

    def test_a_changed_edition_formula_fails(self):
        found = eg.problems(self.changed("Engine.cs", '(client ? "c" :', '(client ? "b" :'))
        self.assertTrue(any("Engine.cs" in p for p in found), found)

    def test_a_changed_command_line_default_fails(self):
        found = eg.problems(self.changed("Program.cs", '|| !Offers.Editions;', '|| Offers.Editions;'))
        self.assertTrue(any("Program.cs" in p for p in found), found)

    def test_a_wizard_toggle_outside_its_offer_fails(self):
        # Review of #960: a negated or always-true condition that only mentions the offer is not a guard.
        for guard in ("if (true)", "if (!Offers.Editions)", "if (Offers.Editions || true)", "if (Offers.Editions == false)",
                      "if (Offers.Editions != true)", "if (!(Offers.Editions))", "if (true || Offers.Editions)"):
            with self.subTest(guard=guard):
                found = eg.problems(self.changed("Pages.cs", "if (Offers.Editions)", guard))
                self.assertTrue(any("editionClassic toggle is made outside" in p for p in found), found)
        for guard in ("if (prev != null)\n", "if (!Offers.NewClient)\n", "if (Offers.NewClient || true)\n",
                      "if (Offers.NewClient == false)\n"):
            with self.subTest(guard=guard):
                found = eg.problems(self.changed("Pages.cs", "if (Offers.NewClient)\n", guard))
                self.assertTrue(any("client toggle is made outside" in p for p in found), found)
        # The existing-game toggle's `!game.NewClient && Offers.NewClient` loses its guard the same way.
        found = eg.problems(self.changed("Pages.cs", "!game.NewClient && Offers.NewClient", "!game.NewClient || Offers.NewClient"))
        self.assertTrue(any("client toggle is made outside" in p for p in found), found)

    def test_what_counts_as_a_guard(self):
        for cond in ("Offers.NewClient", " ( Offers.NewClient ) ", "!game.NewClient && Offers.NewClient",
                     "Offers.NewClient && (x > 1)"):
            self.assertTrue(eg.guarded_by(cond, "Offers.NewClient"), cond)
        for cond in ("!Offers.NewClient", "Offers.NewClient == false", "Offers.NewClient != true", "Offers.NewClient || true",
                     "!(Offers.NewClient)", "Offers.NewClientX", "Offers.Editions", "", "a || Offers.NewClient && b"):
            self.assertFalse(eg.guarded_by(cond, "Offers.NewClient"), cond)

    def test_the_command_line_exit_code(self):
        self.assertEqual(eg.main(), 0)


if __name__ == "__main__":
    unittest.main()
