#!/usr/bin/env python3
"""Route recoveries, keep-route failures and sight holds of a server.log, split by spot and by what came before each
one for the same gamebot (issue #766 step 1: the per-spot join (a)-(d) of the #766 diagnosis).

    python3 source/tools/route_recovery_report.py runtime/server/logs/server.log
    python3 source/tools/route_recovery_report.py server.log --build 1226c04e     # one build by name or commit prefix
    python3 source/tools/route_recovery_report.py server.log --region 200 --keep rvr-keep-51
    python3 source/tools/route_recovery_report.py server.log --json

What it prints, per build (FORK_BUILD name and commit; builds are never mixed):
* Route recoveries (AUTONOMOUS_ROUTE_RECOVERY) by region, with the rate per hour and per 1,000 RVR_DECIDE rows (the
  issue's acceptance is a rate per RvR decision), and the busiest spots: region and an 8,192-unit cell of position=,
  with the share that was travel (no target), the path statuses and what came before.
* What came before each one, for the same bot (by id=) within --window seconds (default 180, the diagnosis' 3 min):
    sight_back_off   RVR_SIGHT_BACK_OFF or RVR_SIGHT_RESUME (diagnosis (a), (b)); "aimed at the back-off point" counts
                     the recoveries whose failedDestination= lies within 96 of the back-off's to=
    battlegroup      RVR_DECIDE rule=battlegroup.follow, zerg.join or zerg.anchor (a battlegroup or zerg trail, #599)
    tour_handoff     RVR_DECIDE what=destination from one RvR objective straight to another, or rule=event.ended (#683)
    keep_route       an earlier RVR_KEEP_ROUTE_FAILED or RVR_KEEP_ROUTE_RESTART (the bot was on a keep route)
    death_release    AUTONOMOUS_BOT_DEATH, BOT_GROUP_RELEASE, BOT_GROUP_RELEASE_REROUTE or BOT_RELEASE_RETRY
    door_cap         RVR_SIEGE action=door_cap (#710; the row names the bot, not its id: joined by name)
    crew_release     RVR_SIEGE action=crew_released
    side_ground      AUTONOMOUS_ROUTE_POCKET_ESCAPE ground=side (#845)
  "Right before" is the latest of these; "within the window" counts every kind seen (one row can have several).
  RVR_DECIDE is written only when a decision's value changes, so a trail or destination decided more than the window
  before a row (a long battlegroup trail) reads as none: a longer --window takes it in.
  A spot also says how many side-ground escapes (ground=side, from=) the log has in the same cell.
* Keep-route failures (RVR_KEEP_ROUTE_FAILED) per keep: rows, bots, realms, reasons, the origin cells of from= and what
  came before; --keep lists every origin cell of one keep.
* The sight-hold lengths: a histogram of RVR_SIGHT_RESUME heldSeconds=, by skill tier (the bot's last
  RVR_SIGHT_SIZE_UP tier=), with repeats= and why=.
* Stuck-15m recoveries (AUTONOMOUS_STUCK_15M_RECOVERY) with the number of RVR_SIGHT_BACK_OFF rows the same bot had in
  the 15 minutes before (diagnosis (c)), by goal.

The kinds are read from rows, so they say what came before, not what caused it. Logs stay out of git (AGENTS.md). Player
names are masked as rc_checklist.py masks them (player=, account=, owner=, guest=), and so is a killer that was a
player; every name the log gives in a player= or guest= field is masked anywhere in a quoted line, a quoted recovery's
target= is masked, and the tables name no bot or player.

Give every file of a run in time order, the first (the one with FORK_BUILD) first: the server archives server.log daily
and above 100 MB, and a file that doesn't open with a server start counts as the previous file's run. A run whose
FORK_BUILD isn't among the files is listed as not judged, never mixed with a build. --year is the first file's year.

Exit code: 0 a report was made, 2 nothing to report (no route row, or no section of the build asked).
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import math
import re
import statistics
import sys
from collections import Counter, defaultdict, deque
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import played_check_log as pcl  # noqa: E402  (line parsing, the clock)
import rc_checklist as rc  # noqa: E402  (name masking)

CELL = 8192
WINDOW_S = 180
STUCK_WINDOW_S = 15 * 60
AIMED_WITHIN = 96            # the keep plan's replan distance; a failedDestination this close is the back-off point
HELD_BUCKETS = ((0, 30), (30, 60), (60, 120), (120, 180), (180, 240), (240, 300), (300, 600), (600, None))
KINDS = ("sight_back_off", "battlegroup", "tour_handoff", "keep_route", "death_release", "door_cap", "crew_release",
         "side_ground")
NONE = "none"
TARGETS = {"AUTONOMOUS_ROUTE_RECOVERY", "RVR_KEEP_ROUTE_FAILED", "AUTONOMOUS_STUCK_15M_RECOVERY"}
PRECURSORS = {"RVR_SIGHT_BACK_OFF", "RVR_SIGHT_RESUME", "RVR_SIGHT_SIZE_UP", "RVR_DECIDE", "RVR_KEEP_ROUTE_RESTART",
              "AUTONOMOUS_BOT_DEATH", "BOT_GROUP_RELEASE", "BOT_GROUP_RELEASE_REROUTE", "BOT_RELEASE_RETRY", "RVR_SIEGE",
              "AUTONOMOUS_ROUTE_POCKET_ESCAPE"}
TRAIL_RULES = {"battlegroup.follow", "zerg.join", "zerg.anchor"}
EMPTY = {"", "-", "none", "null"}
DEATH_TAGS = {"AUTONOMOUS_BOT_DEATH", "BOT_GROUP_RELEASE", "BOT_GROUP_RELEASE_REROUTE", "BOT_RELEASE_RETRY"}
VECTOR_RE = re.compile(r"<\s*(-?[\d.]+),\s*(-?[\d.]+),\s*(-?[\d.]+)\s*>")
KILLER_PLAYER_RE = re.compile(r'\bkiller=("[^"]*"|\S+)')
KILLER_KIND_PLAYER_RE = re.compile(r"\bkillerKind=(game)?player\b", re.IGNORECASE)
TARGET_RE = re.compile(r'\btarget=("[^"]*"|\S+)')
PLAYER_FIELD_RE = re.compile(r'\b(player|guest)=("[^"]+"|[^\s"]+)')
NOT_NAMES = {"none", "null", "true", "false", "yes", "no", "albion", "midgard", "hibernia", "player", "<player>"}


# ---- Fields ---------------------------------------------------------------------------------------------------------

def xy(value):
    """(x, y) of '1,2,3', 'region:1,2,3' or '<1, 2, 3>' (a .NET Vector3), else None."""
    if value is None:
        return None
    text = str(value)
    m = VECTOR_RE.search(text)
    if m:
        return float(m.group(1)), float(m.group(2))
    parts = text.split(":")[-1].split(",")
    try:
        return float(parts[0]), float(parts[1])
    except (ValueError, IndexError):
        return None


def keep_from(message: str):
    """RVR_KEEP_ROUTE_FAILED writes from= as a Vector3 with spaces ('<590000, 350000, 6000>'), which kv() cuts short."""
    m = re.search(r"\bfrom=" + VECTOR_RE.pattern, message)
    return (float(m.group(1)), float(m.group(2))) if m else xy(pcl.kv(message).get("from"))


def region_of(fields: dict, value=None):
    r = fields.get("region")
    if r is None and value and ":" in str(value):
        r = str(value).split(":")[0]
    try:
        return int(float(r))
    except (TypeError, ValueError):
        return None


def cell_of(p, size=CELL):
    return None if p is None else (int(math.floor(p[0] / size)) * size, int(math.floor(p[1] / size)) * size)


def cell_text(region, cell, size=CELL) -> str:
    if cell is None:
        return f"region {region}, no position"
    return f"region {region} x {cell[0]}-{cell[0] + size} y {cell[1]}-{cell[1] + size}"


# ---- Masking --------------------------------------------------------------------------------------------------------

class Masker:
    """rc_checklist.quote, plus a killer that was a player, plus every name the log gives as a player's."""

    def __init__(self):
        self.names: set = set()

    def learn(self, message: str):
        # player= and guest= only: owner= also names a pet's bot or a keep's realm, and some rows count players there.
        for m in PLAYER_FIELD_RE.finditer(message):
            value = m.group(2).strip('"')
            if len(value) >= 3 and value[0].isalpha() and value.lower() not in NOT_NAMES:
                self.names.add(value)

    def __call__(self, message: str) -> str:
        text = rc.quote(message)
        if KILLER_KIND_PLAYER_RE.search(text):   # AutonomousDeathDiagnostics.KillerKind writes "player"
            text = KILLER_PLAYER_RE.sub("killer=<player>", text)
        for name in sorted(self.names, key=len, reverse=True):
            text = re.sub(rf"(?<![\w]){re.escape(name)}(?![\w])", "<player>", text)
        return text


