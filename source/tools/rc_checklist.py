#!/usr/bin/env python3
"""Reads server logs against the rc PC checklists (#503 and #476; rc.3: owner decision 63A) and prints, per issue and
checklist line, PASS / FAIL / NOT SEEN (IN GAME for a line no log row can settle), the row counts behind each result
and the first matching line as evidence, with a summary at the top.

    python3 source/tools/rc_checklist.py runtime/server/logs/server.log
    python3 source/tools/rc_checklist.py server.log --checklist rc4   # the rc.4 list (rc3 is the default)
    python3 source/tools/rc_checklist.py server.log --build 1a2b3c4
    python3 source/tools/rc_checklist.py server.log --json
    python3 source/tools/rc_checklist.py server.log --brief      # the summary and one line per check

The checklists are data: source/tools/rc3-checklist.json and rc4-checklist.json (their "format" field says how a line
is judged). --checklist takes a name (rc3, rc4: source/tools/<name>-checklist.json) or a path. The tool never fetches
them from GitHub.

What a result means:
* PASS: every row the line names was seen, and nothing the line forbids. It never says a feature works on its own:
  the line's "also check" and "in game" parts are printed beside it for the reader, and only a played log counts.
* FAIL: a row the line says must not show did show (the first such line is quoted), a rate, a growth, a share or a
  repeat went over its bar, or a route recovery aimed at a point the line says it must avoid.
* NOT SEEN: some named rows are missing (the count for each is shown), the run is shorter than the line needs, or a
  growth, share or repeat has too few samples to judge.
* IN GAME: the line has no log row; only the screen settles it.

Logs are split by server process and FORK_BUILD as played_check_log.py splits them, reusing its line parsing and its
masking of player names. Each build (name and commit) is judged on its own and never mixed with another; by default
the builds named as the checklist's build (1.2.3), or the ones --build picks by name or commit prefix. Give the
server.log files of a run in time order, archives first (every checklist row, Debug ones such as AUTONOMOUS_AREA_HUNT
included, is written to server.log; detail.log is not a server.log): a file that doesn't open with a server start
goes on with the previous file's run, its build and its clock, as route_recovery_report.py reads them. Logs stay out
of git (AGENTS.md).

Exit code: 0 a report was made, 2 nothing to judge (no FORK_BUILD for the build asked).
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import math
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import played_check_log as pcl  # noqa: E402  (line parsing, the clock and name masking)

TOOLS = Path(__file__).resolve().parent
CHECKLIST = TOOLS / "rc3-checklist.json"
PASS, FAIL, NOT_SEEN, IN_GAME = "PASS", "FAIL", "NOT SEEN", "IN GAME"
ORDER = (FAIL, NOT_SEEN, IN_GAME, PASS)
CHAT_NAME_RE = re.compile(r'\b(from|to|speaker)=("[^"]*"|\S+)')
LEADER_RE = re.compile(r'\b(leader)=("[^"]*"|\S+)')        # COMPANION_* rows: the group leader is the player
ADDR_RE = re.compile(r'\b(addr)=("[^"]*"|\S+)')            # CLIENT_HANDSHAKE: the client's address
# Rows that can name the player in a field played_check_log.py doesn't mask (rc.4): the field names, by row prefix.
NAME_FIELDS = (
    ("GROUP_", ("leader",)),                                  # GROUP_CAMP, GROUP_RALLY: the player who called it
    ("EPIC_", ("team", "party", "tank", "target", "who")),    # a raid's leader or tank may be the player
    ("RVR_CC_ASSIGN", ("subject", "killTarget")),             # the player may be the one held or killed
    ("AUTONOMOUS_SIEGE_RESURRECTION", ("corpse",)),           # the corpse may be the player's
)
RELIC_CARRIER_RE = re.compile(r'\b(carrier)=("[^"]*"|\S+)')  # RELIC_* rows: a carrier with bot=False is the player
CENSUS_PAIR_RE = re.compile(r"([^,=\s]+)=(-?\d+(?:\.\d+)?)")  # SERVER_COLLECTION_CENSUS counts="name=n,name=n"


def checklist_path(value) -> Path:
    """--checklist: a path, or a name such as rc4 for source/tools/rc4-checklist.json."""
    path = Path(value)
    if path.exists() or path.suffix:
        return path
    return TOOLS / f"{value}-checklist.json"


# ---- Matching ---------------------------------------------------------------------------------------------------

def condition(text: str):
    """A field condition from the data file: a function of the field's text (None when the field is missing)."""
    text = str(text)
    if text.startswith("re:"):
        pattern = re.compile(text[3:])
        return lambda v: v is not None and pattern.search(v) is not None
    m = re.fullmatch(r"(-?[\d.]+)\.\.(-?[\d.]+)", text)
    if m:
        low, high = float(m.group(1)), float(m.group(2))
        return lambda v: (n := pcl.num(v, None)) is not None and low <= n <= high
    m = re.fullmatch(r"(>=|<=|>|<)(-?[\d.]+)", text)
    if m:
        op, bar = m.group(1), float(m.group(2))
        test = {">": lambda n: n > bar, ">=": lambda n: n >= bar, "<": lambda n: n < bar, "<=": lambda n: n <= bar}[op]
        return lambda v: (n := pcl.num(v, None)) is not None and test(n)
    return lambda v: v == text


