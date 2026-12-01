#!/usr/bin/env python3
"""Issue #924 step 1b: read server logs for signs that bots pass shut keep gates. Read only; logs stay out of git.

    python3 source/tools/keep_gate_log_scan.py runtime/server/logs/server.log runtime/server/logs/warn.log
    python3 source/tools/keep_gate_log_scan.py runtime/server/logs            # every server/warn/error log in it
    python3 source/tools/keep_gate_log_scan.py logs/ --world runtime/data/opendaoc.sqlite3.db --json

It counts, per keep:
* the start-up error "Failed to register door in pathfinding provider" (DoorMgr.RegisterDoor): a gate with no Door
  polygons on the navmesh, which the live mover does not see shut (door id and spot);
* PATH_CLOSED_DOOR_HOLD (Pathfinder.ReportDoorHold): a mover held at a shut gate it can't open (rows, and the holds
  they sum, holdsLastMinute=);
* RVR_KEEP_ROUTE_FAILED and RVR_KEEP_ROUTE_RESTART (keep travel): a keep route that found no way in (by target=);
* a bot of another realm than the keep's gate-holder standing inside the keep while its gate is standing and shut. Only
  BG_STORM_TRACE carries all of that (the bot's spot at=, the lord's spot lordAt= and the gate it storms,
  gate=<id>@x,y,z alive= state=); a stormer is counted "inside" when it stands past the gate toward the lord by more
  than 150 (the wall's depth), within the keep's footprint along that axis (inside_shut_gate). Other RvR rows carry no gate state, so they can't show it.

Without --world the keeps are named by what the rows carry (rvr-keep-N, the door id and region). With --world (a world
database, opened read only) door ids and rvr-keep-N are named after their keep: a door belongs to the nearest keep of
its region within 2,500.

Files: give server.log and warn.log (and rotated copies such as server.log.2026-11-30.0, or older server-*.log /
warn-*.log); a directory gives every server*/warn*/error* log in it. A warning is written to both server.log and
warn.log, so a line seen twice (same stamp and text) counts once. Player names are masked in quoted lines as
rc_checklist.py masks them; bot names are kept.

Exit code: 0 a report was made, 2 no log could be read.
"""
from __future__ import annotations

import argparse
import json
import math
import re
import sqlite3
import sys
from collections import defaultdict
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import played_check_log as pcl  # noqa: E402  (line parsing)
import rc_checklist  # noqa: E402  (name masking)

FAILED_REGISTER = "Failed to register door in pathfinding provider"
FAILED_RE = re.compile(r"\(Id: (-?\d+)\)\s*\(Name: ([^)]*)\)\s*\(Loc: (-?\d+),(-?\d+),(-?\d+)\)\s*"
                       r"\(ZoneId: (\d*)\)\s*\(RegionId: (\d+)\)")
TAGS = ("PATH_CLOSED_DOOR_HOLD", "RVR_KEEP_ROUTE_FAILED", "RVR_KEEP_ROUTE_RESTART", "BG_STORM_TRACE")
GATE_RE = re.compile(r"\bgate=(-?\d+)@(-?\d+),(-?\d+),(-?\d+) alive=(\w+) state=(\w+)")
KEEP_ID_RE = re.compile(r"rvr-keep-(\d+)")
WALL_DEPTH = 150.0
INSIDE_HALF_WIDTH = 600.0
INSIDE_BEYOND_LORD = 300.0
KEEP_REACH = 2500
EXAMPLES = 3
LOG_GLOBS = ("server*.log*", "warn*.log*", "error*.log*")


# ---- Files -------------------------------------------------------------------------------------------------------

def expand(paths: list[str]) -> list[Path]:
    """Files in the order given; a directory gives its server/warn/error logs, oldest rotation first."""
    out: list[Path] = []
    for p in map(Path, paths):
        if p.is_dir():
            found = sorted({f for g in LOG_GLOBS for f in p.glob(g) if f.is_file()}, key=rotation_key)
            out.extend(found)
        elif p.is_file():
            out.append(p)
    seen, unique = set(), []
    for f in out:
        key = f.resolve()
        if key not in seen:
            seen.add(key)
            unique.append(f)
    return unique


def rotation_key(path: Path):
    """server.log.2026-11-30.0 before server.log; files grouped by kind."""
    name = path.name
    kind = name.split(".", 1)[0].split("-", 1)[0]
    m = re.search(r"(\d{4}-\d{2}-\d{2})(?:\.(\d+))?", name)
    return (kind, 0 if m else 1, m.group(1) if m else "", int(m.group(2) or 0) if m else 0, name)


# ---- The world (optional) ----------------------------------------------------------------------------------------

