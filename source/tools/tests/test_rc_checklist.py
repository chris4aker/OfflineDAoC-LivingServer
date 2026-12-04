"""Tests of rc_checklist.py and rc3-checklist.json on small synthetic server logs (no real log or name from a PC).

    python3 -m pytest -q source/tools/tests/test_rc_checklist.py
"""
import contextlib
import datetime as dt
import io
import json
import re
import sys
import tempfile
import unittest
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOLS))
import rc_checklist as rc  # noqa: E402

REPO = TOOLS.parents[1]
SERVER = REPO / "source" / "server" / "GameServer"
ECONOMY_LOG = SERVER / "craft" / "economy" / "EconomyLog.cs"
T0 = dt.datetime(2026, 11, 28, 6, 0, 0)


class Log:
    """server.log lines as logconfig.xml lays them out: 'MM/DD HH:MM:SS | LVL | logger | message'."""

    def __init__(self):
        self.lines = []

    def add(self, minutes, message, level="INF", logger="DOL.GS.Test"):
        t = T0 + dt.timedelta(minutes=minutes)
        self.lines.append(f"{t.strftime('%m/%d %H:%M:%S')} | {level} | {logger} | {message}")
        return self

    def start(self, minutes=0, name="1.2.3", commit="abc1234def56"):
        self.add(minutes, "Current directory is: C:\\Games\\LivingServer\\runtime\\server", "DBG", "DOL.GS.GameServer")
        return self.add(minutes, f"FORK_BUILD name={name} commit={commit} bot_guilds=on", "WRN", "DOL.GS.ForkBuildInfo")

    def text(self):
        return "\n".join(self.lines) + "\n"


def run(*logs, args=(), checklist=None):
    with tempfile.TemporaryDirectory() as tmp:
        paths = []
        for i, log in enumerate(logs):
            path = Path(tmp) / f"server{i}.log"
            path.write_text(log.text(), encoding="utf-8")
            paths.append(str(path))
        extra = []
        if checklist is not None:
            cpath = Path(tmp) / "checklist.json"
            cpath.write_text(json.dumps(checklist), encoding="utf-8")
            extra = ["--checklist", str(cpath)]
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(io.StringIO()):
            code = rc.main([*paths, "--json", "--year", "2026", *extra, *args])
        return code, json.loads(out.getvalue())


def check(result, check_id, build=0):
    for issue in result["builds"][build]["issues"]:
        for c in issue["checks"]:
            if c["id"] == check_id:
                return c
    raise KeyError(check_id)


def issue(result, number, build=0):
    return next(i for i in result["builds"][build]["issues"] if i["issue"] == number)


class Statuses(unittest.TestCase):
    def test_pass_when_every_row_is_seen_and_first_line_quoted(self):
        log = Log().start()
        log.add(5, "RVR_FORCE_ZERG what=formed id=3 realm=Albion")
        log.add(9, "RVR_FORCE_ZERG what=joined id=3 realm=Albion")
        log.add(10, "RVR_FORCE_ZERG what=joined id=3 realm=Albion")
        code, result = run(log)
        self.assertEqual(code, 0)
        c = check(result, "599-zerg")
        self.assertEqual(c["status"], "PASS")
        self.assertEqual([r["count"] for r in c["rows"]], [1, 2])
        self.assertEqual(c["rows"][0]["first"], "11/28 06:05:00")
        self.assertIn("what=formed", c["rows"][0]["line"])

    def test_not_seen_lists_the_missing_row(self):
        log = Log().start().add(5, "RVR_FORCE_ZERG what=formed id=3 realm=Albion")
        c = check(run(log)[1], "599-zerg")
        self.assertEqual(c["status"], "NOT SEEN")
        self.assertIn("1/2 rows seen", c["why"][0])
        self.assertIn("joined|left|moved|ended", c["why"][0])

    def test_never_row_fails_even_when_rows_are_seen(self):
        log = Log().start()
        log.add(1, "BOT_REALM_ABILITY_USED bot=Aelf ability=BunkerOfFaith health=40")
        log.add(2, 'BOT_REALM_ABILITY_TRAINED bot="Aelf" class=Cleric realmLevel=12 points=3 archetype=Healer '
                   'gained="AvoidanceOfMagic 1"')
        c = check(run(log)[1], "531-realm-abilities")
        self.assertEqual(c["status"], "FAIL")
        self.assertEqual(c["never"][0]["count"], 1)
        self.assertEqual(issue(run(log)[1], 531)["status"], "FAIL")

    def test_in_game_only_line(self):
        c = check(run(Log().start())[1], "564-client")
        self.assertEqual(c["status"], "IN GAME")
        self.assertEqual(len(c["in_game"]), 6)
        self.assertEqual(issue(run(Log().start())[1], 564)["status"], "IN GAME")

    def test_pass_with_in_game_parts_keeps_them_for_the_reader(self):
        log = Log().start().add(3, "KEEP_LEVEL_DEFAULT_RAISED keeps=4 level=5")
        c = check(run(log)[1], "526-keep-level")
        self.assertEqual(c["status"], "PASS")
        self.assertTrue(c["in_game"])
        self.assertTrue(c["also"])


