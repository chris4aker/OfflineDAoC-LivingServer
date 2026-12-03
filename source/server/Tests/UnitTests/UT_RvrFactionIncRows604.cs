using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #604, rc.5 transcript (build e3e9016370dd, 17:34-23:10): the two "contradicting" field incs were not
    /// AutonomousChatFieldTalk.FieldInc lines. 19:11:49 was the frontier alarm ("6 mids at Hlidskialf Faste, who wants to
    /// fight", AutonomousLivingServer.ObserveEnemies) and 22:29:15 a thread's answer off the realm's sightings ("heard 6 hibs at
    /// breifine, just now", AutonomousChatLiveAnswers.EnemySighting). Neither wrote its own RVR_VOICE_EVENT row (and the alarm's
    /// CHAT_SAY row had no id=), so session_transcript.py --rvr-calls matched each to another group's inc of another realm.
    /// Both now write their row with the realm and count the line was made from. Pure rules and source pins; tests only.
    /// </summary>
    [TestFixture]
    public class UT_RvrFactionIncRows604
    {
        private static string Repo()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null);
            return dir;
        }

        private static string Code(params string[] parts) =>
            File.ReadAllText(Path.Combine(new[] { Repo(), "source", "server", "GameServer" }.Concat(parts).ToArray())).Replace("\r\n", "\n");

        [Test]
        public void A_faction_inc_row_names_the_speaker_the_enemy_realm_and_the_counts()
        {
            string row = RvrFightCalls.FactionIncRow(5_000, 1925, 163, eRealm.Albion, eRealm.Hibernia, 6, 6, null);
            Assert.That(row, Does.StartWith("RVR_VOICE_EVENT group=1925 realm=Albion region=163 kind=Inc channel=faction"));
            Assert.That(row, Does.Contain("enemyRealm=Hibernia count=6"));
            Assert.That(row, Does.EndWith("said=1 speakerId=1925 saidCount=6"));
            Assert.That(RvrFightCalls.FactionIncRow(5_000, 7, 163, eRealm.Albion, eRealm.Midgard, 14, 10, null),
                Does.Contain("enemyRealm=Midgard count=14").And.EndWith("speakerId=7 saidCount=10"));
        }

        [Test]
        public void The_alarm_row_says_the_count_the_alarm_line_says()
        {
            foreach (int count in Enumerable.Range(1, 60))
                Assert.That(AutonomousLivingServer.AlarmSaidCount(count).ToString(), Is.EqualTo(AutonomousLivingServer.AlarmSize(count)), $"{count} enemies");
            Assert.That(AutonomousLivingServer.AlarmSaidCount(6), Is.EqualTo(6));
            Assert.That(AutonomousLivingServer.AlarmSaidCount(9), Is.EqualTo(9));
            Assert.That(AutonomousLivingServer.AlarmSaidCount(10), Is.EqualTo(10));
            Assert.That(AutonomousLivingServer.AlarmSaidCount(14), Is.EqualTo(10));
            Assert.That(AutonomousLivingServer.AlarmSaidCount(23), Is.EqualTo(20));
        }

        [Test]
        public void A_sighting_answer_says_its_count_only_from_three_to_seven()
        {
            var now = new DateTime(2026, 12, 2, 22, 29, 15, DateTimeKind.Utc);
            ChatNewsItem Seen(int size) => new("enemy_seen", eRealm.Albion, now) { Enemy = eRealm.Hibernia, Zone = "Breifine", Size = size };
            Assert.That(AutonomousChatLiveAnswers.SightingSaidCount(null), Is.Zero);
            Assert.That(AutonomousChatLiveAnswers.SightingSaidCount(Seen(2)), Is.Zero, "a couple");
            Assert.That(AutonomousChatLiveAnswers.SightingSaidCount(Seen(3)), Is.EqualTo(3));
            Assert.That(AutonomousChatLiveAnswers.SightingSaidCount(Seen(6)), Is.EqualTo(6));
            Assert.That(AutonomousChatLiveAnswers.SightingSaidCount(Seen(7)), Is.EqualTo(7));
            Assert.That(AutonomousChatLiveAnswers.SightingSaidCount(Seen(8)), Is.Zero, "big group of");
            for (int seed = 0; seed < 8; seed++)
            {
                string text = AutonomousChatLiveAnswers.SightingText(Seen(6), now, new Random(seed));
                Assert.That(text, Does.Contain("6 hibs"), "the text says the count the row says");
            }
        }

        [Test]
        public void A_sighting_answer_writes_its_row_once_when_the_answer_is_said()
        {
            var item = new ChatNewsItem("enemy_seen", eRealm.Albion, DateTime.UtcNow) { Enemy = eRealm.Hibernia, Zone = "Breifine", Size = 6 };
            var rows = new List<(eRealm Enemy, int Heads, int Said)>();
            Action<GameBot, int> onLine = AutonomousBotChatCoordinator.SightingAnswerRow(item, "heard 6 hibs at breifine, just now",
                (_, enemy, heads, said) => rows.Add((enemy, heads, said)));
            Assert.That(onLine, Is.Not.Null);
            onLine(null, 0);
            onLine(null, 2);
            Assert.That(rows, Is.Empty, "the question and a third bot's chime are not the answer");
            onLine(null, 1);
            onLine(null, 1);
            onLine(null, 2);
            Assert.That(rows, Is.EqualTo(new[] { (eRealm.Hibernia, 6, 6) }), "one row, the sighting's realm and count");
            Assert.That(AutonomousBotChatCoordinator.SightingAnswerRow(null, "quiet atm"), Is.Null, "no sighting, no row");
            Assert.That(AutonomousBotChatCoordinator.SightingAnswerRow(item, " "), Is.Null, "no answer, no row");
        }

        [Test]
        public void A_faction_line_names_the_bot_that_said_it()
        {
            Assert.That(AutonomousBotChatCoordinator.SpeakerBody("Edenred", "Edenred", "Tragrek", s => s), Is.EqualTo("Edenred"), "the passed speaker first");
            Assert.That(AutonomousBotChatCoordinator.SpeakerBody("Tragrek", "Edenred", "Tragrek", s => s), Is.EqualTo("Tragrek"), "else the tagged one");
            Assert.That(AutonomousBotChatCoordinator.SpeakerBody("Tragrek", null, "Tragrek", s => s), Is.EqualTo("Tragrek"));
            Assert.That(AutonomousBotChatCoordinator.SpeakerBody("Bran", "Edenred", "Tragrek", s => s), Is.Null, "neither is the speaker");
            Assert.That(AutonomousBotChatCoordinator.SpeakerBody<string>("Bran", null, null, s => s), Is.Null);
        }

        [Test]
        public void The_alarm_and_the_sighting_answer_are_wired_to_their_rows()
        {
            string events = Code("bots", "autonomous", "AutonomousLivingServer.Events.cs");
            Assert.That(events, Does.Contain("if (Speak(bot, Channel.Faction, line))\n                RvrFightCalls.LogFactionInc(bot, enemy, count, AlarmSaidCount(count));"));
            string living = Code("bots", "autonomous", "AutonomousLivingServer.cs");
            Assert.That(living, Does.Contain("AutonomousBotChatCoordinator.BroadcastFaction(bot.Name, bot.Realm, text, speaker: bot)"));
            string coordinator = Code("bots", "autonomous", "AutonomousBotChatCoordinator.cs");
            Assert.That(coordinator, Does.Contain("BroadcastFactionAsWritten(speakerName, realm, AutonomousRoleplayers.VoiceByName(speakerName, realm, message), kind, speaker)"));
            Assert.That(coordinator, Does.Contain("{ Body = SpeakerBody(speakerName, speaker, source?.Speaker, bot => bot.Name) }"));
            Assert.That(coordinator, Does.Contain("AutonomousChatLiveAnswers.EnemySighting(answerer, random, out sighting)"));
            Assert.That(coordinator, Does.Contain("KnownAnswer(starter, answerer, said, random, out sighting)"));
            Assert.That(coordinator, Does.Contain("onLine: faction ? SightingAnswerRow(sighting, known) : null"));
            Assert.That(coordinator, Does.Contain("onLine?.Invoke(bot, line.Who);"));
            string answers = Code("bots", "autonomous", "AutonomousChatLiveAnswers.cs");
            Assert.That(answers, Does.Contain("from = latest;"));
        }
    }
}
