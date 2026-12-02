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
# Wizard toggles that may only be assigned behind their offer (any assignment, whatever the right-hand side).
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


class UnreadableSource(Exception):
    """A string form the scanner doesn't model; the guard fails closed on it."""

    def __init__(self, line: int, form: str):
        super().__init__(f"line {line}: {form}")
        self.line, self.form = line, form


def blank_comments_and_strings(text: str) -> str:
    """The C# text with every `//` and `/* */` comment and every string or char literal's content replaced by spaces
    (newlines kept), so the same positions and lines hold. A comment can't then carry a guard, a brace or a toggle.

    It models only what Setup's source uses: plain, verbatim (`@`, also `@$` / `$@`) and interpolated (`$`) strings
    without quotes inside their holes, and char literals. Anything else raises UnreadableSource (#960 re-review: the
    guard is there to catch an accidental change, not to parse all of C#), so the guard fails closed:
    raw strings (a run of 3 or more `"`), `$$` prefixes, a quote inside an interpolation hole, an unterminated literal."""
    out, i, n = list(text), 0, len(text)

    def blank(a: int, b: int) -> None:
        for k in range(a, min(b, n)):
            if out[k] != "\n":
                out[k] = " "

    def line_at(k: int) -> int:
        return text.count("\n", 0, k) + 1

    while i < n:
        two = text[i:i + 2]
        if two == "//":
            end = text.find("\n", i)
            end = n if end < 0 else end
            blank(i, end)
            i = end
        elif two == "/*":
            end = text.find("*/", i + 2)
            if end < 0:
                raise UnreadableSource(line_at(i), "an unterminated /* comment")
            blank(i, end + 2)
            i = end + 2
        elif text[i] == "'":
            j = i + 1
            while j < n and text[j] not in "'\n":
                j += 2 if text[j] == "\\" else 1
            if j >= n or text[j] != "'":
                raise UnreadableSource(line_at(i), "a char literal the scanner can't read")
            blank(i + 1, j)
            i = j + 1
        elif text[i] == '"':
            if text[i:i + 3] == '"""':
                raise UnreadableSource(line_at(i), 'a raw string (3 or more ")')
            k = i
            while k > 0 and text[k - 1] in "@$":
                k -= 1
            prefix = text[k:i]
            if prefix.count("$") > 1 or prefix.count("@") > 1:
                raise UnreadableSource(line_at(i), f"the string prefix {prefix}\"")
            if k > 0 and (text[k - 1].isalnum() or text[k - 1] == "_"):
                raise UnreadableSource(line_at(i), f"a string prefix the scanner doesn't know ({text[k - 1]}{prefix}\")")
            verbatim, interpolated = "@" in prefix, "$" in prefix
            j, holes = i + 1, 0
            while True:
                if j >= n or (text[j] == "\n" and not verbatim):
                    raise UnreadableSource(line_at(i), "an unterminated string")
                ch = text[j]
                if holes:
                    if ch in "\"'":
                        raise UnreadableSource(line_at(j), "a quote inside an interpolated string's {hole}")
                    holes += ch == "{"
                    holes -= ch == "}"
                    j += 1
                    continue
                if interpolated and ch in "{}":
                    if text[j + 1:j + 2] == ch:   # {{ or }}: a literal brace
                        j += 2
                        continue
                    holes += ch == "{"
                    j += 1
                    continue
                if ch == "\\" and not verbatim:
                    j += 2
                    continue
                if ch == '"':
                    if verbatim and text[j + 1:j + 2] == '"':   # "" inside a verbatim string
                        j += 2
                        continue
                    break
                j += 1
            blank(i + 1, j)   # the quotes stay, the content goes
            i = j + 1
        else:
            i += 1
    return "".join(out)


def refuse_unmodelled_code(blanked: str) -> None:
    """Fail closed (#960 round 3) on code the guard's scan doesn't model, in text whose comments and literals are blanked:
    a `\\u` / `\\U` escape outside a literal (an identifier can spell a toggle's name that way), and any preprocessor
    `#if`, `#elif`, `#else`, `#define` or `#undef` line (compiled-out braces would count as blocks)."""
    m = re.search(r"\\[uU]", blanked)
    if m:
        raise UnreadableSource(blanked.count("\n", 0, m.start()) + 1, "a \\u escape outside a literal")
    m = re.search(r"^[ \t]*#[ \t]*(if|elif|else|define|undef)\b", blanked, re.M)
    if m:
        raise UnreadableSource(blanked.count("\n", 0, m.start()) + 1, f"a #{m.group(1)} directive")


def assignments(blanked: str, name: str) -> list[re.Match]:
    """Every assignment to `name` (#960 round 3: whatever the right-hand side): `name =`, `this.name =`, `@name =`,
    compound `??=`, `|=` and the like, and `ref name` / `out name`. `name.Prop =` and `name ==` are not assignments."""
    target = rf"(?<![\w.@])(?:this\s*\.\s*)?@?{name}(?![\w])"
    pattern = rf"{target}\s*(?:\?\?|<<|>>|[-+*/%&|^])?=(?![=>])|\b(?:ref|out)\s+{target}"
    return list(re.finditer(pattern, blanked))


def _if_condition(line: str) -> str | None:
    """The condition of an `if (...)` that ends the line (comments already blanked): from `if (` to its matching `)`,
    with nothing but whitespace after it. None when the line isn't such an `if`."""
    m = None
    for m in re.finditer(r"\bif\s*\(", line):
        pass
    if m is None:
        return None
    depth, start = 1, m.end()
    for k in range(start, len(line)):
        depth += line[k] == "("
        depth -= line[k] == ")"
        if depth == 0:
            return line[start:k] if not line[k + 1:].strip() else None
    return None


def _enclosing_ifs(text: str, index: int) -> list[str]:
    """The conditions of the `if (...) {` blocks that enclose position `index` (innermost first). `text` must have its
    comments and literals blanked (blank_comments_and_strings)."""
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
                conditions.append(_if_condition(last) or "")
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
    (whitespace and enclosing parentheses ignored), and no `?` but `?.` (a `?:` or `??` decides the whole condition).
    `!Offers.X`, `Offers.X == false`, `Offers.X != true`, `Offers.X || true` and `c ? a : b && Offers.X` are not guards. The wizard's existing-game toggle is `!game.NewClient && Offers.NewClient`."""
    cond = _strip_parens(condition)
    if "||" in cond:
        return False
    # #960 re-review: a `?:` or `??` can make the whole condition true whatever the offer; only `?.` is allowed.
    if re.search(r"\?(?!\.)", cond):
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
    try:
        pages = blank_comments_and_strings(sources["Pages.cs"])   # a comment can't guard, open a block or make a toggle
        refuse_unmodelled_code(pages)
    except UnreadableSource as e:
        found.append(f"edition_guard can't read this form at Pages.cs:{e.line} ({e.form}); "
                     "review tools/installer/edition_guard.py with the change")
        pages = ""
    for toggle, offer in GUARDED.items():
        for m in assignments(pages, toggle):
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
