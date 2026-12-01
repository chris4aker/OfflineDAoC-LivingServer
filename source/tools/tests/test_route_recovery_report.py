"""Tests of route_recovery_report.py (#766 step 1) on small synthetic server logs (no real log or name from a PC).

    python3 -m pytest -q source/tools/tests/test_route_recovery_report.py
"""
import contextlib
import datetime as dt
import io
import json
import sys
import tempfile
import unittest
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOLS))
import route_recovery_report as rr  # noqa: E402

T0 = dt.datetime(2026, 11, 28, 6, 0, 0)


class Log:
    """server.log lines as logconfig.xml lays them out: 'MM/DD HH:MM:SS | LVL | logger | message'."""

    def __init__(self):
        self.lines = []

    def add(self, seconds, message, level="INF", logger="DOL.GS.Test"):
        t = T0 + dt.timedelta(seconds=seconds)
        self.lines.append(f"{t.strftime('%m/%d %H:%M:%S')} | {level} | {logger} | {message}")
        return self

    def start(self, seconds=0, name="1.2.3-rc3", commit="1226c04e6f56"):
        self.add(seconds, "Current directory is: C:\\Games\\LivingServer\\runtime\\server", "DBG", "DOL.GS.GameServer")
        return self.add(seconds, f"FORK_BUILD name={name} commit={commit}", "WRN", "DOL.GS.ForkBuildInfo")

    # ---- rows, laid out as the server writes them ----
    def recovery(self, s, bot="Aedan", id=7, region=200, pos=(410000, 290000, 5000), failed=(411000, 291000, 5000),
                 target="", status="NoPathFound"):
        return self.add(s, f'AUTONOMOUS_ROUTE_RECOVERY bot={bot} id={id} level=40 realm=Hibernia class="Ranger" '
                           f'goal="Frontier RvR" target="{target}" region={region} position={pos[0]},{pos[1]},{pos[2]} '
                           f'destination=420000,300000,5000 failedDestination={failed[0]},{failed[1]},{failed[2]} '
                           f'pathStatus={status} reason="three verified local recovery attempts failed; selecting a new goal"',
                        "WRN")

    def back_off(self, s, bot="Aedan", id=7, to=(411000, 291000, 5000), region=200):
        return self.add(s, f"RVR_SIGHT_BACK_OFF bot={bot} id={id} realm=Hibernia region={region} enemies=6 nearest=1800 "
                           f"to={to[0]},{to[1]},{to[2]} waitSeconds=30 called=true")

    def resume(self, s, held, bot="Aedan", id=7, why="waited", repeats=0, region=200):
        return self.add(s, f"RVR_SIGHT_RESUME bot={bot} id={id} realm=Hibernia region={region} why={why} repeat=false "
                           f"repeats={repeats} heldSeconds={held} sinceFreshSeconds={held}")

    def size_up(self, s, tier, bot="Aedan", id=7):
        return self.add(s, f"RVR_SIGHT_SIZE_UP bot={bot} id={id} realm=Hibernia region=200 level=40 tier={tier} "
                           f"enemies=6 allies=1 odds=0.2 call=back_off")

    def decide(self, s, rule, what="destination", frm="-", to="-", bot="Aedan", id=7, player=None):
        extra = f" player={player}" if player else ""
        return self.add(s, f"RVR_DECIDE t=1 bot={bot} id={id} realm=Hibernia force=- layer=controller what={what} "
                           f"from={frm} to={to} rule={rule}{extra}")

    def keep_failed(self, s, keep="rvr-keep-51", bot="Aedan", id=7, realm="Hibernia", frm=(590100, 350200, 6000)):
        return self.add(s, f'RVR_KEEP_ROUTE_FAILED bot="{bot}" id={id} realm={realm} target="{keep}" region=1 '
                           f'from=<{frm[0]}, {frm[1]}, {frm[2]}> queries=800 reason="No connected exterior route" '
                           f'retryMs=31234', "WRN")

    def stuck(self, s, bot="Aedan", id=7, goal="Find a reachable level-appropriate XP camp"):
        return self.add(s, f'AUTONOMOUS_STUCK_15M_RECOVERY bot="{bot}" id={id} level=40 realm=Hibernia class="Ranger" '
                           f'reason="no progress" goal="{goal}" target="" activity="" destination="" recovery=1 '
                           f'from=200:410000,290000,5000 to=200:1,2,3', "WRN")

    def text(self):
        return "\n".join(self.lines) + "\n"