# ---- Reading --------------------------------------------------------------------------------------------------------

class Build:
    """Everything counted for one build (FORK_BUILD name and commit), over all its sections."""

    def __init__(self, name, commit, masker=None, judged=True, where=None):
        self.name, self.commit = name, commit
        self.judged, self.where = judged, where   # judged=False: a section with no FORK_BUILD, at file:line `where`
        self.key = (name, commit) if judged else ("before-FORK_BUILD", where)
        self.masker = masker or Masker()   # lines are masked when reported, after every player name is known
        self.seconds = 0.0
        self.sections = 0
        self.decides = 0
        self.recoveries: list = []      # dicts
        self.keep_failures: list = []
        self.stucks: list = []
        self.resumes: list = []
        self.side_cells: Counter = Counter()   # (region, cell) of ground=side escapes' from=

    def absorb(self, other: "Build"):
        self.seconds += other.seconds
        self.sections += other.sections
        self.decides += other.decides
        for name in ("recoveries", "keep_failures", "stucks", "resumes"):
            getattr(self, name).extend(getattr(other, name))
        self.side_cells.update(other.side_cells)


class Section:
    """Per-bot history of one server process (never carried across a restart)."""

    def __init__(self, window, stuck_window):
        self.window, self.stuck_window = window, stuck_window
        self.recent: dict = defaultdict(deque)        # id -> (t, kind, detail)
        self.back_offs: dict = defaultdict(deque)     # id -> t (for the 15-minute stuck join)
        self.names: dict = {}                         # bot name -> id
        self.tier: dict = {}                          # id -> last RVR_SIGHT_SIZE_UP tier
        self.destination: dict = {}                   # id -> last RVR_DECIDE what=destination to=
        self.first_t = self.last_t = None
        self.where = None                             # file:line of the section's first line

    def note(self, bot, t, kind, detail=None):
        if bot is None:
            return
        q = self.recent[bot]
        q.append((t, kind, detail))
        while q and (t - q[0][0]).total_seconds() > self.window:
            q.popleft()

    def before(self, bot, t):
        """The kinds seen for this bot within the window before t, latest first, with their details."""
        q = self.recent.get(bot)
        if not q:
            return []
        return [(k, d, (t - s).total_seconds()) for s, k, d in reversed(q) if 0 <= (t - s).total_seconds() <= self.window]

    def back_offs_before(self, bot, t) -> int:
        q = self.back_offs.get(bot)
        if not q:
            return 0
        while q and (t - q[0]).total_seconds() > self.stuck_window:
            q.popleft()
        return sum(1 for s in q if 0 <= (t - s).total_seconds() <= self.stuck_window)


