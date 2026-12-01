"""Tests of keep_gate_log_scan.py (#924 step 1b) on small synthetic server logs (no real log or name from a PC).

    python3 -m pytest -q source/tools/tests/test_keep_gate_log_scan.py
"""
import contextlib
import io
import json
import sqlite3
import sys
import tempfile
import unittest
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOLS))
import keep_gate_log_scan as scan  # noqa: E402

SERVER = TOOLS.parents[1] / "source" / "server" / "GameServer"

FAILED = ("Failed to register door in pathfinding provider, possible navmesh/object location mismatch (Id: 15110601) "
          "(Name: Keep Door) (Loc: 652009,346442,6346) (ZoneId: 15) (RegionId: 1)")
HOLD = ("PATH_CLOSED_DOOR_HOLD holdsLastMinute=4 npc=Hrolf id=812 region=1 at=651900,346500,6340 "
        "target=653000,345800,6474 door=Keep Door doorId=15110601 doorAt=652009,346442,6346")
FAILED_ROUTE = ('RVR_KEEP_ROUTE_FAILED bot="Hrolf" id=77 realm=Midgard target="rvr-keep-50" region=1 '
                'from=<650000, 340000, 6000> queries=120 reason="No connected exterior route" retryMs=30000')
RESTART = ('RVR_KEEP_ROUTE_RESTART bot="Hrolf" id=77 realm=Midgard target="rvr-keep-50" region=1 '
           'from=650000,340000,6000 to=655000,293000,4800 failures=2 queries=120')
STORM_INSIDE = ('BG_STORM_TRACE bot=Aelric realm=Albion keep="Thidranki Faste" step=storm wave=10s pending=False '
                'at=33100,38300,3720 toLord=300 lordAt=33089,38271,4592 '
                'gate=25201101@33500,39400,3720 alive=True state=Closed toGate=1100 moving=True path=PathFound dest=1,2,3 '
                'inCombat=False target=')
STORM_OUTSIDE = STORM_INSIDE.replace("at=33100,38300,3720", "at=33600,39700,3720")
STORM_OPEN = STORM_INSIDE.replace("state=Closed", "state=Open")
STORM_BROKEN = STORM_INSIDE.replace("alive=True", "alive=False")
PLAYER_HOLD = HOLD.replace("npc=Hrolf", "npc=Hrolf player=Somebody")


def line(minute: int, message: str, level: str = "INF", logger: str = "DOL.GS.Test") -> str:
    return f"12/01 10:{minute:02d}:00 | {level} | {logger} | {message}\n"


class KeepGateLogScanTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.dir = Path(self.tmp.name)

    def tearDown(self):
        self.tmp.cleanup()

    def write(self, name: str, lines: list[str]) -> Path:
        p = self.dir / name
        p.write_text("".join(lines), encoding="utf-8")
        return p

    def run_tool(self, *args) -> tuple[int, str]:
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = scan.main([str(a) for a in args])
        return code, out.getvalue()

    def world(self) -> Path:
        path = self.dir / "world.db"
        db = sqlite3.connect(path)
        db.execute("create table Zones (ZoneID int, RegionID int)")
        db.execute("create table [Keep] (KeepID int, Name text, Region int, X int, Y int)")
        db.execute("create table Door (InternalID int, X int, Y int)")
        db.executemany("insert into Zones values (?,?)", [(15, 1), (252, 252)])
        db.executemany("insert into [Keep] values (?,?,?,?,?)",
                       [(50, "Caer Benowyc", 1, 653430, 345890), (11, "Thidranki Faste", 252, 33089, 38271),
                        # same spot, another region: a door of region 1 must not land here
                        (31, "Caer Caledon", 250, 653430, 345890)])
        db.execute("insert into Door values (15110601, 652009, 346442)")
        db.commit()
        db.close()
        return path

    def test_every_row_kind_is_counted_per_keep(self):
        log = self.write("server.log", [line(0, FAILED, "ERR", "DOL.GS.DoorMgr"), line(1, HOLD), line(2, FAILED_ROUTE, "WRN"),
                                        line(3, RESTART, "WRN"), line(4, STORM_INSIDE), line(5, STORM_OUTSIDE)])
        code, text = self.run_tool(log, "--json")
        self.assertEqual(code, 0)
        data = {k["keep"]: k for k in json.loads(text)["keeps"]}
        door = data["door 15110601 (r1)"]
        self.assertEqual(door["unregistered_doors"], [{"door": "15110601", "at": "652009,346442,6346"}])
        self.assertEqual((door["door_hold_rows"], door["door_holds"]), (1, 4))
        keep = data["rvr-keep-50"]
        self.assertEqual((keep["route_failed"], keep["route_restart"]), (1, 1))
        storm = data["Thidranki Faste"]
        self.assertEqual((storm["inside_while_gate_shut"], storm["storm_samples"]), (1, 2))

    def test_world_names_keeps_and_groups_door_and_route_rows(self):
        log = self.write("server.log", [line(0, FAILED, "ERR"), line(1, HOLD), line(2, FAILED_ROUTE, "WRN"), line(4, STORM_INSIDE)])
        code, text = self.run_tool(log, "--world", self.world(), "--json")
        self.assertEqual(code, 0)
        data = {k["keep"]: k for k in json.loads(text)["keeps"]}
        benowyc = data["Caer Benowyc (rvr-keep-50, r1)"]
        self.assertEqual(len(benowyc["unregistered_doors"]), 1)
        self.assertEqual(benowyc["door_holds"], 4)
        self.assertEqual(benowyc["route_failed"], 1)
        self.assertIn("Thidranki Faste (rvr-keep-11, r252)", data)
        self.assertNotIn("Caer Caledon (rvr-keep-31, r250)", data)

    def test_a_gate_open_or_broken_is_no_leak_sign(self):
        log = self.write("server.log", [line(0, STORM_OPEN), line(1, STORM_BROKEN), line(2, STORM_OUTSIDE)])
        _, text = self.run_tool(log, "--json")
        storm = json.loads(text)["keeps"][0]
        self.assertEqual((storm["inside_while_gate_shut"], storm["storm_samples"]), (0, 3))

    def test_a_stormer_round_the_outside_wall_is_not_inside(self):
        # rc.3 (1226c04e6f56): the four rows the first scan counted as inside. Battleground outer gates stand about
        # 2,200 from the lord, so "nearer the lord than the gate" took bots walking round the wall for intruders.
        rows = [
            ('Dun Abermenai', 'at=32184,39319,3724', 'lordAt=32880,37637,4937', 'gate=253000301@33849,39604,3737'),
            ('Dun Abermenai', 'at=31326,36413,3322', 'lordAt=32880,37637,4937', 'gate=253000301@33849,39604,3737'),
            ('Dun Abermenai', 'at=34170,37587,3722', 'lordAt=32880,37637,4937', 'gate=253000301@33849,39604,3737'),
            ('Dun Murdaigean', 'at=33386,39942,3659', 'lordAt=33901,38869,4937', 'gate=251000302@32698,37833,3720'),
        ]
        lines = []
        for minute, (keep, at, lord, gate) in enumerate(rows):
            lines.append(line(minute, f'BG_STORM_TRACE bot=Szabys realm=Hibernia keep="{keep}" step=closed-gate wave=0s '
                                      f'pending=False {at} toLord=2000 {lord} {gate} alive=True state=Closed '
                                      f'toGate=2000 moving=True path=PathFound dest=1,2,3 inCombat=False target='))
        lines.append(line(9, STORM_INSIDE))
        log = self.write("server.log", lines)
        _, text = self.run_tool(log, "--json")
        inside = {k["keep"]: k["inside_while_gate_shut"] for k in json.loads(text)["keeps"]}
        self.assertEqual(inside.get("Dun Abermenai"), 0)
        self.assertEqual(inside.get("Dun Murdaigean"), 0)
        self.assertEqual(inside.get("Thidranki Faste"), 1, "a stormer past the gate, near the lord, is still inside")

    def test_a_warning_in_server_and_warn_log_counts_once_and_rotations_are_read(self):
        rotated = self.write("server.log.2026-11-30.0", [line(0, FAILED_ROUTE, "WRN")])
        self.write("server.log", [line(1, RESTART, "WRN")])
        self.write("warn.log", [line(1, RESTART, "WRN")])
        self.write("warn-old.log", [line(9, RESTART, "WRN")])
        self.write("detail.log", [line(5, FAILED_ROUTE, "WRN")])   # not read from a directory
        code, text = self.run_tool(self.dir, "--json")
        self.assertEqual(code, 0)
        data = json.loads(text)
        self.assertEqual(data["files"][0], str(rotated))
        keep = data["keeps"][0]
        self.assertEqual((keep["route_failed"], keep["route_restart"]), (1, 2))
        self.assertEqual(data["duplicates"], 1)

    def test_player_names_are_masked_and_markdown_has_one_row_per_keep(self):
        log = self.write("server.log", [line(0, PLAYER_HOLD), line(1, FAILED_ROUTE, "WRN")])
        code, text = self.run_tool(log)
        self.assertEqual(code, 0)
        self.assertNotIn("Somebody", text)
        self.assertIn("player=<player>", text)
        rows = [l for l in text.splitlines() if l.startswith("| ") and not l.startswith("| keep")]
        self.assertEqual(len(rows), 2)

    def test_nothing_found_and_no_file(self):
        log = self.write("server.log", [line(0, "SOMETHING_ELSE a=1")])
        code, text = self.run_tool(log)
        self.assertEqual(code, 0)
        self.assertIn("No matching rows", text)
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(scan.main([str(self.dir / "missing.log")]), 2)

    def test_the_emitters_still_write_what_the_scanner_reads(self):
        """The formats are read from the C# that writes them: a changed row fails here, not silently in a report."""
        door_mgr = (SERVER / "gameutils" / "DoorMgr.cs").read_text(encoding="utf-8")
        self.assertIn(scan.FAILED_REGISTER, door_mgr)
        for part in ("(Id: {door.DoorId})", "(Name: {door.Name})", "(Loc: {door.X},{door.Y},{door.Z})",
                     "(ZoneId: {door.CurrentZone?.ID})", "(RegionId: {door.CurrentRegionID})"):
            self.assertIn(part, door_mgr)
        pathfinder = (SERVER / "world" / "Pathfinding" / "Pathfinder.cs").read_text(encoding="utf-8")
        for part in ("PATH_CLOSED_DOOR_HOLD holdsLastMinute={holds}", "region={Owner?.CurrentRegionID}", "doorId={door?.DoorId}"):
            self.assertIn(part, pathfinder)
        travel = (SERVER / "bots" / "autonomous" / "AutonomousWorldBotController.KeepTravel.cs").read_text(encoding="utf-8")
        for tag in ("RVR_KEEP_ROUTE_FAILED", "RVR_KEEP_ROUTE_RESTART"):
            self.assertIn(tag + ' bot=\\"{bot.Name}\\"', travel)
        self.assertGreaterEqual(travel.count('target=\\"{destination.Id}\\"'), 2)
        storm = (SERVER / "bots" / "autonomous" / "AutonomousWorldBotController.Battleground.cs").read_text(encoding="utf-8")
        for part in ("BG_STORM_TRACE bot={bot.Name}", 'keep=\\"{keep.Name}\\"', "at={bot.X},{bot.Y},{bot.Z}",
                     "lordAt={lord.X},{lord.Y},{lord.Z}", "{gate.DoorId}@{gate.X},{gate.Y},{gate.Z} alive={gate.IsAlive} state={gate.State}"):
            self.assertIn(part, storm)


if __name__ == "__main__":
    unittest.main()
