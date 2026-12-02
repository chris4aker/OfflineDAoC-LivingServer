#!/usr/bin/env python3
"""Compares repeated runs of the seeded tests (issue #969, the nightly repeat check).

.github/workflows/determinism-nightly.yml builds main once and runs the seeded fight and rehearsal tests three times in
one job, each run to its own trx. A seeded test must give the same outcome every time. This reads the trx files and
fails when:
- a run's file is missing or unreadable, or a run executed no test;
- any test failed in any run;
- a test's outcome differs between runs (passed in one, skipped or missing in another).

    python3 tools/ci/nightly_repeat.py TestResults/run1.trx TestResults/run2.trx TestResults/run3.trx \
        [--summary out.md] [--failures out.txt]

Exit 0: every run agrees and passed. Exit 1: they differ or something failed (the summary says what).
Tests: source/tools/tests/test_nightly_repeat.py.
"""
from __future__ import annotations

import argparse
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def read_trx(path: Path) -> dict[str, tuple[str, str]] | None:
    """test name -> (outcome, first message line), or None when the file is missing or unreadable."""
    try:
        root = ET.parse(path).getroot()
    except (OSError, ET.ParseError):
        return None
    out: dict[str, tuple[str, str]] = {}
    for r in root.iterfind(".//t:UnitTestResult", NS):
        name = r.get("testName") or "?"
        msg = r.find(".//t:Message", NS)
        first = (msg.text or "").strip().splitlines()[0] if msg is not None and (msg.text or "").strip() else ""
        outcome = r.get("outcome") or "Unknown"
        # A data-driven test can report the same name more than once: keep the worst.
        if name in out and out[name][0] == "Failed":
            continue
        out[name] = (outcome, first)
    return out


def compare(runs: list[dict[str, tuple[str, str]] | None], labels: list[str]) -> tuple[list[str], list[str]]:
    """(problems, failing test names). Empty problems: every run agrees and passed."""
    problems: list[str] = []
    failing: list[str] = []
    for label, run in zip(labels, runs):
        if run is None:
            problems.append(f"{label}: no results (the file is missing or unreadable)")
        elif not run:
            problems.append(f"{label}: no test ran (a filter that matches nothing is not a pass)")
    readable = [(lb, r) for lb, r in zip(labels, runs) if r]
    names = sorted({n for _, r in readable for n in r})
    for name in names:
        outcomes = [(lb, r.get(name, ("Missing", ""))) for lb, r in readable]
        kinds = {o for _, (o, _) in outcomes}
        failed = [(lb, msg) for lb, (o, msg) in outcomes if o == "Failed"]
        if failed:
            failing.append(name)
            where = ", ".join(lb for lb, _ in failed)
            msg = next((m for _, m in failed if m), "")
            problems.append(f"FAILED `{name}` in {where}" + (f": {msg[:200]}" if msg else ""))
        elif len(kinds) > 1:
            failing.append(name)
            problems.append(f"DIFFERS `{name}`: " + ", ".join(f"{lb} {o}" for lb, (o, _) in outcomes))
    return problems, failing


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("trx", nargs="+", type=Path)
    ap.add_argument("--summary", type=Path, help="write a markdown summary here")
    ap.add_argument("--failures", type=Path, help="write the failing or differing test names here, one per line")
    args = ap.parse_args(argv)
    if len(args.trx) < 2:
        ap.error("give at least two runs to compare")
    labels = [f"run {i + 1}" for i in range(len(args.trx))]
    runs = [read_trx(p) for p in args.trx]
    problems, failing = compare(runs, labels)
    counts = ", ".join(f"{lb}: {len(r) if r is not None else 'none'}" for lb, r in zip(labels, runs))
    verdict = "SAME" if not problems else "DIFFER"
    lines = [f"## Seeded tests, {len(runs)} runs: {verdict}", f"- tests per run: {counts}"]
    lines += [f"- {p}" for p in problems[:100]]
    if len(problems) > 100:
        lines.append(f"- and {len(problems) - 100} more")
    text = "\n".join(lines) + "\n"
    print(text)
    if args.summary:
        args.summary.write_text(text, encoding="utf-8")
    if args.failures:
        args.failures.write_text("".join(f"{n}\n" for n in failing), encoding="utf-8")
    return 0 if not problems else 1


if __name__ == "__main__":
    sys.exit(main())