def bot_id(fields: dict, sec: Section):
    i = fields.get("id")
    if i and i not in EMPTY:
        if fields.get("bot"):
            sec.names[fields["bot"]] = i
        return i
    return sec.names.get(fields.get("bot"))


def join(sec: Section, bot, t) -> dict:
    seen = sec.before(bot, t)
    kinds = []
    for k, _d, _s in seen:
        if k not in kinds:
            kinds.append(k)
    return {"before": kinds[0] if kinds else NONE, "within": kinds, "seen": seen}


def read(paths, year, window=WINDOW_S, stuck_window=STUCK_WINDOW_S, masker=None):
    """Builds in order of first appearance: one per FORK_BUILD (name, commit), and one per section that has no FORK_BUILD
    (judged=False, keyed by the file and line it starts at, never merged with another).

    The files are one run's in time order. The server archives server.log daily and above 100 MB (logconfig.xml), so
    only a run's first file has its FORK_BUILD: a file that doesn't open with a server start ("Current directory is:")
    goes on with the previous file's section, its build and its per-bot history. One clock runs across the files, so
    --year is the first file's year and a run that crosses New Year counts on."""
    masker = masker or Masker()
    builds: dict = {}
    wanted = TARGETS | PRECURSORS | {"FORK_BUILD"}
    clock = pcl.Clock(year)
    state = {"sec": Section(window, stuck_window), "build": None, "named": False}

    def close():
        sec, build = state["sec"], state["build"]
        if sec.first_t is not None and build is not None:
            build.seconds += (sec.last_t - sec.first_t).total_seconds()
            build.sections += 1

    for path in paths:
        with open(path, encoding="utf-8", errors="replace") as handle:
            for line_no, raw in enumerate(handle, 1):
                head = pcl.parse_head(raw.lstrip("\ufeff") if line_no == 1 else raw)
                if head is None:
                    continue
                t = clock.at(*head[:5])
                if t is None:
                    continue
                _level, logger, message = pcl.split_rest(head[5])
                message = message.rstrip("\r\n")
                if "player=" in message or "guest=" in message:
                    masker.learn(message)
                starts = logger == "DOL.GS.GameServer" and message.startswith("Current directory is:")
                tag = message.split(" ", 1)[0].rstrip(":")
                fork = tag == "FORK_BUILD"
                sec = state["sec"]
                # A new section at each server start, and at a second FORK_BUILD in one process (as rc_checklist).
                if (starts and sec.first_t is not None) or (fork and state["named"]):
                    close()
                    sec = state["sec"] = Section(window, stuck_window)
                    state["build"], state["named"] = None, False
                if fork:
                    f = pcl.kv(message)
                    key = (f.get("name", "?"), f.get("commit", "?"))
                    named = builds.setdefault(key, Build(*key, masker))
                    unbuilt = state["build"]
                    if unbuilt is not None and not unbuilt.judged:
                        # Rows of this process logged before its FORK_BUILD belong to that build.
                        named.absorb(unbuilt)
                        builds.pop(unbuilt.key, None)
                    state["build"], state["named"] = named, True
                if sec.first_t is None:
                    sec.first_t, sec.where = t, f"{path}:{line_no}"
                sec.last_t = t
                if state["build"] is None:
                    unbuilt = Build("before-FORK_BUILD", "-", masker, judged=False, where=sec.where)
                    builds[unbuilt.key] = unbuilt
                    state["build"] = unbuilt
                if fork or tag not in wanted:
                    continue
                feed(state["build"], sec, t, tag, message)
    close()
    return list(builds.values())