class Matcher:
    """One row the checklist looks for: a tag, field conditions and text the line must contain."""

    def __init__(self, spec: dict):
        self.tag = spec["tag"]
        self.where = {k: condition(v) for k, v in (spec.get("where") or {}).items()}
        contains = spec.get("contains") or []
        self.contains = [contains] if isinstance(contains, str) else list(contains)
        self.label = self.tag + "".join(f" {k}={v}" for k, v in (spec.get("where") or {}).items()) + "".join(
            f' "{c}"' for c in self.contains)
        # "of": the line counts only when an earlier line of the same server run, matching the "of" spec, carried the same
        # value in the join field (RAID_ATTEMPT_END of a RAID_ATTEMPT on Roesia, joined by attempt=).
        self.of = Matcher(spec["of"]) if spec.get("of") else None
        self.join = (spec.get("of") or {}).get("join")
        self.keys: set = set()
        if self.of is not None:
            self.label += f" (of {self.of.label}, by {self.join}=)"
        self.count, self.first_t, self.first_line = 0, None, None

    def test(self, message: str, fields: dict) -> bool:
        return (all(c in message for c in self.contains)
                and all(cond(fields.get(k)) for k, cond in self.where.items())
                and (self.of is None or fields.get(self.join) in self.keys))

    def note_of(self, message: str, fields: dict):
        """An "of" line: remember its join value."""
        if self.of is not None and self.of.test(message, fields) and fields.get(self.join) is not None:
            self.keys.add(fields.get(self.join))

    def seen(self, t, message):
        self.count += 1
        if self.first_t is None:
            self.first_t, self.first_line = t, quote(message)

    def as_dict(self) -> dict:
        return {"row": self.label, "count": self.count, "first": pcl.stamp(self.first_t) if self.first_t else None,
                "line": self.first_line}


def quote(message: str) -> str:
    text = pcl.quote(message)
    if text.startswith("CHAT_"):
        text = CHAT_NAME_RE.sub(lambda m: f"{m.group(1)}=<name>", text)
    elif text.startswith("COMPANION_"):
        text = LEADER_RE.sub(lambda m: f"{m.group(1)}=<name>", text)
    elif text.startswith("CLIENT_HANDSHAKE"):
        text = ADDR_RE.sub(lambda m: f"{m.group(1)}=<addr>", text)
    elif text.startswith("RELIC_") and "bot=False" in text:
        text = RELIC_CARRIER_RE.sub(lambda m: f"{m.group(1)}=<name>", text)
    for prefix, names in NAME_FIELDS:
        if text.startswith(prefix):
            pattern = re.compile(r'\b(' + "|".join(names) + r')=("[^"]*"|\S+)')
            text = pattern.sub(lambda m: f"{m.group(1)}=<name>", text)
    return text


def point(value):
    try:
        parts = [float(p) for p in str(value).split(",")[:3]]
    except ValueError:
        return None
    return parts if len(parts) >= 2 else None