def run(*logs, args=(), as_json=True):
    with tempfile.TemporaryDirectory() as tmp:
        paths = []
        for i, log in enumerate(logs):
            path = Path(tmp) / f"server{i}.log"
            path.write_text(log.text(), encoding="utf-8")
            paths.append(str(path))
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(io.StringIO()):
            code = rr.main([*paths, "--year", "2026", *(["--json"] if as_json else []), *args])
        return code, (json.loads(out.getvalue()) if as_json else out.getvalue())


def one(log, args=()):
    code, data = run(log, args=args)
    assert code == 0, code
    assert len(data["builds"]) == 1, data
    return data["builds"][0]


class BeforeJoin(unittest.TestCase):
    def test_back_off_within_the_window_is_right_before_and_aimed(self):
        log = Log().start().back_off(10, to=(411000, 291000, 5000)).recovery(60, failed=(411050, 291020, 5000))
        b = one(log)
        self.assertEqual(b["recoveries"]["rows"], 1)
        self.assertEqual(b["recoveries"]["kinds"]["sight_back_off"], {"right_before": 1, "within_window": 1})
        self.assertEqual(b["recoveries"]["aimed_at_back_off"], 1)

    def test_back_off_far_from_the_failed_point_is_not_aimed(self):
        log = Log().start().back_off(10, to=(400000, 280000, 5000)).recovery(60, failed=(411000, 291000, 5000))
        self.assertEqual(one(log)["recoveries"]["aimed_at_back_off"], 0)

    def test_outside_the_window_or_another_bot_is_none(self):
        log = (Log().start().back_off(0).recovery(181 + 10)            # 191 s later: outside 180
               .back_off(300, bot="Other", id=8).recovery(320))         # another bot's back-off
        b = one(log)
        self.assertEqual(b["recoveries"]["kinds"], {"none": {"right_before": 2, "within_window": 2}})
        # A wider window takes the first one in.
        b = one(log, args=("--window", "240"))
        self.assertEqual(b["recoveries"]["kinds"]["sight_back_off"]["right_before"], 1)

    def test_latest_kind_is_right_before_and_every_kind_is_within(self):
        log = (Log().start().add(0, 'AUTONOMOUS_BOT_DEATH bot="Aedan" id=7 level=40 killer="Grim" killerKind=Bot')
               .decide(30, "battlegroup.follow", what="intent").recovery(60))
        r = one(log)["recoveries"]["kinds"]
        self.assertEqual(r["battlegroup"], {"right_before": 1, "within_window": 1})
        self.assertEqual(r["death_release"], {"right_before": 0, "within_window": 1})

    def test_tour_handoff_door_cap_and_side_ground(self):
        log = (Log().start()
               .decide(5, "exec.committed", frm="rvr-keep-50", to="rvr-keep-51").recovery(10)
               .add(20, "RVR_SIGHT_SIZE_UP bot=Brann id=9 realm=Albion region=1 tier=Veteran")   # learns Brann's id
               .add(30, "RVR_SIEGE action=door_cap bot=Brann keep=rvr-keep-51 engine= door=1 standing=8")
               .recovery(40, bot="Brann", id=9)
               .add(50, "AUTONOMOUS_ROUTE_POCKET_ESCAPE bot=Cara id=10 from=200:330500,483400,7400 "
                        "to=200:331000,484000,7300 terminalFailures=1 sameEscapes=0 camp=\"\" target=\"\" ground=side")
               .recovery(60, bot="Cara", id=10, pos=(330600, 483500, 7400)))
        b = one(log)
        kinds = b["recoveries"]["kinds"]
        self.assertEqual(kinds["tour_handoff"]["right_before"], 1)
        self.assertEqual(kinds["door_cap"]["right_before"], 1)
        self.assertEqual(kinds["side_ground"]["right_before"], 1)
        spot = next(s for s in b["recoveries"]["spots"] if s["cell"] == [327680, 483328])
        self.assertEqual(spot["side_ground_escapes_in_cell"], 1)

    def test_a_destination_from_nothing_is_not_a_handoff(self):
        log = Log().start().decide(5, "exec.committed", frm="-", to="rvr-keep-51").recovery(10)
        self.assertNotIn("tour_handoff", one(log)["recoveries"]["kinds"])

    def test_a_restart_clears_the_history(self):
        log = Log().start().back_off(10).start(20).recovery(30)
        b = one(log)
        self.assertEqual(b["runs"], 2)
        self.assertEqual(b["recoveries"]["kinds"], {"none": {"right_before": 1, "within_window": 1}})


