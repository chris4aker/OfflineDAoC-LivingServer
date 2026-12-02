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

    def test_a_ternary_a_null_coalescing_or_a_comment_is_not_a_guard(self):
        # #960 re-review: six conditions the earlier check took as guarded.
        cases = [
            ("if (Offers.Editions)", "if (Offers.Editions && true ? true : true)", "editionClassic"),
            ("if (Offers.Editions)", "if (true ? true : false && Offers.Editions)", "editionClassic"),
            ("if (Offers.Editions)", "if (prev?.Classic ?? true && Offers.Editions)", "editionClassic"),
            ("if (Offers.Editions)", "if (true) // && Offers.Editions)", "editionClassic"),
            ("if (Offers.Editions)", "if (true /* && Offers.Editions && */)", "editionClassic"),
            ("if (Offers.NewClient)\n", "if (Offers.NewClient && true ? true : true)\n", "client"),
            ("if (Offers.NewClient)\n", "if (true ? true : false && Offers.NewClient)\n", "client"),
            ("if (Offers.NewClient)\n", "if (prev?.NewClient ?? true && Offers.NewClient)\n", "client"),
            ("if (Offers.NewClient)\n", "if (true) // && Offers.NewClient)\n", "client"),
            ("if (Offers.NewClient)\n", "if (true /* && Offers.NewClient && */)\n", "client"),
            ("if (!game.NewClient && Offers.NewClient)", "if (!game.NewClient && Offers.NewClient && true ? true : true)", "client"),
            ("if (!game.NewClient && Offers.NewClient)", "if (true ? true : !game.NewClient && Offers.NewClient)", "client"),
            ("if (!game.NewClient && Offers.NewClient)", "if (game.NewClient ?? true && Offers.NewClient)", "client"),
            ("if (!game.NewClient && Offers.NewClient)", "if (!game.NewClient) // && Offers.NewClient)", "client"),
            ("if (!game.NewClient && Offers.NewClient)", "if (!game.NewClient /* && Offers.NewClient */)", "client"),
        ]
        for old, guard, toggle in cases:
            with self.subTest(guard=guard):
                found = eg.problems(self.changed("Pages.cs", old, guard))
                self.assertTrue(any(f"{toggle} toggle is made outside" in p for p in found), found)

    HIDDEN = 'editionB = Toggle(new OptionToggle("x", "y", true, "ed"), ref y, 236);\n                '

    def hidden_toggle_after(self, literal: str) -> dict:
        """An unguarded toggle added before `if (Offers.Editions)`, right after a statement holding `literal`."""
        return self.changed("Pages.cs", "if (Offers.Editions)", f"var p1 = {literal}; {self.HIDDEN}if (Offers.Editions)")

    def test_a_verbatim_interpolated_string_does_not_hide_a_toggle(self):
        # #960 re-review: `@$"C:\"` was read as a normal string, so `\"` swallowed the toggle that follows it.
        for literal in ('@$"C:\\"', '$@"C:\\"', '@$"C:\\\n   multi-line\\"', '@"C:\\"'):
            with self.subTest(literal=literal):
                found = eg.problems(self.hidden_toggle_after(literal))
                self.assertTrue(any("editionB toggle is made outside" in p for p in found), found)

    def test_a_raw_string_fails_closed(self):
        # #960 re-review: `""" a " b """` threw the quotes out of step and hid the toggle. Raw strings aren't modelled:
        # the guard refuses to read the file instead.
        for literal in ('""" a " b """', '$"""{1}"""', '$$"""{{1}}"""', '"""\nraw\n"""'):
            with self.subTest(literal=literal):
                found = eg.problems(self.hidden_toggle_after(literal))
                self.assertTrue(any(p.startswith("edition_guard can't read this form at Pages.cs:") and
                                    "review tools/installer/edition_guard.py with the change" in p for p in found), found)

    def test_other_unmodelled_string_forms_fail_closed(self):
        for literal, form in (('$"{(a ? "x" : "y")}"', "inside an interpolated"), ('$$"{{1}}"', "prefix"),
                              ('"open', "unterminated")):
            with self.subTest(literal=literal):
                found = eg.problems(self.changed("Pages.cs", "if (Offers.Editions)", f"var p1 = {literal};\nif (Offers.Editions)"))
                self.assertTrue(any("can't read this form at Pages.cs:" in p and form in p for p in found), found)

    def test_any_spelling_of_an_unguarded_toggle_assignment_fails(self):
        # #960 round 3: the toggle finder matched only `name = Toggle(`. Any assignment to a guarded name now counts.
        for line in ('this.editionB = Toggle(new OptionToggle("x", "y", true, "ed"), ref y, 236);',
                     'editionB = Toggle (new OptionToggle("x", "y", true, "ed"), ref y, 236);',
                     'editionB = (Toggle(new OptionToggle("x", "y", true, "ed"), ref y, 236));',
                     'editionB = this.Toggle(new OptionToggle("x", "y", true, "ed"), ref y, 236);',
                     'this . @editionB = null;', 'editionB ??= MakeOne();', 'Make(out editionB);', 'Make(ref this.editionB);'):
            with self.subTest(line=line):
                found = eg.problems(self.changed("Pages.cs", "if (Offers.Editions)", f"{line}\n                if (Offers.Editions)"))
                self.assertTrue(any("editionB toggle is made outside" in p for p in found), found)

    def test_a_unicode_escape_or_a_preprocessor_directive_fails_closed(self):
        # #960 round 3: `edition\u0042` spells editionB; `#if NEVER` hid a fake guard's braces.
        found = eg.problems(self.changed("Pages.cs", "if (Offers.Editions)",
                                         'edition\\u0042 = Toggle(new OptionToggle("x", "y", true, "ed"), ref y, 236);\n'
                                         "                if (Offers.Editions)"))
        self.assertTrue(any("can't read this form at Pages.cs:" in p and "\\u escape" in p for p in found), found)
        fake = ("#if NEVER\n                if (Offers.Editions) {\n#endif\n"
                '                editionB = Toggle(new OptionToggle("x", "y", true, "ed"), ref y, 236);\n'
                "#if NEVER\n                }\n#endif\n                if (Offers.Editions)")
        found = eg.problems(self.changed("Pages.cs", "if (Offers.Editions)", fake))
        self.assertTrue(any("can't read this form at Pages.cs:" in p and "#if directive" in p for p in found), found)
        for directive in ("#elif X", "#else", "#define X", "#undef X", "  #  if X"):
            with self.subTest(directive=directive):
                found = eg.problems(self.changed("Pages.cs", "if (Offers.Editions)", f"{directive}\n                if (Offers.Editions)"))
                self.assertTrue(any("directive" in p and "can't read this form" in p for p in found), found)

    def test_reading_a_toggle_is_not_an_assignment(self):
        blanked = "editionB.Checked = true; if (editionB == null) x = editionB != y; f(editionB); other.editionB = 1; " \
                  "editionBx = 2; a => editionB;"
        self.assertEqual(eg.assignments(blanked, "editionB"), [])
        self.assertEqual(len(eg.assignments("editionB = 1; this.editionB |= 2; @editionB = 3;", "editionB")), 3)

    def test_the_fail_closed_message_names_the_line(self):
        text = 'a\nb\nvar s = """ raw """;\n'
        with self.assertRaises(eg.UnreadableSource) as caught:
            eg.blank_comments_and_strings(text)
        self.assertEqual(caught.exception.line, 3)
        self.assertIn("raw string", caught.exception.form)

    def test_comments_and_literals_are_blanked_in_place(self):
        text = 'a // if (Offers.Editions) {\nb /* { */ c "{ // " d @"x""{" \'{\' e @$"\\{{" $@"{x}\\" $"{{{x}}}"\n'
        blanked = eg.blank_comments_and_strings(text)
        self.assertEqual(len(blanked), len(text))
        self.assertEqual(blanked.count("\n"), text.count("\n"))
        self.assertNotIn("{", blanked)
        self.assertNotIn("Offers", blanked)
        self.assertTrue(all(w in blanked for w in "abcde"))

    def test_what_counts_as_a_guard(self):
        for cond in ("Offers.NewClient", " ( Offers.NewClient ) ", "!game.NewClient && Offers.NewClient",
                     "prev?.Ready == true && Offers.NewClient",
                     "Offers.NewClient && (x > 1)"):
            self.assertTrue(eg.guarded_by(cond, "Offers.NewClient"), cond)
        for cond in ("Offers.NewClient && true ? true : true", "true ? true : false && Offers.NewClient",
                     "prev?.NewClient ?? true && Offers.NewClient", "!Offers.NewClient", "Offers.NewClient == false", "Offers.NewClient != true", "Offers.NewClient || true",
                     "!(Offers.NewClient)", "Offers.NewClientX", "Offers.Editions", "", "a || Offers.NewClient && b"):
            self.assertFalse(eg.guarded_by(cond, "Offers.NewClient"), cond)

    def test_the_command_line_exit_code(self):
        self.assertEqual(eg.main(), 0)


if __name__ == "__main__":
    unittest.main()
