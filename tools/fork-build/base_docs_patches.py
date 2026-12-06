#!/usr/bin/env python3
"""Keeps the base-docs content patches updatable when one of their texts is edited (issue #1030).

Living Server's readme and notes replace the base game's through whole-file entries of content-patches.json ("File":
"content/base-docs/<name>", #847). The installer (install-server-build.ps1, linux/install_living_server.py) replaces an
installed file only when it is the base game's released one ("Released"), the entry's own ("Fixed"), or an earlier
Living Server version listed in "Replaces". So when a text is edited, the old "Fixed" must go into "Replaces": a game
that installed the earlier text holds neither hash otherwise, the install leaves the file alone ("not the released file
(nor an earlier Living Server one)") and the folder keeps the old text for good.

    python3 tools/fork-build/base_docs_patches.py --write                   # after editing a base-docs file
    python3 tools/fork-build/base_docs_patches.py --base origin/main         # tools/check.py: what this branch changes
    python3 tools/fork-build/base_docs_patches.py --base HEAD^1 --strict     # CI, pull request run (its merge commit)

--write sets each changed entry's Fixed and Size from its file and appends the old Fixed to Replaces (the rule
make_command_reference.py applies to ALL SERVER COMMANDS.txt, #1026). The check (the default) fails when an entry's
Fixed or Size doesn't match its file, and, with --base, when a base-docs entry's Fixed changed since the merge base with
REF without the old hash in Replaces, or a hash Replaces held there was dropped. A base git can't read is a note
locally; with --strict (CI) it fails, so a shallow checkout can't switch the check off.

Only this repository's check and tool: the installer and content-patches.json's format are unchanged.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
PATCHES_REL = "tools/fork-build/content-patches.json"
PREFIX = "content/base-docs/"
HASH = re.compile(r"[0-9a-f]{64}")


def is_base_doc(entry: dict) -> bool:
    return str(entry.get("File", "")).replace("\\", "/").startswith(PREFIX)


def replaces(entry: dict) -> list[str]:
    return [str(h).lower() for h in entry.get("Replaces") or []]


def rewrite(entries: list[dict], build: Path) -> list[str]:
    """Sets each base-docs entry's Fixed and Size from its file under <build> (the folder of content-patches.json),
    carrying the old Fixed into Replaces. Returns the paths it changed."""
    changed = []
    for e in entries:
        if not is_base_doc(e):
            continue
        data = (build / e["File"]).read_bytes()
        fixed = hashlib.sha256(data).hexdigest()
        old = str(e.get("Fixed", "")).lower()
        if old == fixed and e.get("Size") == len(data):
            continue
        if old != fixed and HASH.fullmatch(old) and old not in replaces(e):
            e["Replaces"] = replaces(e) + [old]
        e["Fixed"], e["Size"] = fixed, len(data)
        changed.append(e["Path"])
    return changed


def stale(entries: list[dict], build: Path) -> list[str]:
    """Base-docs entries whose Fixed or Size isn't their file's."""
    out = []
    for e in entries:
        if not is_base_doc(e):
            continue
        f = build / e["File"]
        if not f.is_file():
            out.append(f"{e['Path']}: {e['File']} is missing")
            continue
        data = f.read_bytes()
        if (str(e.get("Fixed", "")).lower(), e.get("Size")) != (hashlib.sha256(data).hexdigest(), len(data)):
            out.append(f"{e['Path']}: Fixed/Size don't match {e['File']}")
    return out


def lost_versions(base: list[dict], head: list[dict]) -> list[str]:
    """Earlier Living Server versions an installed copy may hold that head's entry no longer replaces: the base's Fixed
    when it changed, and every hash the base's Replaces listed."""
    now = {e["Path"]: e for e in head if is_base_doc(e)}
    out = []
    for b in base:
        if not is_base_doc(b) or b["Path"] not in now:
            continue
        e = now[b["Path"]]
        fixed, kept = str(e.get("Fixed", "")).lower(), set(replaces(e))
        old = str(b.get("Fixed", "")).lower()
        if old != fixed and HASH.fullmatch(old) and old not in kept:
            out.append(f"{b['Path']}: Fixed changed but the old hash {old[:12]}... is not in Replaces "
                       "(a game holding the earlier text would keep it for good)")
        for h in replaces(b):
            if h not in kept and h != fixed:
                out.append(f"{b['Path']}: Replaces dropped {h[:12]}... (an earlier Living Server version)")
    return out


def _git(repo: Path, *args: str) -> str | None:
    run = subprocess.run(["git", *args], cwd=repo, capture_output=True, text=True, encoding="utf-8")
    return run.stdout if run.returncode == 0 else None


def base_entries(repo: Path, ref: str) -> list[dict] | None:
    """content-patches.json at the merge base of <ref> and HEAD ([] when it had none), or None when git can't read it."""
    mb = _git(repo, "merge-base", ref, "HEAD")
    if mb is None:
        return None
    mb = mb.strip()
    if _git(repo, "cat-file", "-e", f"{mb}:{PATCHES_REL}") is None:
        return []
    text = _git(repo, "show", f"{mb}:{PATCHES_REL}")
    return None if text is None else json.loads(text)


def write_entries(path: Path, entries: list[dict]) -> None:
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(entries, f, indent=1)
        f.write("\n")


def main(argv: list[str] | None = None, repo: Path = REPO) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--write", action="store_true", help="update the entries of edited base-docs files")
    ap.add_argument("--base", help="git ref whose merge base with HEAD holds the entries players may have installed")
    ap.add_argument("--strict", action="store_true", help="fail when git can't read --base (CI)")
    args = ap.parse_args(argv)
    path = repo / PATCHES_REL
    entries = json.loads(path.read_text(encoding="utf-8"))
    if args.write:
        changed = rewrite(entries, path.parent)
        if changed:
            write_entries(path, entries)
        print(f"{path.name}: {', '.join(changed) if changed else 'base-docs entries already up to date'}")
        return 0
    problems = stale(entries, path.parent)
    if problems:
        problems.append("run: python3 tools/fork-build/base_docs_patches.py --write")
    if args.base:
        base = base_entries(repo, args.base)
        if base is None:
            note = f"can't read {PATCHES_REL} at the merge base of {args.base} and HEAD"
            if args.strict:
                problems.append(note)
            else:
                print(f"note: {note}; the Replaces check was skipped", file=sys.stderr)
        else:
            problems += lost_versions(base, entries)
    for p in problems:
        print(p, file=sys.stderr)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