class Conditions(unittest.TestCase):
    def test_numeric_regex_and_range_conditions(self):
        self.assertTrue(rc.condition(">8")("9"))
        self.assertFalse(rc.condition(">8")("8"))
        self.assertFalse(rc.condition(">8")(None))
        self.assertTrue(rc.condition("16..24")("24"))
        self.assertFalse(rc.condition("16..24")("25"))
        self.assertTrue(rc.condition("re:^(own|server)$")("own"))
        self.assertFalse(rc.condition("re:^(own|server)$")("ownx"))
        self.assertTrue(rc.condition("True")("True"))
        self.assertFalse(rc.condition("True")("False"))

    def test_field_conditions_pick_lines(self):
        log = Log().start()
        log.add(1, "RVR_FORCE_CLUSTER t=1 realm=Albion parties=2 bots=8 clusters=1 biggest=8 over24=0")
        log.add(6, "RVR_FORCE_CLUSTER t=2 realm=Albion parties=3 bots=20 clusters=1 biggest=20 over24=0")
        c = check(run(log)[1], "599-cluster")
        self.assertEqual(c["status"], "PASS")
        self.assertEqual(c["rows"][0]["count"], 1)
        self.assertEqual(c["count"][0]["count"], 1)   # 16..24

    def test_any_of_rows(self):
        log = Log().start()
        log.add(1, 'BOT_GUILD_CLAIM_SKIPPED keep="Dun Crauchon" reason=no-members')
        log.add(2, "RVR_CLAIM_HOLD target=12 realm=Albion")
        self.assertEqual(check(run(log)[1], "523-claim")["status"], "PASS")

    def test_rate_bar_and_minimum_run(self):
        log = Log().start()
        for minute in range(0, 7 * 60, 10):
            log.add(minute, f"SERVER_HANDLE_CENSUS total=900 byType=\"File=10\" grew=\"\" ")
            log.add(minute, "SERVER_MEMORY heapMB=1 memoryLoadPct=40 highLoadPct=90 lastBlockingGen2=none "
                            'topAllocations="System.String 3MB/min 40%"')
            log.add(minute, "SERVER_GC_PAUSE ms=30 gc=1 gen=2 reason=x kind=Blocking last=none")
        c = check(run(log)[1], "540-memory")
        self.assertEqual(c["status"], "PASS", c["why"])
        for minute in range(0, 7 * 60, 5):
            log.add(minute, "SERVER_STALL worstTickMs=1500 stage=none")
        c = check(run(log)[1], "540-memory")
        self.assertEqual(c["status"], "FAIL")
        self.assertGreaterEqual(c["rate"][0]["per_hour"], 9.8)

    def test_short_run_is_not_seen(self):
        log = Log().start()
        log.add(1, 'SERVER_HANDLE_CENSUS total=900 byType="File=10"')
        log.add(1, "SERVER_MEMORY memoryLoadPct=40 highLoadPct=90 lastBlockingGen2=none topAllocations=\"x 1MB/min\"")
        log.add(60, "SERVER_GC_PAUSE ms=30 last=none")
        c = check(run(log)[1], "540-memory")
        self.assertEqual(c["status"], "NOT SEEN")
        self.assertIn("needs 6 h", " ".join(c["why"]))

    def test_one_stall_in_a_short_run_is_not_seen_not_fail(self):
        log = Log().start()
        log.add(1, 'SERVER_HANDLE_CENSUS total=900 byType="File=10"')
        log.add(1, "SERVER_MEMORY memoryLoadPct=40 highLoadPct=90 lastBlockingGen2=none topAllocations=\"x 1MB/min\"")
        log.add(2, "SERVER_GC_PAUSE ms=30 last=none")
        log.add(3, "SERVER_STALL worstTickMs=1500 stage=none")
        log.add(5, "SERVER_GC_PAUSE ms=30 last=none")
        c = check(run(log)[1], "540-memory")
        self.assertEqual(c["status"], "NOT SEEN", c["why"])
        self.assertIn("needs 6 h", " ".join(c["why"]))
        self.assertGreater(c["rate"][0]["per_hour"], 9.8)   # the projected rate is still shown

    def test_never_row_fails_a_short_run(self):
        log = Log().start().add(1, "SERVER_MEMORY memoryLoadPct=40 topAllocations="
                                   '"System.ValueTuple`2[System.Int32,System.Int32][] 90MB/min 60%"')
        self.assertEqual(check(run(log)[1], "540-memory")["status"], "FAIL")

    def test_value_tuple_at_top_of_allocations_fails(self):
        log = Log().start().add(1, "SERVER_MEMORY memoryLoadPct=40 topAllocations="
                                   '"System.ValueTuple`2[System.Int32,System.Int32][] 90MB/min 60%; System.String 1MB/min"')
        self.assertEqual(check(run(log)[1], "540-memory")["status"], "FAIL")
        log = Log().start().add(1, "SERVER_MEMORY memoryLoadPct=40 topAllocations="
                                   '"System.String 1MB/min; System.ValueTuple`2[System.Int32,System.Int32][] 2MB/min"')
        self.assertEqual(check(run(log)[1], "540-memory")["never"][0]["count"], 0)


class BackOffJoin(unittest.TestCase):
    def test_route_recovery_aimed_at_a_back_off_point_fails(self):
        log = Log().start()
        log.add(1, "RVR_SIGHT_BACK_OFF bot=Aelf id=7 realm=Albion region=200 enemies=3 nearest=900 to=1000,2000,30 "
                   "waitSeconds=8 called=False")
        log.add(3, "AUTONOMOUS_ROUTE_RECOVERY bot=Other id=8 region=200 failedDestination=1010,2010,30 x=1")
        c = check(run(log)[1], "766-backoff")
        self.assertEqual(c["status"], "PASS")     # another bot: not joined
        log.add(4, "AUTONOMOUS_ROUTE_RECOVERY bot=Aelf id=7 region=200 failedDestination=1050,2050,30 x=1")
        c = check(run(log)[1], "766-backoff")
        self.assertEqual(c["status"], "FAIL")
        self.assertEqual(c["never"][0]["count"], 1)
        self.assertEqual(c["count"][0]["count"], 2)

    def test_far_recovery_passes(self):
        log = Log().start()
        log.add(1, "RVR_SIGHT_BACK_OFF bot=Aelf id=7 region=200 to=1000,2000,30")
        log.add(3, "AUTONOMOUS_ROUTE_RECOVERY bot=Aelf id=7 region=200 failedDestination=1200,2000,30")
        self.assertEqual(check(run(log)[1], "766-backoff")["status"], "PASS")