class World:
    """Keep names and door ownership from a world database (read only)."""

    def __init__(self, path: Path | None = None):
        self.keeps: dict[int, tuple[str, int, float, float]] = {}   # id -> (name, region, x, y)
        self.doors: dict[int, int] = {}                             # door id -> keep id
        if path is None:
            return
        db = sqlite3.connect(f"file:{path}?mode=ro", uri=True)
        try:
            zone_region = {z: r for z, r in db.execute("select ZoneID, RegionID from Zones")}
            for kid, name, region, x, y in db.execute("select KeepID, Name, Region, X, Y from [Keep]"):
                self.keeps[int(kid)] = (str(name), int(region), float(x), float(y))
            for did, x, y in db.execute("select InternalID, X, Y from Door"):
                region = zone_region.get(int(did) // 1000000)
                owner = self.owner(region, float(x), float(y))
                if owner is not None:
                    self.doors[int(did)] = owner
        finally:
            db.close()

    def owner(self, region, x: float, y: float):
        best, best_d = None, None
        for kid, (_, kregion, kx, ky) in self.keeps.items():
            if kregion != region or abs(kx - x) >= KEEP_REACH or abs(ky - y) >= KEEP_REACH:
                continue
            d = math.hypot(kx - x, ky - y)
            if best_d is None or d < best_d:
                best, best_d = kid, d
        return best

    def keep_label(self, kid: int) -> str:
        if kid in self.keeps:
            name, region = self.keeps[kid][0], self.keeps[kid][1]
            return f"{name} (rvr-keep-{kid}, r{region})"
        return f"rvr-keep-{kid}"

    def door_keep(self, door_id: int, region) -> str:
        kid = self.doors.get(door_id)
        if kid is not None:
            return self.keep_label(kid)
        return f"door {door_id} (r{region})" if region not in (None, "") else f"door {door_id}"

    def target_keep(self, target: str) -> str:
        m = KEEP_ID_RE.search(target or "")
        return self.keep_label(int(m.group(1))) if m else (target or "-")

    def named_keep(self, name: str, region) -> str:
        for kid, (kname, kregion, _, _) in self.keeps.items():
            if kname == name and (region in (None, "") or str(kregion) == str(region)):
                return self.keep_label(kid)
        return name


# ---- Scanning ----------------------------------------------------------------------------------------------------

class Keep:
    def __init__(self, label: str):
        self.label = label
        self.unregistered: dict[str, str] = {}      # door id -> "x,y,z"
        self.holds = 0
        self.hold_rows = 0
        self.route_failed = 0
        self.route_restart = 0
        self.inside_shut = 0
        self.storm_samples = 0
        self.examples: list[str] = []

    def example(self, stamp: str, message: str):
        if len(self.examples) < EXAMPLES:
            self.examples.append(f"{stamp} {rc_checklist.quote(message)}")

    def as_dict(self) -> dict:
        return {"keep": self.label, "unregistered_doors": [{"door": d, "at": at} for d, at in sorted(self.unregistered.items())],
                "door_hold_rows": self.hold_rows, "door_holds": self.holds, "route_failed": self.route_failed,
                "route_restart": self.route_restart, "inside_while_gate_shut": self.inside_shut,
                "storm_samples": self.storm_samples, "examples": self.examples}


def inside_shut_gate(fields: dict, message: str) -> bool | None:
    """A BG_STORM_TRACE sample: True when the bot stands inside the keep while the gate it storms is standing and shut;
    None when the row carries no gate.

    "Inside" is measured along the gate-to-lord axis: past the gate by more than the wall's depth, no farther than the
    lord plus INSIDE_BEYOND_LORD, and no farther off the axis than INSIDE_HALF_WIDTH. It is a sign to look at, not proof:
    a wall that bends can still put an outside spot within the band. A plain "nearer the lord than the gate" counted bots walking round a battleground keep's
    outside wall: those keeps' outer gates stand about 2,200 from the lord (rc.3: four rows at Dun Abermenai and Dun
    Murdaigean, every one 1,689-4,089 from the gate at the gate's ground height)."""
    m = GATE_RE.search(message)
    at, lord = pcl.point(fields.get("at")), pcl.point(fields.get("lordAt"))
    if not m or at is None or lord is None:
        return None
    gate = (float(m.group(2)), float(m.group(3)))
    alive, state = m.group(5).lower() == "true", m.group(6)
    if not alive or state != "Closed":
        return False
    ax, ay = lord[0] - gate[0], lord[1] - gate[1]
    gate_to_lord = math.hypot(ax, ay)
    if gate_to_lord <= WALL_DEPTH:
        return False
    bx, by = at[0] - gate[0], at[1] - gate[1]
    along = (bx * ax + by * ay) / gate_to_lord
    off_axis = abs(bx * ay - by * ax) / gate_to_lord
    return WALL_DEPTH < along <= gate_to_lord + INSIDE_BEYOND_LORD and off_axis <= INSIDE_HALF_WIDTH


def scan(paths: list[Path], world: World, year: int = 2026) -> tuple[dict[str, Keep], dict]:
    keeps: dict[str, Keep] = {}
    seen: set[tuple[str, str]] = set()
    stats = {"files": [str(p) for p in paths], "lines": 0, "duplicates": 0}

    def keep(label: str) -> Keep:
        if label not in keeps:
            keeps[label] = Keep(label)
        return keeps[label]

    for path in paths:
        with open(path, encoding="utf-8", errors="replace") as handle:
            for line_no, raw in enumerate(handle, 1):
                line = raw.lstrip("﻿") if line_no == 1 else raw
                line = line.rstrip("\r\n")
                head = pcl.parse_head(line)
                if head is not None:
                    stamp = line[:14]
                    _level, _logger, message = pcl.split_rest(head[5])
                else:
                    stamp, message = "-", line
                if FAILED_REGISTER not in message and not any(t in message for t in TAGS):
                    continue
                key = (stamp, message)
                if head is not None and key in seen:
                    stats["duplicates"] += 1
                    continue
                seen.add(key)
                stats["lines"] += 1
                if FAILED_REGISTER in message:
                    m = FAILED_RE.search(message)
                    if not m:
                        continue
                    door, region = int(m.group(1)), m.group(7)
                    k = keep(world.door_keep(door, region))
                    k.unregistered[str(door)] = f"{m.group(3)},{m.group(4)},{m.group(5)}"
                    k.example(stamp, message)
                    continue
                tag = message.split(" ", 1)[0]
                fields = pcl.kv(message)
                if tag == "PATH_CLOSED_DOOR_HOLD":
                    door = fields.get("doorId", "")
                    k = keep(world.door_keep(int(door), fields.get("region")) if door.lstrip("-").isdigit()
                             else f"door ? (r{fields.get('region', '?')})")
                    k.hold_rows += 1
                    k.holds += int(pcl.num(fields.get("holdsLastMinute"), 1))
                    k.example(stamp, message)
                elif tag in ("RVR_KEEP_ROUTE_FAILED", "RVR_KEEP_ROUTE_RESTART"):
                    k = keep(world.target_keep(fields.get("target", "")))
                    if tag == "RVR_KEEP_ROUTE_FAILED":
                        k.route_failed += 1
                    else:
                        k.route_restart += 1
                    k.example(stamp, message)
                elif tag == "BG_STORM_TRACE":
                    inside = inside_shut_gate(fields, message)
                    if inside is None:
                        continue
                    k = keep(world.named_keep(fields.get("keep", "-"), None))
                    k.storm_samples += 1
                    if inside:
                        k.inside_shut += 1
                        k.example(stamp, message)
    return keeps, stats


# ---- Output ------------------------------------------------------------------------------------------------------

def ordered(keeps: dict[str, Keep]) -> list[Keep]:
    return sorted(keeps.values(), key=lambda k: (-(len(k.unregistered) + k.inside_shut + k.route_failed + k.holds), k.label))


def markdown(keeps: dict[str, Keep], stats: dict) -> str:
    out = ["### #924 keep gate log scan (keep_gate_log_scan.py)", "",
           f"{len(stats['files'])} file(s), {stats['lines']} matching line(s), {stats['duplicates']} duplicate(s) "
           "skipped (warnings are in server.log and warn.log).", ""]
    if not keeps:
        out.append("No matching rows: no unregistered door, door hold, keep route failure or stormer inside a shut gate.")
        return "\n".join(out) + "\n"
    out += ["| keep | unregistered doors | door holds (rows) | route failed | route restart | inside, gate shut (storm samples) |",
            "|---|---|---|---|---|---|"]
    for k in ordered(keeps):
        doors = ", ".join(f"{d}@{at}" for d, at in sorted(k.unregistered.items())) or "-"
        out.append(f"| {k.label} | {doors} | {k.holds} ({k.hold_rows}) | {k.route_failed} | {k.route_restart} | "
                   f"{k.inside_shut} ({k.storm_samples}) |")
    out += ["", "First lines (player names masked):", ""]
    for k in ordered(keeps):
        for e in k.examples:
            out.append(f"- {k.label}: `{e}`")
    return "\n".join(out) + "\n"


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("logs", nargs="+", help="server/warn log files or a log directory")
    ap.add_argument("--world", type=Path, help="world database, read only, to name keeps and doors")
    ap.add_argument("--json", action="store_true", help="JSON instead of the markdown table")
    ap.add_argument("--year", type=int, default=2026, help="the logs' year (the stamps have none)")
    args = ap.parse_args(argv)
    paths = expand(args.logs)
    if not paths:
        print("no log file found", file=sys.stderr)
        return 2
    world = World(args.world) if args.world else World()
    keeps, stats = scan(paths, world, args.year)
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(newline="\n")
    if args.json:
        print(json.dumps({"files": stats["files"], "lines": stats["lines"], "duplicates": stats["duplicates"],
                          "keeps": [k.as_dict() for k in ordered(keeps)]}, indent=2))
    else:
        print(markdown(keeps, stats), end="")
    return 0


if __name__ == "__main__":
    sys.exit(main())