class Spots(unittest.TestCase):
    def test_cells_regions_travel_and_rates(self):
        log = Log().start()
        for i in range(3):
            log.recovery(10 * i, id=20 + i, pos=(410000 + i, 290000, 5000))
        log.recovery(40, id=30, pos=(470000, 350000, 5000), target="Some camp")
        log.recovery(50, id=31, region=1, pos=(100, 100, 0))
        for i in range(10):
            log.decide(60 + i, "roam.next", what="intent", id=40 + i)
        log.add(3600, "end of the hour")
        b = one(log, args=("--top", "2"))
        regions = {g["region"]: g for g in b["recoveries"]["by_region"]}
        self.assertEqual(regions[200]["rows"], 4)
        self.assertEqual(regions[200]["travel"], 3)
        self.assertEqual(regions[200]["per_hour"], 4.0)
        self.assertEqual(b["rvr_decides"], 10)
        self.assertEqual(regions[200]["per_1000_decides"], 400.0)
        top = b["recoveries"]["spots"][0]
        self.assertEqual((top["region"], top["cell"], top["rows"], top["bots"], top["travel"]), (200, [409600, 286720], 3, 3, 3))
        self.assertEqual(top["status"], {"NoPathFound": 3})
        self.assertEqual(len(b["recoveries"]["spots"]), 2)
        # --region narrows the spots to one region.
        b = one(log, args=("--region", "1"))
        self.assertEqual([s["region"] for s in b["recoveries"]["spots"]], [1])


class Keeps(unittest.TestCase):
    def test_per_keep_counts_origins_and_before(self):
        log = (Log().start()
               .keep_failed(0).keep_failed(40)                                            # same bot: 2nd after the 1st
               .keep_failed(50, bot="Brann", id=9, realm="Albion", frm=(530000, 350000, 6000))
               .keep_failed(60, keep="rvr-keep-102", bot="Cara", id=10))
        b = one(log, args=("--keep", "rvr-keep-102"))
        keeps = {k["keep"]: k for k in b["keep_failures"]["keeps"]}
        self.assertEqual(b["keep_failures"]["keeps"][0]["keep"], "rvr-keep-102")    # --keep is listed first
        k51 = keeps["rvr-keep-51"]
        self.assertEqual((k51["rows"], k51["bots"]), (3, 2))
        self.assertEqual(k51["realms"], {"Hibernia": 2, "Albion": 1})
        self.assertEqual(k51["reasons"], {"No connected exterior route": 3})
        self.assertEqual(k51["origins"][0], {"where": "region 1 x 589824-598016 y 344064-352256", "rows": 2})
        self.assertEqual(k51["before"], {"none": 2, "keep_route": 1})

    def test_vector_from_is_read_whole(self):
        self.assertEqual(rr.keep_from('RVR_KEEP_ROUTE_FAILED from=<596048, 582909, 6019> queries=1'), (596048.0, 582909.0))
        self.assertEqual(rr.xy("200:1,2,3"), (1.0, 2.0))
        self.assertIsNone(rr.xy("none"))