class Builds(unittest.TestCase):
    def test_builds_are_judged_apart_and_other_builds_are_not_judged(self):
        log = Log().start(0, commit="aaaa1111")
        log.add(1, "RVR_FORCE_ZERG what=formed id=1")
        log.start(30, commit="bbbb2222")
        log.add(31, "RVR_FORCE_ZERG what=joined id=1")
        log.start(60, name="1.2.2", commit="cccc3333")
        log.add(61, "RVR_FORCE_ZERG what=formed id=1")
        code, result = run(log)
        self.assertEqual(code, 0)
        self.assertEqual([b["commit"] for b in result["builds"]], ["aaaa1111", "bbbb2222"])
        self.assertEqual(check(result, "599-zerg", 0)["status"], "NOT SEEN")
        self.assertEqual(check(result, "599-zerg", 1)["status"], "NOT SEEN")
        self.assertEqual([s["commit"] for s in result["not_judged"]], ["cccc3333"])
        _, picked = run(log, args=("--build", "bbbb"))
        self.assertEqual([b["commit"] for b in picked["builds"]], ["bbbb2222"])

    def test_no_build_is_exit_2(self):
        log = Log().add(1, "RVR_FORCE_ZERG what=formed id=1")
        code, result = run(log)
        self.assertEqual(code, 2)
        self.assertEqual(result["builds"], [])

    def test_a_file_with_no_server_start_goes_on_with_the_previous_run(self):
        server = Log().start().add(1, "RVR_ASSIST_CALL group=g1 realm=Albion region=250")
        archived = Log().add(2, "AUTONOMOUS_AREA_HUNT bot=Aelf id=7 level=12 camp=c", "DBG")
        code, result = run(server, archived)
        self.assertEqual(len(result["builds"]), 1)
        self.assertEqual(result["not_judged"], [])        # the second file is the same run (a rotated server.log)
        self.assertEqual(check(result, "570-hunt")["rows"][0]["count"], 1)

    def test_a_file_that_opens_with_a_server_start_is_a_new_run(self):
        first = Log().start(0, commit="aaaa1111").add(1, "RVR_FORCE_ZERG what=formed id=1")
        second = Log().start(30, commit="bbbb2222").add(31, "RVR_FORCE_ZERG what=joined id=1")
        result = run(first, second)[1]
        self.assertEqual([b["commit"] for b in result["builds"]], ["aaaa1111", "bbbb2222"])
        self.assertEqual(check(result, "599-zerg", 0)["status"], "NOT SEEN")

    def test_a_stray_continuation_file_with_no_run_before_it_stays_apart(self):
        stray = Log().add(1, "RVR_FORCE_ZERG what=formed id=1")
        server = Log().start(10).add(11, "RVR_FORCE_ZERG what=joined id=1")
        code, result = run(stray, server)
        self.assertEqual(len(result["builds"]), 1)
        self.assertEqual(len(result["not_judged"]), 1)
        self.assertEqual(check(result, "599-zerg")["status"], "NOT SEEN")   # the stray file's formed row isn't counted

    def test_chat_names_are_masked(self):
        log = Log().start().add(1, 'CHAT_LINE who=player ch=say realm=Albion from="Somebody" text="hi"')
        line = check(run(log)[1], "480-followups")["rows"][0]["line"]
        self.assertNotIn("Somebody", line)
        self.assertIn("from=<name>", line)

    def test_companion_leader_and_client_address_are_masked(self):
        log = Log().start()
        log.add(1, 'COMPANION_RVR_ENGAGE leader="Somebody" call=assist target="Foe" kind=player why=leader')
        log.add(2, 'COMPANION_RVR_ENGAGE leader="Somebody" call=drop target="Foe" kind=player why=leash')
        log.add(3, 'COMPANION_LEADER_FOCUS bot="Helper" class="Cleric" kind=companion leader="Somebody" why=attacker')
        log.add(4, "CLIENT_HANDSHAKE addr=192.168.1.20 version=1127 type=2 client=original")
        result = run(log)[1]
        lines = [r["line"] for r in check(result, "664-engage")["rows"]]
        lines.append(check(result, "571-focus")["rows"][0]["line"])
        lines.append(check(result, "425-handshake")["rows"][0]["line"])
        for line in lines:
            self.assertIsNotNone(line)
            self.assertNotIn("Somebody", line)
            self.assertNotIn("192.168", line)
        self.assertIn("leader=<name>", lines[0])
        self.assertIn("leader=<name>", lines[2])
        self.assertIn("addr=<addr>", lines[3])
        self.assertIn('bot="Helper"', lines[2])   # a bot's name is not the player's: kept

    def test_text_report_has_summary_first(self):
        log = Log().start().add(1, "RVR_FORCE_ZERG what=formed id=1")
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "server.log"
            path.write_text(log.text(), encoding="utf-8")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(rc.main([str(path), "--year", "2026"]), 0)
        text = out.getvalue()
        self.assertLess(text.index("Summary (issues):"), text.index("\n#766 ("))
        self.assertIn("first 11/28 06:01:00: RVR_FORCE_ZERG what=formed", text)
        out = io.StringIO()
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "server.log"
            path.write_text(log.text(), encoding="utf-8")
            with contextlib.redirect_stdout(out):
                rc.main([str(path), "--year", "2026", "--brief"])
        brief = out.getvalue()
        self.assertIn("[NOT SEEN] 599-zerg", brief)
        self.assertNotIn("in game:", brief)


class DataFile(unittest.TestCase):
    data = json.loads(rc.CHECKLIST.read_text(encoding="utf-8"))

    def matchers(self):
        """Every row spec the file names, with the fields it reads: (spec, extra field names)."""
        def with_of(m, extra=()):
            yield m, tuple(extra)
            if m.get("of"):
                yield m["of"], (m["of"]["join"],)
        for issue in self.data["issues"]:
            for c in issue["checks"]:
                for r in c.get("rows", []):
                    for m in (r["any"] if "any" in r else [r]):
                        yield from with_of(m)
                for key in ("count", "never", "rate"):
                    for m in c.get(key, []):
                        yield from with_of(m)
                for n in c.get("near", []):
                    yield n["a"], ()
                    yield n["b"], ()
                for g in c.get("growth", []):
                    yield g, (g["field"],)
                for sh in c.get("share", []):
                    yield dict(sh, where=dict(sh.get("where") or {}, **sh["part"])), ()
                for r in c.get("repeat", []):
                    yield r, tuple(r["key"])
                for x in c.get("sum_share", []):
                    yield x, (*x["num"], *x["den"])

    def test_both_checklists_are_encoded(self):
        on_503 = {766, 664, 599, 572, 531, 530, 529, 528, 526, 523, 520}
        on_476 = {768, 540, 544, 569, 570, 571, 565, 564, 562, 580, 479, 480, 425}
        self.assertEqual({i["issue"] for i in self.data["issues"] if i["list"] == 503}, on_503)
        self.assertEqual({i["issue"] for i in self.data["issues"] if i["list"] == 476}, on_476)

    def test_check_ids_are_unique(self):
        ids = [c["id"] for i in self.data["issues"] for c in i["checks"]]
        self.assertEqual(len(ids), len(set(ids)))

    def test_every_row_and_field_is_written_by_the_server(self):
        """A typo or a renamed row would leave a line NOT SEEN for ever: every tag is in the server code, and every
        field a line tests is written in a file that writes that tag."""
        writers = {}
        files = [p for p in SERVER.rglob("*.cs") if "Tests" not in p.parts]
        texts = {p: p.read_text(encoding="utf-8", errors="replace") for p in files}
        # Crafting 2.0's rows are written through EconomyLog.Line(EconomyLog.<Name>, ("field", value), ...): a file that
        # names the tag's constant writes the tag, and ("field", is how it writes a field.
        consts = {tag: name for name, tag in re.findall(r'public const string (\w+) = "([A-Z0-9_]+)";', ECONOMY_LOG.read_text(
            encoding="utf-8"))}
        missing = []
        for m, extra in self.matchers():
            tag = m["tag"]
            if tag not in writers:
                const = consts.get(tag)
                writers[tag] = [t for t in texts.values() if re.search(rf"\b{re.escape(tag)}\b", t)
                                or (const and re.search(rf"\bEconomyLog\.{const}\b", t))]
            if not writers[tag]:
                missing.append(tag)
                continue
            for field in [*m.get("where", {}), *extra]:
                if not any(f"{field}=" in t or f'("{field}",' in t for t in writers[tag]):
                    missing.append(f"{tag} {field}=")
        self.assertEqual(missing, [])

    def test_every_condition_parses(self):
        for m, _ in self.matchers():
            for value in (m.get("where") or {}).values():
                rc.condition(value)("1")


