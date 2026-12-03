"""Issue #475: the session chat log into transcripts (session_transcript.py) and the say gate's ratchet (say_gate_ratchet.py).
Synthetic rows only; no played log.

  python -m unittest discover -s tools/bot-voices/tests -v
"""
import json
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))

import say_gate_ratchet  # noqa: E402
import session_transcript as st  # noqa: E402

LOG = """\
11/24 20:00:00 | CHAT_SESSION build=1.2.3 commit=abc1234 rows=say,hear,held,burst,flag gate=pass-through
11/24 20:00:05 | CHAT_SAY seq=2 t=5000 ch=faction room="Albion" realm=Albion from="Marelle" id=7 kind=gamebot src=ambient via=X.Y act=? line=? contract=none styled=? rule=pass heard="Chris" text="anyone for Mularn?"
11/24 20:00:09 | CHAT_HEAR seq=3 t=9000 ch=tell room="Marelle" realm=Albion from="Chris" to="Marelle" intent=Location zone="Camelot" grouped="" heard="Chris" text="I'm by camp station"
11/24 20:00:11 | CHAT_SAY seq=4 t=11000 ch=tell room="Chris" realm=Albion from="Marelle" to="Chris" re=3 src=player_reply via=X.Y act=? line=? contract=none styled=? rule=pass heard="Chris" text="lol Chris"
11/24 20:00:12 | CHAT_SAY seq=5 t=12000 ch=group room="group:Sven" realm=Albion from="Sven" src=other via=X.Y act=? line=? contract=none styled=? rule=pass heard="Other" text="not for Chris"
11/24 20:00:20 | CHAT_HELD seq=6 t=20000 ch=faction realm=Albion to="Chris" outcome=silent code=no-fit rule="none" score=0 trigger="player Chris" reason="nothing fit"
11/24 20:00:30 | SCREEN_BURST seq=7 t=30000 to="Chris" realm=Albion type=25 n=10 window=900ms key="*'s weapon returns to normal." text="XxEvilxX's weapon returns to normal."
11/24 20:30:00 | CHAT_FLAG seq=8 t=40000 to="Chris" realm=Albion at=4 ch=tell lines="2,4" zone="Camelot" note="a laugh to Chris's place"
11/24 21:00:00 | CHAT_SAY seq=9 t=50000 ch=faction room="Albion" realm=Albion from="Marelle" src=ambient via=X.Y act=? line=? contract=none styled=? rule=pass heard="Chris" text="gn all"
11/24 21:05:00 | CHAT_SESSION build=1.2.4 commit=def5678 rows=say,hear,held,burst,flag gate=pass-through
11/24 21:05:10 | CHAT_SAY seq=1 t=1000 ch=say room="Camelot" realm=Albion from="Marelle" src=other via=X.Y act=? line=? contract=none styled=? rule=pass heard="Chris" text="hi"
11/24 21:05:11 | DOL.GS.Something | not a gate row
"""


