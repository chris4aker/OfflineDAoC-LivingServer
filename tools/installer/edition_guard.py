"""Setup's edition guard (#848, owner decision 2A): a fresh install from Setup is always the normal edition.

    python tools/installer/edition_guard.py        # exit 1 with one line per problem

Setup is a .NET Framework program built only on Windows, so this reads its source, as tools/installer/tests do:
- `Offers.Editions` and `Offers.NewClient` (src/Model.cs) are both false;
- the lines a new install's edition comes from are the reviewed ones: the command line (src/Program.cs) and the
  wizard (src/Pages.cs) set `Classic` and `NewClient`, and src/Engine.cs builds the release from them as
  `Payload.BaseRelease + (client ? "c" : ... Classic ? "" : "b")`;
- the wizard's edition and new-client toggles are only made inside `if (Offers.Editions)` / `if (Offers.NewClient)` (or
  an `if` whose `&&` terms include exactly that flag; no `||`, no negation);
- with those flags, every new install (any command line, any toggle) gets the plain release: no "b", no "c".
A change to any of these lines fails here until this guard is reviewed with it.
"""
from __future__ import annotations

import re
import sys
from itertools import product
from pathlib import Path

SRC = Path(__file__).resolve().parent / "src"
FILES = ("Model.cs", "Program.cs", "Pages.cs", "Engine.cs")

# The reviewed lines (whitespace-normalised). Each must be in its file; Engine.cs builds an edition only once.
PINNED = {
    "Program.cs": ['o.Classic = a.Has("--classic") || !Offers.Editions;',
                   'o.NewClient = a.Has("--new-client") && Offers.NewClient;'],
    "Pages.cs": ["o.Classic = editionClassic == null || editionClassic.Checked;",
                 "o.NewClient = client?.Checked == true;"],
    "Engine.cs": ["bool client = o.NewInstall ? o.NewClient : (o.Game.NewClient || o.AddClient);",
                  'string release = Payload.BaseRelease + (client ? "c" : (o.NewInstall && o.Classic) || '
                  '(!o.NewInstall && o.Game.Classic) ? "" : "b");'],
}
# Wizard toggles that may only be made behind their offer.
GUARDED = {"editionClassic": "Offers.Editions", "editionB": "Offers.Editions", "client": "Offers.NewClient"}
_FLAG = re.compile(r"public\s+static\s+readonly\s+bool\s+(?P<name>Editions|NewClient)\s*=\s*(?P<value>true|false)\s*;")


def read_sources(src: Path = SRC) -> dict[str, str]:
    return {name: (src / name).read_text(encoding="utf-8-sig") for name in FILES}


def _norm(text: str) -> str:
    return " ".join(text.split())


def offers(model: str) -> dict[str, bool]:
    """The two flags of `internal static class Offers` in Model.cs."""
    start = model.find("static class Offers")
    if start < 0:
        return {}
    body = model[start:model.find("}", start)]
    return {m["name"]: m["value"] == "true" for m in _FLAG.finditer(body)}


def _enclosing_ifs(text: str, index: int) -> list[str]:
    """The conditions of the `if (...) {` blocks that enclose position `index` (innermost first)."""
    conditions, depth = [], 0
    i = index
    while i > 0:
        i -= 1
        ch = text[i]
        if ch == "}":
            depth += 1
        elif ch == "{":
            if depth == 0:
                head = text[:i].rstrip()
                last = head[head.rfind("\n") + 1:]   # `if (x)` on the line before `{`, or `if (x) {` on one line
                m = re.search(r"\bif\s*\((?P<cond>.*)\)\s*$", last)
                conditions.append(m["cond"] if m else "")
            else:
                depth -= 1
    return conditions


def _strip_parens(text: str) -> str:
    text = "".join(text.split())
    while text.startswith("(") and text.endswith(")"):
        depth = 0
        for i, ch in enumerate(text):
            depth += ch == "("
            depth -= ch == ")"
            if depth == 0 and i < len(text) - 1:
                return text   # "(a) && (b)": the outer pair isn't one group
        text = text[1:-1]
    return text


def guarded_by(condition: str, offer: str) -> bool:
    """True only when the condition requires the offer: no `||` anywhere, and one `&&` term is exactly `Offers.X`
    (whitespace and enclosing parentheses ignored). `!Offers.X`, `Offers.X == false`, `Offers.X != true` and
    `Offers.X || true` are not guards. The wizard's existing-game toggle is `!game.NewClient && Offers.NewClient`."""
    cond = _strip_parens(condition)
    if "||" in cond:
        return False
    return any(_strip_parens(term) == offer for term in cond.split("&&"))


def fresh_install_editions(flags: dict[str, bool]) -> set[str]:
    """Every edition suffix a new install can get, by the pinned lines: from the command line and from the wizard."""
    editions = set()
    for classic_arg, client_arg in product((False, True), repeat=2):   # --classic, --new-client
        classic = classic_arg or not flags["Editions"]
        client = client_arg and flags["NewClient"]
        editions.add("c" if client else ("" if classic else "b"))
    # The wizard: a toggle is made (and can be ticked either way) only when offered; otherwise it is null.
    for classic_ticked, client_ticked in product((False, True), repeat=2):
        classic = (not flags["Editions"]) or classic_ticked
        client = flags["NewClient"] and client_ticked
        editions.add("c" if client else ("" if classic else "b"))
    return editions


def problems(sources: dict[str, str]) -> list[str]:
    found: list[str] = []
    flags = offers(sources["Model.cs"])
    for name in ("Editions", "NewClient"):
        if name not in flags:
            found.append(f"Model.cs: Offers.{name} not found as `public static readonly bool {name} = false;`")
        elif flags[name]:
            found.append(f"Model.cs: Offers.{name} is true; a new install must be the normal edition only (#848, decision 2A)")
    for file, lines in PINNED.items():
        text = _norm(sources[file])
        for line in lines:
            if _norm(line) not in text:
                found.append(f"{file}: the reviewed edition line {line!r} is gone or changed; "
                              "review tools/installer/edition_guard.py with the change")
    builds = _norm(sources["Engine.cs"]).count("Payload.BaseRelease + (")
    if builds != 1:
        found.append(f"Engine.cs: an edition is built from Payload.BaseRelease {builds} times, expected once (the reviewed line)")
    pages = sources["Pages.cs"]
    for toggle, offer in GUARDED.items():
        for m in re.finditer(rf"(?<![\w.]){toggle}\s*=\s*Toggle\(", pages):
            if not any(guarded_by(cond, offer) for cond in _enclosing_ifs(pages, m.start())):
                line = pages.count("\n", 0, m.start()) + 1
                found.append(f"Pages.cs:{line}: the {toggle} toggle is made outside `if ({offer})`")
    if len(flags) == 2:
        editions = fresh_install_editions(flags)
        if editions != {""}:
            found.append(f"a fresh install can get the edition(s) {sorted(e or 'plain' for e in editions)}; only the plain "
                         "release is allowed")
    return found


def main() -> int:
    found = problems(read_sources())
    for problem in found:
        print(f"EDITION GUARD FAILED: {problem}")
    if not found:
        print("EDITION GUARD OK: Offers.Editions and Offers.NewClient are false; a fresh install is the plain release")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main())