class Rc4DataFile(DataFile):
    data = json.loads(rc.checklist_path("rc4").read_text(encoding="utf-8"))

    def test_both_checklists_are_encoded(self):
        """Every rc.4 item a log can confirm, from the PRs merged since rc.3 (#870-#925)."""
        issues = {i["issue"] for i in self.data["issues"]}
        self.assertTrue({842, 869, 865, 731, 849, 850, 852, 851, 843, 860, 861, 862, 855, 854, 856, 840, 603, 845, 846,
                         853, 863, 828}.issubset(issues), issues)
        self.assertEqual({i["list"] for i in self.data["issues"]}, {503, 476})
        self.assertEqual(self.data["build"], "1.2.3")


def run4(*logs, args=()):
    return run(*logs, args=("--checklist", "rc4", *args))


def attempt(log, minute, n, boss, outcome, secs=300):
    log.add(minute, f'RAID_ATTEMPT attempt=dungeon-x.{n} event=dungeon-x kind=dungeon region=1 boss="{boss}" n={n} size=60 '
                    "period=56 sizePct=107 sf=0 roles=8:12:20:20 classes=x players=0 build=abc1234")
    log.add(minute + 5, f"RAID_ATTEMPT_END attempt=dungeon-x.{n} outcome={outcome} secs={secs} engaged=60 fallen=60 died=60 "
                        "left=0 deaths=70 health=100 lowest=12")