def feed(build: Build, sec: Section, t, tag, message):
    f = pcl.kv(message)
    bot = bot_id(f, sec)
    if tag == "RVR_DECIDE":
        build.decides += 1
        rule, what = f.get("rule", ""), f.get("what", "")
        if rule in TRAIL_RULES:
            sec.note(bot, t, "battlegroup", rule)
        elif rule == "event.ended":
            sec.note(bot, t, "tour_handoff", rule)
        elif what == "destination":
            old, new = f.get("from", "-"), f.get("to", "-")
            if old not in EMPTY and new not in EMPTY and old != new:
                sec.note(bot, t, "tour_handoff", f"{old}->{new}")
        return
    if tag == "RVR_SIGHT_SIZE_UP":
        if bot and f.get("tier"):
            sec.tier[bot] = f["tier"]
        return
    if tag == "RVR_SIGHT_BACK_OFF":
        sec.note(bot, t, "sight_back_off", xy(f.get("to")))
        if bot:
            sec.back_offs[bot].append(t)
        return
    if tag == "RVR_SIGHT_RESUME":
        sec.note(bot, t, "sight_back_off", None)
        build.resumes.append({
            "t": t, "region": region_of(f), "why": f.get("why", "?"), "repeats": int(pcl.num(f.get("repeats"), 0)),
            "held": pcl.num(f.get("heldSeconds"), None), "tier": sec.tier.get(bot, "unknown")})
        return
    if tag == "RVR_KEEP_ROUTE_RESTART":
        sec.note(bot, t, "keep_route", f.get("target"))
        return
    if tag in DEATH_TAGS:
        sec.note(bot, t, "death_release", tag)
        return
    if tag == "RVR_SIEGE":
        action = f.get("action")
        if action == "door_cap":
            sec.note(bot, t, "door_cap", f.get("keep"))
        elif action == "crew_released":
            sec.note(bot, t, "crew_release", f.get("keep") or f.get("target"))
        return
    if tag == "AUTONOMOUS_ROUTE_POCKET_ESCAPE":
        if f.get("ground") == "side":
            sec.note(bot, t, "side_ground", None)
            p = xy(f.get("from"))
            build.side_cells[(region_of(f, f.get("from")), cell_of(p))] += 1
        return
    if tag == "AUTONOMOUS_ROUTE_RECOVERY":
        j = join(sec, bot, t)
        failed = xy(f.get("failedDestination"))
        aimed = any(k == "sight_back_off" and d is not None and failed is not None and
                    math.hypot(failed[0] - d[0], failed[1] - d[1]) <= AIMED_WITHIN for k, d, _s in j["seen"])
        p = xy(f.get("position"))
        build.recoveries.append({
            "t": t, "bot": bot, "region": region_of(f), "cell": cell_of(p), "status": f.get("pathStatus", "?"),
            "travel": (f.get("target") or "") in EMPTY, "before": j["before"], "within": j["within"],
            "aimed_at_back_off": aimed, "line": message})
        return
    if tag == "RVR_KEEP_ROUTE_FAILED":
        j = join(sec, bot, t)
        sec.note(bot, t, "keep_route", f.get("target"))   # after the join: a failure is not its own "before"
        p = keep_from(message)
        build.keep_failures.append({
            "t": t, "bot": bot, "keep": f.get("target", "?"), "realm": f.get("realm", "?"), "region": region_of(f),
            "cell": cell_of(p), "reason": f.get("reason", "?"), "before": j["before"], "within": j["within"],
            "line": message})
        return
    if tag == "AUTONOMOUS_STUCK_15M_RECOVERY":
        frm = f.get("from")
        build.stucks.append({
            "t": t, "bot": bot, "goal": f.get("goal", "?"), "region": region_of({}, frm), "cell": cell_of(xy(frm)),
            "back_offs_15m": sec.back_offs_before(bot, t), "line": message})


