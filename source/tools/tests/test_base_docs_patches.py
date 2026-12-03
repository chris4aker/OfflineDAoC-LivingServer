"""Tests for tools/fork-build/base_docs_patches.py (issue #1030): an edited base-docs replacement keeps its old hash in
Replaces, so a game that installed the earlier Living Server text still gets the new one.

    python3 -m unittest discover -s source/tools/tests -p test_base_docs_patches.py -v
"""
import contextlib
import hashlib
import io
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[1]
REPO = TOOLS.parents[1]
sys.path.insert(0, str(REPO / "tools" / "fork-build"))

import base_docs_patches as bdp  # noqa: E402


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


OLD, NEW = b"Living Server readme, first text\r\n", b"Living Server readme, edited\r\n"
EARLIER = "e" * 64


def entry(data: bytes, **extra) -> dict:
    e = {"Path": "README.md", "Released": "r" * 64, "Fixed": sha(data), "Size": len(data),
         "File": "content/base-docs/README.md"}
    e.update(extra)
    return e


class RepoCase(unittest.TestCase):
    """A throwaway git repository with one base-docs entry, committed on main."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = Path(self.tmp.name)
        self.doc = self.root / "tools/fork-build/content/base-docs/README.md"
        self.doc.parent.mkdir(parents=True)
        self.patches = self.root / bdp.PATCHES_REL
        self.git("init", "-q", "-b", "main")
        self.git("config", "user.email", "t@example.invalid")
        self.git("config", "user.name", "t")
        self.doc.write_bytes(OLD)
        bdp.write_entries(self.patches, [{"Path": "navmesh", "Released": "a", "Fixed": "b"}, entry(OLD)])
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "base")
        self.git("checkout", "-q", "-b", "edit")

    def tearDown(self):
        self.tmp.cleanup()

    def git(self, *args):
        subprocess.run(["git", *args], cwd=self.root, check=True, capture_output=True)

    def run_tool(self, *argv):
        err = io.StringIO()
        with contextlib.redirect_stderr(err), contextlib.redirect_stdout(io.StringIO()):
            code = bdp.main(list(argv), repo=self.root)
        return code, err.getvalue()

    def entries(self):
        return json.loads(self.patches.read_text(encoding="utf-8"))

    def commit(self):
        self.git("commit", "-q", "-am", "edit")


class CheckTests(RepoCase):
    def test_unchanged_passes(self):
        self.assertEqual(self.run_tool("--base", "main", "--strict")[0], 0)

    def test_an_edit_with_fixed_set_by_hand_but_no_replaces_fails(self):
        """The issue's case: Fixed and Size updated, the old hash forgotten."""
        self.doc.write_bytes(NEW)
        bdp.write_entries(self.patches, [self.entries()[0], entry(NEW)])
        self.commit()
        code, err = self.run_tool("--base", "main", "--strict")
        self.assertEqual(code, 1)
        self.assertIn("not in Replaces", err)
        self.assertIn(sha(OLD)[:12], err)

    def test_write_fixes_it(self):
        self.doc.write_bytes(NEW)
        self.assertEqual(self.run_tool("--base", "main")[0], 1, "Fixed/Size stale")
        self.assertEqual(self.run_tool("--write")[0], 0)
        e = self.entries()[1]
        self.assertEqual((e["Fixed"], e["Size"], e["Replaces"]), (sha(NEW), len(NEW), [sha(OLD)]))
        self.assertEqual(self.entries()[0], {"Path": "navmesh", "Released": "a", "Fixed": "b"}, "other entries kept")
        self.commit()
        self.assertEqual(self.run_tool("--base", "main", "--strict")[0], 0)
        self.assertEqual(self.run_tool("--write")[0], 0)
        self.assertEqual(self.entries()[1]["Replaces"], [sha(OLD)], "a second --write adds nothing")

    def test_a_stale_fixed_fails_and_names_the_fix(self):
        self.doc.write_bytes(NEW)
        code, err = self.run_tool()
        self.assertEqual(code, 1)
        self.assertIn("--write", err)
        self.doc.write_bytes(OLD)
        bdp.write_entries(self.patches, [self.entries()[0], entry(OLD, Size=len(OLD) + 1)])
        self.assertEqual(self.run_tool()[0], 1, "the size is checked too")

    def test_dropping_an_earlier_version_fails(self):
        self.git("checkout", "-q", "main")
        bdp.write_entries(self.patches, [self.entries()[0], entry(OLD, Replaces=[EARLIER])])
        self.commit()
        self.git("checkout", "-q", "-b", "drop")
        bdp.write_entries(self.patches, [self.entries()[0], entry(OLD)])
        self.commit()
        code, err = self.run_tool("--base", "main", "--strict")
        self.assertEqual(code, 1)
        self.assertIn("dropped", err)

    def test_main_moving_on_does_not_fail_a_stale_branch(self):
        """The base is the merge base: main's own later edit (with its Replaces) isn't this branch's change."""
        self.git("checkout", "-q", "main")
        self.doc.write_bytes(NEW)
        self.run_tool("--write")
        self.commit()
        self.git("checkout", "-q", "edit")
        self.assertEqual(self.run_tool("--base", "main", "--strict")[0], 0)

    def test_an_unreadable_base_is_a_note_locally_and_fails_strict(self):
        self.assertEqual(self.run_tool("--base", "no-such-ref")[0], 0)
        code, err = self.run_tool("--base", "no-such-ref", "--strict")
        self.assertEqual(code, 1)
        self.assertIn("can't read", err)


