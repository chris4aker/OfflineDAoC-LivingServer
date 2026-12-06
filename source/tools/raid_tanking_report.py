#!/usr/bin/env python3
"""#828 step 5: who held the raid bosses, and at what cost, against a baseline (docs/RAID-ATTEMPT-ROWS.md, "Step 5").

    python source/tools/raid_tanking_report.py <server logs...> [--baseline <older server logs...>]

Reads the raid rows of a run (RAID_ATTEMPT, RAID_ATTEMPT_END, RAID_DEATH, and with the diagnostics switch RAID_THREAT and
RAID_ROLE_TOTALS) and RAID_HEALER_POWER, and prints, beside the baseline:
- the boss's new holders by role and why the target changed (taunt, threat, death, mechanic), per attempt;
- per role: the share of the time the boss held it, taunts, healing and the overheal share, deaths, and the time the boss
  held it under 40% health (lowMs=, #828 step 5);
- tank deaths per attempt and the tanks' time under 40% (the owner's answer A on #978's 50% / 80% heal-hold lines stands
  unless tank deaths go up; then the question moves to B, 65%);
- RAID_HEALER_POWER tankHeld= (heal turns held on a tank, #828 step 4);
- per boss: attempts, kills, wipes, break-offs and tank deaths.

Without --baseline the baseline is rc.2's 25 h report (#709, build 4f5a2aaf, 353 raid attempts), the figures #828 quotes: it
has no lowMs, tankHeld or tank deaths. Numbers are what the logs say: a run is a test (or a PC log), and the report says
which build each side came from. Logging only: it reads files and writes nothing.
"""
from __future__ import annotations

import argparse
import sys
from collections import Counter, defaultdict
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
from living_report_sections._raid import ROLES, attempts, count  # noqa: E402
from living_report_sections._util import fields, table, tag  # noqa: E402
from raid_postmortem import read  # noqa: E402

HOLDERS = ROLES + ("pet", "raider", "other", "none")
WHYS = ("taunt", "threat", "death", "mechanic")

# rc.2's 25.4 h report (#709, build 4f5a2aaf), as #828 quotes it.
RC2 = {
    "label": "rc.2 (4f5a2aaf, #709)",
    "builds": ["4f5a2aa"],
    "attempts": 353,
    "threat_changes": 6037,
    "to": {"healer": 1825, "tank": 1771, "attacker": 1104},
    "why": {"threat": 4115, "death": 1846, "mechanic": 60, "taunt": 16},
    "overheal_share": 0.44,
}


def summarise(lines) -> dict:
    """The step 5 figures of one log set (pure). Unknown figures are None, never 0."""
    found = [a for a in attempts(lines) if a.pull or a.end]
    to, why = Counter(), Counter()
    changes = 0
    role = {r: Counter() for r in ROLES}
    diag_attempts = 0
    low_known = False
    tank_deaths = 0
    deaths = Counter()
    bosses: dict[str, Counter] = defaultdict(Counter)
    builds = Counter()
    for a in found:
        if a.pull.get("build"):
            builds[a.pull["build"]] += 1
        b = bosses[a.boss]
        b["attempts"] += 1
        b[a.outcome] += 1
        for _, d in a.deaths:
            deaths[d.get("role", "-")] += 1
            if d.get("role") == "tank":
                tank_deaths += 1
                b["tank deaths"] += 1
        for _, t in a.threats:
            changes += 1
            to[t.get("to", "-")] += 1
            why[t.get("why", "-")] += 1
        if a.roles:
            diag_attempts += 1
        for _, f in a.roles:
            r = f.get("role")
            if r not in role:
                continue
            for key in ("raiders", "healed", "overheal", "deaths", "taunts", "heldMs", "lowMs"):
                value = count(f.get(key))
                if value is not None:
                    role[r][key] += value
            if count(f.get("lowMs")) is not None:
                low_known = True
    tank_held = None
    for line in lines:
        if tag(line) == "RAID_HEALER_POWER":
            value = count(fields(line).get("tankHeld"))
            if value is not None:
                tank_held = (tank_held or 0) + value
    healed = sum(role[r]["healed"] for r in ROLES)
    overheal = sum(role[r]["overheal"] for r in ROLES)
    held = sum(role[r]["heldMs"] for r in ROLES)
    return {
        "label": None,
        "builds": [b for b, _ in builds.most_common()],
        "attempts": len(found),
        "diag_attempts": diag_attempts,
        "threat_changes": changes if diag_attempts or changes else None,
        "to": dict(to),
        "why": dict(why),
        "roles": {r: dict(role[r]) for r in ROLES} if diag_attempts else None,
        "held_ms": held if diag_attempts else None,
        "overheal_share": overheal / (healed + overheal) if healed + overheal else None,
        "low_known": low_known,
        "tank_deaths": tank_deaths,
        "deaths": dict(deaths),
        "tank_held": tank_held,
        "bosses": {k: dict(v) for k, v in bosses.items()},
    }


def per(value, n):
    return None if value is None or not n else value / n


def fmt(value, digits=2) -> str:
    if value is None:
        return "-"
    if isinstance(value, float):
        return f"{value:.{digits}f}"
    return str(value)


def share(value) -> str:
    return "-" if value is None else f"{100 * value:.0f}%"


def tank_low_share(s: dict):
    """The tanks' time under 40% as a share of the time the boss held them (None when not logged)."""
    if not s.get("roles") or not s.get("low_known"):
        return None
    tank = s["roles"]["tank"]
    return per(tank.get("lowMs", 0), tank.get("heldMs", 0))