class Near:
    """FAIL when a b row's point lands within `within` (x, y) of an earlier a row's point with the same join field."""

    def __init__(self, spec: dict):
        self.a, self.b = Matcher(spec["a"]), Matcher(spec["b"])
        self.a_point, self.b_point, self.join, self.within = spec["a_point"], spec["b_point"], spec.get("join"), float(
            spec["within"])
        self.points: dict = {}
        self.label = f"{self.b.label} {self.b_point}= within {spec['within']} of {self.a.label} {self.a_point}="
        self.hits = Matcher({"tag": self.b.tag})
        self.hits.label = self.label

    def feed(self, t, tag, message, fields):
        if tag == self.a.tag and self.a.test(message, fields):
            p = point(fields.get(self.a_point))
            if p is not None:
                self.points.setdefault(fields.get(self.join) if self.join else None, []).append(p)
        if tag == self.b.tag and self.b.test(message, fields):
            p = point(fields.get(self.b_point))
            if p is None:
                return
            for q in self.points.get(fields.get(self.join) if self.join else None, ()):
                if math.hypot(p[0] - q[0], p[1] - q[1]) <= self.within:
                    self.hits.seen(t, message)
                    return


def slope(samples) -> float | None:
    """Least-squares slope of (hours, value) samples, per hour; None for fewer than two samples or no time between them."""
    if len(samples) < 2:
        return None
    n = len(samples)
    mx = sum(h for h, _ in samples) / n
    my = sum(v for _, v in samples) / n
    var = sum((h - mx) ** 2 for h, _ in samples)
    if var <= 0:
        return None
    return sum((h - mx) * (v - my) for h, v in samples) / var


class Growth:
    """How fast a field grows per hour, by a least-squares line through its samples, run by run (a restart starts a new
    line), counted from `after_hours` into each run; the runs are weighed by the hours each covers. With `key`, the field is
    a SERVER_COLLECTION_CENSUS-style list ("name=n,name=n") and the named entry is read; key "*" reads every entry and
    reports the fastest growers. FAILs at or above max_per_hour (when given) once the samples span min_hours."""

    TOP = 5

    def __init__(self, spec: dict):
        self.spec = spec
        self.matcher = Matcher({k: v for k, v in spec.items() if k in ("tag", "where", "contains")})
        self.tag, self.field, self.key = spec["tag"], spec["field"], spec.get("key")
        self.after = float(spec.get("after_hours", 0))
        self.bar = float(spec["max_per_hour"]) if "max_per_hour" in spec else None
        self.need = float(spec.get("min_hours", 0))
        self.label = (f"{self.matcher.label} {self.field}" + (f"[{self.key}]" if self.key else "") + " growth"
                      + (f" from {self.after:g} h into each run" if self.after else ""))
        self.runs: dict = {}      # run id -> {name: [(hours, value)]}

    def feed(self, run, start, t, message, fields):
        if not self.matcher.test(message, fields):
            return
        hours = (t - start).total_seconds() / 3600
        if hours < self.after:
            return
        raw = fields.get(self.field)
        if raw is None:
            return
        samples = self.runs.setdefault(run, {})
        if self.key is None:
            value = pcl.num(raw, None)
            if value is not None:
                samples.setdefault(None, []).append((hours, value))
            return
        for name, value in CENSUS_PAIR_RE.findall(raw):
            if self.key == "*" or name == self.key:
                samples.setdefault(name, []).append((hours, float(value)))

    def rate(self, name):
        """(per hour, samples, hours spanned) over every run for one entry."""
        total = weight = 0.0
        count = 0
        for samples in self.runs.values():
            s = samples.get(name, [])
            count += len(s)
            k = slope(s)
            if k is None:
                continue
            span = s[-1][0] - s[0][0]
            total += k * span
            weight += span
        return (total / weight if weight > 0 else None), count, weight

    def result(self) -> dict:
        names = {n for samples in self.runs.values() for n in samples}
        if self.key == "*":
            rates = [(n, *self.rate(n)) for n in names]
            rates = [r for r in rates if r[1] is not None]
            rates.sort(key=lambda r: -r[1])
            span = max((r[3] for r in rates), default=0.0)
            top = [{"name": n, "per_hour": round(k, 2)} for n, k, _c, _w in rates[:self.TOP]]
            worst = rates[0][1] if rates else None
            count = sum(r[2] for r in rates)
            return {"row": self.label, "samples": count, "hours": round(span, 2), "per_hour": None if worst is None else
                    round(worst, 2), "bar": self.bar, "top": top}
        per_hour, count, span = self.rate(self.key if self.key else None)
        return {"row": self.label, "samples": count, "hours": round(span, 2),
                "per_hour": None if per_hour is None else round(per_hour, 2), "bar": self.bar, "top": []}

    def verdict(self):
        """(status, why) for this growth: None when it passes."""
        r = self.result()
        if r["per_hour"] is None:
            return NOT_SEEN, f"{self.label}: too few samples ({r['samples']})"
        if self.bar is None:
            return None
        if r["hours"] < self.need:
            return NOT_SEEN, f"{self.label}: the samples span {r['hours']:.1f} h; the line needs {self.need:g} h"
        if r["per_hour"] >= self.bar:
            return FAIL, f"{self.label}: {r['per_hour']:+.1f}/h, bar {self.bar:g}/h"
        return None