class TranscriptTests(unittest.TestCase):
    def setUp(self):
        self.dir = Path(tempfile.mkdtemp())
        self.log = self.dir / "session-chat.log"
        self.log.write_text(LOG, encoding="utf-8")

    def test_rows_are_split_by_build_and_never_mixed(self):
        parts = st.sections(st.read_rows([self.log], 2026))
        self.assertEqual([p["build"] for p in parts], ["1.2.3", "1.2.4"])
        self.assertEqual(len(parts[0]["rows"]), 8)
        self.assertEqual(len(parts[1]["rows"]), 1)

    def test_the_transcript_is_the_players_screen_with_names_masked(self):
        out = self.dir / "out"
        self.assertEqual(st.main([str(self.log), "--out", str(out), "--year", "2026"]), 0)
        md = (out / "session-11-24-1.2.3-Player1.md").read_text(encoding="utf-8")
        self.assertIn("(Marelle) <Faction> anyone for Mularn?", md)
        self.assertIn('You send, "I\'m by camp station" to Marelle', md)
        self.assertIn('Marelle sends, "lol Player1"', md)
        self.assertIn("-- held (faction, nobody): no-fit", md)
        self.assertIn("[System x10 in 900ms] XxEvilxX's weapon returns to normal.", md)
        self.assertIn(">>> /odd #8 marks 2,4: a laugh to Player1's place", md)
        self.assertNotIn("not for", md, "a line the player didn't get isn't on their screen")
        self.assertNotIn("Chris", md)
        lines = [json.loads(line) for line in (out / "session-11-24-1.2.3.jsonl").read_text(encoding="utf-8").splitlines()]
        self.assertNotIn("Chris", json.dumps(lines))
        self.assertEqual(lines[2]["re"], "3")
        self.assertEqual(lines[0]["seen_by"], ["Player1"])
        # Screen order: the rows' order in the file.
        order = [line.split("#", 1)[1].split()[0] for line in md.splitlines() if line[:2].isdigit()]
        self.assertEqual(order, ["2", "3", "4", "6", "7", "8", "9"])

    def test_defects_are_counted_per_hour_per_channel_per_build(self):
        summary = self.dir / "summary.json"
        st.main([str(self.log), "--json", str(summary), "--year", "2026"])
        first, second = json.loads(summary.read_text(encoding="utf-8"))
        self.assertEqual(first["build"], "1.2.3")
        self.assertEqual(first["hours"], 1.0)
        self.assertEqual(first["flags"], 1)
        self.assertEqual(first["per_hour"], 1.0)
        self.assertEqual(first["per_channel"], {"tell": {"flags": 1, "per_hour": 1.0}})
        self.assertEqual(first["bursts"], 1)
        self.assertEqual(first["held"], 1)
        self.assertEqual(second["flags"], 0)

    def test_a_log_without_rows_says_so(self):
        empty = self.dir / "empty.log"
        empty.write_text("11/24 20:00:00 | INF | DOL | nothing\n", encoding="utf-8")
        self.assertEqual(st.main([str(empty)]), 2)


class RatchetTests(unittest.TestCase):
    def test_sends_inside_a_gate_call_are_not_raw(self):
        lines = [
            '        BotSayGate.Say(new BotSayGate.Utterance("group", bot.Name, bot.Realm, text), said =>',
            "        {",
            '            bot.Group.SendMessageToGroupMembers(bot, said, eChatType.CT_Group, eChatLoc.CL_ChatWindow); // (a ")" here',
            "            return said;",
            "        });",
            "        player.Out.SendMessage(\"(raw) text\", eChatType.CT_System, eChatLoc.CL_SystemWindow);",
        ]
        self.assertEqual(say_gate_ratchet.gated_lines(lines), {0, 1, 2, 3, 4})

    def test_a_rise_fails_and_a_fall_is_reported(self):
        rises, falls = say_gate_ratchet.check({"a.cs": 3, "new.cs": 1}, {"a.cs": 2, "b.cs": 4})
        self.assertEqual(len(rises), 2)
        self.assertEqual(len(falls), 1)

    def test_the_repository_passes_its_own_ratchet(self):
        counts, outside, gate_calls = say_gate_ratchet.scan()
        self.assertEqual(outside, [], "only BotSayGate.cs records a bot line")
        baseline = json.loads(say_gate_ratchet.BASELINE.read_text(encoding="utf-8"))
        rises, _ = say_gate_ratchet.check(counts, baseline["raw_sends"])
        self.assertEqual(rises, [])
        self.assertGreaterEqual(gate_calls, 17, "the 17 wire exits go through the gate")


CHAT = """\
12/01 20:00:00 | CHAT_SESSION build=1.2.3 commit=abc1234 rows=say,hear,held,burst,flag gate=pass-through
12/01 20:00:05 | CHAT_SAY seq=2 t=5000 ch=group room="group:Sven" realm=Albion from="Sven" id=11 kind=gamebot src=other via=X.Y act=rvr_call line=rvr:Inc contract=some styled=? rule=pass heard="Chris" text="inc 4 mids mmg"
12/01 20:00:09 | CHAT_SAY seq=3 t=9000 ch=group room="group:Sven" realm=Albion from="Bria" id=12 kind=gamebot src=other via=X.Y act=rvr_call line=rvr:Controlled contract=some styled=? rule=pass heard="Chris" text="im mezzed"
12/01 20:00:20 | CHAT_SAY seq=4 t=20000 ch=faction room="Albion" realm=Albion from="Odo" id=13 kind=gamebot src=ambient via=X.Y act=? line=? contract=none styled=? rule=pass heard="Chris" text="8 hibs at crauchon road"
12/01 20:00:40 | CHAT_SAY seq=5 t=40000 ch=group room="group:Sven" realm=Albion from="Sven" id=11 kind=gamebot src=other via=X.Y act=rvr_call line=rvr:Inc contract=some styled=? rule=pass heard="Chris" text="inc 9 hibs"
12/01 20:00:50 | CHAT_SAY seq=6 t=50000 ch=faction room="Albion" realm=Albion from="Odo" id=13 kind=gamebot src=ambient via=X.Y act=? line=? contract=none styled=? rule=pass heard="Chris" text="anyone for a group?"
"""