# ---- Summaries ------------------------------------------------------------------------------------------------------

def bucket_label(low, high) -> str:
    return f"{low}+ s" if high is None else f"{low}-{high} s"


def held_histogram(values) -> dict:
    out = {bucket_label(lo, hi): 0 for lo, hi in HELD_BUCKETS}
    for v in values:
        for lo, hi in HELD_BUCKETS:
            if v >= lo and (hi is None or v < hi):
                out[bucket_label(lo, hi)] += 1
                break
    return out


def percentile(values, share):
    values = sorted(values)
    if not values:
        return None
    return values[min(len(values) - 1, int(math.ceil(share * len(values))) - 1)]


def kinds_table(rows) -> dict:
    before = Counter(r["before"] for r in rows)
    within = Counter(k for r in rows for k in (r["within"] or [NONE]))
    return {k: {"right_before": before.get(k, 0), "within_window": within.get(k, 0)} for k in (*KINDS, NONE)
            if before.get(k) or within.get(k)}


def summarize(build: Build, top=10, region=None, keep=None, window=WINDOW_S) -> dict:
    hours = build.seconds / 3600
    rec = [r for r in build.recoveries if region is None or r["region"] == region]
    per = lambda n: round(n / hours, 1) if hours > 0 else None             # noqa: E731
    per_k = lambda n: round(1000 * n / build.decides, 2) if build.decides else None   # noqa: E731

    regions = []
    for reg, n in Counter(r["region"] for r in build.recoveries).most_common():
        regions.append({"region": reg, "rows": n, "per_hour": per(n), "per_1000_decides": per_k(n),
                        "travel": sum(1 for r in build.recoveries if r["region"] == reg and r["travel"])})

    spots = []
    by_spot = defaultdict(list)
    for r in rec:
        by_spot[(r["region"], r["cell"])].append(r)
    for (reg, cell), rows in sorted(by_spot.items(), key=lambda kv_: -len(kv_[1]))[:top]:
        spots.append({
            "region": reg, "cell": list(cell) if cell else None, "where": cell_text(reg, cell), "rows": len(rows),
            "bots": len({r["bot"] for r in rows}), "travel": sum(1 for r in rows if r["travel"]),
            "status": dict(Counter(r["status"] for r in rows).most_common(3)),
            "before": dict(Counter(r["before"] for r in rows).most_common()),
            "side_ground_escapes_in_cell": build.side_cells.get((reg, cell), 0)})

    examples = {}
    for r in rec:
        # target= is a name field (LOG-ROWS.md): it may name the player, so a quoted example never shows it.
        examples.setdefault(r["before"], TARGET_RE.sub(
            lambda m: m.group(0) if m.group(1) in ('""', "-") else "target=<name>", build.masker(r["line"])))

    keeps = []
    by_keep = defaultdict(list)
    for k in build.keep_failures:
        by_keep[k["keep"]].append(k)
    chosen = sorted(by_keep.items(), key=lambda kv_: -len(kv_[1]))
    if keep:
        chosen = [(keep, by_keep.get(keep, []))] + [c for c in chosen if c[0] != keep]
    for name, rows in chosen[:max(top, 1)]:
        cells = Counter((r["region"], r["cell"]) for r in rows).most_common(None if name == keep else 3)
        keeps.append({
            "keep": name, "rows": len(rows), "per_1000_decides": per_k(len(rows)), "bots": len({r["bot"] for r in rows}),
            "realms": dict(Counter(r["realm"] for r in rows).most_common()),
            "reasons": dict(Counter(r["reason"] for r in rows).most_common(3)),
            "origins": [{"where": cell_text(reg, cell), "rows": n} for (reg, cell), n in cells],
            "before": dict(Counter(r["before"] for r in rows).most_common()),
            "example": build.masker(rows[0]["line"]) if rows else None})

    held = [r["held"] for r in build.resumes if r["held"] is not None and (region is None or r["region"] == region)]
    resumes = [r for r in build.resumes if region is None or r["region"] == region]
    tiers = {}
    for tier in sorted({r["tier"] for r in resumes}):
        values = [r["held"] for r in resumes if r["tier"] == tier and r["held"] is not None]
        tiers[tier] = {"rows": len(values), "median": statistics.median(values) if values else None,
                       "p90": percentile(values, 0.9), "max": max(values) if values else None,
                       "histogram": held_histogram(values)}

    stuck = [s for s in build.stucks if region is None or s["region"] == region]
    goals = []
    for goal, n in Counter(s["goal"] for s in stuck).most_common(top):
        mine = [s for s in stuck if s["goal"] == goal]
        goals.append({"goal": build.masker(goal), "rows": n, "with_back_off": sum(1 for s in mine if s["back_offs_15m"]),
                      "back_offs": sum(s["back_offs_15m"] for s in mine)})

    return {
        "build": build.name, "commit": build.commit, "runs": build.sections, "hours": round(hours, 2),
        "rvr_decides": build.decides, "window_seconds": window, "region_filter": region,
        "recoveries": {
            "rows": len(rec), "aimed_at_back_off": sum(1 for r in rec if r["aimed_at_back_off"]),
            "by_region": regions, "kinds": kinds_table(rec), "spots": spots, "examples": examples},
        "keep_failures": {"rows": len(build.keep_failures), "kinds": kinds_table(build.keep_failures), "keeps": keeps},
        "sight_holds": {
            "rows": len(resumes), "median": statistics.median(held) if held else None, "p90": percentile(held, 0.9),
            "max": max(held) if held else None, "histogram": held_histogram(held), "by_tier": tiers,
            "repeats": dict(sorted(Counter(min(r["repeats"], 10) for r in resumes).items())),
            "why": dict(Counter(r["why"] for r in resumes).most_common())},
        "stuck_15m": {
            "rows": len(stuck), "with_back_off": sum(1 for s in stuck if s["back_offs_15m"]),
            "back_off_counts": dict(sorted(Counter(min(s["back_offs_15m"], 10) for s in stuck).items())),
            "goals": goals},
    }