class Share:
    """The share of a row's lines that match `part` (RVR_CC_ASSIGN kind=None). FAILs at or above max_pct once min_rows
    lines are seen; fewer is NOT SEEN."""

    def __init__(self, spec: dict):
        base = {k: v for k, v in spec.items() if k in ("tag", "where", "contains")}
        self.total = Matcher(base)
        self.part = Matcher(dict(base, where=dict(spec.get("where") or {}, **spec["part"])))
        self.bar, self.min_rows = float(spec["max_pct"]), int(spec.get("min_rows", 1))
        self.label = f"{self.part.label} share of {self.total.label}"

    def matchers(self):
        yield self.total
        yield self.part

    def result(self) -> dict:
        pct = round(100 * self.part.count / self.total.count, 1) if self.total.count else None
        return {"row": self.label, "count": self.part.count, "of": self.total.count, "pct": pct, "bar": self.bar,
                "min_rows": self.min_rows, "line": self.part.first_line, "first": pcl.stamp(self.part.first_t)
                if self.part.first_t else None}

    def verdict(self):
        r = self.result()
        if self.total.count < self.min_rows:
            return NOT_SEEN, f"{self.label}: {self.total.count} lines; the line needs {self.min_rows}"
        if r["pct"] >= self.bar:
            return FAIL, f"{self.label}: {r['pct']:g}%, bar {self.bar:g}%"
        return None


class Repeat:
    """The share of a row's lines that repeat an earlier line of the same key (the same healer on the same corpse) within
    within_s seconds. FAILs at or above max_pct once min_rows lines are seen."""

    def __init__(self, spec: dict):
        self.matcher = Matcher({k: v for k, v in spec.items() if k in ("tag", "where", "contains")})
        self.tag, self.key = spec["tag"], list(spec["key"])
        self.within, self.bar, self.min_rows = float(spec["within_s"]), float(spec["max_pct"]), int(spec.get("min_rows", 1))
        self.label = f"{self.matcher.label} repeats of {'+'.join(self.key)} within {self.within:g} s"
        self.total = self.repeats = 0
        self.last: dict = {}
        self.first_line = self.first_t = None

    def new_run(self):
        self.last = {}

    def feed(self, run, start, t, message, fields):
        if not self.matcher.test(message, fields):
            return
        self.total += 1
        key = tuple(fields.get(k) for k in self.key)
        before = self.last.get(key)
        self.last[key] = t
        if before is not None and (t - before).total_seconds() <= self.within:
            self.repeats += 1
            if self.first_line is None:
                self.first_t, self.first_line = t, quote(message)

    def result(self) -> dict:
        pct = round(100 * self.repeats / self.total, 1) if self.total else None
        return {"row": self.label, "count": self.repeats, "of": self.total, "pct": pct, "bar": self.bar,
                "min_rows": self.min_rows, "line": self.first_line, "first": pcl.stamp(self.first_t) if self.first_t else None}

    def verdict(self):
        r = self.result()
        if self.total < self.min_rows:
            return NOT_SEEN, f"{self.label}: {self.total} lines; the line needs {self.min_rows}"
        if r["pct"] >= self.bar:
            return FAIL, f"{self.label}: {r['pct']:g}%, bar {self.bar:g}%"
        return None


