#!/usr/bin/env python3
"""Fails when a pull request commits a file main generates (issue #817, owner decision 59A).

docs/LOG-ROWS.md and tools/grafana/alloy/config.alloy are written on main after each merge (kit.py --write --generated,
.github/workflows/generated-files.yml). A pull request that commits them conflicts with the next one that adds a row.

    python3 tools/grafana/generated_guard.py --base HEAD^1 --strict      # CI, pull request run: its merge commit
    python3 tools/grafana/generated_guard.py --base origin/main --strict # CI, push run of a branch
    python3 tools/grafana/generated_guard.py --base origin/main          # tools/check.py: what this branch changes
    python3 tools/grafana/generated_guard.py --merge-group BASE_SHA [--exempt-head SHA] --strict  # CI, merge queue (#969)

It compares the base's merge base with HEAD (git diff BASE...HEAD), so main's own changes to the files never count.
A merge group (#969) is BASE_SHA plus one merge commit per queued pull request. Each pull request is checked on its own:
its merge commit's second parent against the first (git diff P1...P2). --exempt-head names the head commit of this
repository's open bot/generated-files pull request: that one may change the two files and nothing else. A commit in the
group that isn't a two-parent merge is checked against its parent, with no exemption.

A base that git doesn't know (no origin/main in a fresh clone) is a note locally. With --strict (CI) it fails, so a
shallow checkout or a missed fetch can't switch the guard off.
Fix: git checkout origin/main -- docs/LOG-ROWS.md tools/grafana/alloy/config.alloy
"""
from __future__ import annotations

import argparse
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
GENERATED = ("docs/LOG-ROWS.md", "tools/grafana/alloy/config.alloy")


def changed(repo: Path, base: str) -> list[str] | None:
    """The generated files the range base...HEAD changes, or None when git can't read the range."""
    run = subprocess.run(["git", "diff", "--name-only", f"{base}...HEAD", "--", *GENERATED], cwd=repo,
                         capture_output=True, text=True)
    if run.returncode != 0:
        return None
    return [line for line in run.stdout.splitlines() if line.strip()]


def _git(repo: Path, *args: str) -> str | None:
    run = subprocess.run(["git", *args], cwd=repo, capture_output=True, text=True)
    return run.stdout if run.returncode == 0 else None


def group_errors(repo: Path, base: str, exempt: set[str]) -> list[str] | None:
    """The merge group's offences, one line each (empty when clean), or None when git can't read the group or it is
    empty (a merge group always holds at least one pull request)."""
    out = _git(repo, "rev-list", "--first-parent", "--reverse", "--parents", f"{base}..HEAD")
    if out is None:
        return None
    rows = [line.split() for line in out.splitlines() if line.strip()]
    if not rows:
        return None
    errors: list[str] = []
    for commit, *parents in rows:
        if len(parents) == 2:
            p1, p2 = parents
            names = _git(repo, "diff", "--name-only", f"{p1}...{p2}")
            what = f"the pull request merged at {commit[:12]} (head {p2[:12]})"
        else:
            p2 = None
            names = _git(repo, "diff", "--name-only", f"{commit}^1", commit)
            what = f"commit {commit[:12]}"
        if names is None:
            return None
        files = [n for n in names.splitlines() if n.strip()]
        generated = [f for f in files if f in GENERATED]
        if p2 is not None and any(p2.startswith(e) or e.startswith(p2) for e in exempt if len(e) >= 7):
            others = [f for f in files if f not in GENERATED]
            for f in others:
                errors.append(f"{what} is the bot/generated-files pull request, which may change only {', '.join(GENERATED)}; "
                              f"it changes {f}")
            continue
        for f in generated:
            errors.append(f"{what} changes {f}, which main generates after each merge (#817). Restore main's copy: "
                          f"git checkout origin/main -- {f}")
    return errors


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    mode = ap.add_mutually_exclusive_group(required=True)
    mode.add_argument("--base", help="the branch the pull request merges into, or HEAD^1 on its merge commit")
    mode.add_argument("--merge-group", metavar="BASE_SHA", help="a merge-queue commit: check each pull request merged "
                      "since BASE_SHA (the merge_group event's base_sha) on its own (#969)")
    ap.add_argument("--exempt-head", action="append", default=[], metavar="SHA",
                    help="with --merge-group: the head commit of this repository's open bot/generated-files pull request")
    ap.add_argument("--repo", type=Path, default=REPO)
    ap.add_argument("--strict", action="store_true", help="fail when git can't compare with the base (CI)")
    args = ap.parse_args(argv)
    if args.exempt_head and not args.merge_group:
        ap.error("--exempt-head goes with --merge-group")
    if args.merge_group:
        errors = group_errors(args.repo, args.merge_group, set(args.exempt_head))
        if errors is None:
            if args.strict:
                print(f"error: git can't read the merge group {args.merge_group}..HEAD, or it holds no commit, so the "
                      f"generated-file guard can't run (#969). CI needs the whole history (fetch-depth 0).", file=sys.stderr)
                return 1
            print(f"note: git can't read the merge group {args.merge_group}..HEAD; the guard is skipped here")
            return 0
        for e in errors:
            print(f"error: {e}", file=sys.stderr)
        if errors:
            return 1
        print(f"No pull request in the merge group since {args.merge_group[:12]} commits {', '.join(GENERATED)}.")
        return 0
    files = changed(args.repo, args.base)
    if files is None and args.strict:
        print(f"error: git can't compare {args.base}...HEAD, so the generated-file guard can't run (#817). CI needs "
              f"the base's history: fetch-depth 2 on a pull request run, origin/main fetched with history on a push run.",
              file=sys.stderr)
        return 1
    if files is None:
        print(f"note: git can't compare with {args.base}; the generated-file guard is skipped here (CI runs it)")
        return 0
    if files:
        for f in files:
            print(f"error: this branch changes {f}, which main generates after each merge (#817). Restore main's copy: "
                  f"git checkout origin/main -- {f}", file=sys.stderr)
        return 1
    print(f"Generated files untouched since {args.base}: {', '.join(GENERATED)}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