# ---- Report ---------------------------------------------------------------------------------------------------------

def fmt(value) -> str:
    if value is None:
        return "-"
    return f"{value:g}" if isinstance(value, float) else str(value)


def counts(d: dict) -> str:
    return ", ".join(f"{k}: {v}" for k, v in d.items()) or "-"


def print_report(blocks, out=None):
    w = (out or sys.stdout).write
    for s in blocks:
        w(f"\n=== Build {s['build']} commit {s['commit']}: {s['runs']} server run(s), {s['hours']:.1f} h of log, "
          f"{s['rvr_decides']} RVR_DECIDE rows ===\n")
        if s["region_filter"] is not None:
            w(f"(spots, sight holds and stuck rows: region {s['region_filter']} only)\n")
        r = s["recoveries"]
        w(f"\n## Route recoveries (AUTONOMOUS_ROUTE_RECOVERY): {r['rows']}\n")
        w("By region:\n")
        for g in r["by_region"]:
            w(f"  - region {g['region']}: **{g['rows']}** ({fmt(g['per_hour'])}/h, {fmt(g['per_1000_decides'])} per 1,000 "
              f"RVR_DECIDE), travel (no target) {g['travel']}\n")
        w(f"What came before (same bot, {s['window_seconds']} s window):\n")
        for k, v in r["kinds"].items():
            w(f"  - **{k}**: right before {v['right_before']}, within the window {v['within_window']}\n")
        w(f"  - aimed at the back-off point (failedDestination within {AIMED_WITHIN} of to=): {r['aimed_at_back_off']}\n")
        w("Busiest spots:\n")
        for p in r["spots"]:
            w(f"  - **{p['where']}**: {p['rows']} rows, {p['bots']} bots, travel {p['travel']}; status {counts(p['status'])}; "
              f"before {counts(p['before'])}"
              + (f"; side-ground escapes in this cell {p['side_ground_escapes_in_cell']}" if p["side_ground_escapes_in_cell"] else "")
              + "\n")
        for k, line in r["examples"].items():
            w(f"  e.g. ({k}) {line}\n")

        k = s["keep_failures"]
        w(f"\n## Keep-route failures (RVR_KEEP_ROUTE_FAILED): {k['rows']}\n")
        for name, v in k["kinds"].items():
            w(f"  - **{name}**: right before {v['right_before']}, within the window {v['within_window']}\n")
        for keep in k["keeps"]:
            w(f"  - **{keep['keep']}**: {keep['rows']} rows ({fmt(keep['per_1000_decides'])} per 1,000 RVR_DECIDE), "
              f"{keep['bots']} bots; realms {counts(keep['realms'])}; reasons {counts(keep['reasons'])}; "
              f"before {counts(keep['before'])}\n")
            for o in keep["origins"]:
                w(f"      from {o['where']}: {o['rows']}\n")

        h = s["sight_holds"]
        w(f"\n## Sight holds (RVR_SIGHT_RESUME heldSeconds=): {h['rows']}; median {fmt(h['median'])} s, "
          f"p90 {fmt(h['p90'])} s, max {fmt(h['max'])} s\n")
        peak = max(h["histogram"].values(), default=0) or 1
        for label, n in h["histogram"].items():
            w(f"  {label:>10} {n:>7} {'#' * round(40 * n / peak)}\n")
        for tier, v in h["by_tier"].items():
            w(f"  - tier **{tier}**: {v['rows']} holds, median {fmt(v['median'])} s, p90 {fmt(v['p90'])} s, "
              f"max {fmt(v['max'])} s\n")
        w(f"  - repeats= (10 = 10 or more): {counts(h['repeats'])}\n")
        w(f"  - why=: {counts(h['why'])}\n")

        st = s["stuck_15m"]
        w(f"\n## Stuck-15m recoveries (AUTONOMOUS_STUCK_15M_RECOVERY): {st['rows']}; "
          f"with a sight back-off in the 15 min before: {st['with_back_off']}\n")
        w(f"  - back-offs in the 15 min before (10 = 10 or more): {counts(st['back_off_counts'])}\n")
        for g in st["goals"]:
            w(f"  - {g['goal']}: {g['rows']} ({g['with_back_off']} after a back-off, {g['back_offs']} back-offs)\n")


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("logs", nargs="+", type=Path, help="server.log files, in time order")
    ap.add_argument("--build", help="a FORK_BUILD name or commit prefix (default: every build, each on its own)")
    ap.add_argument("--year", type=int, default=dt.date.today().year,
                    help="the year of the first file's first line (the clock counts on across files and New Year)")
    ap.add_argument("--window", type=int, default=WINDOW_S, help="seconds before a row that count as 'before' (180)")
    ap.add_argument("--region", type=int, help="spots, sight holds and stuck rows of one region only")
    ap.add_argument("--keep", help="a keep id (rvr-keep-51) to list first, with every origin cell")
    ap.add_argument("--top", type=int, default=10, help="spots, keeps and goals listed (10)")
    ap.add_argument("--json", action="store_true")
    args = ap.parse_args(argv)
    builds = [b for b in read(args.logs, args.year, window=args.window)
              if b.recoveries or b.keep_failures or b.resumes or b.stucks]
    # A section with no FORK_BUILD is never judged and never merged with another (the build it came from is unknown).
    unjudged = [b for b in builds if not b.judged]
    builds = [b for b in builds if b.judged]
    if args.build:
        builds = [b for b in builds if b.name == args.build or (len(args.build) >= 4 and (b.commit or "").startswith(args.build))]
    blocks = [summarize(b, top=args.top, region=args.region, keep=args.keep, window=args.window) for b in builds]
    not_judged = [{"where": b.where, "recoveries": len(b.recoveries), "keep_failures": len(b.keep_failures),
                   "sight_resumes": len(b.resumes), "stuck_15m": len(b.stucks)} for b in unjudged]
    if args.json:
        json.dump({"builds": blocks, "not_judged": not_judged}, sys.stdout, indent=1, default=str)
        sys.stdout.write("\n")
    else:
        if not blocks:
            sys.stdout.write("No route row (AUTONOMOUS_ROUTE_RECOVERY, RVR_KEEP_ROUTE_FAILED, RVR_SIGHT_RESUME, "
                             "AUTONOMOUS_STUCK_15M_RECOVERY) in the log(s)" + (f" for {args.build}" if args.build else "")
                             + ".\n")
        print_report(blocks)
        if not_judged:
            sys.stdout.write("\nNot judged (no FORK_BUILD for the run; give its first file before it):\n")
            for n in not_judged:
                sys.stdout.write(f"  - {n['where']}: recoveries {n['recoveries']}, keep failures {n['keep_failures']}, "
                                 f"sight resumes {n['sight_resumes']}, stuck-15m {n['stuck_15m']}\n")
    return 0 if blocks else 2


if __name__ == "__main__":
    sys.exit(main())