class SumShare:
    """A share of summed fields over a row's lines (#977): sum(num fields) / sum(den fields), in percent, from hourly
    tallies such as ECON_COMMISSION outcome=hour expired= / (delivered= + expired=). A line share can't measure this when
    one event writes two lines (a commission made and then lapsed writes outcome=made and outcome=expired). FAILs at or
    above max_pct once the denominator reaches min_total; less is NOT SEEN."""

    def __init__(self, spec: dict):
        self.matcher = Matcher({k: v for k, v in spec.items() if k in ("tag", "where", "contains")})
        self.tag, self.num, self.den = spec["tag"], list(spec["num"]), list(spec["den"])
        self.bar, self.min_total = float(spec["max_pct"]), float(spec.get("min_total", 1))
        self.label = f"{self.matcher.label} sum({'+'.join(self.num)}) / sum({'+'.join(self.den)})"
        self.lines = 0
        self.top = self.bottom = 0.0

    def feed(self, run, start, t, message, fields):
        if not self.matcher.test(message, fields):
            return
        self.lines += 1
        self.top += sum(pcl.num(fields.get(f), 0.0) for f in self.num)
        self.bottom += sum(pcl.num(fields.get(f), 0.0) for f in self.den)

    def result(self) -> dict:
        pct = round(100 * self.top / self.bottom, 1) if self.bottom else None
        return {"row": self.label, "lines": self.lines, "num": round(self.top, 2), "den": round(self.bottom, 2), "pct": pct,
                "bar": self.bar, "min_total": self.min_total}

    def verdict(self):
        r = self.result()
        if self.bottom < self.min_total:
            return NOT_SEEN, f"{self.label}: a total of {self.bottom:g}; the line needs {self.min_total:g}"
        if r["pct"] >= self.bar:
            return FAIL, f"{self.label}: {r['pct']:g}% ({self.top:g} of {self.bottom:g}), bar {self.bar:g}%"
        return None