class Holds(unittest.TestCase):
    def test_histogram_by_tier_repeats_and_why(self):
        log = Log().start().size_up(0, "Casual").size_up(0, "Veteran", bot="Brann", id=9)
        for s, held in enumerate((10, 45, 45, 130, 700)):
            log.resume(10 + s, held, repeats=s)
        log.resume(20, 250, bot="Brann", id=9, why="attacked")
        log.resume(21, 5, bot="Dun", id=11)
        h = one(log)["sight_holds"]
        self.assertEqual(h["rows"], 7)
        self.assertEqual(h["histogram"], {"0-30 s": 2, "30-60 s": 2, "60-120 s": 0, "120-180 s": 1, "180-240 s": 0,
                                          "240-300 s": 1, "300-600 s": 0, "600+ s": 1})
        self.assertEqual(h["by_tier"]["Casual"]["rows"], 5)
        self.assertEqual(h["by_tier"]["Casual"]["median"], 45)
        self.assertEqual(h["by_tier"]["Veteran"]["max"], 250)
        self.assertEqual(h["by_tier"]["unknown"]["rows"], 1)
        self.assertEqual(h["why"], {"waited": 6, "attacked": 1})
        self.assertEqual(h["repeats"], {"0": 3, "1": 1, "2": 1, "3": 1, "4": 1})
        self.assertEqual(h["max"], 700)


class Stuck(unittest.TestCase):
    def test_back_offs_in_the_15_minutes_before(self):
        log = Log().start().back_off(0).back_off(300).back_off(600).stuck(910)     # the first is 910 s back: out
        log.stuck(920, bot="Brann", id=9, goal="Frontier RvR")
        st = one(log)["stuck_15m"]
        self.assertEqual(st["rows"], 2)
        self.assertEqual(st["with_back_off"], 1)
        goals = {g["goal"]: g for g in st["goals"]}
        self.assertEqual(goals["Find a reachable level-appropriate XP camp"]["back_offs"], 2)
        self.assertEqual(goals["Frontier RvR"]["with_back_off"], 0)


class Builds(unittest.TestCase):
    def test_builds_are_reported_apart_and_build_picks_one(self):
        a = Log().start(name="1.2.3-rc2", commit="4f5a2aafeed0").recovery(10)
        b = Log().start(name="1.2.3-rc3", commit="1226c04e6f56").recovery(10).recovery(20)
        code, data = run(a, b)
        self.assertEqual(code, 0)
        self.assertEqual([(x["build"], x["recoveries"]["rows"]) for x in data["builds"]], [("1.2.3-rc2", 1), ("1.2.3-rc3", 2)])
        code, data = run(a, b, args=("--build", "1226c04e"))
        self.assertEqual([x["build"] for x in data["builds"]], ["1.2.3-rc3"])

    def test_nothing_to_report_exits_2(self):
        code, text = run(Log().start().add(5, "nothing here"), as_json=False)
        self.assertEqual(code, 2)
        self.assertIn("No route row", text)


