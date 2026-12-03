"""Tests for tools/ci/nightly_repeat.py, the nightly repeat check's comparison (issue #969).

    python3 -m unittest discover -s source/tools/tests -p test_nightly_repeat.py -v
"""
import contextlib
import io
import re
import sys
import tempfile
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(REPO / "tools" / "ci"))

import nightly_repeat as nr  # noqa: E402


def trx(results: dict[str, str], msg: str = "") -> str:
    rows = []
    for name, outcome in results.items():
        inner = f"<Output><ErrorInfo><Message>{msg}</Message></ErrorInfo></Output>" if outcome == "Failed" and msg else ""
        rows.append(f'<UnitTestResult testName="{name}" outcome="{outcome}">{inner}</UnitTestResult>')
    return ('<?xml version="1.0"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>'
            + "".join(rows) + "</Results></TestRun>")


class NightlyRepeat(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.dir = Path(self.tmp.name)

    def run_with(self, *runs):
        paths = []
        for i, run in enumerate(runs, 1):
            p = self.dir / f"run{i}.trx"
            if run is not None:
                p.write_text(run, encoding="utf-8")
            paths.append(str(p))
        fails = self.dir / "failing.txt"
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = nr.main(paths + ["--summary", str(self.dir / "s.md"), "--failures", str(fails)])
        return code, out.getvalue(), fails.read_text(encoding="utf-8").split()

    def test_three_identical_passing_runs_pass(self):
        run = trx({"A.one": "Passed", "A.two": "Passed", "B.skip": "NotExecuted"})
        code, out, fails = self.run_with(run, run, run)
        self.assertEqual(code, 0, out)
        self.assertIn("SAME", out)
        self.assertEqual(fails, [])

    def test_a_failure_in_one_run_fails_and_names_the_test(self):
        ok = trx({"A.one": "Passed", "A.two": "Passed"})
        bad = trx({"A.one": "Passed", "A.two": "Failed"}, "Expected 3 kills but was 2")
        code, out, fails = self.run_with(ok, bad, ok)
        self.assertEqual(code, 1)
        self.assertIn("FAILED `A.two` in run 2: Expected 3 kills but was 2", out)
        self.assertEqual(fails, ["A.two"])

    def test_an_outcome_that_flips_between_runs_fails(self):
        a = trx({"A.one": "Passed"})
        b = trx({"A.one": "NotExecuted"})
        code, out, fails = self.run_with(a, b, a)
        self.assertEqual(code, 1)
        self.assertIn("DIFFERS `A.one`", out)

    def test_a_test_missing_from_one_run_fails(self):
        code, out, fails = self.run_with(trx({"A.one": "Passed", "A.two": "Passed"}), trx({"A.one": "Passed"}),
                                         trx({"A.one": "Passed", "A.two": "Passed"}))
        self.assertEqual(code, 1)
        self.assertIn("run 2 Missing", out)

    def test_a_missing_file_or_an_empty_run_fails(self):
        run = trx({"A.one": "Passed"})
        code, out, _ = self.run_with(run, None, run)
        self.assertEqual(code, 1)
        self.assertIn("run 2: no results", out)
        empty = trx({})
        code, out, _ = self.run_with(empty, empty, empty)
        self.assertEqual(code, 1)
        self.assertIn("no test ran", out)

    def test_the_workflow_runs_three_times_and_compares(self):
        text = (REPO / ".github" / "workflows" / "determinism-nightly.yml").read_text(encoding="utf-8")
        self.assertIn("for i in 1 2 3; do", text)
        self.assertIn("tools/ci/nightly_repeat.py TestResults/run1.trx TestResults/run2.trx TestResults/run3.trx", text)
        self.assertIn('ISSUE_TITLE: "Nightly: seeded tests differ"', text)
        for cls in ("UT_RvrFightRehearsal", "UT_BotRandom605", "UT_BattlegroundFights617", "UT_RamCrews572",
                    "UT_RvrFirstPick531", "UT_GroupOrders", "UT_CompanionRvr", "UT_RaidTanking828",
                    "UT_RvrForceRehearsal599"):
            self.assertIn(f"FullyQualifiedName~{cls}", text)

    def test_the_issue_lookup_pipes_nothing_into_head(self):
        # Review of #971: under pipefail, `gh api --paginate ... | head -n 1` can fail on SIGPIPE.
        text = (REPO / ".github" / "workflows" / "determinism-nightly.yml").read_text(encoding="utf-8")
        self.assertNotIn("| head", text)
        self.assertIn("number=${numbers%%$'\\n'*}", text)

    def test_every_seeded_class_in_the_filter_exists(self):
        tests = REPO / "source" / "server" / "Tests"
        text = (REPO / ".github" / "workflows" / "determinism-nightly.yml").read_text(encoding="utf-8")
        prefixes = sorted(set(re.findall(r"FullyQualifiedName~(UT_\w+)", text)))
        self.assertGreaterEqual(len(prefixes), 8)
        classes = set()
        for path in tests.rglob("UT_*.cs"):
            classes.update(re.findall(r"\bclass (UT_\w+)", path.read_text(encoding="utf-8", errors="replace")))
        for prefix in prefixes:
            self.assertTrue(any(c.startswith(prefix) for c in classes), f"no test class starts with {prefix}")

    def test_every_group_order_class_is_in_the_filter(self):
        # #972: the filter held UT_GroupOrders667, which misses UT_GroupOrdersKite667Harness and the other harnesses.
        tests = REPO / "source" / "server" / "Tests"
        text = (REPO / ".github" / "workflows" / "determinism-nightly.yml").read_text(encoding="utf-8")
        prefixes = set(re.findall(r"FullyQualifiedName~(UT_\w+)", text))
        seeded = set()
        for path in tests.rglob("UT_*.cs"):
            seeded.update(re.findall(r"\bclass (UT_GroupOrders\w*667\w*)",
                                     path.read_text(encoding="utf-8", errors="replace")))
        self.assertGreaterEqual(len(seeded), 10)
        missed = sorted(c for c in seeded if not any(p in c for p in prefixes))
        self.assertEqual(missed, [], f"not in SEEDED_FILTER: {missed}")

if __name__ == "__main__":
    unittest.main()
