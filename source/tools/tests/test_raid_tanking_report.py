"""Tests of raid_tanking_report.py (#828 step 5) and the #644 recovery fields in the raid row parser, on synthetic rows in the
layout of LivingRows.Raid.cs's and LivingRows.RaidMechanics.cs's Format* functions (no real log).

    python3 -m unittest source/tools/tests/test_raid_tanking_report.py
"""
import contextlib
import io
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(HERE))
import raid_postmortem as pm  # noqa: E402
import raid_tanking_report as rt  # noqa: E402
from living_report_sections import _raid  # noqa: E402

K = "dungeon-albion-corrupt"


def at(clock):
    return f"12/02 {clock} | INF | DOL.GS.LivingRows | "


def pull(clock, aid, boss="Aidon the Archwizard", build="abc1234", prev=None):
    row = (f"RAID_ATTEMPT attempt={aid} event={K} kind=dungeon region=277 boss=\"{boss}\" n=1 size=60 period=48 sizePct=125 "
           f"sf=0 roles=8:16:4:32 classes=Cleric:10,Armsman:8 players=0 build={build}")
    if prev:
        row += f" prev={prev} wipeToPullS=240"
    return at(clock) + row


def end(clock, aid, outcome="wipe", rezzed="3", deaths=1):
    tail = "" if rezzed is None else f" rezzed={rezzed}"
    return at(clock) + (f"RAID_ATTEMPT_END attempt={aid} outcome={outcome} secs=300 engaged=60 fallen=40 died=35 left=5 deaths={deaths} "
                        f"health=60 lowest=20{tail}")


def death(clock, aid, t, role):
    return at(clock) + (f"RAID_DEATH attempt={aid} t={t} idx=4 kind=gamebot player=0 class=Armsman role={role} level=50 "
                        f"killerKind=boss killer=\"Aidon the Archwizard\" source=melee spellId=0 mechanic=- dist=120 healersIn=6 "
                        f"attackers=1")


def threat(clock, aid, to, why, held=5000):
    return at(clock) + (f"RAID_THREAT attempt={aid} boss=\"Aidon the Archwizard\" t=10 from=tank to={to} toKind=gamebot why={why} "
                        f"heldMs={held}")


def roles(clock, aid, role, healed=0, over=0, taunts=0, held=0, low="0"):
    tail = "" if low is None else f" lowMs={low}"
    return at(clock) + (f"RAID_ROLE_TOTALS attempt={aid} role={role} raiders=8 dealtBoss=100 dealtAdds=0 took=0 healed={healed} "
                        f"overheal={over} deaths=0 cc=0 interrupts=0 powerOuts=0 classes=Armsman:8/100/0 taunts={taunts} "
                        f"heldMs={held}{tail}")


def recovery(clock, aid, prev):
    return at(clock) + (f"RAID_RECOVERY attempt={aid} prev={prev} wipeToPullS=240 dead=35 rezzed=20 released=10 stillDead=5 "
                        f"lastRezS=180 gatherS=60")


RUN = [
    pull("10:00:00", f"{K}.1"),
    threat("10:00:10", f"{K}.1", "tank", "taunt"),
    threat("10:00:20", f"{K}.1", "healer", "threat"),
    death("10:01:00", f"{K}.1", 60, "tank"),
    end("10:05:00", f"{K}.1"),
    roles("10:05:00", f"{K}.1", "tank", taunts=6, held=200_000, low="50000"),
    roles("10:05:00", f"{K}.1", "healer", healed=6000, over=2000, held=50_000, low="0"),
    roles("10:05:00", f"{K}.1", "buffer"),
    roles("10:05:00", f"{K}.1", "attacker"),
    "12/02 10:05:30 | INF | DOL.GS.RaidHealerPowerLog | RAID_HEALER_POWER region=277 transfers=0 power=0 givers=0 receivers=0 "
    "songs=0 triage=0 held=0 seconds=60 tankHeld=7",
    pull("10:09:00", f"{K}.2", prev=f"{K}.1"),
    recovery("10:09:00", f"{K}.2", f"{K}.1"),
    end("10:15:00", f"{K}.2", outcome="killed", rezzed="0", deaths=0),
]