def compare_tank_deaths(run: dict, base: dict) -> str:
    """The owner's A/B line (#978: keep the hold at 50% unless tank deaths go up). Pure."""
    now = per(run.get("tank_deaths"), run.get("attempts"))
    before = per(base.get("tank_deaths"), base.get("attempts"))
    if now is None:
        return "Tank deaths per attempt: no attempts in the run."
    if before is None:
        return (f"Tank deaths per attempt: {now:.2f}; the baseline has no tank-death count, so give the step 5 check a "
                f"baseline log (--baseline).")
    verdict = "up" if now > before else "not up"
    return (f"Tank deaths per attempt: {now:.2f} against {before:.2f}: **{verdict}**. The owner's answer A (hold at 50%, "
            f"projection at 80%) stands while this is not up; if it is up, the question moves to B (65%).")


def report(run: dict, base: dict) -> str:
    out = ["# #828 step 5: raid tanking against the baseline", ""]
    out.append(f"- Run: builds {', '.join(run['builds']) or '-'}; {run['attempts']} attempts, {run['diag_attempts']} with the "
               f"diagnostics rows (RAID_THREAT, RAID_ROLE_TOTALS).")
    out.append(f"- Baseline: {base.get('label') or ', '.join(base.get('builds') or []) or '-'}; {base.get('attempts', '-')} attempts.")
    if not run["diag_attempts"]:
        out.append("- **No diagnostics rows in the run**: turn on `raid_diagnostic_rows` in the test install (docs/"
                   "RAID-ATTEMPT-ROWS.md, \"The diagnostics switch\"). Holders, taunts, overheal and time under 40% are '-'.")
    out.append("")
    n, bn = run["attempts"], base.get("attempts")
    out += ["## Who the boss turned to", "",
            "New holders at each RAID_THREAT change, per attempt (and the share of all changes).", ""]
    rows = [["all changes", fmt(per(run["threat_changes"], n)), fmt(per(base.get("threat_changes"), bn)), "", ""]]
    for holder in HOLDERS:
        a, b = run["to"].get(holder), (base.get("to") or {}).get(holder)
        if a is None and b is None:
            continue
        rows.append([f"to {holder}", fmt(per(a or 0, n)), fmt(per(b, bn)), share(per(a or 0, run["threat_changes"])),
                     share(per(b, base.get("threat_changes")))])
    for w in WHYS:
        a, b = run["why"].get(w), (base.get("why") or {}).get(w)
        rows.append([f"why {w}", fmt(per(a or 0, n)), fmt(per(b, bn)), share(per(a or 0, run["threat_changes"])),
                     share(per(b, base.get("threat_changes")))])
    out += [table(["Per attempt", "Run", "Baseline", "Run share", "Baseline share"], rows), ""]

    out += ["## Roles", "",
            "Held: share of the time the boss fought each role's raiders. Under 40%: the part of that time with the raider under "
            "40% health (lowMs=, #828 step 5). Overheal: share of what heals cast that restored nothing.", ""]
    if run["roles"]:
        rows = []
        for r in ROLES:
            x = run["roles"][r]
            rows.append([r, x.get("raiders", 0), share(per(x.get("heldMs", 0), run["held_ms"])),
                         share(per(x.get("lowMs", 0), x.get("heldMs", 0))) if run["low_known"] else "-",
                         fmt(per(x.get("taunts", 0), run["diag_attempts"])), x.get("healed", 0), x.get("overheal", 0),
                         fmt(per(run["deaths"].get(r, 0), n))])
        out += [table(["Role", "Raiders (sum)", "Held", "Under 40%", "Taunts/attempt", "Healed", "Overheal", "Deaths/attempt"],
                      rows), ""]
    out.append(f"- Overheal share: run {share(run['overheal_share'])}, baseline {share(base.get('overheal_share'))}.")
    out.append(f"- Tanks' time under 40% while holding the boss: run {share(tank_low_share(run))}, baseline "
               f"{share(tank_low_share(base))}.")
    out.append(f"- Heal turns held on a tank (RAID_HEALER_POWER tankHeld=, #828 step 4): run {fmt(run['tank_held'])}, baseline "
               f"{fmt(base.get('tank_held'))}.")
    out.append(f"- {compare_tank_deaths(run, base)}")
    out.append("")

    out += ["## Per boss (run)", ""]
    rows = []
    for boss, b in sorted(run["bosses"].items(), key=lambda kv: (-kv[1].get("attempts", 0), kv[0])):
        before = (base.get("bosses") or {}).get(boss, {})
        rows.append([boss, b.get("attempts", 0), b.get("killed", 0), b.get("wipe", 0), b.get("broke-off", 0),
                     b.get("tank deaths", 0), fmt(before.get("attempts")), fmt(before.get("killed")), fmt(before.get("wipe")),
                     fmt(before.get("broke-off"))])
    out.append(table(["Boss", "Attempts", "Killed", "Wipes", "Broke off", "Tank deaths", "Base attempts", "Base killed",
                      "Base wipes", "Base broke off"], rows) if rows else "No raid attempts in the run.")
    out += ["", "_Tests and logs only: a run counts as working once one of the owner's PC logs shows it (AGENTS.md)._"]
    return "\n".join(out) + "\n"


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("logs", nargs="+", help="server logs of the run")
    parser.add_argument("--baseline", nargs="+", help="server logs of the baseline run (default: rc.2's quoted figures)")
    args = parser.parse_args(argv)
    run = summarise(read(args.logs))
    base = RC2
    if args.baseline:
        base = summarise(read(args.baseline))
        base["label"] = f"logs ({', '.join(base['builds']) or 'no build'})"
    sys.stdout.write(report(run, base))
    return 0


if __name__ == "__main__":
    sys.exit(main())