class Check:
    def __init__(self, issue: dict, spec: dict):
        self.issue, self.spec = issue, spec
        self.rows = [[Matcher(m) for m in r["any"]] if "any" in r else [Matcher(r)] for r in spec.get("rows", [])]
        self.counts = [Matcher(m) for m in spec.get("count", [])]
        self.never = [Matcher(m) for m in spec.get("never", [])]
        self.rates = [(Matcher(m), float(m["max_per_hour"])) for m in spec.get("rate", [])]
        self.near = [Near(n) for n in spec.get("near", [])]
        self.growth = [Growth(g) for g in spec.get("growth", [])]
        self.shares = [Share(s) for s in spec.get("share", [])]
        self.repeats = [Repeat(r) for r in spec.get("repeat", [])]
        self.sums = [SumShare(x) for x in spec.get("sum_share", [])]

    def matchers(self):
        for group in self.rows:
            yield from group
        yield from self.counts
        yield from self.never
        for m, _ in self.rates:
            yield m
        for s in self.shares:
            yield from s.matchers()

    def feeders(self):
        """What reads lines on its own (by tag): the growth lines and the repeat counts."""
        yield from self.growth
        yield from self.repeats
        yield from self.sums

    def tags(self) -> set:
        tags = {m.tag for m in self.matchers()} | {m.of.tag for m in self.matchers() if m.of is not None}
        tags |= {f.tag for f in self.feeders()} | {n.a.tag for n in self.near} | {n.b.tag for n in self.near}
        return tags

    def judge(self, hours: float) -> dict:
        status, why = PASS, []
        bad = [m for m in self.never if m.count] + [n.hits for n in self.near if n.hits.count]
        short = self.spec.get("min_hours") and hours < float(self.spec["min_hours"])
        # A rate is projected from the run's length, so it is judged only once the run is as long as the line needs;
        # a short run is NOT SEEN (the rate is still shown). A never row FAILs at any length.
        over = [(m, bar) for m, bar in self.rates if hours > 0 and not short and m.count / hours >= bar]
        verdicts = [v for v in (x.verdict() for x in [*self.growth, *self.shares, *self.repeats, *self.sums]) if v is not None]
        failed = [why_ for s, why_ in verdicts if s == FAIL and not short]
        unseen = [why_ for s, why_ in verdicts if s == NOT_SEEN or (s == FAIL and short)]
        if bad or over or failed:
            status = FAIL
            why += [f"must not show: {m.label} ({m.count})" for m in bad]
            why += [f"{m.label}: {m.count / hours:.1f}/h, bar {bar:g}/h" for m, bar in over]
            why += failed
        missing = [g for g in self.rows if not any(m.count >= 1 for m in g)]
        if status != FAIL:
            if not (self.rows or self.near or self.never or self.rates or self.growth or self.shares or self.repeats
                    or self.sums):
                status = IN_GAME
            elif missing or short or unseen:
                status = NOT_SEEN
                if missing:
                    why.append(f"{len(self.rows) - len(missing)}/{len(self.rows)} rows seen; missing: "
                               + "; ".join(" or ".join(m.label for m in g) for g in missing))
                if short:
                    why.append(f"the run is {hours:.1f} h; the line needs {self.spec['min_hours']} h or more")
                why += unseen
        return {
            "issue": self.issue["issue"], "list": self.issue["list"], "id": self.spec["id"], "look": self.spec["look"],
            "status": status, "why": why,
            "rows": [m.as_dict() for g in self.rows for m in g],
            "count": [m.as_dict() for m in self.counts],
            "never": [m.as_dict() for m in self.never] + [n.hits.as_dict() for n in self.near],
            "rate": [dict(m.as_dict(), per_hour=round(m.count / hours, 2) if hours else None, bar=bar)
                     for m, bar in self.rates],
            "growth": [g.result() for g in self.growth],
            "share": [s.result() for s in self.shares],
            "repeat": [r.result() for r in self.repeats],
            "sum_share": [x.result() for x in self.sums],
            "also": self.spec.get("also"), "in_game": self.spec.get("in_game", []),
        }


def build_checks(data: dict) -> list[Check]:
    return [Check(issue, spec) for issue in data["issues"] for spec in issue["checks"]]


# ---- Reading the logs -------------------------------------------------------------------------------------------

class Section:
    def __init__(self, path, line_no):
        self.path, self.line_no = path, line_no
        self.name = self.commit = None
        self.started = False
        self.first_t = self.last_t = None
        self.lines: list = []   # (t, tag, message), only lines whose tag the checklist names


def read_sections(paths, tags: set, year: int) -> list[Section]:
    """One section per server run. The files are given in time order: the server archives server.log daily and above
    100 MB (logconfig.xml), so only a run's first file has its FORK_BUILD, and a file that doesn't open with a server
    start ("Current directory is:") goes on with the previous file's section: its build, its start (growth's warm-up)
    and its join keys. One clock runs across the files, so --year is the first file's year. A first file with no run
    before it stays a section of its own, with no build (not judged)."""
    sections = []
    clock = pcl.Clock(year)
    sec = None
    for path in paths:
        if sec is None:
            sec = Section(path, 1)
            sections.append(sec)
        with open(path, encoding="utf-8", errors="replace") as handle:
            for line_no, raw in enumerate(handle, 1):
                head = pcl.parse_head(raw.lstrip("﻿") if line_no == 1 else raw)
                if head is None:
                    continue
                t = clock.at(*head[:5])
                if t is None:
                    continue
                _level, logger, message = pcl.split_rest(head[5])
                message = message.rstrip("\r\n")
                starts = logger == "DOL.GS.GameServer" and message.startswith("Current directory is:")
                fork = message.startswith("FORK_BUILD ")
                if (starts and sec.first_t is not None) or (fork and (sec.commit is not None or (
                        sec.first_t is not None and not sec.started))):
                    sec = Section(path, line_no)
                    sections.append(sec)
                if starts:
                    sec.started = True
                if fork:
                    fields = pcl.kv(message)
                    sec.name, sec.commit = fields.get("name"), fields.get("commit", "")
                sec.first_t = sec.first_t or t
                sec.last_t = t
                tag = message.split(" ", 1)[0].rstrip(":")
                if tag in tags:
                    sec.lines.append((t, tag, message))
    return [s for s in sections if s.first_t is not None]