SERVER = """\
12/01 20:00:04 | INF | DOL.GS.RvrFightCalls | RVR_VOICE_EVENT group=11 realm=Albion region=1 kind=Inc channel=group subject=none subjectId=0 class=Unknown caller=none enemyRealm=Midgard count=4 control=None place=hw-mmg stance=Engage skipped=0 said=1 speakerId=11 saidCount=4
12/01 20:00:09 | INF | DOL.GS.RvrFightCalls | RVR_VOICE_EVENT group=11 realm=Albion region=1 kind=Controlled channel=group subject=bot subjectId=12 class=Cleric caller=none enemyRealm=none count=0 control=Mezzed place=none stance=Engage skipped=0 said=1 speakerId=12 saidCount=0
12/01 20:00:19 | INF | DOL.GS.RvrFightCalls | RVR_VOICE_EVENT group=13 realm=Albion region=200 kind=Inc channel=faction subject=none subjectId=0 class=Unknown caller=none enemyRealm=Hibernia count=7 control=None place=emain-crauchon-road stance=Engage skipped=0 said=1 speakerId=13 saidCount=8
12/01 20:00:39 | INF | DOL.GS.RvrFightCalls | RVR_VOICE_EVENT group=11 realm=Albion region=1 kind=Inc channel=group subject=none subjectId=0 class=Unknown caller=none enemyRealm=Midgard count=3 control=None place=none stance=Engage skipped=0 said=1 speakerId=11 saidCount=9
"""


class RvrCallTests(unittest.TestCase):
    """#604 step 5: RvR call lines against the RVR_VOICE_EVENT rows. Synthetic rows only."""

    def setUp(self):
        self.dir = Path(tempfile.mkdtemp())
        self.chat = self.dir / "session-chat.log"
        self.chat.write_text(CHAT, encoding="utf-8")
        self.server = self.dir / "server.log"
        self.server.write_text(SERVER, encoding="utf-8")

    def result(self):
        rows = st.read_rows([self.chat, self.server], 2026)
        voice = st.read_voice_rows([self.chat, self.server], 2026)
        self.assertEqual(len(voice), 4, "server.log's layout is read")
        return st.check_rvr_calls(st.sections(rows)[0]["rows"], voice)

    def test_calls_backed_by_their_rows_match(self):
        result = self.result()
        self.assertEqual(result["calls"], 4, "small talk is no call")
        self.assertEqual(result["matched"], 3)
        self.assertEqual(result["unmatched"], [])

    def test_a_call_whose_row_saw_another_realm_or_count_contradicts(self):
        result = self.result()
        self.assertEqual(len(result["contradicting"]), 1)
        self.assertIn("inc 9 hibs", result["contradicting"][0])
        self.assertIn("names Hibernia, the event saw Midgard", result["contradicting"][0])

    def test_a_call_with_no_row_is_unmatched(self):
        self.server.write_text(SERVER.splitlines()[0] + "\n", encoding="utf-8")
        result = self.result_without_count_check()
        self.assertEqual(len(result["unmatched"]), 3)

    def result_without_count_check(self):
        rows = st.read_rows([self.chat, self.server], 2026)
        voice = st.read_voice_rows([self.server], 2026)
        return st.check_rvr_calls(st.sections(rows)[0]["rows"], voice)

    def test_the_fuzz_is_the_servers(self):
        self.assertEqual(st.fuzz_range(10), (7, 13))
        self.assertEqual(st.fuzz_range(1), (1, 1))
        self.assertEqual(st.fuzz_range(14), (10, 18))
        self.assertEqual(st.fuzz_range(0), (0, 0))

    def test_a_count_out_of_the_fuzz_contradicts(self):
        say = {"text": "inc 20 mids", "tag": "CHAT_SAY", "ch": "group"}
        self.assertIsNotNone(st.contradiction(say, {"kind": "Inc", "enemyRealm": "Midgard", "count": "5"}))
        self.assertIsNone(st.contradiction(say, {"kind": "Inc", "enemyRealm": "Midgard", "count": "18"}))

    def test_the_cli_prints_the_check(self):
        out = self.dir / "summary.json"
        self.assertEqual(st.main([str(self.chat), str(self.server), "--rvr-calls", "--json", str(out), "--year", "2026"]), 0)
        summary = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(summary[0]["rvr_calls"]["matched"], 3)