class Rc4(unittest.TestCase):
    def test_checklist_by_name_or_path(self):
        self.assertEqual(rc.checklist_path("rc4").name, "rc4-checklist.json")
        self.assertEqual(rc.checklist_path("rc3"), rc.CHECKLIST)
        self.assertEqual(rc.checklist_path("some/path.json"), Path("some/path.json"))
        code, result = run4(Log().start())
        self.assertEqual(code, 0)
        self.assertTrue(result["title"].startswith("rc.4"))

    def test_joined_row_counts_only_its_boss(self):
        log = Log().start()
        attempt(log, 1, 1, "Krackenschtein", "wipe")
        self.assertEqual(check(run4(log)[1], "849-myrddraxis-wipe")["status"], "NOT SEEN")
        attempt(log, 10, 2, "Myrddraxis", "broke-off")
        c = check(run4(log)[1], "849-myrddraxis-wipe")
        self.assertEqual(c["status"], "NOT SEEN")
        self.assertEqual(c["count"][1]["count"], 1)       # the broke-off, joined
        attempt(log, 20, 3, "Myrddraxis", "wipe")
        c = check(run4(log)[1], "849-myrddraxis-wipe")
        self.assertEqual(c["status"], "PASS", c["why"])
        self.assertEqual(c["rows"][0]["count"], 1)
        self.assertIn("dungeon-x.3", c["rows"][0]["line"])

    def test_join_values_do_not_cross_a_restart(self):
        log = Log().start()
        log.add(1, 'RAID_ATTEMPT attempt=dungeon-x.1 event=dungeon-x boss="Summoner Roesia" n=1')
        log.start(30)                                       # the same build restarts: attempt ids start again
        log.add(31, "RAID_ATTEMPT_END attempt=dungeon-x.1 outcome=wipe secs=100")
        self.assertEqual(check(run4(log)[1], "850-roesia-closes")["rows"][0]["count"], 0)

    def test_critical_nre_fails_the_line(self):
        log = Log().start()
        log.add(1, "RVR_STEALTH_UNCOVER t=1 hider=bot bot=Aelf realm=Albion byKind=Guard by=Guard byLevel=50 distance=100")
        log.add(2, "Critical error encountered in TimerService: System.NullReferenceException: Object reference not set",
                "ERR", "DOL.GS.GameServiceUtils")
        c = check(run4(log)[1], "842-timer-nre")
        self.assertEqual(c["status"], "FAIL")
        self.assertEqual(c["never"][0]["count"], 1)
        log = Log().start().add(2, "Critical error encountered in NpcService: System.NullReferenceException: x", "ERR")
        self.assertEqual(check(run4(log)[1], "869-npc-nre")["status"], "FAIL")
        log = Log().start().add(2, "Critical error encountered in NpcService: System.InvalidOperationException: x", "ERR")
        self.assertEqual(check(run4(log)[1], "869-npc-nre")["status"], "PASS")   # another exception: not this line

    def test_share_of_kind_none(self):
        log = Log().start()
        for i in range(200):
            kind = "None" if i % 2 else "Mez"
            log.add(i / 10, f'RVR_CC_ASSIGN group=g member="Aelf" subject="Foe" subjectClass=Cleric kind={kind} action=assign')
        c = check(run4(log)[1], "861-cc-kind")
        self.assertEqual(c["status"], "FAIL")
        self.assertEqual(c["share"][0]["pct"], 50.0)
        log = Log().start()
        for i in range(200):
            kind = "None" if i % 10 == 0 else "Stun"
            log.add(i / 10, f'RVR_CC_ASSIGN group=g member="Aelf" subject="Foe" kind={kind} action=assign')
        c = check(run4(log)[1], "861-cc-kind")
        self.assertEqual(c["status"], "PASS", c["why"])
        self.assertEqual(c["share"][0]["pct"], 10.0)
        log = Log().start().add(1, 'RVR_CC_ASSIGN subject="Foe" kind=Mez')
        self.assertEqual(check(run4(log)[1], "861-cc-kind")["status"], "NOT SEEN")   # 1 of the 200 lines it needs

    def test_repeat_of_the_same_raise(self):
        def raise_(log, second, healer, corpse):
            log.add(second / 60, f'AUTONOMOUS_SIEGE_RESURRECTION healer="{healer}" corpse="{corpse}" realm=Albion region=1')
        log = Log().start()
        for i in range(100):
            raise_(log, i * 30, f"H{i % 7}", f"C{i}")
        c = check(run4(log)[1], "854-raise-loop")
        self.assertEqual(c["status"], "PASS", c["why"])
        self.assertEqual(c["repeat"][0]["count"], 0)
        for i in range(20):
            raise_(log, i * 30 + 5, f"H{i % 7}", f"C{i}")   # the same healer on the same corpse 5 s later
        c = check(run4(log)[1], "854-raise-loop")
        self.assertEqual(c["status"], "FAIL")
        self.assertEqual(c["repeat"][0]["count"], 20)
        line = c["repeat"][0]["line"]
        self.assertIn('healer="H0"', line)          # a bot's name is kept
        self.assertIn("corpse=<name>", line)         # the corpse may be the player's

    def test_live_mb_growth_bar(self):
        def memory(rate):
            log = Log().start()
            for minute in range(0, 13 * 60, 10):
                log.add(minute, f"SERVER_MEMORY heapMB=1 liveMB={1000 + int(rate * minute / 60)} handles=900")
            return log
        c = check(run4(memory(2))[1], "731-live-mb")
        self.assertEqual(c["status"], "PASS", c["why"])
        self.assertAlmostEqual(c["growth"][0]["per_hour"], 2, delta=0.1)
        c = check(run4(memory(40))[1], "731-live-mb")
        self.assertEqual(c["status"], "FAIL")
        self.assertIn("bar 5/h", " ".join(c["why"]))

    def test_growth_needs_its_hours_and_skips_the_first_two(self):
        log = Log().start()
        for minute in range(0, 3 * 60, 10):       # fast warm-up, then flat
            live = 500 + 10 * minute if minute < 120 else 2000
            log.add(minute, f"SERVER_MEMORY liveMB={live}")
        c = check(run4(log)[1], "865-departed-sweep")
        self.assertEqual(c["growth"][0]["per_hour"], 0)        # the first 2 h of the run are left out
        self.assertEqual(c["status"], "NOT SEEN")              # no sweep row, and a 3 h run is under the 4 h it needs

    def test_census_top_growers(self):
        log = Log().start()
        for minute in range(0, 4 * 60, 30):
            log.add(minute, f'SERVER_COLLECTION_CENSUS part=1/1 collections=3 counts="A.x={minute},B.y=5,C.z={minute // 3}"')
            log.add(minute, f"SERVER_HANDLE_OWNERS osHandles={9000 + minute * 10} osEvents={4000 + minute * 13} "
                            f"eventsUnowned={minute * 13} lockEvents=100 waitHandles=2 clientSockets=1")
        c = check(run4(log)[1], "731-handle-owners")
        self.assertEqual(c["status"], "PASS", c["why"])         # diagnostics: shown, never judged
        census = c["growth"][-1]
        self.assertEqual([e["name"] for e in census["top"]][:3], ["A.x", "C.z", "B.y"])
        self.assertAlmostEqual(census["top"][0]["per_hour"], 60, delta=0.1)
        events = next(g for g in c["growth"] if g["row"].startswith("SERVER_HANDLE_OWNERS osEvents"))
        self.assertAlmostEqual(events["per_hour"], 780, delta=1)

    def test_new_rows_pass(self):
        log = Log().start()
        log.add(1, 'GROUP_CAMP leader="Somebody" call=set via=command why=- bots=3 region=1 loc=1,2,3')
        log.add(2, 'GROUP_CAMP leader="Somebody" call=ended via=command why=follow bots=- region=1 loc=1,2,3')
        log.add(3, 'GROUP_RALLY leader="Somebody" call=rally via=command walked=2 moved=1 why=- region=1')
        log.add(4, 'RELIC_HANDOVER relic="Scabbard" bot=Aelf player=Somebody realm=Albion region=1 x=1 y=2 z=3')
        log.add(5, 'RELIC_PICKUP relic="Scabbard" carrier=Somebody bot=False mounted=False region=1 x=1 y=2 z=3')
        log.add(6, 'EPIC_TACTIC_TAUNT boss="Summoner Roesia" tank=Somebody dist=100 spell=False style="x" held=True')
        log.add(7, 'EPIC_TACTIC_ERRAND end job=vifil bot="Aelf" reason="done" cleared=True at=1,2,3 goal=10')
        log.add(8, "BG_RALLY_REGROUP battleground=Thidranki realm=Albion keep=\"Thidranki Faste\" upPeak=4")
        result = run4(log)[1]
        self.assertEqual(check(result, "846-camp")["status"], "PASS")
        self.assertEqual(check(result, "898-rally")["status"], "PASS")
        self.assertEqual(check(result, "862-handover")["status"], "PASS")
        self.assertEqual(check(result, "860-jail")["status"], "PASS")
        lines = [check(result, "846-camp")["rows"][0]["line"], check(result, "898-rally")["rows"][0]["line"],
                 check(result, "862-handover")["rows"][0]["line"], check(result, "862-handover")["count"][1]["line"],
                 check(result, "860-taunt")["rows"][1]["line"]]
        for line in lines:
            self.assertIsNotNone(line)
            self.assertNotIn("Somebody", line)
        self.assertIn('bot="Aelf"', check(result, "860-jail")["rows"][0]["line"])   # a bot's name is kept
        self.assertEqual(check(result, "855-bg-capture")["rows"][1]["count"], 1)

    def test_a_14_hour_run_across_two_files_is_one_run(self):
        first, second = Log().start(), Log()
        for minute in range(0, 14 * 60, 10):
            (first if minute < 6 * 60 else second).add(minute, f"SERVER_MEMORY heapMB=1 liveMB={1000 + 40 * minute // 60}")
        attempt(first, 5 * 60, 7, "Myrddraxis", "wipe")
        # the attempt opens in file 1 and ends in file 2
        first.lines.pop()
        second.lines.insert(0, Log().add(6 * 60 + 1, "RAID_ATTEMPT_END attempt=dungeon-x.7 outcome=wipe secs=100").lines[0])
        second.lines.sort()
        code, result = run4(first, second)
        self.assertEqual(result["not_judged"], [])
        self.assertAlmostEqual(result["builds"][0]["hours"], 13.83, delta=0.01)
        c = check(result, "731-live-mb")
        self.assertEqual(c["status"], "FAIL", c["why"])                   # 14 h at +40 MB/h, not "the run is 5.8 h"
        self.assertAlmostEqual(c["growth"][0]["per_hour"], 40, delta=0.5)
        self.assertEqual(check(result, "849-myrddraxis-wipe")["status"], "PASS")

    def test_repeat_keys_reset_at_a_restart(self):
        log = Log().start()
        for i in range(100):
            log.add(i / 10, f'AUTONOMOUS_SIEGE_RESURRECTION healer="H{i}" corpse="C{i}"')
        log.add(10.0, 'AUTONOMOUS_SIEGE_RESURRECTION healer="H0" corpse="C0"')
        log.start(10.05)                                       # 3 s later, in a new run
        log.add(10.05, 'AUTONOMOUS_SIEGE_RESURRECTION healer="H0" corpse="C0"')
        c = check(run4(log)[1], "854-raise-loop")
        self.assertEqual(c["repeat"][0]["count"], 0)
        self.assertEqual(c["repeat"][0]["of"], 102)

    def test_growth_weighs_each_run_by_its_hours(self):
        log = Log().start(0, commit="aaaa1111")
        for minute in range(0, 61, 12):                        # run 1: +10/h over 1 h
            log.add(minute, f"SERVER_MEMORY liveMB={1000 + minute // 6}")
        log.start(70, commit="aaaa1111")
        for minute in range(70, 70 + 181, 10):                 # run 2: flat at a new level over 3 h
            log.add(minute, "SERVER_MEMORY liveMB=500")
        checklist = {"title": "t", "build": "1.2.3", "format": "", "issues": [{"issue": 1, "list": 1, "checks": [{
            "id": "g", "look": "x", "growth": [{"tag": "SERVER_MEMORY", "field": "liveMB"}]}]}]}
        c = check(run(log, checklist=checklist)[1], "g")
        self.assertAlmostEqual(c["growth"][0]["per_hour"], 2.5, delta=0.01)   # (10 x 1 + 0 x 3) / 4, not a pooled line
        self.assertEqual(c["growth"][0]["hours"], 4.0)

    def test_near_reads_its_b_row_when_nothing_else_names_it(self):
        checklist = {"title": "t", "build": "1.2.3", "format": "", "issues": [{"issue": 1, "list": 1, "checks": [{
            "id": "n", "look": "x", "near": [{"a": {"tag": "ROW_A"}, "a_point": "to", "b": {"tag": "ROW_B"},
                                             "b_point": "at", "within": 10}]}]}]}
        log = Log().start().add(1, "ROW_A to=1,1,0").add(2, "ROW_B at=2,2,0")
        self.assertEqual(check(run(log, checklist=checklist)[1], "n")["status"], "FAIL")

    def test_cc_subject_and_kill_target_are_masked(self):
        log = Log().start().add(1, 'RVR_CC_ASSIGN group=g member="Aelf" subject="Somebody" subjectClass=Wizard kind=Mez '
                                   'action=assign killTarget="Other Body" tier=1')
        line = check(run4(log)[1], "861-cc-kind")["rows"][0]["line"]
        self.assertIn("subject=<name>", line)
        self.assertIn("killTarget=<name>", line)
        self.assertNotIn("Somebody", line)
        self.assertIn('member="Aelf"', line)

    def test_ice_bomb_share_of_albion_eights(self):
        log = Log().start()
        for i in range(30):
            template = "ice-bomb-albion" if i % 10 == 0 else "standard-albion"
            log.add(i, f"RVR_PARTY_FORMED group=g{i} realm=Albion kind=Eight template={template} size=8 tier=1")
        log.add(40, "RVR_PARTY_FORMED group=w realm=Albion kind=Warband template=- size=8 tier=1")
        c = check(run4(log)[1], "603-ice-bomb")
        self.assertEqual(c["status"], "PASS", c["why"])
        self.assertEqual((c["share"][0]["count"], c["share"][0]["of"]), (3, 30))   # the warband isn't an eight

    def test_taunt_counts_need_the_diagnostic_rows(self):
        self.assertEqual(check(run4(Log().start())[1], "828-taunt-counts")["status"], "NOT SEEN")
        log = Log().start().add(1, "RAID_ROLE_TOTALS attempt=a role=Tank dmg=1 heal=0 cc=0 interrupts=0 powerOuts=0 "
                                   "classes=Armsman taunts=4 heldMs=60000")
        self.assertEqual(check(run4(log)[1], "828-taunt-counts")["status"], "PASS")

    def test_a_long_roesia_attempt_fails(self):
        log = Log().start()
        attempt(log, 1, 1, "Summoner Roesia", "wipe")
        c = check(run4(log)[1], "850-roesia-closes")
        self.assertEqual(c["status"], "PASS", c["why"])
        attempt(log, 20, 2, "Summoner Roesia", "wipe", secs=3960)          # rc.3's attempt 4: open 66 minutes
        c = check(run4(log)[1], "850-roesia-closes")
        self.assertEqual(c["status"], "FAIL")
        self.assertEqual(c["never"][0]["count"], 1)
        attempt(log, 90, 3, "Krackenschtein", "wipe", secs=3960)           # another boss's long attempt isn't Roesia's
        self.assertEqual(check(run4(log)[1], "850-roesia-closes")["never"][0]["count"], 1)
        log = Log().start()
        log.add(1, 'RAID_ATTEMPT attempt=dungeon-x.9 event=dungeon-x boss="Summoner Roesia" n=9')
        c = check(run4(log)[1], "850-roesia-closes")                      # still open when the log ends
        self.assertEqual((c["count"][0]["count"], c["count"][1]["count"]), (1, 0))
        self.assertEqual(c["status"], "NOT SEEN")

    def test_returners_held_needs_one_of_the_two_reasons(self):
        log = Log().start().add(1, 'REALM_EXPEDITION_RETURNERS_HELD region=1 target="Summoner Roesia" held=True why=other')
        self.assertEqual(check(run4(log)[1], "850-returners-held")["status"], "NOT SEEN")
        log.add(2, 'REALM_EXPEDITION_RETURNERS_HELD region=1 target="Summoner Roesia" held=True why=no-new-low')
        self.assertEqual(check(run4(log)[1], "850-returners-held")["status"], "PASS")

    def test_relic_custody_pass_fail_and_not_seen(self):
        pickup = 'RELIC_PICKUP relic="Scabbard" carrier=Aelf bot=True mounted=True region=1 x=1 y=2 z=3'
        drop = 'RELIC_DROP relic="Scabbard" carrier=Aelf bot=True reason=carrier-died region=1 x=1 y=2 z=3'
        log = Log().start().add(1, pickup)
        c = check(run4(log)[1], "862-bot-custody")
        self.assertEqual(c["status"], "NOT SEEN")                         # a pickup with no carrier-died drop
        self.assertIn("RELIC_DROP reason=carrier-died", " ".join(c["why"]))
        log.add(2, 'RELIC_DROP relic="Scabbard" carrier=Aelf bot=True reason=dead region=1 x=1 y=2 z=3')
        self.assertEqual(check(run4(log)[1], "862-bot-custody")["status"], "NOT SEEN")
        log.add(3, drop)
        self.assertEqual(check(run4(log)[1], "862-bot-custody")["status"], "PASS")
        log.add(4, 'RELIC_PICKUP_FAILED relic="Scabbard" carrier=Aelf bot=True mounted=True step=handlers')
        c = check(run4(log)[1], "862-bot-custody")
        self.assertEqual(c["status"], "FAIL")
        self.assertEqual(c["never"][0]["count"], 1)
        self.assertEqual(issue(run4(log)[1], 862)["status"], "FAIL")

    def test_865_live_mb_and_detached_bots_bars(self):
        def run_of(live_rate, bot_rate):
            log = Log().start()
            for minute in range(0, 6 * 60 + 1, 10):
                grown = max(0, minute - 120) / 60
                log.add(minute, f"SERVER_MEMORY heapMB=1 liveMB={1000 + int(live_rate * grown)} "
                                f'caches="zoneRoutes=5 npcDetached=9 botDetached={40 + int(bot_rate * grown)} petDetached=3"')
                if minute % 30 == 0:
                    log.add(minute, "SERVER_DEPARTED_SWEEP sweeps=15 livings=2800 failures=0 totalMs=12 boards=4")
            return check(run4(log)[1], "865-departed-sweep")
        c = run_of(0, 0)
        self.assertEqual(c["status"], "PASS", c["why"])
        self.assertEqual([g["per_hour"] for g in c["growth"]], [0, 0, 0])
        c = run_of(20, 0)
        self.assertEqual(c["status"], "FAIL")
        self.assertIn("liveMB growth", " ".join(c["why"]))
        self.assertAlmostEqual(c["growth"][0]["per_hour"], 20, delta=0.5)
        c = run_of(0, 370)                                                  # rc.3's brb leak
        self.assertEqual(c["status"], "FAIL")
        self.assertIn("caches[botDetached]", " ".join(c["why"]))
        self.assertEqual(c["growth"][2]["per_hour"], 0)                     # petDetached read on its own

    def test_krondon_short_muster_is_region_61(self):
        line = ('REALM_EXPEDITION_SHORT_MUSTER_START region={} target="Orshom Brong" present=45 required=50 floor=45 '
                "living=45 shortMinutes=10.0 minutes=25.0 attempt=1")
        log = Log().start().add(1, line.format(50))
        self.assertEqual(check(run4(log)[1], "843-krondon")["rows"][0]["count"], 0)
        log.add(2, line.format(61))
        self.assertEqual(check(run4(log)[1], "843-krondon")["rows"][0]["count"], 1)

    def test_true_sight_and_vanish_both_needed(self):
        log = Log().start().add(1, "BOT_REALM_ABILITY_USED bot=Aelf ability=TrueSight health=90 endurance=90 region=200")
        self.assertEqual(check(run4(log)[1], "840-vanish-true-sight")["status"], "NOT SEEN")
        log.add(2, "BOT_REALM_ABILITY_USED bot=Shade ability=Vanish health=40 endurance=90 region=200")
        self.assertEqual(check(run4(log)[1], "840-vanish-true-sight")["status"], "PASS")

    def test_merchant_ammo_needs_a_swap(self):
        log = Log().start().add(1, "MERCHANT_REALM_AMMO list=fletcher realm=Albion swapped=0")
        self.assertEqual(check(run4(log)[1], "863-ammo")["status"], "NOT SEEN")
        log.add(2, "MERCHANT_REALM_AMMO list=fletcher2 realm=Albion swapped=12")
        self.assertEqual(check(run4(log)[1], "863-ammo")["status"], "PASS")

    def test_dummy_uncover_fails(self):
        log = Log().start()
        log.add(1, 'RVR_STEALTH_UNCOVER t=1 hider=bot bot=Aelf realm=Albion byKind=Npc by="Total: 0 DPS: 0" byLevel=50')
        log.add(2, "RVR_NOTICE bot=Aelf id=1 realm=Midgard target=\"Foe\" kind=Bot reasonFactors=Close+Stealth")
        c = check(run4(log)[1], "856-uncover")
        self.assertEqual(c["status"], "FAIL")
        self.assertEqual(c["rows"][0]["count"], 1)

    def test_text_report_shows_growth_share_and_repeat(self):
        log = Log().start()
        for minute in range(0, 60, 10):
            log.add(minute, f"SERVER_MEMORY liveMB={1000 + minute}")
            log.add(minute, 'RVR_CC_ASSIGN subject="Foe" kind=None')
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "server.log"
            path.write_text(log.text(), encoding="utf-8")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(rc.main([str(path), "--year", "2026", "--checklist", "rc4"]), 0)
        text = out.getvalue()
        self.assertIn("growth: SERVER_MEMORY liveMB growth", text)
        self.assertIn("share: RVR_CC_ASSIGN kind=None share of RVR_CC_ASSIGN: 6 of 6 (100%, bar 20%", text)
        self.assertIn("repeat: AUTONOMOUS_SIEGE_RESURRECTION repeats of healer+corpse within 10 s: 0 of 0", text)

    def test_977_crafting_rows(self):
        """Crafting 2.0's rows as EconomyLog.Line writes them (text quoted, realms unquoted)."""
        log = Log().start()
        log.add(2, 'CRAFT_RECIPE_AUDIT skill="all" recipes=4100 valid=4098 hidden=2 albion=1300 midgard=1300 hibernia=1300 '
                   'norealm=198 materials=90 match="nocase"')
        log.add(2, 'CRAFT_WORLD_AUDIT realm="all" masters=57 forges=40 lathes=40 tables=40 onSale=90 materials=90')
        log.add(30, 'CRAFT_SESSION_START bot="Aelf" id=7 level=31 realm="Albion" craft="Weaponcrafting" skill=320 '
                    'recipe="Short Sword" recipeLevel=300 copies=10 materials=900 station=1 zone="Camelot" order=0')
        log.add(50, 'CRAFT_SESSION_END bot="Aelf" id=7 level=31 realm="Albion" craft="Weaponcrafting" skill=322 '
                    'recipe="Short Sword" attempts=10 made=9 masterpieces=0 best="Short Sword" bestQuality=97 seconds=8 '
                    'enchant="none" reason="done"')
        made = 'ECON_ORDER outcome="{}" source="quartermaster" order="o{}" realm=Albion crafter="Aelf" crafterId=7 item="Pike"'
        for n in range(15):
            log.add(60 + n, made.format("made", n))
        for n in range(5):
            log.add(80 + n, made.format("expired", 100 + n))
        log.add(85, made.format("withdrawn", 200))
        for hour in range(1, 9):
            minute = hour * 60
            log.add(minute, f'ECON_SUPPLY hour=2026-11-28T{6 + hour:02d}:00:00Z realm=All window=3600 bot_coin=1')
            log.add(minute, f'ECON_FLOWS hour=2026-11-28T{6 + hour:02d}:00:00Z realm=All window=3600 faucets=1 sinks=1')
            log.add(minute, 'ECON_COMMISSION outcome="hour" realm=Albion mode="doubled" governor=1 posted=60 delivered=12 '
                            'expired=1 paid=100 withdrawn=2')
            log.add(minute, 'ECON_UNDRESS_GUARD event="hour" checked=400 blocked=0 blocked_since_start=0')
            log.add(minute, 'ECON_INDEX realm=Albion bands=40 stock=300 demand=20 sales=4 medianFactor=1 flooded=0 starved=0 '
                            f'craftedListed=12 craftedPosted={0 if hour < 3 else 3} craftedListed20=2')
        result = run4(log)[1]
        for check_id in ("977-recipe-audit", "977-ledger", "977-crafter-sessions", "977-crafter-listings",
                         "977-commissions", "977-undress-guard"):
            self.assertEqual(check(result, check_id)["status"], "PASS", (check_id, check(result, check_id)["why"]))
        share = check(result, "977-commissions")["sum_share"][0]
        # 8 hours of delivered=12 expired=1 (withdrawn=2 is not a lapse): 8 of 104
        self.assertEqual((share["num"], share["den"], share["lines"], share["pct"]), (8, 104, 8, 7.7))
        self.assertEqual(check(result, "977-player-craft")["status"], "IN GAME")
        self.assertEqual(check(result, "977-lscraft")["status"], "IN GAME")
        self.assertEqual(issue(result, 977)["status"], "PASS")

    def test_977_crafting_failures(self):
        log = Log().start()
        log.add(2, "CRAFT_RECIPE_AUDIT failed: the recipe catalog did not load (players craft as before; nothing reads "
                   "the catalog yet)", level="ERR")
        made = 'ECON_ORDER outcome="{}" source="quartermaster" order="o{}" realm=Albion'
        for n in range(8):
            log.add(10 + n, made.format("made", n))
        for hour in range(1, 7):                                                # the 11/17 night: most lapsed
            log.add(hour * 60, 'ECON_COMMISSION outcome="hour" realm=Albion mode="doubled" governor=1 posted=60 '
                               'delivered=37 expired=41 paid=1 withdrawn=0')
        for hour in range(1, 9):
            log.add(hour * 60, f'ECON_UNDRESS_GUARD event="hour" checked=400 blocked={1 if hour == 5 else 0} '
                               'blocked_since_start=1')
        log.add(9 * 60, 'ECON_SUPPLY hour=x realm=All baseline=1')
        result = run4(log)[1]
        self.assertEqual(check(result, "977-recipe-audit")["status"], "FAIL")
        self.assertEqual(check(result, "977-undress-guard")["status"], "FAIL")
        c = check(result, "977-commissions")
        self.assertEqual(c["status"], "FAIL", c["why"])
        self.assertEqual(c["sum_share"][0]["pct"], 52.6)
        self.assertEqual(check(result, "977-crafter-sessions")["status"], "NOT SEEN")
        self.assertEqual(check(result, "977-ledger")["status"], "NOT SEEN")      # ECON_FLOWS missing

    def test_977_a_short_run_does_not_judge_the_commissions(self):
        log = Log().start()
        made = 'ECON_ORDER outcome="{}" source="quartermaster" order="o{}" realm=Albion'
        for n in range(20):
            log.add(10 + n, made.format("expired", n))
        log.add(120, 'ECON_COMMISSION outcome="hour" realm=Albion posted=60 delivered=0 expired=20 withdrawn=0')
        self.assertEqual(check(run4(log)[1], "977-commissions")["status"], "NOT SEEN")

    def test_977_made_then_lapsed_counts_once(self):
        """The #979 review's probe: 20 made, 10 of them lapsed after being made (each writes made and expired). Half
        lapsed, so the line fails; a share of ECON_ORDER lines read it as 10 of 30 (33%) and passed."""
        log = Log().start()
        order = 'ECON_ORDER outcome="{}" source="quartermaster" order="o{}" realm=Albion state="{}"'
        for n in range(20):
            log.add(10 + n, order.format("made", n, "made"))
        for n in range(10):
            log.add(200 + n, order.format("expired", n, "made"))
        log.add(300, 'ECON_COMMISSION outcome="hour" realm=Albion posted=20 delivered=10 expired=10 withdrawn=0')
        for hour in range(1, 6):
            log.add(hour * 60, "ECON_SUPPLY hour=x realm=All")
        c = check(run4(log)[1], "977-commissions")
        self.assertEqual(c["status"], "FAIL", c["why"])
        self.assertEqual((c["sum_share"][0]["num"], c["sum_share"][0]["den"], c["sum_share"][0]["pct"]), (10, 20, 50.0))
        self.assertEqual(c["count"][2]["count"], 10)                            # made, never handed over

    def test_977_a_blocked_equip_fails_even_in_the_last_partial_hour(self):
        log = Log().start()
        for hour in range(1, 10):
            log.add(hour * 60, 'ECON_UNDRESS_GUARD event="hour" checked=400 blocked=0 blocked_since_start=0')
        log.add(9 * 60 + 30, 'ECON_UNDRESS_GUARD event="blocked" bot="Aelf" id=7 realm=Albion level=50 slot=TorsoArmor '
                             'item="Robe" worn="Hauberk" source="exchange" before=900 after=400', level="WRN")
        c = check(run4(log)[1], "977-undress-guard")
        self.assertEqual(c["status"], "FAIL", c["why"])

    def test_text_report_shows_the_sum_share(self):
        log = Log().start().add(60, 'ECON_COMMISSION outcome="hour" realm=Albion posted=60 delivered=30 expired=10')
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "server.log"
            path.write_text(log.text(), encoding="utf-8")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                rc.main([str(path), "--year", "2026", "--checklist", "rc4"])
        self.assertIn("sum share: ECON_COMMISSION outcome=hour sum(expired) / sum(delivered+expired): 10 of 40 (25%, bar "
                      "50%, needs a total of 20; 1 lines)", out.getvalue())


