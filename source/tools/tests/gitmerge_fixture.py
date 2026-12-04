"""A throwaway git repository with a reviewed pull request head, main moved on, and one merge per case (issue #975, the
review of #976's probe). Used by test_merge_ready.py and test_merge_next.py; clean_update reads it through GitHistory.
"""
import os
import subprocess
import sys
import tempfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO / "tools" / "ci"))

import merge_ready as mr  # noqa: E402


class MergeRepo:
    def __init__(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="cu-")
        self.dir = Path(self.tmp.name)
        self.git("init", "-q", "-b", "main")
        self.git("config", "user.email", "t@example.invalid")
        self.git("config", "user.name", "t")
        self.write(a="a1\n", b="b1\n", c="c1\n", shared="x\ny\nz\n", conflict="one\n")
        self.git("add", ".")
        self.git("commit", "-qm", "base")
        self.git("checkout", "-qb", "pr")
        # The pull request changes a and the first line of shared; main changes b (a fix) and the last line of shared.
        self.write(a="a2 PR change\n", shared="x PR\ny\nz\n")
        self.git("commit", "-qam", "pr")
        self.reviewed = self.rev("HEAD")
        self.git("checkout", "-q", "main")
        self.write(b="b2 FIX on main\n", shared="x\ny\nz main\n")
        self.git("commit", "-qam", "main")
        self.main = self.rev("HEAD")
        self.git("checkout", "-qb", "side", self.reviewed)
        self.write(c="c side\n")
        self.git("commit", "-qam", "side")
        self.side = self.rev("HEAD")
        self.history = mr.GitHistory(cwd=self.dir)

    def close(self):
        self.tmp.cleanup()

    def git(self, *args, ok=False):
        run = subprocess.run(["git", *args], cwd=self.dir, capture_output=True, text=True)
        if run.returncode and not ok:
            raise AssertionError(f"git {args}: {run.stderr}")
        return run.stdout.strip()

    def rev(self, ref):
        return self.git("rev-parse", ref)

    def write(self, **files):
        for name, text in files.items():
            (self.dir / f"{name}.txt").write_text(text, encoding="utf-8")

    def merge(self, build) -> str:
        """Start from the reviewed head, run build(), return the new head."""
        self.git("checkout", "-q", "--detach", self.reviewed)
        build(self)
        return self.rev("HEAD")

    def hand_resolved(self):
        """A reviewed head and a main that conflict, and the author's merge resolved by hand: (reviewed, main, head)."""
        self.git("checkout", "-q", "main")
        self.write(conflict="main says two\n")
        self.git("commit", "-qam", "main conflict")
        main2 = self.rev("HEAD")
        self.git("checkout", "-q", "--detach", self.reviewed)
        self.write(conflict="pr says three\n")
        self.git("commit", "-qam", "pr conflict")
        reviewed2 = self.rev("HEAD")
        self.git("merge", "-q", "--no-edit", main2, ok=True)
        self.write(conflict="resolved by hand\n")
        self.git("add", ".")
        self.git("commit", "-qm", "resolved")
        return reviewed2, main2, self.rev("HEAD")

    def check(self, head, base=None, main=None):
        return mr.clean_update(self.history, base or self.reviewed, head, main or self.main)


# Each case: (name, build, accepted)
def honest(r):
    r.git("merge", "-q", "--no-ff", "--no-edit", r.main)


def ours(r):
    r.git("merge", "-q", "--no-ff", "--no-edit", "-s", "ours", r.main)


def keep_old_fix(r):
    r.git("merge", "-q", "--no-ff", "--no-edit", "--no-commit", r.main)
    r.git("checkout", r.reviewed, "--", "b.txt")
    r.git("commit", "-qm", "m")


def drop_pr_change(r):
    r.git("merge", "-q", "--no-ff", "--no-edit", "--no-commit", r.main)
    r.git("checkout", r.main, "--", "a.txt")
    r.git("commit", "-qm", "m")


def extra_edit(r):
    r.git("merge", "-q", "--no-ff", "--no-edit", "--no-commit", r.main)
    r.write(c="c EVIL\n")
    r.git("add", ".")
    r.git("commit", "-qm", "m")


def new_file(r):
    r.git("merge", "-q", "--no-ff", "--no-edit", "--no-commit", r.main)
    (r.dir / "evil.txt").write_text("new\n", encoding="utf-8")
    r.git("add", ".")
    r.git("commit", "-qm", "m")


def delete_file(r):
    r.git("merge", "-q", "--no-ff", "--no-edit", "--no-commit", r.main)
    r.git("rm", "-q", "c.txt")
    r.git("commit", "-qm", "m")


def non_main(r):
    r.git("merge", "-q", "--no-ff", "--no-edit", r.side)


def octopus(r):
    r.git("merge", "-q", "--no-ff", "--no-edit", r.main, r.side)


def plain_commit(r):
    r.write(c="c plain\n")
    r.git("commit", "-qam", "plain")


CASES = [
    ("honest merge of main, both sides touched shared.txt", honest, True),
    ("merge -s ours main (keeps the old tree: undoes main)", ours, False),
    ("merge that keeps the branch's old copy of main's fix", keep_old_fix, False),
    ("merge that drops the pull request's own change", drop_pr_change, False),
    ("merge plus an edit to an untouched file", extra_edit, False),
    ("merge plus a new file", new_file, False),
    ("merge that deletes an untouched file", delete_file, False),
    ("merge of a commit that isn't on main", non_main, False),
    ("octopus merge (main and another branch)", octopus, False),
    ("a plain new commit", plain_commit, False),
]