def picks(sec: Section, build: str | None, default_name: str) -> bool:
    if sec.commit is None:
        return False
    if build:
        return sec.name == build or (len(build) >= 4 and (sec.commit or "").startswith(build))
    return sec.name == default_name


def judge(data: dict, sections: list[Section]) -> dict:
    checks = build_checks(data)
    by_tag: dict = {}
    of_tag: dict = {}
    feed_tag: dict = {}
    for c in checks:
        for m in c.matchers():
            by_tag.setdefault(m.tag, []).append(m)
            if m.of is not None:
                of_tag.setdefault(m.of.tag, []).append(m)
        for f in c.feeders():
            feed_tag.setdefault(f.tag, []).append(f)
    joined = [m for ms in of_tag.values() for m in ms]
    repeats = [r for c in checks for r in c.repeats]
    nears = [n for c in checks for n in c.near]
    seconds = 0.0
    for run, sec in enumerate(sections):
        seconds += (sec.last_t - sec.first_t).total_seconds()
        for m in joined:            # join values (attempt ids) belong to one server run
            m.keys = set()
        for r in repeats:
            r.new_run()
        for t, tag, message in sec.lines:
            matchers = by_tag.get(tag)
            fields = None
            if tag in of_tag or matchers or tag in feed_tag:
                fields = pcl.kv(message)
            for m in of_tag.get(tag, ()):
                m.note_of(message, fields)
            if matchers:
                for m in matchers:
                    if m.test(message, fields):
                        m.seen(t, message)
            for f in feed_tag.get(tag, ()):
                f.feed(run, sec.first_t, t, message, fields)
            for n in nears:
                if tag in (n.a.tag, n.b.tag):
                    n.feed(t, tag, message, fields if fields is not None else pcl.kv(message))
    hours = seconds / 3600
    results = [c.judge(hours) for c in checks]
    issues = []
    for issue in data["issues"]:
        mine = [r for r in results if r["issue"] == issue["issue"]]
        # Any FAIL fails the issue, any NOT SEEN leaves it unseen; a PASS beside IN GAME lines is a PASS whose screen
        # checks are printed with it; only an issue with nothing but IN GAME lines is IN GAME.
        status = next(s for s in (FAIL, NOT_SEEN, PASS) if any(r["status"] == s for r in mine)) if any(
            r["status"] != IN_GAME for r in mine) else IN_GAME
        issues.append({"issue": issue["issue"], "list": issue["list"], "steps": issue.get("steps"),
                       "bots": issue.get("bots"), "open": issue.get("open"), "status": status, "checks": mine})
    return {"hours": round(hours, 2), "issues": issues}


# ---- Report -----------------------------------------------------------------------------------------------------

def summary_counts(issues):
    return {s: [i["issue"] for i in issues if i["status"] == s] for s in ORDER}