class RotatedFiles(unittest.TestCase):
    """The server archives server.log daily and above 100 MB: only a run's first file has its FORK_BUILD."""

    def test_a_continuation_file_counts_as_its_runs_build(self):
        first = Log().start(name="1.2.3-rc3", commit="1226c04e6f56").back_off(10).recovery(20, id=8)
        for i in range(5):
            first.decide(30 + i, "roam.next", what="intent", id=50 + i)
        rest = Log().add(1800, "a continuation's first line").recovery(1810).recovery(1820, id=9)
        for i in range(5):
            rest.decide(1830 + i, "roam.next", what="intent", id=60 + i)
        rest.add(3600, "the run's last line")
        code, data = run(first, rest)
        self.assertEqual(code, 0)
        self.assertEqual(data["not_judged"], [])
        [b] = data["builds"]
        self.assertEqual((b["build"], b["runs"], b["hours"], b["rvr_decides"]), ("1.2.3-rc3", 1, 1.0, 10))
        self.assertEqual(b["recoveries"]["rows"], 3)
        region = b["recoveries"]["by_region"][0]
        self.assertEqual((region["per_hour"], region["per_1000_decides"]), (3.0, 300.0))

    def test_a_continuation_keeps_the_runs_per_bot_history(self):
        first = Log().start().back_off(10)
        rest = Log().add(30, "rotated").recovery(60)
        code, data = run(first, rest)
        self.assertEqual(data["builds"][0]["recoveries"]["kinds"]["sight_back_off"]["right_before"], 1)

    def test_continuations_of_different_runs_are_never_merged(self):
        a = Log().add(0, "a continuation of some run").recovery(10)
        b = Log().start(20, name="1.2.3-rc3", commit="1226c04e6f56").recovery(30)
        c = Log().add(40, "a continuation of rc3").recovery(50)
        code, data = run(a, b, c)
        self.assertEqual(code, 0)
        self.assertEqual([(x["build"], x["runs"], x["recoveries"]["rows"]) for x in data["builds"]], [("1.2.3-rc3", 1, 2)])
        self.assertEqual([n["recoveries"] for n in data["not_judged"]], [1])        # a's row: not rc3's
        # Two runs with no FORK_BUILD (a continuation, then a start that wrote none, and its continuation) stay apart.
        d = Log().add(60, "Current directory is: C:\\x", "DBG", "DOL.GS.GameServer").recovery(70)
        e = Log().add(80, "its continuation").recovery(90).recovery(95)
        code, data = run(a, d, e)
        self.assertEqual(code, 2)
        self.assertEqual([(n["where"].rsplit("server", 1)[1], n["recoveries"]) for n in data["not_judged"]],
                         [("0.log:1", 1), ("1.log:1", 3)])

    def test_text_lists_the_unjudged_runs(self):
        code, text = run(Log().add(0, "x").recovery(10), as_json=False)
        self.assertEqual(code, 2)
        self.assertIn("Not judged", text)
        self.assertIn("recoveries 1", text)

    def test_the_clock_counts_on_across_new_year(self):
        global T0
        saved = T0
        try:
            T0 = dt.datetime(2026, 12, 31, 23, 50, 0)
            first = Log().start().recovery(10)
            rest = Log().add(1200, "rotated after midnight").recovery(1210)
            code, data = run(first, rest)
        finally:
            T0 = saved
        b = data["builds"][0]
        self.assertEqual((b["recoveries"]["rows"], b["hours"]), (2, round(1210 / 3600, 2)))


class Masking(unittest.TestCase):
    def test_player_names_are_masked_in_quoted_lines(self):
        log = (Log().start()
               .decide(1, "exec.engage", what="target", to="player", player="Sirthomas")
               .recovery(5, target="Sirthomas")
               .add(10, 'AUTONOMOUS_BOT_DEATH bot="Brann" id=9 killer="Sirthomas" killerKind=player')
               .recovery(20, bot="Brann", id=9))
        code, text = run(log, as_json=False)
        self.assertEqual(code, 0)
        self.assertNotIn("Sirthomas", text)
        self.assertIn("target=<name>", text)
        self.assertIn('target="" region=200', text)                       # travel stays readable
        # A target= name the log never gave as a player's is masked in a quoted recovery all the same.
        code, text = run(Log().start().recovery(5, target="Lonelyknight"), as_json=False)
        self.assertNotIn("Lonelyknight", text)
        masker = rr.Masker()
        self.assertEqual(masker('X bot=Brann killer="Sirthomas" killerKind=player'), "X bot=Brann killer=<player> killerKind=player")
        self.assertEqual(masker('X killer="Sirthomas" killerKind=bot'), 'X killer="Sirthomas" killerKind=bot')
        masker.learn("BG_POPULATION player=1 owner=Albion")
        self.assertEqual(masker.names, set())

    def test_text_report_has_every_section(self):
        log = (Log().start().size_up(0, "Average").back_off(1).resume(40, 39).recovery(50).keep_failed(60)
               .stuck(70))
        code, text = run(log, as_json=False)
        self.assertEqual(code, 0)
        for heading in ("## Route recoveries", "## Keep-route failures", "## Sight holds", "## Stuck-15m recoveries",
                        "**rvr-keep-51**", "tier **Average**", "Build 1.2.3-rc3 commit 1226c04e6f56"):
            self.assertIn(heading, text)


if __name__ == "__main__":
    unittest.main()