class RuleTests(unittest.TestCase):
    def test_lost_versions(self):
        base = [entry(OLD, Replaces=[EARLIER])]
        self.assertEqual(bdp.lost_versions(base, [entry(OLD, Replaces=[EARLIER])]), [])
        self.assertEqual(bdp.lost_versions(base, [entry(NEW, Replaces=[EARLIER, sha(OLD)])]), [])
        self.assertEqual(len(bdp.lost_versions(base, [entry(NEW, Replaces=[EARLIER])])), 1)
        self.assertEqual(len(bdp.lost_versions(base, [entry(NEW)])), 2)
        # Back to the earlier text: that hash is Fixed again, so dropping it from Replaces loses nothing.
        back = entry(OLD, Replaces=[sha(NEW)])
        back["Fixed"] = EARLIER
        self.assertEqual(bdp.lost_versions([entry(NEW, Replaces=[EARLIER])], [back]), [])
        # Only base-docs entries: the loading screen and byte patches are not this check's.
        other = dict(entry(OLD), File="content/pregame-splash.mpk")
        self.assertEqual(bdp.lost_versions([other], [dict(other, Fixed=sha(NEW))]), [])
        self.assertEqual(bdp.lost_versions([other], [entry(NEW)]), [], "a base entry of another kind is not this file's")
        # A hash in a different case is the same hash.
        self.assertEqual(bdp.lost_versions(base, [entry(NEW, Replaces=[EARLIER.upper(), sha(OLD).upper()])]), [])

    def test_rewrite_skips_placeholder_hashes(self):
        with tempfile.TemporaryDirectory() as d:
            build = Path(d)
            (build / "content/base-docs").mkdir(parents=True)
            (build / "content/base-docs/README.md").write_bytes(NEW)
            fresh = [dict(entry(NEW), Fixed="x")]
            self.assertEqual(bdp.rewrite(fresh, build), ["README.md"])
            self.assertNotIn("Replaces", fresh[0], "a placeholder is no earlier version")
            listed = [entry(OLD, Replaces=[sha(OLD)])]
            bdp.rewrite(listed, build)
            self.assertEqual(listed[0]["Replaces"], [sha(OLD)], "a hash already listed isn't listed twice")
            sized = [entry(NEW, Size=1)]
            self.assertEqual(bdp.rewrite(sized, build), ["README.md"])
            self.assertEqual(sized[0]["Size"], len(NEW), "a stale size alone is rewritten")
            self.assertNotIn("Replaces", sized[0], "the same text is no earlier version")

    def test_the_repository_is_clean(self):
        """Every base-docs entry of the real content-patches.json matches its file."""
        entries = json.loads((REPO / bdp.PATCHES_REL).read_text(encoding="utf-8"))
        self.assertTrue([e for e in entries if bdp.is_base_doc(e)])
        self.assertEqual(bdp.stale(entries, REPO / "tools/fork-build"), [])


if __name__ == "__main__":
    unittest.main()