class GmTestPlan(unittest.TestCase):
    def test_every_command_in_the_plan_is_registered_in_the_server(self):
        """docs/RC4-GM-TEST-PLAN.md names only commands the server registers (CmdAttribute "&name" or an alias)."""
        plan = (REPO / "docs" / "RC4-GM-TEST-PLAN.md").read_text(encoding="utf-8")
        named = set(re.findall(r"`/([a-z]+)\b", plan))
        self.assertGreater(len(named), 20)
        code = "\n".join(p.read_text(encoding="utf-8", errors="replace") for p in SERVER.rglob("*.cs")
                         if "Tests" not in p.parts and ("commands" in p.parts or "Cmd" in p.read_text(errors="replace")[:4000]))
        missing = sorted(n for n in named if f'"&{n}"' not in code)
        self.assertEqual(missing, [])

    def test_the_plan_uses_only_its_allowlist(self):
        """Every command the plan tells the agent to type is on its allowlist; nothing on the ban list is allowed."""
        plan = (REPO / "docs" / "RC4-GM-TEST-PLAN.md").read_text(encoding="utf-8")
        allow_part = plan.split("**Allowlist", 1)[1].split("**Never type these**", 1)[0]
        ban_part = plan.split("**Never type these**", 1)[1].split("**Owner decision 136A", 1)[0]
        allowed = set(re.findall(r"`/([a-z]+)\b", allow_part))
        banned = set(re.findall(r"`/([a-z]+)\b", ban_part)) - {"player", "epictest"}   # banned except the read-only forms
        rest = plan.replace(ban_part, "")
        used = set(re.findall(r"`/([a-z]+)\b", rest))
        self.assertEqual(sorted(used - allowed), [])
        self.assertEqual(sorted(allowed & banned), [])
        for needed in ("cast", "heal", "resetability", "speclock", "crafting", "jump", "zone", "minorelic"):
            self.assertIn(needed, banned)

    def test_the_plan_ends_with_the_rc4_checklist(self):
        plan = (REPO / "docs" / "RC4-GM-TEST-PLAN.md").read_text(encoding="utf-8")
        self.assertIn("--checklist rc4", plan.split("## 4.")[-1])


if __name__ == "__main__":
    unittest.main()