RC5_CHAT = """\
12/02 19:11:40 | CHAT_SESSION build=1.2.3 commit=e3e9016370dd rows=say,hear,held,burst,flag gate=pass-through
12/02 19:11:49 | CHAT_SAY seq=341 t=1950999 ch=faction room="Albion" realm=Albion from="Edenred" id=21 kind=gamebot src=alarm via=AutonomousLivingServer.ObserveEnemies act=? line=? contract=none styled=? rule=pass heard="Chris" text="6 mids at Hlidskialf Faste, who wants to fight"
12/02 19:11:55 | CHAT_SAY seq=342 t=1956999 ch=faction room="Albion" realm=Albion from="Tragrek" id=1925 kind=gamebot src=thread ex=2049 i=1 role=answerer via=AutonomousBotChatCoordinator.PlayThread~ act=? line=? contract=none styled=? rule=pass heard="Chris" text="heard 6 hibs at breifine, just now, verily"
"""

# Another Albion group's inc of another realm in the same seconds (what the rc.5 check matched both lines to).
RC5_OTHER = ("12/02 19:11:44 | INF | DOL.GS.RvrFightCalls | RVR_VOICE_EVENT group=40 realm=Albion region=1 kind=Inc channel=group "
             "subject=none subjectId=0 class=Unknown caller=none enemyRealm={other} count=5 control=None place=none stance=Engage skipped=0\n")

RC5_OWN = """\
12/02 19:11:49 | INF | DOL.GS.RvrFightCalls | RVR_VOICE_EVENT group=21 realm=Albion region=100 kind=Inc channel=faction subject=none subjectId=0 class=Unknown caller=none enemyRealm=Midgard count=6 control=None place=none stance=Engage skipped=0 said=1 speakerId=21 saidCount=6
12/02 19:11:55 | INF | DOL.GS.RvrFightCalls | RVR_VOICE_EVENT group=1925 realm=Albion region=200 kind=Inc channel=faction subject=none subjectId=0 class=Unknown caller=none enemyRealm=Hibernia count=6 control=None place=none stance=Engage skipped=0 said=1 speakerId=1925 saidCount=6
"""


class Rc5FactionIncTests(unittest.TestCase):
    """#604 after rc.5: the frontier alarm and a thread's sighting answer write their own rows (AutonomousLivingServer.
    ObserveEnemies, AutonomousBotChatCoordinator.SightingAnswerRow), so another group's inc no longer stands in for them."""

    def check(self, server: str) -> dict:
        folder = Path(tempfile.mkdtemp())
        chat, log = folder / "session-chat.log", folder / "server.log"
        chat.write_text(RC5_CHAT, encoding="utf-8")
        log.write_text(server, encoding="utf-8")
        rows = st.read_rows([chat], 2026)
        return st.check_rvr_calls(st.sections(rows)[0]["rows"], st.read_voice_rows([log], 2026))

    def test_without_their_own_rows_another_groups_inc_contradicts_them(self):
        result = self.check(RC5_OTHER.format(other="Hibernia") + RC5_OTHER.replace("19:11:44", "19:11:58").format(other="Midgard"))
        self.assertEqual(result["calls"], 2)
        self.assertEqual(len(result["contradicting"]), 2, "the rc.5 finding")

    def test_with_their_own_rows_both_match(self):
        result = self.check(RC5_OWN + RC5_OTHER.format(other="Hibernia") + RC5_OTHER.replace("19:11:44", "19:11:58").format(other="Midgard"))
        self.assertEqual(result["matched"], 2)
        self.assertEqual(result["contradicting"], [])
        self.assertEqual(result["unmatched"], [])

if __name__ == "__main__":
    unittest.main()