def print_report(data, blocks, unjudged, out=None, brief=False):
    w = (out or sys.stdout).write
    w(f"{data['title']}\n")
    for build, sections, result in blocks:
        w(f"\n=== Build {build[0]} commit {build[1]}: {len(sections)} server run(s), {result['hours']:.1f} h of log ===\n")
        counts = summary_counts(result["issues"])
        w("Summary (issues): " + ", ".join(f"{s} {len(counts[s])}" for s in ORDER) + "\n")
        for s in ORDER:
            if counts[s]:
                w(f"  {s}: " + " ".join(f"#{n}" for n in counts[s]) + "\n")
        for issue in result["issues"]:
            w(f"\n#{issue['issue']} ({issue['steps']}; list #{issue['list']}) - {issue['status']}\n")
            for c in issue["checks"]:
                w(f"  [{c['status']}] {c['id']}: {c['look']}\n")
                for why in c["why"]:
                    w(f"      ! {why}\n")
                if brief:
                    continue
                for kind in ("rows", "never", "rate", "count"):
                    for r in c[kind]:
                        label = {"rows": "row", "never": "never", "rate": "rate", "count": "count"}[kind]
                        extra = f" ({r['per_hour']}/h, bar {r['bar']:g}/h)" if kind == "rate" and r.get("per_hour") is not None else ""
                        w(f"      {label}: {r['row']}: {r['count']}{extra}\n")
                        if r["line"]:
                            w(f"        first {r['first']}: {r['line']}\n")
                for r in c.get("growth", []):
                    rate = "no line yet" if r["per_hour"] is None else f"{r['per_hour']:+g}/h over {r['hours']:g} h"
                    bar = f", bar {r['bar']:g}/h" if r["bar"] is not None else ""
                    w(f"      growth: {r['row']}: {rate} ({r['samples']} samples{bar})\n")
                    if r["top"]:
                        w("        fastest: " + ", ".join(f"{e['name']} {e['per_hour']:+g}/h" for e in r["top"]) + "\n")
                for kind in ("share", "repeat"):
                    for r in c.get(kind, []):
                        pct = "-" if r["pct"] is None else f"{r['pct']:g}%"
                        w(f"      {kind}: {r['row']}: {r['count']} of {r['of']} ({pct}, bar {r['bar']:g}%, "
                          f"needs {r['min_rows']} lines)\n")
                        if r["line"]:
                            w(f"        first {r['first']}: {r['line']}\n")
                for r in c.get("sum_share", []):
                    pct = "-" if r["pct"] is None else f"{r['pct']:g}%"
                    w(f"      sum share: {r['row']}: {r['num']:g} of {r['den']:g} ({pct}, bar {r['bar']:g}%, needs a total of "
                      f"{r['min_total']:g}; {r['lines']} lines)\n")
                if c["also"]:
                    w(f"      also check: {c['also']}\n")
                for item in c["in_game"]:
                    w(f"      in game: {item}\n")
            if issue.get("open") and not brief:
                w(f"  (stays open: {issue['open']})\n")
    if unjudged:
        w("\nNot judged (another build, or no FORK_BUILD line):\n")
        for sec in unjudged:
            w(f"  {sec.path}:{sec.line_no} {pcl.stamp(sec.first_t)}-{pcl.stamp(sec.last_t)} "
              f"build={sec.name or '-'} commit={sec.commit or '-'}\n")


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("logs", nargs="+", type=Path,
                    help="server.log files in time order, archives first (server.2026-12-01.0.log, then server.log)")
    ap.add_argument("--build", help="a FORK_BUILD name or commit prefix (default: the checklist's build)")
    ap.add_argument("--checklist", type=checklist_path, default=CHECKLIST,
                    help="a checklist name (rc3, rc4: source/tools/<name>-checklist.json) or a path; default rc3")
    ap.add_argument("--year", type=int, default=dt.date.today().year, help="the year of the log's first line")
    ap.add_argument("--json", action="store_true")
    ap.add_argument("--brief", action="store_true", help="the summary and one line per check (no rows or evidence)")
    args = ap.parse_args(argv)
    data = json.loads(args.checklist.read_text(encoding="utf-8"))
    tags = set().union(*(c.tags() for c in build_checks(data)))
    sections = read_sections(args.logs, tags, args.year)
    chosen = [s for s in sections if picks(s, args.build, data["build"])]
    unjudged = [s for s in sections if s not in chosen]
    builds: dict = {}
    for sec in chosen:
        builds.setdefault((sec.name, sec.commit), []).append(sec)
    blocks = [(build, secs, judge(data, secs)) for build, secs in builds.items()]
    if args.json:
        json.dump({"title": data["title"], "builds": [
            {"name": b[0], "commit": b[1], "runs": len(s), **r, "summary": summary_counts(r["issues"])}
            for b, s, r in blocks],
            "not_judged": [{"file": str(s.path), "line": s.line_no, "name": s.name, "commit": s.commit}
                           for s in unjudged]}, sys.stdout, indent=1)
        sys.stdout.write("\n")
    else:
        if not blocks:
            sys.stdout.write(f"No FORK_BUILD for {args.build or data['build']} in the log(s): nothing to judge.\n")
        print_report(data, blocks, unjudged, brief=args.brief)
    return 0 if blocks else 2


if __name__ == "__main__":
    sys.exit(main())