class RecoveryRows(unittest.TestCase):
    def test_the_recovery_row_joins_its_pull_and_its_fields_are_the_servers(self):
        found = _raid.attempts(RUN)
        second = next(a for a in found if a.id == f"{K}.2")
        self.assertEqual((second.recovery["prev"], second.recovery["rezzed"], second.recovery["stillDead"]), (f"{K}.1", "20", "5"))
        self.assertEqual(_raid.check(RUN), [], "rezzed=, lowMs= and RAID_RECOVERY are the server's fields")

    def test_older_rows_without_the_new_fields_still_read(self):
        old = [pull("10:00:00", f"{K}.1"), end("10:05:00", f"{K}.1", rezzed=None, deaths=0),
               roles("10:05:00", f"{K}.1", "tank", low=None)]
        self.assertEqual(_raid.check(old), [])

    def test_a_field_out_of_order_is_a_problem(self):
        bad = [at("10:00:00") + f"RAID_RECOVERY attempt={K}.2 wipeToPullS=1 prev={K}.1 dead=0 rezzed=0 released=0 stillDead=0 "
                                "lastRezS=- gatherS=-"]
        self.assertTrue(_raid.check(bad))

    def test_the_postmortem_shows_the_recovery_and_the_rezzes(self):
        found = _raid.attempts(RUN)
        second = next(a for a in found if a.id == f"{K}.2")
        first = next(a for a in found if a.id == f"{K}.1")
        self.assertIn("20 rezzed, 10 released and 5 still dead", pm.report(second, RUN))
        text = pm.report(first, RUN)
        self.assertIn("Rezzed during it: 3.", text)
        self.assertIn("Under 40%", text)


class TankingReport(unittest.TestCase):
    def test_the_run_is_summed_per_role_and_per_attempt(self):
        s = rt.summarise(RUN)
        self.assertEqual((s["attempts"], s["diag_attempts"], s["threat_changes"]), (2, 1, 2))
        self.assertEqual(s["to"], {"tank": 1, "healer": 1})
        self.assertEqual(s["why"], {"taunt": 1, "threat": 1})
        self.assertEqual(s["tank_deaths"], 1)
        self.assertEqual(s["tank_held"], 7)
        self.assertAlmostEqual(s["overheal_share"], 0.25)
        self.assertAlmostEqual(rt.tank_low_share(s), 0.25, msg="lowMs 50 s of the tanks' 200 s held")
        self.assertEqual(s["bosses"]["Aidon the Archwizard"]["killed"], 1)

    def test_without_low_rows_the_time_under_40_is_unknown_not_zero(self):
        old = [pull("10:00:00", f"{K}.1"), end("10:05:00", f"{K}.1"), roles("10:05:00", f"{K}.1", "tank", held=1000, low=None)]
        self.assertIsNone(rt.tank_low_share(rt.summarise(old)))
        self.assertIsNone(rt.tank_low_share(rt.RC2), "rc.2 had no lowMs=")

    def test_the_owner_line_says_up_only_when_tank_deaths_per_attempt_rise(self):
        run = {"tank_deaths": 3, "attempts": 2}
        self.assertIn("**up**", rt.compare_tank_deaths(run, {"tank_deaths": 2, "attempts": 4}))
        self.assertIn("**not up**", rt.compare_tank_deaths(run, {"tank_deaths": 6, "attempts": 4}))
        self.assertIn("no tank-death count", rt.compare_tank_deaths(run, rt.RC2))

    def test_the_report_runs_on_files_against_rc2_and_against_a_baseline_log(self):
        with tempfile.TemporaryDirectory() as tmp:
            log = Path(tmp) / "server.log"
            log.write_text("\n".join(RUN) + "\n", encoding="utf-8")
            for extra in ([], ["--baseline", str(log)]):
                buf = io.StringIO()
                with contextlib.redirect_stdout(buf):
                    self.assertEqual(rt.main([str(log)] + extra), 0)
                text = buf.getvalue()
                self.assertIn("| to healer |", text)
                self.assertIn("Overheal share: run 25%", text)
                self.assertIn("Tanks' time under 40% while holding the boss: run 25%", text)
            self.assertIn("rc.2 (4f5a2aaf, #709)", self._run_default(log))

    @staticmethod
    def _run_default(log):
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf):
            rt.main([str(log)])
        return buf.getvalue()


if __name__ == "__main__":
    unittest.main()
